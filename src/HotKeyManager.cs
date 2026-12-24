using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Windows.System;

namespace SoundboardVB;

[Flags]
public enum HotKeyModifiers : uint
{
    None = 0,
    Alt = 0x0001,
    Control = 0x0002,
    Shift = 0x0004,
    Windows = 0x0008
}

/// <summary>
/// Converts between stored hotkey text ("Ctrl+Alt+F1") and Win32 / WinRT VirtualKey values.
/// </summary>
public static class HotKeyText
{
    public static string Format(HotKeyModifiers mods, VirtualKey key)
    {
        var parts = new List<string>(5);
        if (mods.HasFlag(HotKeyModifiers.Control)) parts.Add("Ctrl");
        if (mods.HasFlag(HotKeyModifiers.Alt)) parts.Add("Alt");
        if (mods.HasFlag(HotKeyModifiers.Shift)) parts.Add("Shift");
        if (mods.HasFlag(HotKeyModifiers.Windows)) parts.Add("Win");
        parts.Add(KeyName(key));
        return string.Join("+", parts);
    }

    private static string KeyName(VirtualKey key) => key switch
    {
        >= VirtualKey.Number0 and <= VirtualKey.Number9 => ((int)key - (int)VirtualKey.Number0).ToString(),
        _ => key.ToString()
    };

    public static bool TryParse(string? text, out HotKeyModifiers mods, out VirtualKey key)
    {
        mods = HotKeyModifiers.None;
        key = VirtualKey.None;
        if (string.IsNullOrWhiteSpace(text)) return false;

        foreach (string raw in text.Split('+', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            switch (raw.ToLowerInvariant())
            {
                case "ctrl": case "control": mods |= HotKeyModifiers.Control; continue;
                case "alt": mods |= HotKeyModifiers.Alt; continue;
                case "shift": mods |= HotKeyModifiers.Shift; continue;
                case "win": case "windows": mods |= HotKeyModifiers.Windows; continue;
            }

            if (key != VirtualKey.None) return false;

            if (raw.Length == 1 && char.IsDigit(raw[0]))
            {
                key = VirtualKey.Number0 + (raw[0] - '0');
            }
            else if (raw.Length == 2 && (raw[0] == 'D' || raw[0] == 'd') && char.IsDigit(raw[1]))
            {
                // Backward compatibility with WPF-saved "D0".."D9" hotkey strings.
                key = VirtualKey.Number0 + (raw[1] - '0');
            }
            else if (string.Equals(raw, "Return", StringComparison.OrdinalIgnoreCase))
            {
                key = VirtualKey.Enter;
            }
            else if (string.Equals(raw, "Back", StringComparison.OrdinalIgnoreCase))
            {
                key = VirtualKey.Back;
            }
            else if (!Enum.TryParse(raw, ignoreCase: true, out key) || key == VirtualKey.None)
            {
                return false;
            }
        }

        return key != VirtualKey.None;
    }

    public static bool TryToNative(HotKeyModifiers mods, VirtualKey key, out uint fsModifiers, out uint virtualKey)
    {
        fsModifiers = (uint)mods;
        virtualKey = (uint)key;
        return virtualKey != 0;
    }
}

/// <summary>
/// System-wide hotkeys (work while the window is not focused) via RegisterHotKey + SetWindowSubclass.
/// Hotkey id = slot index + 1. All callbacks arrive on the UI thread.
/// 100% NativeAOT-compatible (uses UnmanagedCallersOnly).
/// </summary>
public sealed unsafe class HotKeyManager : IDisposable
{
    private const int WM_HOTKEY = 0x0312;
    private const uint MOD_NOREPEAT = 0x4000;
    private const nuint SubclassId = 0x5342_484B; // 'SBHK'

    private static HotKeyManager? _activeInstance;

    private readonly HashSet<int> _registeredIds = new();
    private IntPtr _hwnd;
    private bool _subclassed;

    public event Action<int>? Triggered;

    public void Attach(IntPtr hwnd)
    {
        if (_subclassed || hwnd == IntPtr.Zero) return;
        _hwnd = hwnd;
        _activeInstance = this;
        _subclassed = SetWindowSubclass(_hwnd, &SubclassProc, SubclassId, 0);
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvStdcall) })]
    private static nint SubclassProc(IntPtr hWnd, uint uMsg, nuint wParam, nint lParam, nuint uIdSubclass, nuint dwRefData)
    {
        if (uMsg == WM_HOTKEY && _activeInstance is HotKeyManager mgr)
        {
            int id = (int)wParam;
            if (mgr._registeredIds.Contains(id))
            {
                mgr.Triggered?.Invoke(id - 1);
                return 0;
            }
        }
        return DefSubclassProc(hWnd, uMsg, wParam, lParam);
    }

    public bool Register(int slotIndex, string hotKeyText, out string? error)
    {
        error = null;
        if (_hwnd == IntPtr.Zero)
        {
            error = "window not ready";
            return false;
        }

        if (!HotKeyText.TryParse(hotKeyText, out var mods, out var key)
            || !HotKeyText.TryToNative(mods, key, out uint fsMods, out uint vk))
        {
            error = "invalid hotkey";
            return false;
        }

        Unregister(slotIndex);

        int id = slotIndex + 1;
        if (!RegisterHotKey(_hwnd, id, fsMods | MOD_NOREPEAT, vk))
        {
            int code = Marshal.GetLastWin32Error();
            error = code == 1409 ? "already in use" : $"error {code}";
            return false;
        }

        _registeredIds.Add(id);
        return true;
    }

    public void Unregister(int slotIndex)
    {
        int id = slotIndex + 1;
        if (_registeredIds.Remove(id) && _hwnd != IntPtr.Zero)
        {
            UnregisterHotKey(_hwnd, id);
        }
    }

    public void UnregisterAll()
    {
        foreach (int id in _registeredIds.ToList())
        {
            if (_hwnd != IntPtr.Zero) UnregisterHotKey(_hwnd, id);
        }
        _registeredIds.Clear();
    }

    public void Dispose()
    {
        UnregisterAll();
        if (_subclassed && _hwnd != IntPtr.Zero)
        {
            RemoveWindowSubclass(_hwnd, &SubclassProc, SubclassId);
            _subclassed = false;
        }
        if (ReferenceEquals(_activeInstance, this))
        {
            _activeInstance = null;
        }
        _hwnd = IntPtr.Zero;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    [DllImport("comctl32.dll", SetLastError = true)]
    private static extern bool SetWindowSubclass(
        IntPtr hWnd,
        delegate* unmanaged[Stdcall]<IntPtr, uint, nuint, nint, nuint, nuint, nint> pfnSubclass,
        nuint uIdSubclass,
        nuint dwRefData);

    [DllImport("comctl32.dll", SetLastError = true)]
    private static extern bool RemoveWindowSubclass(
        IntPtr hWnd,
        delegate* unmanaged[Stdcall]<IntPtr, uint, nuint, nint, nuint, nuint, nint> pfnSubclass,
        nuint uIdSubclass);

    [DllImport("comctl32.dll")]
    private static extern nint DefSubclassProc(IntPtr hWnd, uint uMsg, nuint wParam, nint lParam);
}
