using Zmist.Core.Claude;
using Zmist.Core.Costs;
using Zmist.Core.Settings;
using Zmist.Core.Spaces;
using Zmist.Core.Storage;
using Zmist.Core.Storage.Records;

namespace Zmist.Core.Answers;

/// <summary>What every conversation's answers share: the provider, the books and the source of materials.</summary>
public sealed record AnswerEnvironment(
    IAnswerProvider Provider, IUsageRecorder Usage, ICostLedger Ledger, ISettingsStore Settings, IConversationStore Conversations, AppDatabase Database)
{
    public IMaterialAnswerSource? Materials { get; init; }
    public Func<DateTimeOffset> Now { get; init; } = () => DateTimeOffset.UtcNow;
    public TimeZoneInfo Zone { get; init; } = TimeZoneInfo.Local;

    /// <summary>The space and its materials for a conversation.</summary>
    public Task<AnswerContext> ContextAsync(Space space, long conversationId, CancellationToken cancellationToken = default) =>
        Materials is { } materials ? materials.ContextAsync(space, conversationId, cancellationToken) : Task.FromResult(new AnswerContext(space));

    public AnswerDependencies Dependencies(Space space, long conversationId) =>
        new(Provider, Conversations, Usage, Ledger, Settings, cancellationToken => ContextAsync(space, conversationId, cancellationToken))
        {
            Materials = Materials,
            Now = Now,
            Zone = Zone,
        };
}
