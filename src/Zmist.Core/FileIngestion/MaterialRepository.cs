using Microsoft.Data.Sqlite;
using Zmist.Core.Costs;
using Zmist.Core.Storage;
using Zmist.Core.Storage.Records;

namespace Zmist.Core.FileIngestion;

public enum MoveToSpaceOutcome
{
    Moved,
    AlreadyInSpace,
}

/// <summary>Reads and writes materials, their pages and modes.</summary>
public sealed class MaterialRepository(AppDatabase database)
{
    public static string OwnerFilter(MaterialOwner owner) => owner is MaterialOwner.OfSpace ? "space_id = $owner" : "conversation_id = $owner";

    public static long OwnerId(MaterialOwner owner) => owner switch
    {
        MaterialOwner.OfSpace space => space.SpaceId,
        MaterialOwner.OfConversation conversation => conversation.ConversationId,
        _ => throw new ArgumentOutOfRangeException(nameof(owner)),
    };

    public async Task<IReadOnlyList<Material>> MaterialsAsync(MaterialOwner owner, CancellationToken cancellationToken = default) =>
        await database.ReadAsync(db => Materials(db, null, owner), cancellationToken);

    public static List<Material> Materials(SqliteConnection db, SqliteTransaction? tx, MaterialOwner owner) =>
        AppDatabase.Query(db, tx, $"SELECT * FROM files WHERE {OwnerFilter(owner)} ORDER BY added_at, id", RecordRows.ReadMaterial, ("$owner", OwnerId(owner)));

    public async Task<IReadOnlyList<Page>> PagesAsync(long fileId, CancellationToken cancellationToken = default) =>
        await database.ReadAsync(db => AppDatabase.Query(db, null, "SELECT * FROM pages WHERE file_id = $id ORDER BY number", RecordRows.ReadPage, ("$id", fileId)), cancellationToken);

    public async Task<FileMap?> MapAsync(long fileId, CancellationToken cancellationToken = default) =>
        await database.ReadAsync(db => AppDatabase.Query(db, null, "SELECT * FROM maps WHERE file_id = $id", RecordRows.ReadMap, ("$id", fileId)).FirstOrDefault(), cancellationToken);

    public async Task<Material?> MaterialAsync(long fileId, CancellationToken cancellationToken = default) =>
        await database.ReadAsync(db => AppDatabase.Query(db, null, "SELECT * FROM files WHERE id = $id", RecordRows.ReadMaterial, ("$id", fileId)).FirstOrDefault(), cancellationToken);

    /// <summary>Re-plans the modes of a space's files, then of a conversation's files against what the space left (1.0 spec §3.9).</summary>
    public Task ReplanModesAsync(long spaceId, long? conversationId = null, CancellationToken cancellationToken = default) =>
        database.WriteAsync((db, tx) =>
        {
            var spaceFiles = Materials(db, tx, new MaterialOwner.OfSpace(spaceId));
            var spaceModes = FileModePlanner.Plan([.. spaceFiles.Select(Candidate)], Budgets.ReadsInFullTokens);
            Apply(spaceModes, spaceFiles, db, tx);
            if (conversationId is not { } conversation)
            {
                return;
            }
            var used = spaceFiles.Where(file => spaceModes.GetValueOrDefault(file.Id ?? 0) == ReadingMode.ReadsInFull).Sum(file => file.WeightTokens ?? 0);
            var files = Materials(db, tx, new MaterialOwner.OfConversation(conversation));
            Apply(FileModePlanner.Plan([.. files.Select(Candidate)], Budgets.ReadsInFullTokens - used), files, db, tx);
        }, cancellationToken);

    /// <summary>After the call, a conversation's file joins its space (1.0 spec §3.9). The same file already in the space is not added twice.</summary>
    public async Task<MoveToSpaceOutcome> MoveToSpaceAsync(long fileId, CancellationToken cancellationToken = default)
    {
        var (outcome, spaceId) = await database.WriteAsync((db, tx) =>
        {
            var file = AppDatabase.Query(db, tx, "SELECT * FROM files WHERE id = $id", RecordRows.ReadMaterial, ("$id", fileId)).FirstOrDefault();
            if (file?.ConversationId is not { } conversationId)
            {
                throw new InvalidOperationException($"File {fileId} does not belong to a conversation.");
            }
            var owningSpace = AppDatabase.Scalar<long>(db, tx, "SELECT space_id FROM conversations WHERE id = $id", ("$id", conversationId));
            var duplicate = AppDatabase.Scalar<long>(db, tx, "SELECT count(*) FROM files WHERE space_id = $space AND sha256 = $sha",
                ("$space", owningSpace), ("$sha", file.Sha256)) > 0;
            if (duplicate)
            {
                return (MoveToSpaceOutcome.AlreadyInSpace, owningSpace);
            }
            AppDatabase.Execute(db, tx, "UPDATE files SET space_id = $space, conversation_id = NULL WHERE id = $id", ("$space", owningSpace), ("$id", fileId));
            return (MoveToSpaceOutcome.Moved, owningSpace);
        }, cancellationToken);
        if (outcome == MoveToSpaceOutcome.Moved)
        {
            await ReplanModesAsync(spaceId, cancellationToken: cancellationToken);
        }
        return outcome;
    }

    /// <summary>The user's switch; a switch to «reads in full» that does not fit is refused.</summary>
    public async Task<FileModePlanner.SwitchCheck> ChooseModeAsync(ReadingMode mode, long fileId, long spaceId, CancellationToken cancellationToken = default)
    {
        var check = mode != ReadingMode.ReadsInFull
            ? new FileModePlanner.SwitchCheck.Fits()
            : await database.ReadAsync(db => FileModePlanner.CheckSwitchToFull(fileId,
                [.. Materials(db, null, new MaterialOwner.OfSpace(spaceId)).Select(Candidate)], Budgets.ReadsInFullTokens), cancellationToken);
        if (check is not FileModePlanner.SwitchCheck.Fits)
        {
            return check;
        }
        await database.WriteAsync((db, tx) => AppDatabase.Execute(db, tx, "UPDATE files SET mode = $mode, mode_chosen_by_user = 1 WHERE id = $id",
            ("$mode", mode.Stored()), ("$id", fileId)), cancellationToken);
        await ReplanModesAsync(spaceId, cancellationToken: cancellationToken);
        return check;
    }

    /// <summary>Switching a page off removes it from reading, search and the budget.</summary>
    public Task SetPageAsync(long pageId, bool enabled, CancellationToken cancellationToken = default) => database.WriteAsync((db, tx) =>
    {
        AppDatabase.Execute(db, tx, "UPDATE pages SET enabled = $enabled WHERE id = $id", ("$enabled", enabled), ("$id", pageId));
        AppDatabase.Execute(db, tx, """
            UPDATE files SET weight_tokens = (SELECT SUM(weight_tokens) FROM pages WHERE pages.file_id = files.id AND enabled = 1)
            WHERE id = (SELECT file_id FROM pages WHERE id = $id) AND weight_tokens IS NOT NULL
            """, ("$id", pageId));
    }, cancellationToken);

    private static FileModePlanner.Candidate Candidate(Material file) =>
        new(file.Id ?? 0, file.Status == MaterialStatus.Ready ? file.WeightTokens : null, file.ModeChosenByUser ? file.Mode : null);

    private static void Apply(Dictionary<long, ReadingMode> modes, IEnumerable<Material> files, SqliteConnection db, SqliteTransaction tx)
    {
        foreach (var file in files)
        {
            if (file.Id is { } id && modes.TryGetValue(id, out var mode) && mode != file.Mode)
            {
                AppDatabase.Execute(db, tx, "UPDATE files SET mode = $mode WHERE id = $id", ("$mode", mode.Stored()), ("$id", id));
            }
        }
    }
}
