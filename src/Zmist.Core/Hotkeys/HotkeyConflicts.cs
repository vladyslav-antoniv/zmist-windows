using Zmist.Core.Settings;

namespace Zmist.Core.Hotkeys;

public abstract record HotkeyConflict
{
    private HotkeyConflict()
    {
    }

    public sealed record UsedTwice(KeyCombo Combo, IReadOnlyList<HotkeyAction> Actions) : HotkeyConflict
    {
        public bool Equals(UsedTwice? other) => other is not null && Combo == other.Combo && Actions.SequenceEqual(other.Actions);

        public override int GetHashCode() => Combo.GetHashCode();
    }

    /// <summary>Ctrl+Shift+M mutes Microsoft Teams; Alt+A mutes Zoom.</summary>
    public sealed record MutesCallApp(KeyCombo Combo, HotkeyAction Action) : HotkeyConflict;

    /// <summary>Taken by Windows or by every app: Alt+Tab, Alt+F4, Ctrl+C…</summary>
    public sealed record ReservedBySystem(KeyCombo Combo, HotkeyAction Action) : HotkeyConflict;
}

/// <summary>Checks a set of hotkeys before they are registered (Windows 1.0 spec §6.2 «Hotkeys»).</summary>
public static class HotkeyConflicts
{
    private static readonly HashSet<KeyCombo> CallAppMute = [new(KeyModifiers.Ctrl | KeyModifiers.Shift, "M"), new(KeyModifiers.Alt, "A")];

    private static readonly HashSet<KeyCombo> System =
    [
        .. new[] { "C", "V", "X", "Z", "Y", "A", "S", "O", "N", "P", "F", "W" }.Select(key => new KeyCombo(KeyModifiers.Ctrl, key)),
        new(KeyModifiers.Alt, "TAB"), new(KeyModifiers.Alt, "F4"), new(KeyModifiers.Alt, "SPACE"), new(KeyModifiers.Ctrl, "ESCAPE"),
        new(KeyModifiers.Win | KeyModifiers.Shift, "S"),
    ];

    public static IReadOnlyList<HotkeyConflict> Find(IReadOnlyDictionary<HotkeyAction, IReadOnlyList<KeyCombo>> assignments)
    {
        var conflicts = new List<HotkeyConflict>();
        var owners = new Dictionary<KeyCombo, List<HotkeyAction>>();
        foreach (var action in Enum.GetValues<HotkeyAction>())
        {
            foreach (var combo in assignments.GetValueOrDefault(action) ?? [])
            {
                if (!owners.TryGetValue(combo, out var list))
                {
                    owners[combo] = list = [];
                }
                list.Add(action);
                if (CallAppMute.Contains(combo))
                {
                    conflicts.Add(new HotkeyConflict.MutesCallApp(combo, action));
                }
                if (System.Contains(combo))
                {
                    conflicts.Add(new HotkeyConflict.ReservedBySystem(combo, action));
                }
            }
        }
        conflicts.AddRange(owners.Where(owner => owner.Value.Count > 1).Select(owner => new HotkeyConflict.UsedTwice(owner.Key, owner.Value)));
        return conflicts;
    }

    public static Dictionary<HotkeyAction, IReadOnlyList<KeyCombo>> Defaults(HotkeyHands hands) =>
        Enum.GetValues<HotkeyAction>().ToDictionary(action => action, action => HotkeyTable.Combos(action, hands));
}
