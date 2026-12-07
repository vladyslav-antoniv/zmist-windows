namespace Zmist.Core.Hotkeys;

/// <summary>The Windows virtual-key code of each key name Zmist uses. A name missing here is a key that is never registered.</summary>
public static class VirtualKeys
{
    public static int? CodeOf(string key) => Codes.TryGetValue(key, out var code) ? code : null;

    public static readonly IReadOnlyDictionary<string, int> Codes = new Dictionary<string, int>(StringComparer.Ordinal)
    {
        // VK_A … VK_Z are the ASCII codes of the capital letters.
        ["A"] = 'A', ["C"] = 'C', ["D"] = 'D', ["E"] = 'E', ["F"] = 'F', ["J"] = 'J', ["K"] = 'K', ["L"] = 'L',
        ["M"] = 'M', ["N"] = 'N', ["O"] = 'O', ["P"] = 'P', ["S"] = 'S', ["V"] = 'V', ["W"] = 'W', ["X"] = 'X', ["Y"] = 'Y', ["Z"] = 'Z',
        ["TAB"] = 0x09, ["ESCAPE"] = 0x1B, ["SPACE"] = 0x20, ["F4"] = 0x73,
    };
}
