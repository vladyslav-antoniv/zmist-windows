using Zmist.Core.Storage;
using Zmist.Core.Storage.Records;

namespace Zmist.Core.Costs;

/// <summary>The four rows of screen 15 «Costs».</summary>
public enum CostGroup
{
    Transcription,
    QuickAnswers,
    DetailedAnswers,
    FilePreparation,
}

public sealed record CostRow
{
    public Money Total { get; init; } = Money.Zero;
    /// <summary>Answers counted (quick or detailed), or streams for transcription.</summary>
    public int Count { get; init; }
    public long AudioMilliseconds { get; init; }
    public IReadOnlySet<string> Models { get; init; } = new HashSet<string>();

    /// <summary>"≈8 cents each" on screen 15; <c>null</c> when nothing was counted.</summary>
    public Money? AveragePerAnswer => Count > 0 ? new Money(Total.Nanodollars / Count) : null;
}

public sealed class CostBreakdown
{
    private readonly Dictionary<CostGroup, CostRow> _rows = [];

    public IReadOnlyDictionary<CostGroup, CostRow> Rows => _rows;

    public Money Total => _rows.Values.Aggregate(Money.Zero, (sum, row) => sum + row.Total);

    public CostRow Row(CostGroup group) => _rows.GetValueOrDefault(group) ?? new CostRow();

    public static CostGroup GroupOf(UsageStep step) => step switch
    {
        UsageStep.Transcription => CostGroup.Transcription,
        UsageStep.CacheWarm or UsageStep.QuickAnswer or UsageStep.RollingSummary or UsageStep.AfterCallSummary => CostGroup.QuickAnswers,
        UsageStep.PageSelection or UsageStep.DetailedAnswer => CostGroup.DetailedAnswers,
        UsageStep.PageDescription or UsageStep.FileMap => CostGroup.FilePreparation,
        _ => throw new ArgumentOutOfRangeException(nameof(step)),
    };

    public static CostBreakdown From(IEnumerable<UsageEntry> entries)
    {
        var breakdown = new CostBreakdown();
        foreach (var entry in entries)
        {
            var group = GroupOf(entry.Step);
            var row = breakdown.Row(group);
            var counted = entry.Step is UsageStep.QuickAnswer or UsageStep.DetailedAnswer or UsageStep.Transcription;
            var models = new HashSet<string>(row.Models);
            if (entry.Step != UsageStep.Transcription)
            {
                models.Add(entry.Model);
            }
            breakdown._rows[group] = row with
            {
                Total = row.Total + entry.Price,
                AudioMilliseconds = row.AudioMilliseconds + entry.AudioMilliseconds,
                Count = row.Count + (counted ? 1 : 0),
                Models = models,
            };
        }
        return breakdown;
    }
}

/// <summary>Reads money spent from <c>usage_log</c>, the only source (1.0 spec §7.3).</summary>
public interface ICostLedger
{
    Task<CostBreakdown> BreakdownAsync(long conversationId, CancellationToken cancellationToken = default);

    Task<Money> SpentAsync(DateTimeOffset start, DateTimeOffset end, CancellationToken cancellationToken = default);
}

public sealed class DatabaseCostLedger(AppDatabase database) : ICostLedger
{
    /// <summary>The conversation's requests, and the preparation of its own files, which is logged against the file.</summary>
    public async Task<CostBreakdown> BreakdownAsync(long conversationId, CancellationToken cancellationToken = default)
    {
        var entries = await database.ReadAsync(db => AppDatabase.Query(db, null, """
            SELECT * FROM usage_log WHERE conversation_id = $id
               OR (conversation_id IS NULL AND file_id IN (SELECT id FROM files WHERE conversation_id = $id))
            """, RecordRows.ReadUsage, ("$id", conversationId)), cancellationToken);
        return CostBreakdown.From(entries);
    }

    public async Task<Money> SpentAsync(DateTimeOffset start, DateTimeOffset end, CancellationToken cancellationToken = default)
    {
        var nanodollars = await database.ReadAsync(db => AppDatabase.Scalar<long>(db, null,
            "SELECT COALESCE(SUM(price_nanodollars), 0) FROM usage_log WHERE started_at >= $start AND started_at < $end",
            ("$start", DbValues.Date(start)), ("$end", DbValues.Date(end))), cancellationToken);
        return new Money(nanodollars);
    }
}

/// <summary>Writes one <c>usage_log</c> row per paid request (1.0 spec §7.3).</summary>
public interface IUsageRecorder
{
    Task RecordUsageAsync(UsageEntry entry, CancellationToken cancellationToken = default);
}

public sealed class DatabaseUsageRecorder(AppDatabase database) : IUsageRecorder
{
    public Task RecordUsageAsync(UsageEntry entry, CancellationToken cancellationToken = default) =>
        database.WriteAsync((db, tx) => RecordRows.Insert(db, tx, entry), cancellationToken);
}
