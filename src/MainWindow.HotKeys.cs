using Microsoft.UI.Input;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;
using Windows.UI.Core;

namespace SoundboardVB;

public sealed partial class MainWindow
{
    private void OnHotKeyTriggered(int index)
    {
        var slot = GetSlot(index);
        if (slot == null || string.IsNullOrEmpty(slot.FilePath)) return;

        _ = PlaySlotAsync(index, slot);
    }

    private int RegisterAllHotKeys()
    {
        _hotkeys.UnregisterAll();

        int failed = 0;
        foreach (var s in _config.Slots)
        {
            if (string.IsNullOrEmpty(s.HotKey) || string.IsNullOrEmpty(s.FilePath)) continue;
            if (!_hotkeys.Register(s.Index, s.HotKey, out _)) failed++;
        }
        return failed;
    }

    private static HotKeyModifiers GetCurrentModifiers()
    {
        static bool IsDown(VirtualKey vk) =>
            InputKeyboardSource.GetKeyStateForCurrentThread(vk).HasFlag(CoreVirtualKeyStates.Down);

        HotKeyModifiers mods = HotKeyModifiers.None;
        if (IsDown(VirtualKey.Control) || IsDown(VirtualKey.LeftControl) || IsDown(VirtualKey.RightControl))
            mods |= HotKeyModifiers.Control;
        if (IsDown(VirtualKey.Menu) || IsDown(VirtualKey.LeftMenu) || IsDown(VirtualKey.RightMenu))
            mods |= HotKeyModifiers.Alt;
        if (IsDown(VirtualKey.Shift) || IsDown(VirtualKey.LeftShift) || IsDown(VirtualKey.RightShift))
            mods |= HotKeyModifiers.Shift;
        if (IsDown(VirtualKey.LeftWindows) || IsDown(VirtualKey.RightWindows))
            mods |= HotKeyModifiers.Windows;
        return mods;
    }

    private async Task PromptHotKeyAsync(int index)
    {
        var slot = GetSlot(index);
        if (slot == null || string.IsNullOrEmpty(slot.FilePath))
        {
            StatusText.Text = _lang["HotKeyNeedAudio"];
            return;
        }

        string? original = string.IsNullOrEmpty(slot.HotKey) ? null : slot.HotKey;
        string? pending = original;

        var root = new StackPanel { Spacing = 10, MinWidth = 300 };
        root.Children.Add(new TextBlock
        {
            Text = _lang["HotKeyPrompt"],
            TextWrapping = TextWrapping.Wrap
        });

        var display = new TextBlock
        {
            Text = pending ?? _lang["HotKeyNone"],
            FontSize = 18,
            FontWeight = FontWeights.SemiBold,
            TextAlignment = TextAlignment.Center
        };

        var captureBox = new Border
        {
            BorderBrush = (Brush)Application.Current.Resources["ControlStrokeColorDefaultBrush"],
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(8, 10, 8, 10),
            Child = display
        };
        root.Children.Add(captureBox);

        var clearBtn = new Button { Content = _lang["Clear"], HorizontalAlignment = HorizontalAlignment.Right };
        clearBtn.Click += (_, _) =>
        {
            pending = null;
            display.Text = _lang["HotKeyNone"];
        };
        root.Children.Add(clearBtn);

        var dialog = new ContentDialog
        {
            Title = _lang["HotKeyTitle"],
            Content = root,
            PrimaryButtonText = _lang["Ok"],
            CloseButtonText = _lang["Cancel"],
            DefaultButton = ContentDialogButton.None,
            XamlRoot = RootGrid.XamlRoot
        };

        dialog.PreviewKeyDown += (_, e) =>
        {
            var key = e.Key;
            if (key is VirtualKey.None
                or VirtualKey.Control or VirtualKey.LeftControl or VirtualKey.RightControl
                or VirtualKey.Shift or VirtualKey.LeftShift or VirtualKey.RightShift
                or VirtualKey.Menu or VirtualKey.LeftMenu or VirtualKey.RightMenu
                or VirtualKey.LeftWindows or VirtualKey.RightWindows)
            {
                return;
            }

            var mods = GetCurrentModifiers();
            if (key == VirtualKey.Escape && mods == HotKeyModifiers.None)
            {
                // Let Escape close the dialog naturally.
                return;
            }

            if (HotKeyText.TryToNative(mods, key, out uint _, out uint _))
            {
                pending = HotKeyText.Format(mods, key);
                display.Text = pending;
                e.Handled = true;
            }
        };

        _hotkeys.UnregisterAll();
        try
        {
            var result = await dialog.ShowAsync();
            if (result != ContentDialogResult.Primary || string.Equals(pending, original, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            if (pending != null)
            {
                var other = _config.Slots.FirstOrDefault(s =>
                    s.Index != index && string.Equals(s.HotKey, pending, StringComparison.OrdinalIgnoreCase));
                if (other != null)
                {
                    string otherName = string.IsNullOrWhiteSpace(other.Name) ? _lang["Unnamed"] : other.Name;
                    StatusText.Text = _lang.Format("HotKeyInUse", pending, otherName);
                    return;
                }

                bool free = _hotkeys.Register(index, pending, out _);
                _hotkeys.Unregister(index);
                if (!free)
                {
                    StatusText.Text = _lang.Format("HotKeyRegisterFailed", pending);
                    return;
                }
            }

            slot.HotKey = pending;
            SaveConfig();
            UpdatePadVisual(index);

            string slotName = string.IsNullOrWhiteSpace(slot.Name) ? _lang["Unnamed"] : slot.Name;
            StatusText.Text = pending == null
                ? _lang["HotKeyCleared"]
                : _lang.Format("HotKeyBound", pending, slotName);
        }
        finally
        {
            RegisterAllHotKeys();
        }
    }

    // ---------------------------------------------------------------- Monitor

    private void MicMonitorBtn_Click(object sender, RoutedEventArgs e)
    {
        if (MicMonitorBtn.IsChecked == true)
        {
            SyncMicMonitor();
        }
        else
        {
            _audio.TrySetMicMonitor(false, null, out _);
            _config.MicMonitorEnabled = false;
            StatusText.Text = _lang["MicMonitorOff"];
        }
        SaveConfig();
    }

    private void SyncMicMonitor()
    {
        if (MicMonitorBtn.IsChecked != true) return;

        string? error = null;
        bool ok = InputDeviceCombo.SelectedItem is AudioDeviceInfo input
                  && _audio.TrySetMicMonitor(true, input.Id, out error);

        MicMonitorBtn.IsChecked = ok;
        _config.MicMonitorEnabled = ok;
        StatusText.Text = ok
            ? _lang.Format("MicMonitorOn", _audio.MonitorDeviceName ?? string.Empty)
            : _lang.Format("MicMonitorFailed", error ?? _lang["MicMonitorNoDevice"]);
    }

    private void MonitorBtn_Click(object sender, RoutedEventArgs e)
    {
        bool want = MonitorBtn.IsChecked == true;
        bool ok = _audio.TrySetMonitor(want, out string? error);

        if (want && !ok)
        {
            MonitorBtn.IsChecked = false;
            want = false;
            StatusText.Text = error == null
                ? _lang["MonitorNoDevice"]
                : _lang.Format("MonitorFailed", error);
        }
        else
        {
            StatusText.Text = want
                ? _lang.Format("MonitorOn", _audio.MonitorDeviceName ?? string.Empty)
                : _lang["MonitorOff"];
        }

        _config.MonitorEnabled = want;
        SaveConfig();
    }
}
