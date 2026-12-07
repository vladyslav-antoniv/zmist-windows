using System.Globalization;
using System.Text;
using Zmist.Core.Diagnostics;

namespace Zmist.Core.Tests.Diagnostics;

public class DebugLogTests
{
    private static string Line(int number) => string.Create(CultureInfo.InvariantCulture, $"line {number:000000} {new string('x', 80)}\n");

    private static string Log(int lines)
    {
        var path = Path.Combine(Path.GetTempPath(), $"zmist-log-{Guid.NewGuid()}.log");
        File.WriteAllText(path, string.Concat(Enumerable.Range(1, lines).Select(Line)), new UTF8Encoding(false));
        return path;
    }

    [Fact]
    public void ALogOverTheLimitKeepsItsNewestLinesWhole()
    {
        var path = Log(1_000);
        try
        {
            DebugLog.Trim(path, 50_000, 10_000);
            var kept = File.ReadAllText(path);
            Assert.True(Encoding.UTF8.GetByteCount(kept) <= 10_000);
            Assert.StartsWith("line ", kept, StringComparison.Ordinal);
            Assert.EndsWith(Line(1_000), kept, StringComparison.Ordinal);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void ALogUnderTheLimitIsLeftAlone()
    {
        var path = Log(300);
        try
        {
            var before = File.ReadAllBytes(path);
            DebugLog.Trim(path, 50_000, 10_000);
            Assert.Equal(before, File.ReadAllBytes(path));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void NoLogIsNotAnError()
    {
        var path = Path.Combine(Path.GetTempPath(), $"zmist-log-{Guid.NewGuid()}.log");
        DebugLog.Trim(path, 50_000, 10_000);
        Assert.False(File.Exists(path));
    }
}
