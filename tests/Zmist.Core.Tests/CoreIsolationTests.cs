using System.Reflection;
using System.Runtime.Versioning;

namespace Zmist.Core.Tests;

public class CoreIsolationTests
{
    private static readonly Assembly Core = Assembly.Load("Zmist.Core");

    [Fact]
    public void CoreTargetsPlainDotNetSoItRunsOnMacOS()
    {
        var framework = Core.GetCustomAttribute<TargetFrameworkAttribute>();

        Assert.Equal(".NETCoreApp,Version=v10.0", framework?.FrameworkName);
        Assert.Null(Core.GetCustomAttribute<TargetPlatformAttribute>());
    }

    [Fact]
    public void CoreReferencesNoWindowsOrPlatformAssembly()
    {
        string[] forbidden = ["Zmist.Windows", "Zmist.App", "Microsoft.Windows", "Microsoft.WinUI", "WinRT", "Windows"];

        var offenders = Core.GetReferencedAssemblies()
            .Select(reference => reference.Name ?? "")
            .Where(name => forbidden.Any(prefix => name.StartsWith(prefix, StringComparison.Ordinal)))
            .ToList();

        Assert.Empty(offenders);
    }
}
