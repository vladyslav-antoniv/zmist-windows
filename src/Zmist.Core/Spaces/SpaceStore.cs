using Zmist.Core.Costs;
using Zmist.Core.Storage;
using Zmist.Core.Storage.Records;

namespace Zmist.Core.Spaces;

/// <summary>A space as the spaces list shows it (screen 3).</summary>
public sealed record SpaceSummary(Space Space, int FileCount, int ConversationCount);

public sealed class SpaceValidationException(string field, int? limit)
    : Exception(limit is null ? $"The {field} is empty." : $"The {field} is longer than {limit} characters.")
{
    public string Field { get; } = field;
    public int? Limit { get; } = limit;
}

public interface ISpaceStore
{
    Task<IReadOnlyList<SpaceSummary>> SpaceSummariesAsync(CancellationToken cancellationToken = default);

    Task<Space?> SpaceAsync(long id, CancellationToken cancellationToken = default);

    /// <summary>Validates and inserts; returns the space with its id.</summary>
    Task<Space> InsertSpaceAsync(Space space, CancellationToken cancellationToken = default);

    Task UpdateSpaceAsync(Space space, CancellationToken cancellationToken = default);

    /// <summary>Deletes the space and, by cascade, its conversations and files.</summary>
    Task DeleteSpaceAsync(long id, CancellationToken cancellationToken = default);
}

public sealed class DatabaseSpaceStore(AppDatabase database) : ISpaceStore
{
    public async Task<IReadOnlyList<SpaceSummary>> SpaceSummariesAsync(CancellationToken cancellationToken = default) =>
        await database.ReadAsync(db => AppDatabase.Query(db, null, """
            SELECT spaces.*,
                   (SELECT count(*) FROM files WHERE files.space_id = spaces.id) AS file_count,
                   (SELECT count(*) FROM conversations WHERE conversations.space_id = spaces.id) AS conversation_count
            FROM spaces
            ORDER BY spaces.created_at, spaces.id
            """, row => new SpaceSummary(RecordRows.ReadSpace(row), row.Int32("file_count"), row.Int32("conversation_count"))),
            cancellationToken);

    public async Task<Space?> SpaceAsync(long id, CancellationToken cancellationToken = default) =>
        await database.ReadAsync(db => AppDatabase.Query(db, null, "SELECT * FROM spaces WHERE id = $id", RecordRows.ReadSpace, ("$id", id))
            .FirstOrDefault(), cancellationToken);

    public Task<Space> InsertSpaceAsync(Space space, CancellationToken cancellationToken = default)
    {
        SpaceRules.Validate(space);
        return database.WriteAsync((db, tx) => RecordRows.Insert(db, tx, space), cancellationToken);
    }

    public Task UpdateSpaceAsync(Space space, CancellationToken cancellationToken = default)
    {
        SpaceRules.Validate(space);
        return database.WriteAsync((db, tx) => RecordRows.Update(db, tx, space), cancellationToken);
    }

    public Task DeleteSpaceAsync(long id, CancellationToken cancellationToken = default) =>
        database.WriteAsync((db, tx) => AppDatabase.Execute(db, tx, "DELETE FROM spaces WHERE id = $id", ("$id", id)), cancellationToken);
}

/// <summary>Limits of 1.0 spec §1.3 «Spaces».</summary>
public static class SpaceRules
{
    public static void Validate(Space space)
    {
        if (string.IsNullOrWhiteSpace(space.Name))
        {
            throw new SpaceValidationException("name", null);
        }
        if (space.Description.Length > Budgets.SpaceTextMaxCharacters)
        {
            throw new SpaceValidationException("description", Budgets.SpaceTextMaxCharacters);
        }
        if (space.AboutMe.Length > Budgets.SpaceTextMaxCharacters)
        {
            throw new SpaceValidationException("aboutMe", Budgets.SpaceTextMaxCharacters);
        }
        if (space.OtherSideName.Length > Budgets.OtherSideNameMaxCharacters)
        {
            throw new SpaceValidationException("otherSideName", Budgets.OtherSideNameMaxCharacters);
        }
    }
}
