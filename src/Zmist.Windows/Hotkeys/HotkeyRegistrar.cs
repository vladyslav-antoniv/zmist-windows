using System.Runtime.InteropServices;
using Zmist.Core.Hotkeys;
using Zmist.Windows.Interop;

namespace Zmist.Windows.Hotkeys;

/// <summary>
/// Global hotkeys with <c>RegisterHotKey</c> on a message-only window (Windows 1.0 spec §6.2). Create
/// it on the UI thread: that thread's message loop delivers <c>WM_HOTKEY</c>, and <see cref="Pressed"/>
/// is raised there. A key another app holds is reported as taken, not as an error.
/// </summary>
public sealed unsafe class HotkeyRegistrar : IDisposable
{
    private const string ClassName = "ZmistHotkeys";
    private static readonly Lock Instances = new();
    private static readonly Dictionary<IntPtr, HotkeyRegistrar> ByWindow = [];
    private static bool _classRegistered;

    private readonly IntPtr _window;
    private readonly Dictionary<int, HotkeyAction> _actions = [];
    private int _nextId = 1;

    public HotkeyRegistrar()
    {
        var instance = User32.GetModuleHandle(null);
        fixed (char* name = ClassName)
        {
            lock (Instances)
            {
                if (!_classRegistered)
                {
                    var windowClass = new User32.WindowClass
                    {
                        Size = (uint)sizeof(User32.WindowClass),
                        WindowProcedure = &WindowProcedure,
                        Instance = instance,
                        ClassName = name,
                    };
                    if (User32.RegisterClass(&windowClass) == 0)
                    {
                        throw new InvalidOperationException($"The hotkey window class could not be registered (error {Marshal.GetLastPInvokeError()}).");
                    }
                    _classRegistered = true;
                }
            }
            _window = User32.CreateWindow(0, name, name, 0, 0, 0, 0, 0, User32.MessageOnlyParent, IntPtr.Zero, instance, IntPtr.Zero);
        }
        if (_window == IntPtr.Zero)
        {
            throw new InvalidOperationException($"The hotkey window could not be created (error {Marshal.GetLastPInvokeError()}).");
        }
        lock (Instances)
        {
            ByWindow[_window] = this;
        }
    }

    public event Action<HotkeyAction>? Pressed;

    /// <summary>True when the key is now Zmist's; false when another app holds it (Settings shows it as taken).</summary>
    /// <exception cref="ArgumentException">A key name without a virtual-key code.</exception>
    public bool Register(HotkeyAction action, KeyCombo combo)
    {
        var code = VirtualKeys.CodeOf(combo.Key) ?? throw new ArgumentException($"No virtual-key code for {combo.Key}.", nameof(combo));
        var id = _nextId++;
        if (!User32.RegisterHotKey(_window, id, (uint)combo.Modifiers | User32.ModNoRepeat, (uint)code))
        {
            var error = Marshal.GetLastPInvokeError();
            return error == User32.ErrorHotkeyAlreadyRegistered
                ? false
                : throw new InvalidOperationException($"{combo.DisplayText} could not be registered (error {error}).");
        }
        _actions[id] = action;
        return true;
    }

    /// <summary>Gives every key of an action back to other apps.</summary>
    public void Unregister(HotkeyAction action)
    {
        foreach (var id in _actions.Where(entry => entry.Value == action).Select(entry => entry.Key).ToList())
        {
            User32.UnregisterHotKey(_window, id);
            _actions.Remove(id);
        }
    }

    public void Dispose()
    {
        foreach (var id in _actions.Keys.ToList())
        {
            User32.UnregisterHotKey(_window, id);
        }
        _actions.Clear();
        lock (Instances)
        {
            ByWindow.Remove(_window);
        }
        User32.DestroyWindow(_window);
    }

    [UnmanagedCallersOnly]
    private static IntPtr WindowProcedure(IntPtr window, uint message, IntPtr wParam, IntPtr lParam)
    {
        if (message == User32.WmHotkey)
        {
            HotkeyRegistrar? owner;
            lock (Instances)
            {
                ByWindow.TryGetValue(window, out owner);
            }
            if (owner is not null && owner._actions.TryGetValue((int)wParam, out var action))
            {
                owner.Pressed?.Invoke(action);
            }
            return IntPtr.Zero;
        }
        return User32.DefaultWindowProcedure(window, message, wParam, lParam);
    }
}
