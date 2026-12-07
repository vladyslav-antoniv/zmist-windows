namespace Zmist.Core.Hotkeys;

/// <summary>Modifier keys, with the values <c>RegisterHotKey</c> takes (<c>MOD_ALT</c>, <c>MOD_CONTROL</c>, <c>MOD_SHIFT</c>, <c>MOD_WIN</c>).</summary>
[Flags]
public enum KeyModifiers
{
    None = 0,
    Alt = 1,
    Ctrl = 2,
    Shift = 4,
    Win = 8,
}

/// <summary>A key with modifiers, as shown and as registered.</summary>
public sealed record KeyCombo
{
    public KeyCombo(KeyModifiers modifiers, string key)
    {
        Modifiers = modifiers;
        Key = key.ToUpperInvariant();
    }

    public KeyModifiers Modifiers { get; }

    /// <summary>The key's name, upper-case: "M", "J", "TAB".</summary>
    public string Key { get; }

    /// <summary>"Ctrl+Shift+K": Windows writes the modifiers in this fixed order, so equal combos always read the same.</summary>
    public string DisplayText
    {
        get
        {
            var parts = new List<string>();
            foreach (var (modifier, name) in new[] { (KeyModifiers.Win, "Win"), (KeyModifiers.Ctrl, "Ctrl"), (KeyModifiers.Alt, "Alt"), (KeyModifiers.Shift, "Shift") })
            {
                if (Modifiers.HasFlag(modifier))
                {
                    parts.Add(name);
                }
            }
            parts.Add(Key.Length == 1 ? Key : char.ToUpperInvariant(Key[0]) + Key[1..].ToLowerInvariant());
            return string.Join("+", parts);
        }
    }
}

public enum HotkeyAction
{
    QuickAnswer,
    DetailedAnswer,
    FullScreenshot,
    RegionScreenshot,
    FloatingPanel,
    Summary,
}
