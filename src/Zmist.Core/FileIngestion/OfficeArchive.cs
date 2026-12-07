using System.IO.Compression;
using System.Xml;

namespace Zmist.Core.FileIngestion;

/// <summary>Reads the XML parts of an Office file. Office files are ZIP archives.</summary>
public sealed class OfficeArchive : IDisposable
{
    private readonly ZipArchive _archive;

    public OfficeArchive(string path)
    {
        try
        {
            _archive = ZipFile.OpenRead(path);
        }
        catch (Exception error) when (error is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            throw IngestionException.Unreadable($"Not a valid Office file: {error.Message}");
        }
    }

    public IReadOnlyList<string> Paths => [.. _archive.Entries.Select(entry => entry.FullName)];

    public byte[]? Data(string path)
    {
        var entry = _archive.GetEntry(path);
        if (entry is null)
        {
            return null;
        }
        try
        {
            using var stream = entry.Open();
            using var memory = new MemoryStream();
            stream.CopyTo(memory);
            return memory.ToArray();
        }
        catch (InvalidDataException error)
        {
            throw IngestionException.Unreadable($"Could not read {path}: {error.Message}");
        }
    }

    /// <summary><c>Target</c> values of a part's relationships of one kind (<c>/image</c>, <c>/notesSlide</c>).</summary>
    public IReadOnlyList<string> RelationshipTargets(string part, string kind)
    {
        var folder = Folder(part);
        var rels = folder + "/_rels/" + part[(part.LastIndexOf('/') + 1)..] + ".rels";
        if (Data(rels) is not { } data)
        {
            return [];
        }
        return [.. OfficeXml.Attributes(data, "Relationship")
            .Where(attributes => attributes.GetValueOrDefault("Type", "").EndsWith(kind, StringComparison.Ordinal) && attributes.ContainsKey("Target"))
            .Select(attributes => Resolve(attributes["Target"], folder))];
    }

    /// <summary><c>ppt/slides</c> + <c>../media/a.png</c> → <c>ppt/media/a.png</c>.</summary>
    public static string Resolve(string target, string folder)
    {
        var parts = target.StartsWith('/') ? [] : folder.Split('/', StringSplitOptions.RemoveEmptyEntries).ToList();
        foreach (var part in target.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            if (part == "..")
            {
                if (parts.Count > 0)
                {
                    parts.RemoveAt(parts.Count - 1);
                }
            }
            else if (part != ".")
            {
                parts.Add(part);
            }
        }
        return string.Join("/", parts);
    }

    private static string Folder(string part) => part.Contains('/', StringComparison.Ordinal) ? part[..part.LastIndexOf('/')] : "";

    public void Dispose() => _archive.Dispose();
}

/// <summary>Small helpers over <see cref="XmlReader"/> for Office parts. Element names are compared without their namespace prefix.</summary>
public static class OfficeXml
{
    public static XmlReader Reader(byte[] data) => XmlReader.Create(new MemoryStream(data), new XmlReaderSettings
    {
        DtdProcessing = DtdProcessing.Prohibit,
        XmlResolver = null,
        IgnoreComments = true,
    });

    /// <summary>The attributes (by qualified name) of every element with this local name.</summary>
    public static List<Dictionary<string, string>> Attributes(byte[] data, string localName)
    {
        var found = new List<Dictionary<string, string>>();
        try
        {
            using var reader = Reader(data);
            while (reader.Read())
            {
                if (reader.NodeType != XmlNodeType.Element || reader.LocalName != localName)
                {
                    continue;
                }
                var attributes = new Dictionary<string, string>(StringComparer.Ordinal);
                if (reader.MoveToFirstAttribute())
                {
                    do
                    {
                        attributes[reader.Name] = reader.Value;
                    }
                    while (reader.MoveToNextAttribute());
                    reader.MoveToElement();
                }
                found.Add(attributes);
            }
        }
        catch (XmlException error)
        {
            throw IngestionException.Unreadable($"Broken XML in an Office file: {error.Message}");
        }
        return found;
    }
}
