using System.Globalization;
using Microsoft.Data.Sqlite;
using Zmist.Core.Costs;
using Zmist.Core.FileIngestion;
using Zmist.Core.Storage;
using Zmist.Core.Storage.Records;
using Zmist.Core.Transcript;

namespace Zmist.Core.SearchIndex;

/// <summary>A page found by local search. The model always gets the whole page.</summary>
/// <param name="Snippet">The best chunk, for page selection's snippets.</param>
public sealed record PageHit(long PageId, PageTag Tag, string Snippet, double Score);

/// <summary>
/// Word index and vectors over the same chunks, merged by reciprocal rank fusion (1.0 spec §3.7).
/// Only enabled pages of the given files are found. Vectors are compared exactly in managed code
/// (docs/decisions/2026-12-07-vectors-without-sqlite-vec.md).
/// </summary>
public sealed class PageSearch(AppDatabase database, IEmbedder embedder)
{
    private sealed record ChunkRow(long ChunkId, long PageId, long FileId, int PageNumber, string Text);

    private const string ChunkColumns = "chunks.id AS chunk_id, pages.id AS page_id, pages.file_id, pages.number, chunks.header || ' ' || chunks.text AS text";

    public async Task<IReadOnlyList<PageHit>> SearchAsync(string query, IReadOnlyList<long> fileIds, int limit, CancellationToken cancellationToken = default)
    {
        if (fileIds.Count == 0)
        {
            return [];
        }
        var candidates = limit * Budgets.SearchCandidatesPerResult;
        var words = await WordRanksAsync(query, fileIds, candidates, cancellationToken);
        var vectors = await VectorRanksAsync(query, fileIds, candidates, cancellationToken);
        var scores = RankFusion.Fuse([[.. words.Select(row => row.ChunkId)], [.. vectors.Select(row => row.ChunkId)]]);
        var byChunk = new Dictionary<long, ChunkRow>();
        foreach (var row in words.Concat(vectors))
        {
            byChunk.TryAdd(row.ChunkId, row);
        }
        var best = new Dictionary<long, PageHit>();
        foreach (var (chunkId, score) in scores)
        {
            if (!byChunk.TryGetValue(chunkId, out var row) || (best.TryGetValue(row.PageId, out var existing) && existing.Score >= score))
            {
                continue;
            }
            best[row.PageId] = new PageHit(row.PageId, new PageTag(row.FileId, row.PageNumber), row.Text, score);
        }
        return [.. best.Values.OrderByDescending(hit => hit.Score).ThenBy(hit => hit.Tag).Take(limit)];
    }

    private static string InList(IReadOnlyList<long> ids) => string.Join(",", ids.Select((_, index) => "$f" + index.ToString(CultureInfo.InvariantCulture)));

    private static (string, object?)[] InParameters(IReadOnlyList<long> ids) => [.. ids.Select((id, index) => ("$f" + index.ToString(CultureInfo.InvariantCulture), (object?)id))];

    private Task<List<ChunkRow>> WordRanksAsync(string query, IReadOnlyList<long> fileIds, int limit, CancellationToken cancellationToken)
    {
        if (WordQuery.FtsExpression(query) is not { } match)
        {
            return Task.FromResult(new List<ChunkRow>());
        }
        return database.ReadAsync(db => AppDatabase.Query(db, null, $"""
            SELECT {ChunkColumns} FROM chunks_fts
            JOIN chunks ON chunks.id = chunks_fts.rowid JOIN pages ON pages.id = chunks.page_id
            WHERE chunks_fts MATCH $match AND pages.enabled = 1 AND pages.file_id IN ({InList(fileIds)})
            ORDER BY bm25(chunks_fts) LIMIT $limit
            """, Row, [("$match", match), ("$limit", limit), .. InParameters(fileIds)]), cancellationToken);
    }

    /// <summary>Cosine distance to every vector of the files in scope, nearest first: what vec0 does, with the file filter before the comparison.</summary>
    private async Task<List<ChunkRow>> VectorRanksAsync(string query, IReadOnlyList<long> fileIds, int limit, CancellationToken cancellationToken)
    {
        var vectors = await embedder.EmbedAsync([query], cancellationToken);
        if (vectors.Count == 0)
        {
            return [];
        }
        var target = vectors[0];
        var scored = await database.ReadAsync(db =>
        {
            var rows = new List<(ChunkRow Row, double Distance)>();
            using var command = AppDatabase.Command(db, null, $"""
                SELECT {ChunkColumns}, chunk_vectors.embedding FROM chunk_vectors
                JOIN chunks ON chunks.id = chunk_vectors.chunk_id JOIN pages ON pages.id = chunks.page_id
                WHERE pages.enabled = 1 AND pages.file_id IN ({InList(fileIds)})
                """, InParameters(fileIds));
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                var embedding = VectorBlob.Floats((byte[])reader["embedding"]);
                rows.Add((Row(reader), CosineDistance(target, embedding)));
            }
            return rows;
        }, cancellationToken);
        return [.. scored.OrderBy(entry => entry.Distance).ThenBy(entry => entry.Row.ChunkId).Take(limit).Select(entry => entry.Row)];
    }

    public static double CosineDistance(float[] first, float[] second)
    {
        if (first.Length != second.Length)
        {
            throw new InvalidOperationException($"Vectors of {first.Length} and {second.Length} dimensions cannot be compared.");
        }
        double dot = 0, firstNorm = 0, secondNorm = 0;
        for (var index = 0; index < first.Length; index++)
        {
            dot += first[index] * second[index];
            firstNorm += first[index] * first[index];
            secondNorm += second[index] * second[index];
        }
        return firstNorm == 0 || secondNorm == 0 ? 1 : 1 - dot / (Math.Sqrt(firstNorm) * Math.Sqrt(secondNorm));
    }

    private static ChunkRow Row(SqliteDataReader row) =>
        new(row.Int64("chunk_id"), row.Int64("page_id"), row.Int64("file_id"), row.Int32("number"), row.Text("text"));
}

/// <summary>Reciprocal rank fusion: Σ 1 / (k + rank) over the lists an item is in.</summary>
public static class RankFusion
{
    public static Dictionary<long, double> Fuse(IEnumerable<IReadOnlyList<long>> lists)
    {
        var scores = new Dictionary<long, double>();
        foreach (var list in lists)
        {
            for (var rank = 0; rank < list.Count; rank++)
            {
                scores[list[rank]] = scores.GetValueOrDefault(list[rank]) + 1.0 / (Budgets.RankFusionK + rank + 1);
            }
        }
        return scores;
    }
}

/// <summary>
/// Builds the FTS5 query for a spoken question. SQLite has no Ukrainian stemmer, so long words
/// lose their last letters (the case ending) and the trigram index finds them in any form.
/// </summary>
public static class WordQuery
{
    public static string? FtsExpression(string query)
    {
        var stems = WordSplitter.Split(query.ToLowerInvariant()).Select(Stem).OfType<string>().Distinct().Order(StringComparer.Ordinal).ToList();
        return stems.Count == 0 ? null : string.Join(" OR ", stems.Select(stem => $"\"{stem}\""));
    }

    public static string? Stem(string word)
    {
        var length = Text.Graphemes.Count(word);
        if (length < Budgets.MinimumSearchWordLength || StopWords.Contains(word))
        {
            return null;
        }
        if (length <= Budgets.StemmingMinimumWordLength)
        {
            return word;
        }
        return Text.Graphemes.Prefix(word, length - (length > Budgets.StemmingMinimumWordLength + 2 ? 2 : 1));
    }

    public static readonly IReadOnlySet<string> StopWords = new HashSet<string>(StringComparer.Ordinal)
    {
        "які", "яка", "який", "яке", "що", "але", "або", "для", "про", "чому", "коли", "where", "what", "which", "that", "the", "and", "with",
        "this", "from", "how", "you", "your", "ваш", "ваша", "його", "вона", "вони", "так", "там", "тут", "цей", "ця", "це",
    };
}

/// <summary>Vectors as little-endian <c>float32</c> blobs.</summary>
public static class VectorBlob
{
    public static byte[] Bytes(float[] vector)
    {
        var bytes = new byte[vector.Length * sizeof(float)];
        for (var index = 0; index < vector.Length; index++)
        {
            System.Buffers.Binary.BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(index * sizeof(float)), vector[index]);
        }
        return bytes;
    }

    public static float[] Floats(byte[] bytes)
    {
        var vector = new float[bytes.Length / sizeof(float)];
        for (var index = 0; index < vector.Length; index++)
        {
            vector[index] = System.Buffers.Binary.BinaryPrimitives.ReadSingleLittleEndian(bytes.AsSpan(index * sizeof(float)));
        }
        return vector;
    }
}

/// <summary>Cuts a page into ~400-token chunks that never leave the page; each starts with <c>[file · section · p. N]</c> (1.0 spec §3.7).</summary>
public static class Chunker
{
    public static List<(string Header, string Text)> Chunks(Page page, string fileName)
    {
        var header = "[" + string.Join(" · ", new[] { fileName, page.Section, string.Create(CultureInfo.InvariantCulture, $"p. {page.Number}") }.Where(part => part.Length > 0)) + "]";
        var searchable = string.Join("\n", new[] { page.Text, page.Description ?? "" }.Where(part => part.Length > 0));
        if (searchable.Length == 0)
        {
            return [];
        }
        var limit = Budgets.ChunkTokens * Budgets.SplitCharactersPerToken;
        return [.. TextSplitter.Split(searchable, limit).Select(text => (header, text))];
    }
}

/// <summary>
/// Character trigrams hashed into 768 floats, normalized: what the Mac app ships until a real
/// embedding model does (Mac docs/decisions/2026-12-01-embeddings.md). Finds shared word pieces, not meaning.
/// </summary>
public sealed class HashingEmbedder : IEmbedder
{
    public int Dimensions => Budgets.EmbeddingDimensions;

    public Task<IReadOnlyList<float[]>> EmbedAsync(IReadOnlyList<string> texts, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<float[]>>([.. texts.Select(Vector)]);

    public float[] Vector(string text)
    {
        var vector = new float[Dimensions];
        var kept = new System.Text.StringBuilder(" ");
        var elements = StringInfo.GetTextElementEnumerator(text.ToLowerInvariant());
        while (elements.MoveNext())
        {
            var element = elements.GetTextElement();
            if (element == " " || char.IsLetterOrDigit(element, 0))
            {
                kept.Append(element);
            }
        }
        kept.Append(' ');
        var letters = new List<string>();
        var enumerator = StringInfo.GetTextElementEnumerator(kept.ToString());
        while (enumerator.MoveNext())
        {
            letters.Add(enumerator.GetTextElement());
        }
        if (letters.Count < 3)
        {
            return vector;
        }
        for (var index = 0; index <= letters.Count - 3; index++)
        {
            var trigram = letters[index] + letters[index + 1] + letters[index + 2];
            vector[(int)(StableHash(trigram) % (ulong)Dimensions)] += 1;
        }
        var norm = Math.Sqrt(vector.Sum(value => (double)value * value));
        if (norm > 0)
        {
            for (var index = 0; index < vector.Length; index++)
            {
                vector[index] = (float)(vector[index] / norm);
            }
        }
        return vector;
    }

    /// <summary>FNV-1a over UTF-8: the same text gives the same vector in every run, on every platform.</summary>
    public static ulong StableHash(string text)
    {
        var hash = 14_695_981_039_346_656_037UL;
        foreach (var value in System.Text.Encoding.UTF8.GetBytes(text))
        {
            hash = unchecked((hash ^ value) * 1_099_511_628_211UL);
        }
        return hash;
    }
}
