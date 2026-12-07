namespace Zmist.Core.FileIngestion;

/// <summary>
/// Where copies of originals, page images and screenshots live (Windows 1.0 spec §5.2). Paths in
/// the database are relative to <see cref="Root"/>, with forward slashes, as on the Mac.
/// </summary>
public sealed class MaterialFolders(string root)
{
    public string Root { get; } = root;

    public string FullPath(string relative) => Path.Combine(Root, relative.Replace('/', Path.DirectorySeparatorChar));

    public static string CopyPath(string sha256, string extension) => $"files/{sha256}.{extension}";

    public static string PageImagePath(long fileId, int page) => $"pages/{fileId}-{page}.jpg";

    public void Write(byte[] data, string relative)
    {
        var target = FullPath(relative);
        Directory.CreateDirectory(Path.GetDirectoryName(target) ?? Root);
        var temporary = target + ".tmp";
        File.WriteAllBytes(temporary, data);
        File.Move(temporary, target, overwrite: true);
    }

    public byte[] Read(string relative) => File.ReadAllBytes(FullPath(relative));

    /// <summary>Removes a file if it is there; a missing file is not an error.</summary>
    public void Remove(string relative)
    {
        var target = FullPath(relative);
        if (File.Exists(target))
        {
            File.Delete(target);
        }
    }
}
