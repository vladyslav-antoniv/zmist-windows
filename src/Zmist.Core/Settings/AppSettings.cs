using Zmist.Core.Costs;

namespace Zmist.Core.Settings;

public enum JsonExportFormat
{
    Simple,
    Full,
}

public enum HotkeyHands
{
    Both,
    Right,
    Left,
}

/// <summary>What the user sets on screen 17 «Settings». Keys live in Credential Manager, not here.</summary>
public sealed record AppSettings
{
    public HotkeyHands HotkeyHands { get; init; } = HotkeyHands.Both;
    public Money DailyLimit { get; init; } = Budgets.DefaultDailyLimit;
    public JsonExportFormat JsonExportFormat { get; init; } = JsonExportFormat.Simple;
    public bool KeepsHistory { get; init; } = true;
    public bool FinishedOnboarding { get; init; }
    /// <summary>The day the user answered "Yes, double it".</summary>
    public DateTimeOffset? DailyLimitDoubledOn { get; init; }
    /// <summary>The day the user answered "No": answers stay off until tomorrow.</summary>
    public DateTimeOffset? DailyLimitDeclinedOn { get; init; }
    /// <summary>A whole-screen screenshot keeps Zmist's own windows (1.0 spec §4.7).</summary>
    public bool ScreenshotIncludesZmist { get; init; }
    /// <summary>The "share a window, not the screen" reminder was shown (§6.3, once).</summary>
    public bool ShareWindowReminderShown { get; init; }
}

public interface ISettingsStore
{
    /// <summary>Defaults when nothing was saved yet. Unreadable saved settings throw.</summary>
    AppSettings LoadSettings();

    void SaveSettings(AppSettings settings);
}

public sealed class InMemorySettingsStore(AppSettings? settings = null) : ISettingsStore
{
    private readonly Lock _lock = new();
    private AppSettings _settings = settings ?? new AppSettings();

    public AppSettings LoadSettings()
    {
        lock (_lock)
        {
            return _settings;
        }
    }

    public void SaveSettings(AppSettings settings)
    {
        lock (_lock)
        {
            _settings = settings;
        }
    }
}
