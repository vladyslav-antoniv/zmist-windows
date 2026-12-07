using System.Reflection;
using System.Runtime.Versioning;

namespace Zmist.Windows.Tests;

public class PlatformTargetTests
{
    [Fact]
    public void PlatformLayerStillSupportsWindows10Version2004()
    {
        var platformLayer = Assembly.Load("Zmist.Windows");

        var supported = platformLayer.GetCustomAttribute<SupportedOSPlatformAttribute>();

        Assert.Equal("Windows10.0.19041.0", supported?.PlatformName);
    }
}
