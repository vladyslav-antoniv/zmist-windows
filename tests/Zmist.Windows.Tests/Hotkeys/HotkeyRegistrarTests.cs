using Zmist.Core.Hotkeys;
using Zmist.Windows.Hotkeys;

namespace Zmist.Windows.Tests.Hotkeys;

/// <summary>Registers a key nobody uses, on this machine for real, and gives it back.</summary>
public class HotkeyRegistrarTests
{
    private static readonly KeyCombo Unusual = new(KeyModifiers.Ctrl | KeyModifiers.Alt | KeyModifiers.Shift, "F4");

    [Fact]
    public void AFreeKeyIsTakenAndTheSameKeyASecondTimeIsReportedAsTaken()
    {
        using var first = new HotkeyRegistrar();
        using var second = new HotkeyRegistrar();
        Assert.True(first.Register(HotkeyAction.Summary, Unusual));
        Assert.False(second.Register(HotkeyAction.Summary, Unusual));
        first.Unregister(HotkeyAction.Summary);
        Assert.True(second.Register(HotkeyAction.Summary, Unusual));
    }
}
