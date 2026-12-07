using Zmist.Core.Settings;

namespace Zmist.Core.Hotkeys;

/// <summary>
/// The default keys (Windows 1.0 spec §6.2 «Hotkeys»): one modifier and one letter for what is
/// pressed during a call, with the letters next to each other, so "screenshot, then detailed" is two
/// neighbouring keys.
/// <code>
///  right hand, Ctrl:   J detailed   K screenshot   M quick
///  left hand,  Alt:    S quick      D screenshot   F detailed
/// </code>
/// </summary>
public static class HotkeyTable
{
    public static KeyCombo? RightHand(HotkeyAction action) => action switch
    {
        HotkeyAction.QuickAnswer => new KeyCombo(KeyModifiers.Ctrl, "M"),
        HotkeyAction.DetailedAnswer => new KeyCombo(KeyModifiers.Ctrl, "J"),
        HotkeyAction.FullScreenshot => new KeyCombo(KeyModifiers.Ctrl, "K"),
        HotkeyAction.RegionScreenshot => new KeyCombo(KeyModifiers.Ctrl | KeyModifiers.Shift, "K"),
        _ => null,
    };

    public static KeyCombo? LeftHand(HotkeyAction action) => action switch
    {
        HotkeyAction.QuickAnswer => new KeyCombo(KeyModifiers.Alt, "S"),
        HotkeyAction.DetailedAnswer => new KeyCombo(KeyModifiers.Alt, "F"),
        HotkeyAction.FullScreenshot => new KeyCombo(KeyModifiers.Alt, "D"),
        HotkeyAction.RegionScreenshot => new KeyCombo(KeyModifiers.Alt | KeyModifiers.Shift, "D"),
        HotkeyAction.FloatingPanel => new KeyCombo(KeyModifiers.Ctrl | KeyModifiers.Alt, "F"),
        HotkeyAction.Summary => new KeyCombo(KeyModifiers.Ctrl | KeyModifiers.Alt, "E"),
        _ => null,
    };

    /// <summary>What Settings and the buttons' tooltips show: "Ctrl+M · Alt+S"; empty when the action has no key.</summary>
    public static string KeysText(HotkeyAction action, HotkeyHands hands) => string.Join(" · ", Combos(action, hands).Select(combo => combo.DisplayText));

    /// <summary>The keys active for an action under a hands setting, right hand first.</summary>
    public static IReadOnlyList<KeyCombo> Combos(HotkeyAction action, HotkeyHands hands)
    {
        KeyCombo?[] combos = hands switch
        {
            HotkeyHands.Right => [RightHand(action)],
            HotkeyHands.Left => [LeftHand(action)],
            _ => [RightHand(action), LeftHand(action)],
        };
        return [.. combos.OfType<KeyCombo>()];
    }

    /// <summary>Answer and screenshot keys are taken from other apps only while Zmist records; the panel and summary keys always.</summary>
    public static bool IsTakenOnlyWhileRecording(HotkeyAction action) => action is not (HotkeyAction.FloatingPanel or HotkeyAction.Summary);
}
