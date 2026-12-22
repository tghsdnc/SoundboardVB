using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;

namespace SoundboardVB;

public partial class MainWindow : Window
{
    private sealed record EffectOption(VoiceEffectMode Mode, string DisplayName)
    {
        public override string ToString() => DisplayName;
    }

    // Slightly larger fixed button size; resizing adds/removes columns and rows automatically.
    private const double PadWidth = 100;
    private const double PadHeight = 46;
    private const double PadMargin = 2;
    private const double CellWidth = PadWidth + PadMargin * 2;
    private const double CellHeight = PadHeight + PadMargin * 2;

    private readonly AudioEngine _audio = new();
    private readonly Localization _lang = new();
    private readonly AppConfig _config;
    private readonly List<Button> _padButtons = new();
    private readonly HashSet<int> _playingSlots = new();
    private readonly Dictionary<int, CancellationTokenSource> _pendingDelays = new();
    private readonly HotKeyManager _hotkeys = new();

    private bool _initializing = true;
    private bool _updatingEffects;
    private bool _syncingMicVol;
    private bool _syncingSoundVol;
    private bool _syncingIntensity;

    public MainWindow()
    {
        InitializeComponent();

        _config = ConfigStore.Load();
        _lang.SetLanguage(_config.Language);

        double maxW = SystemParameters.VirtualScreenWidth;
        double maxH = SystemParameters.VirtualScreenHeight;
        Width = Math.Clamp(_config.WindowWidth, MinWidth, Math.Max(MinWidth, maxW));
        Height = Math.Clamp(_config.WindowHeight, MinHeight, Math.Max(MinHeight, maxH));

        _hotkeys.Triggered += OnHotKeyTriggered;
        SourceInitialized += (_, _) =>
        {
            _hotkeys.Attach(this);
            int failed = RegisterAllHotKeys();
            if (failed > 0)
            {
                StatusText.Text = _lang.Format("HotKeyStartupFail", failed);
            }
        };

        _audio.SlotPlayingChanged += OnSlotPlayingChanged;
        _audio.StatusMessage += OnAudioStatusMessage;

        int soundPct = (int)Math.Round(Math.Clamp(_config.SoundVolume * 100f, 0, 200));
        int micPct = (int)Math.Round(Math.Clamp(_config.MicVolume * 100f, 0, 200));
        int intensityPct = (int)Math.Round(Math.Clamp(_config.EffectIntensity * 100f, 0, 100));

        SoundVolumeSlider.Value = soundPct;
        SoundVolumeBox.Text = soundPct.ToString();
        MicVolumeSlider.Value = micPct;
        MicVolumeBox.Text = micPct.ToString();
        IntensitySlider.Value = intensityPct;
        IntensityBox.Text = intensityPct.ToString();

        _audio.SoundVolume = soundPct / 100f;
        _audio.MicVolume = micPct / 100f;
        _audio.EffectIntensity = intensityPct / 100f;

        // Language dropdown
        LanguageCombo.ItemsSource = _lang.AvailableLanguages;
        LanguageCombo.SelectedItem = _lang.AvailableLanguages.FirstOrDefault(l =>
            string.Equals(l.Code, _lang.CurrentCode, StringComparison.OrdinalIgnoreCase))
            ?? _lang.AvailableLanguages.FirstOrDefault();

        // Voice effect preset
        _audio.VoiceEffect = VoiceEffectCatalog.FromId(_config.VoiceEffect);

        // Play delay
        DelayTextBox.Text = _config.PlayDelaySeconds.ToString("0.##", CultureInfo.InvariantCulture);

        ApplyLanguage();
        LoadDevices();

        _initializing = false;

        if (_config.MicPassthroughEnabled && InputDeviceCombo.SelectedItem is AudioDeviceInfo inputDev)
        {
            MicPassthroughCheck.IsChecked = true;
            _audio.SetMicPassthrough(true, inputDev.Id);
        }

        UpdateStatusBar();

        if (_config.MonitorEnabled)
        {
            bool monitorOk = _audio.TrySetMonitor(true, out _);
            MonitorBtn.IsChecked = monitorOk;
            if (!monitorOk) _config.MonitorEnabled = false;
        }

        if (_config.MicMonitorEnabled)
        {
            MicMonitorBtn.IsChecked = true;
            SyncMicMonitor();
        }

        Loaded += (_, _) =>
        {
            UpdateResponsiveGrid();
            Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, AudioEngine.TrimWorkingSet);
        };
    }

    private void ApplyLanguage()
    {
        Title = _lang["WindowTitle"];
        OutputLabelText.Text = _lang["OutputLabel"];
        RefreshBtn.Content = _lang["Refresh"];
        MicPassthroughCheck.Content = _lang["Passthrough"];
        GainLabelText.Text = _lang["GainLabel"];
        VolumeLabelText.Text = _lang["VolumeLabel"];
        EffectLabelText.Text = _lang["EffectLabel"];
        IntensityLabelText.Text = _lang["IntensityLabel"];
        DelayLabelText.Text = _lang["DelayLabel"];
        SecondsUnitText.Text = _lang["SecondsUnit"];
        StopAllBtn.Content = _lang["Stop"];
        InfoBtn.Content = _lang["Info"];
        MonitorBtn.Content = _lang["Monitor"];
        MonitorBtn.ToolTip = _lang["MonitorTip"];
        MicMonitorBtn.Content = _lang["MicMonitor"];
        MicMonitorBtn.ToolTip = _lang["MicMonitorTip"];

        _updatingEffects = true;
        var currentMode = _audio.VoiceEffect;
        var options = VoiceEffectCatalog.AllModes
            .Select(m => new EffectOption(m, _lang.EffectName(m)))
            .ToList();
        EffectCombo.ItemsSource = options;
        EffectCombo.SelectedItem = options.FirstOrDefault(o => o.Mode == currentMode) ?? options[0];
        _updatingEffects = false;

        for (int i = 0; i < _padButtons.Count; i++)
        {
            UpdatePadContextMenu(_padButtons[i], i);
            UpdatePadVisual(i);
        }

        UpdateStatusBar();
    }

    private void LoadDevices()
    {
        var prevOutId = (OutputDeviceCombo.SelectedItem as AudioDeviceInfo)?.Id ?? _config.OutputDeviceId;
        var prevInId = (InputDeviceCombo.SelectedItem as AudioDeviceInfo)?.Id ?? _config.InputDeviceId;

        var outputs = AudioEngine.GetOutputDevices();
        OutputDeviceCombo.ItemsSource = outputs;

        AudioDeviceInfo? selectedOut = null;
        if (!string.IsNullOrEmpty(prevOutId))
        {
            selectedOut = outputs.FirstOrDefault(d => d.Id == prevOutId);
        }
        selectedOut ??= outputs.FirstOrDefault(d => d.IsVbAudio) ?? outputs.FirstOrDefault();

        OutputDeviceCombo.SelectedItem = selectedOut;
        _audio.SetOutputDevice(selectedOut?.Id);
        _config.OutputDeviceId = selectedOut?.Id;

        var inputs = AudioEngine.GetInputDevices();
        InputDeviceCombo.ItemsSource = inputs;

        AudioDeviceInfo? selectedIn = null;
        if (!string.IsNullOrEmpty(prevInId))
        {
            selectedIn = inputs.FirstOrDefault(d => d.Id == prevInId);
        }
        selectedIn ??= inputs.FirstOrDefault(d => !d.IsVbAudio) ?? inputs.FirstOrDefault();

        InputDeviceCombo.SelectedItem = selectedIn;
        _config.InputDeviceId = selectedIn?.Id;

        if (selectedOut == null)
        {
            StatusText.Text = _lang["NoOutput"];
        }
        else if (!selectedOut.IsVbAudio)
        {
            StatusText.Text = _lang.Format("NonVbHint", selectedOut.Name);
        }
    }

    private void Window_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (_initializing || WindowState != WindowState.Normal) return;
        _config.WindowWidth = ActualWidth;
        _config.WindowHeight = ActualHeight;
    }

    private void PadScrollViewer_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        UpdateResponsiveGrid();
    }

    private void UpdateResponsiveGrid()
    {
        double availW = PadScrollViewer.ViewportWidth > 0
            ? PadScrollViewer.ViewportWidth
            : PadScrollViewer.ActualWidth;
        double availH = PadScrollViewer.ViewportHeight > 0
            ? PadScrollViewer.ViewportHeight
            : PadScrollViewer.ActualHeight;

        if (availW <= 0 || availH <= 0) return;

        int cols = Math.Max(1, (int)Math.Floor(availW / CellWidth));
        int rows = Math.Max(1, (int)Math.Floor(availH / CellHeight));

        int minForAssigned = 0;
        foreach (var s in _config.Slots)
        {
            if (!string.IsNullOrEmpty(s.FilePath) && s.Index + 1 > minForAssigned)
            {
                minForAssigned = s.Index + 1;
            }
        }

        int targetCount = cols * rows;
        if (minForAssigned > targetCount)
        {
            int totalRows = (int)Math.Ceiling(minForAssigned / (double)cols);
            targetCount = totalRows * cols;
        }

        PadPanel.Width = cols * CellWidth;

        while (_padButtons.Count < targetCount)
        {
            int idx = _padButtons.Count;
            var btn = CreatePadButton(idx);
            _padButtons.Add(btn);
            PadPanel.Children.Add(btn);
            UpdatePadVisual(idx);
        }

        while (_padButtons.Count > targetCount)
        {
            int lastIdx = _padButtons.Count - 1;
            _padButtons.RemoveAt(lastIdx);
            PadPanel.Children.RemoveAt(lastIdx);
        }

        _config.SlotCount = targetCount;
        int displayRows = (int)Math.Ceiling(targetCount / (double)cols);
        GridInfoText.Text = $"{cols}×{displayRows}";
    }

    private Button CreatePadButton(int index)
    {
        var btn = new Button
        {
            Tag = index,
            Width = PadWidth,
            Height = PadHeight,
            Margin = new Thickness(PadMargin),
            AllowDrop = true,
            Padding = new Thickness(4, 2, 4, 2),
            FontSize = 12,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center
        };

        btn.Click += PadButton_Click;
        btn.DragOver += PadButton_DragOver;
        btn.Drop += PadButton_Drop;

        UpdatePadContextMenu(btn, index);
        return btn;
    }

    private void UpdatePadContextMenu(Button btn, int index)
    {
        var menu = new ContextMenu();

        var stopItem = new MenuItem { Header = _lang["MenuStop"] };
        stopItem.Click += (_, _) => StopSlotAndDelay(index);

        var assignItem = new MenuItem { Header = _lang["MenuChange"] };
        assignItem.Click += (_, _) => PickAndAssignFile(index);

        var renameItem = new MenuItem { Header = _lang["MenuRename"] };
        renameItem.Click += (_, _) => PromptRename(index);

        var hotkeyItem = new MenuItem { Header = _lang["MenuHotKey"] };
        hotkeyItem.Click += (_, _) => PromptHotKey(index);

        var clearItem = new MenuItem { Header = _lang["MenuClear"] };
        clearItem.Click += (_, _) => ClearSlot(index);

        menu.Items.Add(stopItem);
        menu.Items.Add(new Separator());
        menu.Items.Add(assignItem);
        menu.Items.Add(renameItem);
        menu.Items.Add(hotkeyItem);
        AddStyleMenuItems(menu, index);
        menu.Items.Add(clearItem);
        btn.ContextMenu = menu;
    }

    private SoundSlotConfig? GetSlot(int index) =>
        _config.Slots.FirstOrDefault(s => s.Index == index);

    private void UpdatePadVisual(int index)
    {
        if (index < 0 || index >= _padButtons.Count) return;

        var btn = _padButtons[index];
        var slot = GetSlot(index);
        bool isPlaying = _playingSlots.Contains(index);
        bool isDelayed = _pendingDelays.ContainsKey(index);

        if (slot == null || string.IsNullOrEmpty(slot.FilePath))
        {
            btn.ClearValue(Control.FontWeightProperty);
            btn.ClearValue(Control.ForegroundProperty);
            btn.Content = new TextBlock
            {
                Text = "+",
                Foreground = SystemColors.GrayTextBrush,
                TextAlignment = TextAlignment.Center
            };
            btn.ToolTip = _lang["EmptySlotTip"];
        }
        else
        {
            string label = string.IsNullOrWhiteSpace(slot.Name) ? _lang["Unnamed"] : slot.Name;
            string prefix = isPlaying ? "▶ " : (isDelayed ? "⏳ " : "");
            btn.FontWeight = isPlaying ? FontWeights.Bold : FontWeights.Normal;
            btn.Foreground = isPlaying ? Brushes.DarkGreen : SystemColors.ControlTextBrush;
            btn.Content = BuildPadContent(slot, prefix + label);
            btn.ToolTip = string.IsNullOrEmpty(slot.HotKey) ? slot.FilePath : slot.FilePath + "\n[" + slot.HotKey + "]";
        }
    }

    private async void PadButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.Tag is not int index) return;

        var slot = GetSlot(index);
        if (slot == null || string.IsNullOrEmpty(slot.FilePath))
        {
            PickAndAssignFile(index);
            return;
        }

        await PlaySlotAsync(index, slot);
    }

    private async Task PlaySlotAsync(int index, SoundSlotConfig slot)
    {
        double delaySec = _config.PlayDelaySeconds;
        if (delaySec <= 0.001)
        {
            if (!_audio.PlayFile(index, ResolvePath(slot.FilePath), SlotEffect(slot)))
            {
                UpdateStatusBar();
            }
            return;
        }

        CancelSlotDelay(index);
        var cts = new CancellationTokenSource();
        _pendingDelays[index] = cts;
        UpdatePadVisual(index);
        StatusText.Text = _lang.Format("Waiting", delaySec.ToString("0.##"), slot.Name);

        try
        {
            await Task.Delay(TimeSpan.FromSeconds(delaySec), cts.Token);
            _pendingDelays.Remove(index);
            cts.Dispose();
            UpdatePadVisual(index);

            if (!_audio.PlayFile(index, ResolvePath(slot.FilePath), SlotEffect(slot)))
            {
                UpdateStatusBar();
            }
        }
        catch (TaskCanceledException)
        {
            cts.Dispose();
            if (_pendingDelays.TryGetValue(index, out var cur) && cur == cts)
            {
                _pendingDelays.Remove(index);
            }
            UpdatePadVisual(index);
        }
    }

    private void CancelSlotDelay(int index)
    {
        if (_pendingDelays.Remove(index, out var cts))
        {
            cts.Cancel();
        }
    }

    private void CancelAllDelays()
    {
        foreach (var kv in _pendingDelays.ToList())
        {
            kv.Value.Cancel();
        }
        _pendingDelays.Clear();
    }

    private void StopSlotAndDelay(int index)
    {
        CancelSlotDelay(index);
        _audio.StopSlot(index);
        UpdatePadVisual(index);
        UpdateStatusBar();
    }

    private void PadButton_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop)
            ? DragDropEffects.Copy
            : DragDropEffects.None;
        e.Handled = true;
    }

    private void PadButton_Drop(object sender, DragEventArgs e)
    {
        if (sender is not Button btn || btn.Tag is not int index) return;
        if (e.Data.GetData(DataFormats.FileDrop) is string[] files && files.Length > 0)
        {
            AssignFile(index, files[0]);
        }
    }

    private void PickAndAssignFile(int index)
    {
        var dialog = new OpenFileDialog
        {
            Title = _lang["PickAudioTitle"],
            Filter = _lang["AudioFilter"],
            CheckFileExists = true
        };

        if (dialog.ShowDialog(this) == true)
        {
            AssignFile(index, dialog.FileName);
        }
    }

    private void AssignFile(int index, string filePath)
    {
        if (!File.Exists(filePath)) return;

        string autoName = Path.GetFileNameWithoutExtension(filePath);
        var slot = GetSlot(index);
        if (slot == null)
        {
            slot = new SoundSlotConfig { Index = index };
            _config.Slots.Add(slot);
        }
        slot.Name = autoName;
        slot.FilePath = ToStoredPath(filePath);

        SaveConfig();
        UpdatePadVisual(index);
        StatusText.Text = _lang.Format("Bound", autoName);
    }

    private void PromptRename(int index)
    {
        var slot = GetSlot(index);
        if (slot == null || string.IsNullOrEmpty(slot.FilePath)) return;

        var dialog = new Window
        {
            Title = _lang["RenameTitle"],
            Width = 280,
            Height = 120,
            ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Owner = this
        };

        var root = new StackPanel { Margin = new Thickness(10) };
        var box = new TextBox
        {
            Text = slot.Name,
            Margin = new Thickness(0, 0, 0, 8)
        };
        var okBtn = new Button
        {
            Content = _lang["Ok"],
            Width = 70,
            HorizontalAlignment = HorizontalAlignment.Right,
            IsDefault = true
        };
        okBtn.Click += (_, _) => dialog.DialogResult = true;

        root.Children.Add(box);
        root.Children.Add(okBtn);
        dialog.Content = root;
        box.SelectAll();
        box.Focus();

        if (dialog.ShowDialog() == true && !string.IsNullOrWhiteSpace(box.Text))
        {
            slot.Name = box.Text.Trim();
            SaveConfig();
            UpdatePadVisual(index);
        }
    }

    private void ClearSlot(int index)
    {
        StopSlotAndDelay(index);
        _hotkeys.Unregister(index);
        _config.Slots.RemoveAll(s => s.Index == index);
        SaveConfig();
        UpdatePadVisual(index);
        UpdateResponsiveGrid();
        StatusText.Text = _lang["Cleared"];
    }

    private void LanguageCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_initializing) return;
        if (LanguageCombo.SelectedItem is LanguageOption opt)
        {
            _config.Language = opt.Code;
            _lang.SetLanguage(opt.Code);
            ApplyLanguage();
            SaveConfig();
        }
    }

    private void OutputDeviceCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_initializing) return;
        if (OutputDeviceCombo.SelectedItem is AudioDeviceInfo dev)
        {
            _config.OutputDeviceId = dev.Id;
            _audio.SetOutputDevice(dev.Id);
            SaveConfig();
            UpdateStatusBar();
        }
    }

    private void InputDeviceCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_initializing) return;
        if (InputDeviceCombo.SelectedItem is AudioDeviceInfo dev)
        {
            _config.InputDeviceId = dev.Id;
            if (MicPassthroughCheck.IsChecked == true)
            {
                _audio.SetMicPassthrough(true, dev.Id);
            }
            SyncMicMonitor();
            SaveConfig();
            UpdateStatusBar();
        }
    }

    private void MicPassthroughCheck_Click(object sender, RoutedEventArgs e)
    {
        bool enabled = MicPassthroughCheck.IsChecked == true;
        var inputDev = InputDeviceCombo.SelectedItem as AudioDeviceInfo;

        _audio.SetMicPassthrough(enabled, inputDev?.Id);

        if (enabled && !_audio.IsMicPassthroughActive)
        {
            MicPassthroughCheck.IsChecked = false;
            enabled = false;
        }

        _config.MicPassthroughEnabled = enabled;
        SaveConfig();
        UpdateStatusBar();
    }

    private void EffectCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_initializing || _updatingEffects) return;
        if (EffectCombo.SelectedItem is EffectOption opt)
        {
            _config.VoiceEffect = opt.Mode.ToString();
            _audio.VoiceEffect = opt.Mode;
            SaveConfig();
            UpdateStatusBar();
        }
    }

    private void IntensitySlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_syncingIntensity || IntensityBox == null) return;
        int pct = (int)Math.Round(e.NewValue);
        _syncingIntensity = true;
        IntensityBox.Text = pct.ToString();
        _syncingIntensity = false;
        _audio.EffectIntensity = pct / 100f;
        if (!_initializing)
        {
            _config.EffectIntensity = _audio.EffectIntensity;
            SaveConfig();
        }
    }

    private void IntensityBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_initializing || _syncingIntensity || IntensitySlider == null) return;
        if (int.TryParse(IntensityBox.Text.Trim(), out int pct))
        {
            pct = Math.Clamp(pct, 0, 100);
            _syncingIntensity = true;
            IntensitySlider.Value = pct;
            _syncingIntensity = false;
            _audio.EffectIntensity = pct / 100f;
            _config.EffectIntensity = _audio.EffectIntensity;
            SaveConfig();
        }
    }

    private void DelayTextBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_initializing) return;
        string raw = DelayTextBox.Text.Trim();
        if (string.IsNullOrEmpty(raw))
        {
            _config.PlayDelaySeconds = 0;
            return;
        }
        if (double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out double sec) && sec >= 0)
        {
            _config.PlayDelaySeconds = Math.Min(sec, 60.0);
        }
    }

    private void RefreshDevices_Click(object sender, RoutedEventArgs e)
    {
        _initializing = true;
        LoadDevices();
        _initializing = false;

        if (MicPassthroughCheck.IsChecked == true && InputDeviceCombo.SelectedItem is AudioDeviceInfo inDev)
        {
            _audio.SetMicPassthrough(true, inDev.Id);
            if (!_audio.IsMicPassthroughActive)
            {
                MicPassthroughCheck.IsChecked = false;
                _config.MicPassthroughEnabled = false;
            }
        }

        SyncMicMonitor();
        SaveConfig();
        StatusText.Text = _lang["Refreshed"];
    }

    private void MicVolumeSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_syncingMicVol || MicVolumeBox == null) return;
        int pct = (int)Math.Round(e.NewValue);
        _syncingMicVol = true;
        MicVolumeBox.Text = pct.ToString();
        _syncingMicVol = false;
        _audio.MicVolume = pct / 100f;
        if (!_initializing)
        {
            _config.MicVolume = _audio.MicVolume;
            SaveConfig();
        }
    }

    private void MicVolumeBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_initializing || _syncingMicVol || MicVolumeSlider == null) return;
        if (int.TryParse(MicVolumeBox.Text.Trim(), out int pct))
        {
            pct = Math.Clamp(pct, 0, 200);
            _syncingMicVol = true;
            MicVolumeSlider.Value = pct;
            _syncingMicVol = false;
            _audio.MicVolume = pct / 100f;
            _config.MicVolume = _audio.MicVolume;
            SaveConfig();
        }
    }

    private void SoundVolumeSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_syncingSoundVol || SoundVolumeBox == null) return;
        int pct = (int)Math.Round(e.NewValue);
        _syncingSoundVol = true;
        SoundVolumeBox.Text = pct.ToString();
        _syncingSoundVol = false;
        _audio.SoundVolume = pct / 100f;
        if (!_initializing)
        {
            _config.SoundVolume = _audio.SoundVolume;
            SaveConfig();
        }
    }

    private void SoundVolumeBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_initializing || _syncingSoundVol || SoundVolumeSlider == null) return;
        if (int.TryParse(SoundVolumeBox.Text.Trim(), out int pct))
        {
            pct = Math.Clamp(pct, 0, 200);
            _syncingSoundVol = true;
            SoundVolumeSlider.Value = pct;
            _syncingSoundVol = false;
            _audio.SoundVolume = pct / 100f;
            _config.SoundVolume = _audio.SoundVolume;
            SaveConfig();
        }
    }

    private void StopAll_Click(object sender, RoutedEventArgs e)
    {
        CancelAllDelays();
        _audio.StopAll();
        for (int i = 0; i < _padButtons.Count; i++)
        {
            UpdatePadVisual(i);
        }
        UpdateStatusBar();
    }

    private void OnSlotPlayingChanged(int slotIndex, bool isPlaying)
    {
        Dispatcher.BeginInvoke(() =>
        {
            if (isPlaying)
                _playingSlots.Add(slotIndex);
            else
                _playingSlots.Remove(slotIndex);

            UpdatePadVisual(slotIndex);
            UpdateStatusBar();
        });
    }

    private void OnAudioStatusMessage(string msg)
    {
        Dispatcher.BeginInvoke(() => StatusText.Text = msg);
    }

    private void UpdateStatusBar()
    {
        int active = _audio.GetActiveClipCount();
        string mic = _audio.IsMicPassthroughActive ? _lang["MicOn"] : _lang["MicOff"];
        string fx = _audio.VoiceEffect == VoiceEffectMode.None
            ? ""
            : _lang.Format("FxPart", _lang.EffectName(_audio.VoiceEffect));
        StatusText.Text = active > 0
            ? _lang.Format("PlayingStatus", active, mic, fx)
            : _lang.Format("IdleStatus", mic, fx);
    }

    private void SaveConfig() => ConfigStore.Save(_config);

    private void Window_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (WindowState == WindowState.Normal)
        {
            _config.WindowWidth = ActualWidth;
            _config.WindowHeight = ActualHeight;
        }
        CancelAllDelays();
        SaveConfig();
        _hotkeys.Dispose();
        _audio.Dispose();
    }
}
