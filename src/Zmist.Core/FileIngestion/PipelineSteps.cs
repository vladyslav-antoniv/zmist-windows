using Zmist.Core.Answers;
using Zmist.Core.Claude;
using Zmist.Core.Costs;
using Zmist.Core.SearchIndex;
using Zmist.Core.Storage;
using Zmist.Core.Storage.Records;
using Zmist.Core.Text;

namespace Zmist.Core.FileIngestion;

public sealed partial class IngestionPipeline
{
    private async Task RunAsync(IngestionStep step, Material file)
    {
        if (file.Id is not { } fileId)
        {
            return;
        }
        switch (step)
        {
            case IngestionStep.TextExtracted:
                await ExtractTextAsync(file, fileId);
                break;
            case IngestionStep.WordIndexed:
                await IndexWordsAsync(file, fileId);
                break;
            case IngestionStep.VisualPagesDetected:
                await DetectVisualPagesAsync(file, fileId);
                break;
            case IngestionStep.Described:
                await DescribeVisualPagesAsync(file, fileId);
                break;
            case IngestionStep.Counted:
                await CountTokensAsync(fileId);
                break;
            case IngestionStep.Mapped:
                await WriteMapAsync(file, fileId);
                break;
            case IngestionStep.Embedded:
                await EmbedChunksAsync(fileId);
                break;
        }
    }

    /// <summary>Pasted text has no file on disk: its pages are written at once.</summary>
    private async Task StorePastedTextAsync(string text, long fileId)
    {
        await ReplacePagesAsync(PlainTextExtractor.PagesFrom(text), fileId);
        await Deps.Database.WriteAsync((db, tx) => AppDatabase.Execute(db, tx, "UPDATE files SET completed_step = $step WHERE id = $id",
            ("$step", (int)IngestionStep.TextExtracted), ("$id", fileId)));
    }

    // Step 3

    private async Task ExtractTextAsync(Material file, long fileId)
    {
        var extraction = await Task.Run(() => _formats.ExtractorFor(file.Format).ExtractAsync(Deps.Folders.FullPath(file.StoredPath)));
        if (extraction.Pages.Count == 0)
        {
            throw new IngestionException(IngestionFailure.Empty, "The file has no pages.");
        }
        await ReplacePagesAsync(extraction.Pages, fileId);
        await Deps.Database.WriteAsync((db, tx) => AppDatabase.Execute(db, tx, "UPDATE files SET table_row_count = $rows WHERE id = $id",
            ("$rows", extraction.TableRowCount), ("$id", fileId)));
    }

    private async Task ReplacePagesAsync(IReadOnlyList<ExtractedPage> pages, long fileId)
    {
        await Deps.Database.WriteAsync((db, tx) =>
        {
            AppDatabase.Execute(db, tx, "DELETE FROM pages WHERE file_id = $id", ("$id", fileId));
            foreach (var page in pages)
            {
                RecordRows.Insert(db, tx, new Page { FileId = fileId, Number = page.Number, Section = page.Section, Text = page.Text, IsVisual = page.Image is not null });
            }
        });
        foreach (var (number, image) in pages.Where(page => page.Image is not null).Select(page => (page.Number, page.Image)))
        {
            if (image is null)
            {
                continue;
            }
            var path = MaterialFolders.PageImagePath(fileId, number);
            Deps.Folders.Write(image.Jpeg, path);
            await Deps.Database.WriteAsync((db, tx) => AppDatabase.Execute(db, tx, "UPDATE pages SET image_path = $path WHERE file_id = $id AND number = $number",
                ("$path", path), ("$id", fileId), ("$number", number)));
        }
    }

    // Step 4 — from here the file is usable

    private Task IndexWordsAsync(Material file, long fileId) => Deps.Database.WriteAsync((db, tx) =>
    {
        AppDatabase.Execute(db, tx, "DELETE FROM chunks WHERE page_id IN (SELECT id FROM pages WHERE file_id = $id)", ("$id", fileId));
        foreach (var page in AppDatabase.Query(db, tx, "SELECT * FROM pages WHERE file_id = $id", RecordRows.ReadPage, ("$id", fileId)))
        {
            var ordinal = 0;
            foreach (var (header, text) in Chunker.Chunks(page, file.Name))
            {
                RecordRows.Insert(db, tx, new Chunk { PageId = page.Id ?? 0, Ordinal = ordinal++, Header = header, Text = text });
            }
        }
    });

    // Step 5

    private async Task DetectVisualPagesAsync(Material file, long fileId)
    {
        if (file.Format != MaterialFormat.Pdf)
        {
            return;
        }
        var path = Deps.Folders.FullPath(file.StoredPath);
        var layouts = await Task.Run(() => PdfPages.Layouts(path).ToDictionary(layout => layout.Number));
        var pages = await new MaterialRepository(Deps.Database).PagesAsync(fileId);
        foreach (var page in pages)
        {
            if (!layouts.TryGetValue(page.Number, out var layout) || layout.Width <= 0 || layout.Height <= 0)
            {
                continue;
            }
            var (width, height, scale) = VisualPageDetector.ProbeSize(layout.Width, layout.Height);
            var gray = await Deps.PdfRenderer.RenderGrayAsync(path, page.Number - 1, width, height);
            var shapes = VisualPageDetector.InkShapes(gray, width, height, scale, layout.TextRectangles);
            if (!VisualPageDetector.IsVisual(Graphemes.Count(page.Text), shapes, layout.Width, layout.Height))
            {
                continue;
            }
            var imagePath = MaterialFolders.PageImagePath(fileId, page.Number);
            Deps.Folders.Write((await Deps.PdfRenderer.RenderJpegAsync(path, page.Number - 1, Budgets.ImageLongSidePixels)).Jpeg, imagePath);
            await Deps.Database.WriteAsync((db, tx) => AppDatabase.Execute(db, tx, "UPDATE pages SET is_visual = 1, image_path = $path WHERE id = $id",
                ("$path", imagePath), ("$id", page.Id)));
        }
    }

    // Step 6 — paid, 8 in parallel

    private async Task DescribeVisualPagesAsync(Material file, long fileId)
    {
        var pages = await new MaterialRepository(Deps.Database).PagesAsync(fileId);
        var waiting = new List<(Page Page, string Path)>();
        foreach (var page in pages)
        {
            if (page.IsVisual && page.Description is null && page.ImagePath is { } imagePath)
            {
                waiting.Add((page, imagePath));
            }
        }
        var estimate = PreparationEstimate.Descriptions(waiting.Count) + PreparationEstimate.Map(pages.Sum(page => Graphemes.Count(page.Text)));
        if (estimate > Budgets.PreparationConfirmAbove && !await Deps.Approval.ApproveAsync(file.Name, estimate))
        {
            await SkipPaidStepsAsync(file, fileId);
            return;
        }
        using var slots = new SemaphoreSlim(Budgets.DescriptionParallelRequests);
        await Task.WhenAll(waiting.Select(async entry =>
        {
            var page = entry.Page;
            await slots.WaitAsync();
            try
            {
                var data = Deps.Folders.Read(entry.Path);
                var (width, height) = JpegHeader.Size(data);
                var isScan = Graphemes.Count(page.Text) < Budgets.VisualPageMinTextCharacters && file.Format == MaterialFormat.Pdf;
                var description = await Deps.Describer.DescribeAsync(new ExtractedPage(page.Number, page.Section, page.Text), new EncodedImage(data, width, height), isScan, fileId);
                await Deps.Database.WriteAsync((db, tx) => AppDatabase.Execute(db, tx, "UPDATE pages SET description = $text WHERE id = $id",
                    ("$text", description), ("$id", page.Id)));
            }
            finally
            {
                slots.Release();
            }
        }));
    }

    /// <summary>The user declined the paid steps: no descriptions and an empty map. The text stays searchable.</summary>
    private Task SkipPaidStepsAsync(Material file, long fileId) => Deps.Database.WriteAsync((db, tx) =>
    {
        AppDatabase.Execute(db, tx, "UPDATE pages SET description = '' WHERE file_id = $id AND is_visual = 1 AND description IS NULL", ("$id", fileId));
        AppDatabase.Execute(db, tx, "DELETE FROM maps WHERE file_id = $id", ("$id", fileId));
        RecordRows.Insert(db, tx, new FileMap { FileId = fileId, FileLine = file.Name, SectionLines = "", PageLines = "" });
        AppDatabase.Execute(db, tx, "UPDATE files SET completed_step = $step WHERE id = $id", ("$step", (int)IngestionStep.Described), ("$id", fileId));
    });

    // Step 7 — free

    /// <summary>The file's weight comes from <c>count_tokens</c> (1.0 spec §7.3); a page's share follows its characters.</summary>
    private async Task CountTokensAsync(long fileId)
    {
        var pages = await new MaterialRepository(Deps.Database).PagesAsync(fileId);
        var weights = new Dictionary<long, int>();
        foreach (var group in pages.Chunk(Budgets.PagesPerCountRequest))
        {
            var texts = group.Select(ReadableText).ToList();
            var request = new ClaudeRequest(RequestPurpose.FileMap, ClaudeModel.Haiku, 1, [],
                [new ClaudeMessage(MessageRole.User, [new ContentBlock.Text(string.Join("\n\n", texts))])]);
            var counted = await Deps.Counter.CountTokensAsync(request);
            var characters = Math.Max(1, texts.Sum(Graphemes.Count));
            for (var index = 0; index < group.Length; index++)
            {
                weights[group[index].Id ?? 0] = (int)((long)counted * Graphemes.Count(texts[index]) / characters);
            }
        }
        await Deps.Database.WriteAsync((db, tx) =>
        {
            foreach (var (pageId, weight) in weights)
            {
                AppDatabase.Execute(db, tx, "UPDATE pages SET weight_tokens = $weight WHERE id = $id", ("$weight", weight), ("$id", pageId));
            }
            AppDatabase.Execute(db, tx, "UPDATE files SET weight_tokens = (SELECT COALESCE(SUM(weight_tokens), 0) FROM pages WHERE file_id = $id AND enabled = 1) WHERE id = $id",
                ("$id", fileId));
        });
    }

    // Step 8 — paid

    private async Task WriteMapAsync(Material file, long fileId)
    {
        var repository = new MaterialRepository(Deps.Database);
        if (await repository.MapAsync(fileId) is not null)
        {
            return;
        }
        var map = await Deps.MapWriter.WriteMapAsync(file.Name, await repository.PagesAsync(fileId), fileId);
        await Deps.Database.WriteAsync((db, tx) =>
        {
            AppDatabase.Execute(db, tx, "DELETE FROM maps WHERE file_id = $id", ("$id", fileId));
            RecordRows.Insert(db, tx, map);
        });
    }

    // Step 9

    private async Task EmbedChunksAsync(long fileId)
    {
        var chunks = await Deps.Database.ReadAsync(db => AppDatabase.Query(db, null, """
            SELECT chunks.* FROM chunks JOIN pages ON pages.id = chunks.page_id
            WHERE pages.file_id = $id AND chunks.id NOT IN (SELECT chunk_id FROM chunk_vectors)
            """, RecordRows.ReadChunk, ("$id", fileId)));
        foreach (var batch in chunks.Chunk(Budgets.EmbeddingBatch))
        {
            var vectors = await Deps.Embedder.EmbedAsync([.. batch.Select(chunk => chunk.Header + "\n" + chunk.Text)]);
            await Deps.Database.WriteAsync((db, tx) =>
            {
                for (var index = 0; index < batch.Length; index++)
                {
                    AppDatabase.Execute(db, tx, "INSERT INTO chunk_vectors(chunk_id, embedding) VALUES ($id, $vector)",
                        ("$id", batch[index].Id), ("$vector", VectorBlob.Bytes(vectors[index])));
                }
            });
        }
    }

    /// <summary>"Fix" on screen 21: the user's own description replaces Haiku's.</summary>
    public Task UpdateDescriptionAsync(long pageId, string text) => _actor.RunAsync(() => UpdateDescriptionCoreAsync(pageId, text));

    private async Task UpdateDescriptionCoreAsync(long pageId, string text)
    {
        var fileId = await Deps.Database.WriteAsync((db, tx) =>
        {
            AppDatabase.Execute(db, tx, "UPDATE pages SET description = $text WHERE id = $id", ("$text", text), ("$id", pageId));
            return AppDatabase.Query(db, tx, "SELECT file_id FROM pages WHERE id = $id", row => (long?)row.GetInt64(0), ("$id", pageId)).FirstOrDefault();
        });
        if (fileId is { } id)
        {
            await ReweighAsync(id);
        }
    }

    /// <summary>"Describe again" on screen 21: one more paid description.</summary>
    public Task RedescribeAsync(long pageId) => _actor.RunAsync(async () =>
    {
        var found = await Deps.Database.ReadAsync(db =>
        {
            var page = AppDatabase.Query(db, null, "SELECT * FROM pages WHERE id = $id", RecordRows.ReadPage, ("$id", pageId)).FirstOrDefault();
            var file = page is null ? null : AppDatabase.Query(db, null, "SELECT * FROM files WHERE id = $id", RecordRows.ReadMaterial, ("$id", page.FileId)).FirstOrDefault();
            return (page, file);
        });
        if (found.page is not { ImagePath: { } path } page || found.file is not { Id: { } fileId } file)
        {
            return;
        }
        var data = Deps.Folders.Read(path);
        var (width, height) = JpegHeader.Size(data);
        var description = await Deps.Describer.DescribeAsync(new ExtractedPage(page.Number, page.Section, page.Text), new EncodedImage(data, width, height),
            Graphemes.Count(page.Text) < Budgets.VisualPageMinTextCharacters && file.Format == MaterialFormat.Pdf, fileId);
        await UpdateDescriptionCoreAsync(pageId, description);
    });

    /// <summary>A description changed: the file's weight is counted again (free), its index rebuilt and modes re-planned.</summary>
    private async Task ReweighAsync(long fileId)
    {
        if (await LoadFileAsync(fileId) is not { } file)
        {
            return;
        }
        await RunAsync(IngestionStep.Counted, file);
        await RunAsync(IngestionStep.WordIndexed, file);
        await Deps.Database.WriteAsync((db, tx) => AppDatabase.Execute(db, tx, "DELETE FROM chunk_vectors WHERE chunk_id NOT IN (SELECT id FROM chunks)"));
        await RunAsync(IngestionStep.Embedded, file);
        if (file.SpaceId is { } spaceId)
        {
            await new MaterialRepository(Deps.Database).ReplanModesAsync(spaceId);
        }
    }
}
