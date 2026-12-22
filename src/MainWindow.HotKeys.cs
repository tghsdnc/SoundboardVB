using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace SoundboardVB;

public partial class MainWindow
{
    // ---------------------------------------------------------------- Hotkeys

    private void OnHotKeyTriggered(int index)
    {
        var slot = GetSlot(index);
        if (slot == null || string.IsNullOrEmpty(slot.FilePath)) return;

        _ = PlaySlotAsync(index, slot);
    }

    /// <summary>(Re)registers every configured hotkey. Returns how many failed (e.g. taken by another app).</summary>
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

    private void PromptHotKey(int index)
    {
        var slot = GetSlot(index);
        if (slot == null || string.IsNullOrEmpty(slot.FilePath))
        {
            StatusText.Text = _lang["HotKeyNeedAudio"];
            return;
        }

        string? original = string.IsNullOrEmpty(slot.HotKey) ? null : slot.HotKey;
        string? pending = original;

        var dialog = new Window
        {
            Title = _lang["HotKeyTitle"],
            Width = 340,
            Height = 200,
            ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ShowInTaskbar = false,
            Owner = this
        };

        var root = new StackPanel { Margin = new Thickness(12) };
        root.Children.Add(new TextBlock
        {
            Text = _lang["HotKeyPrompt"],
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 8)
        });

        var display = new TextBlock
        {
            Text = pending ?? _lang["HotKeyNone"],
            FontSize = 18,
            FontWeight = FontWeights.SemiBold,
            TextAlignment = TextAlignment.Center
        };
        root.Children.Add(new Border
        {
            BorderBrush = SystemColors.ControlDarkBrush,
            BorderThickness = new Thickness(1),
            Padding = new Thickness(8, 6, 8, 6),
            Margin = new Thickness(0, 0, 0, 12),
            Child = display
        });

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right
        };
        var clearBtn = new Button { Content = _lang["Clear"], Width = 70, Margin = new Thickness(0, 0, 6, 0) };
        var okBtn = new Button { Content = _lang["Ok"], Width = 70, Margin = new Thickness(0, 0, 6, 0) };
        var cancelBtn = new Button { Content = _lang["Cancel"], Width = 70 };
        buttons.Children.Add(clearBtn);
        buttons.Children.Add(okBtn);
        buttons.Children.Add(cancelBtn);
        root.Children.Add(buttons);
        dialog.Content = root;

        clearBtn.Click += (_, _) =>
        {
            pending = null;
            display.Text = _lang["HotKeyNone"];
        };
        okBtn.Click += (_, _) => dialog.DialogResult = true;
        cancelBtn.Click += (_, _) => dialog.DialogResult = false;

        // Capture every key (Enter/Space/Tab included) so it becomes the binding instead of "clicking" a button.
        dialog.PreviewKeyDown += (sender, e) =>
        {
            e.Handled = true;

            Key key = e.Key switch
            {
                Key.System => e.SystemKey,
                Key.ImeProcessed => e.ImeProcessedKey,
                _ => e.Key
            };

            if (key is Key.None or Key.DeadCharProcessed
                or Key.LeftCtrl or Key.RightCtrl or Key.LeftShift or Key.RightShift
                or Key.LeftAlt or Key.RightAlt or Key.LWin or Key.RWin)
            {
                return;
            }

            var mods = Keyboard.Modifiers;
            if (key == Key.Escape && mods == ModifierKeys.None)
            {
                dialog.DialogResult = false;
                return;
            }

            if (HotKeyText.TryToNative(mods, key, out _, out _))
            {
                pending = HotKeyText.Format(mods, key);
                display.Text = pending;
            }
        };

        // Registered hotkeys would swallow the very keys we want to capture, so release them while the dialog is open.
        _hotkeys.UnregisterAll();
        try
        {
            bool? result = dialog.ShowDialog();
            if (result != true || string.Equals(pending, original, StringComparison.OrdinalIgnoreCase))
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

                // Probe: is the combination free system-wide (not taken by another program)?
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

    /// <summary>If the toggle is on, (re)starts mic monitoring on the selected input and keeps button/config in step.</summary>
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
