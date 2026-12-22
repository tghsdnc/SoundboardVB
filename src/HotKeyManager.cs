using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;

namespace SoundboardVB;

/// <summary>
/// Converts between the stored hotkey text ("Ctrl+Alt+F1") and WPF / Win32 values.
/// </summary>
public static class HotKeyText
{
    public const uint ModAlt = 0x0001;
    public const uint ModControl = 0x0002;
    public const uint ModShift = 0x0004;
    public const uint ModWin = 0x0008;

    public static string Format(ModifierKeys mods, Key key)
    {
        var parts = new List<string>(5);
        if (mods.HasFlag(ModifierKeys.Control)) parts.Add("Ctrl");
        if (mods.HasFlag(ModifierKeys.Alt)) parts.Add("Alt");
        if (mods.HasFlag(ModifierKeys.Shift)) parts.Add("Shift");
        if (mods.HasFlag(ModifierKeys.Windows)) parts.Add("Win");
        parts.Add(KeyName(key));
        return string.Join("+", parts);
    }

    private static string KeyName(Key key) => key switch
    {
        >= Key.D0 and <= Key.D9 => ((int)key - (int)Key.D0).ToString(),
        _ => key.ToString()
    };

    public static bool TryParse(string? text, out ModifierKeys mods, out Key key)
    {
        mods = ModifierKeys.None;
        key = Key.None;
        if (string.IsNullOrWhiteSpace(text)) return false;

        foreach (string raw in text.Split('+', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            switch (raw.ToLowerInvariant())
            {
                case "ctrl": case "control": mods |= ModifierKeys.Control; continue;
                case "alt": mods |= ModifierKeys.Alt; continue;
                case "shift": mods |= ModifierKeys.Shift; continue;
                case "win": case "windows": mods |= ModifierKeys.Windows; continue;
            }

            if (key != Key.None) return false; // more than one main key

            if (raw.Length == 1 && char.IsDigit(raw[0]))
            {
                key = Key.D0 + (raw[0] - '0');
            }
            else if (!Enum.TryParse(raw, ignoreCase: true, out key) || key == Key.None)
            {
                return false;
            }
        }

        return key != Key.None;
    }

    public static bool TryToNative(ModifierKeys mods, Key key, out uint fsModifiers, out uint virtualKey)
    {
        fsModifiers = 0;
        if (mods.HasFlag(ModifierKeys.Alt)) fsModifiers |= ModAlt;
        if (mods.HasFlag(ModifierKeys.Control)) fsModifiers |= ModControl;
        if (mods.HasFlag(ModifierKeys.Shift)) fsModifiers |= ModShift;
        if (mods.HasFlag(ModifierKeys.Windows)) fsModifiers |= ModWin;

        virtualKey = (uint)KeyInterop.VirtualKeyFromKey(key);
        return virtualKey != 0;
    }
}

/// <summary>
/// System-wide hotkeys (work while the window is not focused) via RegisterHotKey.
/// Hotkey id = slot index + 1. All callbacks arrive on the UI thread.
/// </summary>
public sealed class HotKeyManager : IDisposable
{
    private const int WM_HOTKEY = 0x0312;
    private const uint MOD_NOREPEAT = 0x4000;

    private readonly HashSet<int> _registeredIds = new();
    private HwndSource? _source;
    private IntPtr _hwnd;

    public event Action<int>? Triggered;

    public void Attach(Window window)
    {
        if (_source != null) return;
        _hwnd = new WindowInteropHelper(window).Handle;
        _source = HwndSource.FromHwnd(_hwnd);
        _source?.AddHook(WndProc);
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

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WM_HOTKEY)
        {
            int id = wParam.ToInt32();
            if (_registeredIds.Contains(id))
            {
                handled = true;
                Triggered?.Invoke(id - 1);
            }
        }
        return IntPtr.Zero;
    }

    public void Dispose()
    {
        UnregisterAll();
        _source?.RemoveHook(WndProc);
        _source = null;
        _hwnd = IntPtr.Zero;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);
}
