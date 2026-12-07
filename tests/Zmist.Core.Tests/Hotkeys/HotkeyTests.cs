using Zmist.Core.Hotkeys;
using Zmist.Core.Settings;

namespace Zmist.Core.Tests.Hotkeys;

public class HotkeyTableTests
{
    [Fact]
    public void CombosReadInTheOrderWindowsPrintsModifiers()
    {
        Assert.Equal("Ctrl+Shift+J", new KeyCombo(KeyModifiers.Shift | KeyModifiers.Ctrl, "j").DisplayText);
        Assert.Equal("Ctrl+Alt+A", new KeyCombo(KeyModifiers.Alt | KeyModifiers.Ctrl, "A").DisplayText);
        Assert.Equal("Alt+Tab", new KeyCombo(KeyModifiers.Alt, "TAB").DisplayText);
    }

    [Fact]
    public void NoDefaultKeyMutesTeamsOrZoom()
    {
        KeyCombo[] avoided = [new(KeyModifiers.Ctrl | KeyModifiers.Shift, "M"), new(KeyModifiers.Alt, "A")];
        foreach (var action in Enum.GetValues<HotkeyAction>())
        {
            Assert.All(HotkeyTable.Combos(action, HotkeyHands.Both), combo => Assert.DoesNotContain(combo, avoided));
        }
    }

    [Fact]
    public void RightHandOnlyLeavesTheFloatingPanelWithoutAKey()
    {
        Assert.Empty(HotkeyTable.Combos(HotkeyAction.FloatingPanel, HotkeyHands.Right));
        Assert.Equal([new KeyCombo(KeyModifiers.Ctrl | KeyModifiers.Alt, "F")], HotkeyTable.Combos(HotkeyAction.FloatingPanel, HotkeyHands.Both));
    }

    [Fact]
    public void TheDefaultsAreTheOnesOfTheSpec()
    {
        Assert.Equal("Ctrl+M · Alt+S", HotkeyTable.KeysText(HotkeyAction.QuickAnswer, HotkeyHands.Both));
        Assert.Equal("Ctrl+J · Alt+F", HotkeyTable.KeysText(HotkeyAction.DetailedAnswer, HotkeyHands.Both));
        Assert.Equal("Ctrl+K · Alt+D", HotkeyTable.KeysText(HotkeyAction.FullScreenshot, HotkeyHands.Both));
        Assert.Equal("Ctrl+Shift+K · Alt+Shift+D", HotkeyTable.KeysText(HotkeyAction.RegionScreenshot, HotkeyHands.Both));
        Assert.Equal("Ctrl+Alt+F", HotkeyTable.KeysText(HotkeyAction.FloatingPanel, HotkeyHands.Both));
        Assert.Equal("Ctrl+Alt+E", HotkeyTable.KeysText(HotkeyAction.Summary, HotkeyHands.Left));
        Assert.Equal("", HotkeyTable.KeysText(HotkeyAction.Summary, HotkeyHands.Right));
    }

    [Fact]
    public void OnlyThePanelAndSummaryKeysStayTakenBetweenCalls()
    {
        Assert.Equal([HotkeyAction.FloatingPanel, HotkeyAction.Summary], Enum.GetValues<HotkeyAction>().Where(action => !HotkeyTable.IsTakenOnlyWhileRecording(action)));
    }

    [Fact]
    public void EveryKeyOfEveryActionHasAVirtualKeyCode()
    {
        foreach (var hands in Enum.GetValues<HotkeyHands>())
        {
            foreach (var action in Enum.GetValues<HotkeyAction>())
            {
                Assert.All(HotkeyTable.Combos(action, hands), combo => Assert.True(VirtualKeys.CodeOf(combo.Key) is not null, $"{combo.DisplayText} would never be registered"));
            }
        }
    }

    [Fact]
    public void NoTwoKeysShareAVirtualKeyCode()
    {
        Assert.Equal(VirtualKeys.Codes.Count, VirtualKeys.Codes.Values.Distinct().Count());
    }

    [Fact]
    public void LettersHaveTheirWindowsCodes()
    {
        Assert.Equal(0x4D, VirtualKeys.CodeOf("M"));
        Assert.Equal(0x4A, VirtualKeys.CodeOf("J"));
        Assert.Null(VirtualKeys.CodeOf("Q"));
    }
}

public class HotkeyConflictTests
{
    [Fact]
    public void TheDefaultsHaveNoConflicts()
    {
        foreach (var hands in Enum.GetValues<HotkeyHands>())
        {
            Assert.Empty(HotkeyConflicts.Find(HotkeyConflicts.Defaults(hands)));
        }
    }

    [Fact]
    public void AKeyUsedTwiceAndTheTeamsMuteKeyAreConflicts()
    {
        var combo = new KeyCombo(KeyModifiers.Ctrl | KeyModifiers.Alt, "A");
        var teamsMute = new KeyCombo(KeyModifiers.Ctrl | KeyModifiers.Shift, "M");
        var conflicts = HotkeyConflicts.Find(new Dictionary<HotkeyAction, IReadOnlyList<KeyCombo>>
        {
            [HotkeyAction.QuickAnswer] = [combo],
            [HotkeyAction.DetailedAnswer] = [combo, teamsMute],
        });
        Assert.Contains(new HotkeyConflict.UsedTwice(combo, [HotkeyAction.QuickAnswer, HotkeyAction.DetailedAnswer]), conflicts);
        Assert.Contains(new HotkeyConflict.MutesCallApp(teamsMute, HotkeyAction.DetailedAnswer), conflicts);
    }

    [Fact]
    public void AltF4IsReserved()
    {
        var closeWindow = new KeyCombo(KeyModifiers.Alt, "F4");
        Assert.Equal([new HotkeyConflict.ReservedBySystem(closeWindow, HotkeyAction.Summary)],
            HotkeyConflicts.Find(new Dictionary<HotkeyAction, IReadOnlyList<KeyCombo>> { [HotkeyAction.Summary] = [closeWindow] }));
    }

    [Fact]
    public void CopyIsReserved()
    {
        var copy = new KeyCombo(KeyModifiers.Ctrl, "C");
        Assert.Contains(new HotkeyConflict.ReservedBySystem(copy, HotkeyAction.QuickAnswer),
            HotkeyConflicts.Find(new Dictionary<HotkeyAction, IReadOnlyList<KeyCombo>> { [HotkeyAction.QuickAnswer] = [copy] }));
    }
}
