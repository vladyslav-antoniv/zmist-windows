using Zmist.Core.Settings;

namespace Zmist.Core.Costs;

/// <summary>The daily limit of 1.0 spec §7.4.</summary>
public enum DailyLimitState
{
    Normal,
    /// <summary>80 % reached: the meter turns red.</summary>
    Warning,
    /// <summary>100 % reached and the user has not answered the banner yet.</summary>
    ReachedAsking,
    /// <summary>100 % reached and the user said "No": silent until tomorrow.</summary>
    ReachedDeclined,
}

public static class DailyLimit
{
    /// <summary>The limit in force today: doubled after "Yes, double it", until midnight.</summary>
    public static Money EffectiveLimit(AppSettings settings, DateTimeOffset today, TimeZoneInfo zone)
    {
        if (settings.DailyLimitDoubledOn is { } doubled && SameDay(doubled, today, zone))
        {
            return settings.DailyLimit * 2;
        }
        return settings.DailyLimit;
    }

    public static DailyLimitState State(Money spent, AppSettings settings, DateTimeOffset today, TimeZoneInfo zone)
    {
        var limit = EffectiveLimit(settings, today, zone);
        if (spent >= limit)
        {
            if (settings.DailyLimitDeclinedOn is { } declined && SameDay(declined, today, zone))
            {
                return DailyLimitState.ReachedDeclined;
            }
            return DailyLimitState.ReachedAsking;
        }
        var warningLine = (long)Math.Round(limit.Nanodollars * Budgets.DailyLimitWarningShare, MidpointRounding.AwayFromZero);
        return spent.Nanodollars >= warningLine ? DailyLimitState.Warning : DailyLimitState.Normal;
    }

    /// <summary>Answers are allowed below the limit only; recording never stops.</summary>
    public static bool AllowsAnswers(DailyLimitState state) => state is DailyLimitState.Normal or DailyLimitState.Warning;

    /// <summary>Today's spending against today's limit, read from the books.</summary>
    public sealed record Check(Money Spent, Money Limit, DailyLimitState State);

    public static async Task<Check> CheckAsync(ICostLedger ledger, ISettingsStore settings, DateTimeOffset now, TimeZoneInfo zone, CancellationToken cancellationToken = default)
    {
        var (start, end) = Today(now, zone);
        var current = settings.LoadSettings();
        var spent = await ledger.SpentAsync(start, end, cancellationToken);
        return new Check(spent, EffectiveLimit(current, start, zone), State(spent, current, start, zone));
    }

    /// <summary>Midnight to midnight in the user's time zone.</summary>
    public static (DateTimeOffset Start, DateTimeOffset End) Today(DateTimeOffset now, TimeZoneInfo zone)
    {
        var local = TimeZoneInfo.ConvertTime(now, zone);
        var midnight = new DateTime(local.Year, local.Month, local.Day, 0, 0, 0, DateTimeKind.Unspecified);
        var start = new DateTimeOffset(midnight, zone.GetUtcOffset(midnight));
        var nextMidnight = midnight.AddDays(1);
        var end = new DateTimeOffset(nextMidnight, zone.GetUtcOffset(nextMidnight));
        return (start, end);
    }

    private static bool SameDay(DateTimeOffset first, DateTimeOffset second, TimeZoneInfo zone) =>
        TimeZoneInfo.ConvertTime(first, zone).Date == TimeZoneInfo.ConvertTime(second, zone).Date;
}
