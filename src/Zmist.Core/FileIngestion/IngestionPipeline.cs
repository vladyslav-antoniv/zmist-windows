using System.Security.Cryptography;
using System.Threading.Channels;
using Zmist.Core.Claude;
using Zmist.Core.Concurrency;
using Zmist.Core.Costs;
using Zmist.Core.Storage;
using Zmist.Core.Storage.Records;

namespace Zmist.Core.FileIngestion;

/// <summary>Asked before a file's paid preparation costs more than $0.10 (§3.3).</summary>
public interface IPreparationApproval
{
    Task<bool> ApproveAsync(string fileName, Money estimatedCost);
}

public sealed class AlwaysApprove : IPreparationApproval
{
    public Task<bool> ApproveAsync(string fileName, Money estimatedCost) => Task.FromResult(true);
}

public sealed record IngestionProgress(long FileId, IngestionStep Step);

/// <summary>
/// The nine steps of 1.0 spec §3.3, one file at a time, resumable: each finished step is recorded
/// in <c>files.completed_step</c>, and every step can run again over its own output without paying twice.
/// </summary>
public sealed partial class IngestionPipeline
{
    public sealed record Dependencies(
        AppDatabase Database, MaterialFolders Folders, IPageDescriber Describer, IMapWriter MapWriter, ITokenCounter Counter,
        IEmbedder Embedder, IImageCodec Images, IPdfPageRenderer PdfRenderer)
    {
        public IPreparationApproval Approval { get; init; } = new AlwaysApprove();
    }

    private readonly SerialExecutor _actor = new();
    private readonly Lock _subscribersLock = new();
    private readonly List<Channel<IngestionProgress>> _subscribers = [];
    private readonly FormatRegistry _formats;

    public IngestionPipeline(Dependencies dependencies)
    {
        Deps = dependencies;
        _formats = new FormatRegistry(dependencies.Images);
    }

    public Dependencies Deps { get; }

    /// <summary>Every finished step and the end of processing, for each screen that listens.</summary>
    public ChannelReader<IngestionProgress> Updates()
    {
        var channel = Channel.CreateUnbounded<IngestionProgress>();
        lock (_subscribersLock)
        {
            _subscribers.Add(channel);
        }
        return channel.Reader;
    }

    private void Publish(IngestionProgress progress)
    {
        lock (_subscribersLock)
        {
            foreach (var subscriber in _subscribers)
            {
                subscriber.Writer.TryWrite(progress);
            }
        }
    }

    /// <summary>Steps 1–2, then the rest. The same bytes twice in one owner process nothing.</summary>
    public Task<AddOutcome> AddAsync(MaterialSource source, MaterialOwner owner) => _actor.RunAsync(async () =>
    {
        var (data, name, format) = Read(source);
        if (data.Length > Budgets.FileMaxBytes)
        {
            throw new IngestionException(IngestionFailure.TooLarge, $"The file is {data.Length / 1_048_576} MB; the limit is {Budgets.FileMaxBytes / 1_048_576} MB.");
        }
        var sha = Convert.ToHexStringLower(SHA256.HashData(data));
        var existing = await Deps.Database.ReadAsync(db => AppDatabase.Query(db, null,
            $"SELECT * FROM files WHERE {MaterialRepository.OwnerFilter(owner)} AND sha256 = $sha", RecordRows.ReadMaterial,
            ("$owner", MaterialRepository.OwnerId(owner)), ("$sha", sha)).FirstOrDefault());
        if (existing?.Id is { } existingId)
        {
            return (AddOutcome)new AddOutcome.AlreadyPresent(existingId);
        }
        if (owner is MaterialOwner.OfSpace)
        {
            var count = await Deps.Database.ReadAsync(db => AppDatabase.Scalar<long>(db, null,
                $"SELECT count(*) FROM files WHERE {MaterialRepository.OwnerFilter(owner)}", ("$owner", MaterialRepository.OwnerId(owner))));
            if (count >= Budgets.SpaceMaxFiles)
            {
                throw new IngestionException(IngestionFailure.SpaceFull, $"A space holds at most {Budgets.SpaceMaxFiles} files.");
            }
        }
        var storedPath = "";
        if (source is MaterialSource.FromFile file)
        {
            storedPath = MaterialFolders.CopyPath(sha, Path.GetExtension(file.Path).TrimStart('.').ToLowerInvariant());
            Deps.Folders.Write(data, storedPath);
        }
        var row = Material.Create(owner, name, format, sha, data.Length, storedPath) with { CompletedStep = (int)IngestionStep.Registered };
        var fileId = (await Deps.Database.WriteAsync((db, tx) => RecordRows.Insert(db, tx, row))).Id ?? 0;
        if (source is MaterialSource.PastedText pasted)
        {
            await StorePastedTextAsync(pasted.Text, fileId);
        }
        await ProcessAsync(fileId);
        return new AddOutcome.Added(fileId);
    });

    /// <summary>After a restart: every file still <c>processing</c> continues from its last step.</summary>
    public Task ResumeUnfinishedAsync() => _actor.RunAsync(async () =>
    {
        var ids = await Deps.Database.ReadAsync(db => AppDatabase.Query(db, null, "SELECT id FROM files WHERE status = 'processing' ORDER BY id", row => row.GetInt64(0)));
        foreach (var id in ids)
        {
            await ProcessAsync(id);
        }
    });

    /// <summary>Removes everything of §3.2: the copy, page images, pages, map, chunks, vectors.</summary>
    public Task DeleteAsync(long fileId) => _actor.RunAsync(async () =>
    {
        var (file, images) = await Deps.Database.ReadAsync(db => (
            AppDatabase.Query(db, null, "SELECT * FROM files WHERE id = $id", RecordRows.ReadMaterial, ("$id", fileId)).FirstOrDefault(),
            AppDatabase.Query(db, null, "SELECT image_path FROM pages WHERE file_id = $id AND image_path IS NOT NULL", row => row.GetString(0), ("$id", fileId))));
        if (file is null)
        {
            return;
        }
        var copyIsShared = await Deps.Database.WriteAsync((db, tx) =>
        {
            AppDatabase.Execute(db, tx, "DELETE FROM files WHERE id = $id", ("$id", fileId));
            return AppDatabase.Scalar<long>(db, tx, "SELECT count(*) FROM files WHERE stored_path = $path", ("$path", file.StoredPath)) > 0;
        });
        // The copy is named by its hash, so the same file in another space or conversation shares it.
        if (file.StoredPath.Length > 0 && !copyIsShared)
        {
            Deps.Folders.Remove(file.StoredPath);
        }
        foreach (var image in images)
        {
            Deps.Folders.Remove(image);
        }
        if (file.SpaceId is { } spaceId)
        {
            await new MaterialRepository(Deps.Database).ReplanModesAsync(spaceId);
        }
    });

    private async Task ProcessAsync(long fileId)
    {
        try
        {
            foreach (var step in Enum.GetValues<IngestionStep>().Where(step => step > IngestionStep.Registered))
            {
                var file = await LoadFileAsync(fileId);
                if (file is null || file.Status != MaterialStatus.Processing)
                {
                    return;
                }
                if (file.CompletedStep >= (int)step)
                {
                    continue;
                }
                await RunAsync(step, file);
                await Deps.Database.WriteAsync((db, tx) => AppDatabase.Execute(db, tx, "UPDATE files SET completed_step = $step WHERE id = $id",
                    ("$step", (int)step), ("$id", fileId)));
                Publish(new IngestionProgress(fileId, step));
            }
            await FinishAsync(fileId);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            // Any failure of one file marks that file failed with the reason; the other files go on.
            await Deps.Database.WriteAsync((db, tx) => AppDatabase.Execute(db, tx, "UPDATE files SET status = 'failed', failure = $failure WHERE id = $id",
                ("$failure", Describe(error)), ("$id", fileId)));
        }
        finally
        {
            // The status changed after the last step was published: without this a screen keeps
            // showing "Preparing" for a file that is ready or failed.
            Publish(new IngestionProgress(fileId, IngestionStep.Embedded));
        }
    }

    private async Task FinishAsync(long fileId)
    {
        var file = await Deps.Database.WriteAsync((db, tx) =>
        {
            AppDatabase.Execute(db, tx, "UPDATE files SET status = 'ready', failure = NULL WHERE id = $id", ("$id", fileId));
            return AppDatabase.Query(db, tx, "SELECT * FROM files WHERE id = $id", RecordRows.ReadMaterial, ("$id", fileId)).FirstOrDefault();
        });
        if (file is null)
        {
            return;
        }
        var repository = new MaterialRepository(Deps.Database);
        if (file.SpaceId is { } spaceId)
        {
            await repository.ReplanModesAsync(spaceId);
        }
        if (file.ConversationId is { } conversationId)
        {
            var owningSpace = await Deps.Database.ReadAsync(db => AppDatabase.Scalar<long>(db, null, "SELECT space_id FROM conversations WHERE id = $id", ("$id", conversationId)));
            await repository.ReplanModesAsync(owningSpace, conversationId);
        }
    }

    private Task<Material?> LoadFileAsync(long fileId) => new MaterialRepository(Deps.Database).MaterialAsync(fileId);

    private static (byte[] Data, string Name, MaterialFormat Format) Read(MaterialSource source)
    {
        switch (source)
        {
            case MaterialSource.PastedText pasted:
                if (pasted.Text.Trim().Length == 0)
                {
                    throw new IngestionException(IngestionFailure.Empty, "The text is empty.");
                }
                return (System.Text.Encoding.UTF8.GetBytes(pasted.Text), pasted.Name, MaterialFormat.PastedText);
            case MaterialSource.FromFile file:
                var format = FormatRegistry.FormatOf(file.Path);
                try
                {
                    return (File.ReadAllBytes(file.Path), Path.GetFileName(file.Path), format);
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    throw IngestionException.Unreadable(error.Message);
                }
            default:
                throw new ArgumentOutOfRangeException(nameof(source));
        }
    }

    /// <summary>The reason a file failed, as its row shows it.</summary>
    public static string Describe(Exception error) => error switch
    {
        IngestionException { Failure: IngestionFailure.PasswordProtected } => "The PDF is password-protected. Remove the password and add it again.",
        IngestionException { Failure: IngestionFailure.UnsupportedFormat } unsupported => unsupported.Message,
        IngestionException { Failure: IngestionFailure.Unreadable } unreadable => $"The file could not be read: {unreadable.Message}",
        IngestionException { Failure: IngestionFailure.Empty } => "The file has no text or pictures.",
        _ => error.Message,
    };

    /// <summary>What the quick model reads for a page: its text, and for a visual page the description instead of the image (1.0 spec §4.1).</summary>
    public static string ReadableText(Page page) =>
        string.Join("\n", new[] { page.Text, page.Description is { } description ? "Picture: " + description : "" }.Where(part => part.Length > 0));
}
