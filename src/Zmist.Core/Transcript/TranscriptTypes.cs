using Zmist.Core.Storage.Records;

namespace Zmist.Core.Transcript;

/// <summary>What the chat shows for a channel while someone is speaking.</summary>
public sealed record LiveUtterance(Speaker Speaker, string Text, DateTimeOffset StartedAt);

/// <summary>Writes utterances the moment they are final (CLAUDE.md «Core guardrails»).</summary>
public interface IUtteranceStore
{
    /// <summary>Inserts a new utterance row; returns its id.</summary>
    Task<long> InsertUtteranceAsync(StoredMessage message, CancellationToken cancellationToken = default);

    /// <summary>Replaces the text and end of a row when a neighbor is merged into it.</summary>
    Task ExtendUtteranceAsync(long id, string text, DateTimeOffset endedAt, CancellationToken cancellationToken = default);
}

/// <summary>Writes the rolling summary (1.0 spec §4.6). Haiku in the app.</summary>
public interface ISummaryWriter
{
    Task<string> WriteSummaryAsync(string previous, IReadOnlyList<StoredMessage> utterances, CancellationToken cancellationToken = default);
}
