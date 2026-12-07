using System.Globalization;
using System.Text;
using Zmist.Core.Costs;

namespace Zmist.Core.Diagnostics;

/// <summary>
/// A plain-text log at <c>%LOCALAPPDATA%\Zmist\logs\zmist.log</c>: what a live run did, for
/// finding a fault nobody can see on screen. It holds counts, formats and errors — never a word
/// of the conversation, never a file name and never a key.
/// </summary>
public static class DebugLog
{
    private static readonly Lock Gate = new();
    private static string? _path;

    /// <summary>Set once at launch; until then lines are dropped (tests write nowhere).</summary>
    public static void UseFile(string? path)
    {
        lock (Gate)
        {
            _path = path;
            if (path is not null && Path.GetDirectoryName(Path.GetFullPath(path)) is { } folder)
            {
                Directory.CreateDirectory(folder);
            }
        }
    }

    /// <summary>At launch: a log over the limit keeps its newest part, from the start of a line.</summary>
    public static void TrimAtLaunch()
    {
        lock (Gate)
        {
            if (_path is null)
            {
                return;
            }
            try
            {
                Trim(_path, Budgets.DebugLogMaxBytes, Budgets.DebugLogKeptBytes);
            }
            catch (IOException error)
            {
                AppendLine($"debug log: could not trim: {error.GetType().Name}");
            }
        }
    }

    public static void Trim(string path, int maxBytes, int keptBytes)
    {
        var file = new FileInfo(path);
        if (!file.Exists || file.Length <= maxBytes)
        {
            return;
        }
        byte[] tail;
        using (var stream = file.OpenRead())
        {
            stream.Seek(file.Length - keptBytes, SeekOrigin.Begin);
            tail = new byte[keptBytes];
            stream.ReadExactly(tail);
        }
        var firstLine = Array.IndexOf(tail, (byte)'\n') + 1;
        var temporary = path + ".tmp";
        File.WriteAllBytes(temporary, tail[firstLine..]);
        File.Move(temporary, path, overwrite: true);
    }

    public static void Write(string message)
    {
        lock (Gate)
        {
            if (_path is null)
            {
                return;
            }
            try
            {
                AppendLine(message);
            }
            catch (IOException)
            {
                // The log is for diagnosis only; a full disk must not stop a recording.
            }
        }
    }

    private static void AppendLine(string message)
    {
        if (_path is null)
        {
            return;
        }
        var line = DateTimeOffset.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture) + " " + message + "\n";
        File.AppendAllText(_path, line, Encoding.UTF8);
    }
}
