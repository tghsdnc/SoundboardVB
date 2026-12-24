using System.Globalization;
using System.IO;
using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Windows.ApplicationModel.DataTransfer;
using Windows.Graphics;
using Windows.Storage;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace SoundboardVB;

public sealed partial class MainWindow : Window
{
    private sealed record EffectOption(VoiceEffectMode Mode, string DisplayName)
    {
        public override string ToString() => DisplayName;
    }

    private const double PadWidth = 104;
    private const double PadHeight = 48;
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
    private readonly IntPtr _hwnd;
    private readonly AppWindow _appWindow;

    private bool _initializing = true;
    private bool _updatingEffects;
    private bool _syncingMicVol;
    private bool _syncingSoundVol;
    private bool _syncingIntensity;
    private bool _disposed;

    public MainWindow()
    {
        InitializeComponent();

        _hwnd = WindowNative.GetWindowHandle(this);
        var windowId = Win32Interop.GetWindowIdFromWindow(_hwnd);
        _appWindow = AppWindow.GetFromWindowId(windowId);

        _config = ConfigStore.Load();
        _lang.SetLanguage(_config.Language);

        int w = (int)Math.Clamp(_config.WindowWidth, 560, 4096);
        int h = (int)Math.Clamp(_config.WindowHeight, 360, 4096);
        _appWindow.Resize(new SizeInt32(w, h));
        _appWindow.Closing += OnAppWindowClosing;

        _hotkeys.Triggered += OnHotKeyTriggered;
        _hotkeys.Attach(_hwnd);
        int failedHotKeys = RegisterAllHotKeys();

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

        LanguageCombo.ItemsSource = _lang.AvailableLanguages;
        LanguageCombo.SelectedItem = _lang.AvailableLanguages.FirstOrDefault(l =>
            string.Equals(l.Code, _lang.CurrentCode, StringComparison.OrdinalIgnoreCase))
            ?? _lang.AvailableLanguages.FirstOrDefault();

        _audio.VoiceEffect = VoiceEffectCatalog.FromId(_config.VoiceEffect);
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

        if (failedHotKeys > 0)
        {
            StatusText.Text = _lang.Format("HotKeyStartupFail", failedHotKeys);
        }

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

        RootGrid.Loaded += (_, _) =>
        {
            UpdateResponsiveGrid();
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, AudioEngine.TrimWorkingSet);
        };
    }

    private void ApplyLanguage()
    {
        ApplyBranding();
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
        ToolTipService.SetToolTip(MonitorBtn, _lang["MonitorTip"]);
        MicMonitorBtn.Content = _lang["MicMonitor"];
        ToolTipService.SetToolTip(MicMonitorBtn, _lang["MicMonitorTip"]);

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

    private void RootGrid_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (_initializing) return;
        if (_appWindow.Presenter is OverlappedPresenter p && p.State == OverlappedPresenterState.Restored)
        {
            _config.WindowWidth = _appWindow.Size.Width;
            _config.WindowHeight = _appWindow.Size.Height;
        }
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
        var menu = new MenuFlyout();

        var stopItem = new MenuFlyoutItem { Text = _lang["MenuStop"] };
        stopItem.Click += (_, _) => StopSlotAndDelay(index);

        var assignItem = new MenuFlyoutItem { Text = _lang["MenuChange"] };
        assignItem.Click += async (_, _) => await PickAndAssignFileAsync(index);

        var renameItem = new MenuFlyoutItem { Text = _lang["MenuRename"] };
        renameItem.Click += async (_, _) => await PromptRenameAsync(index);

        var hotkeyItem = new MenuFlyoutItem { Text = _lang["MenuHotKey"] };
        hotkeyItem.Click += async (_, _) => await PromptHotKeyAsync(index);

        var clearItem = new MenuFlyoutItem { Text = _lang["MenuClear"] };
        clearItem.Click += (_, _) => ClearSlot(index);

        menu.Items.Add(stopItem);
        menu.Items.Add(new MenuFlyoutSeparator());
        menu.Items.Add(assignItem);
        menu.Items.Add(renameItem);
        menu.Items.Add(hotkeyItem);
        AddStyleMenuItems(menu, index);
        menu.Items.Add(clearItem);
        btn.ContextFlyout = menu;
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
                Opacity = 0.5,
                TextAlignment = TextAlignment.Center
            };
            ToolTipService.SetToolTip(btn, _lang["EmptySlotTip"]);
        }
        else
        {
            string label = string.IsNullOrWhiteSpace(slot.Name) ? _lang["Unnamed"] : slot.Name;
            string prefix = isPlaying ? "▶ " : (isDelayed ? "⏳ " : "");
            btn.FontWeight = isPlaying ? FontWeights.Bold : FontWeights.Normal;
            if (isPlaying)
                btn.Foreground = new SolidColorBrush(Colors.ForestGreen);
            else
                btn.ClearValue(Control.ForegroundProperty);
            btn.Content = BuildPadContent(slot, prefix + label);
            ToolTipService.SetToolTip(btn, string.IsNullOrEmpty(slot.HotKey) ? slot.FilePath : slot.FilePath + "\n[" + slot.HotKey + "]");
        }
    }

    private async void PadButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.Tag is not int index) return;

        var slot = GetSlot(index);
        if (slot == null || string.IsNullOrEmpty(slot.FilePath))
        {
            await PickAndAssignFileAsync(index);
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
        e.AcceptedOperation = e.DataView.Contains(StandardDataFormats.StorageItems)
            ? DataPackageOperation.Copy
            : DataPackageOperation.None;
    }

    private async void PadButton_Drop(object sender, DragEventArgs e)
    {
        if (sender is not Button btn || btn.Tag is not int index) return;
        if (!e.DataView.Contains(StandardDataFormats.StorageItems)) return;

        var items = await e.DataView.GetStorageItemsAsync();
        var file = items.OfType<StorageFile>().FirstOrDefault();
        if (file != null)
        {
            AssignFile(index, file.Path);
        }
    }

    private async Task PickAndAssignFileAsync(int index)
    {
        var picker = new FileOpenPicker();
        InitializeWithWindow.Initialize(picker, _hwnd);
        foreach (var ext in new[] { ".wav", ".mp3", ".m4a", ".aac", ".flac", ".wma", ".aiff", ".aif" })
        {
            picker.FileTypeFilter.Add(ext);
        }

        var file = await picker.PickSingleFileAsync();
        if (file != null)
        {
            AssignFile(index, file.Path);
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

    private async Task PromptRenameAsync(int index)
    {
        var slot = GetSlot(index);
        if (slot == null || string.IsNullOrEmpty(slot.FilePath)) return;

        var box = new TextBox { Text = slot.Name };
        box.SelectAll();

        var dialog = new ContentDialog
        {
            Title = _lang["RenameTitle"],
            Content = box,
            PrimaryButtonText = _lang["Ok"],
            CloseButtonText = _lang["Cancel"],
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = RootGrid.XamlRoot
        };

        if (await dialog.ShowAsync() == ContentDialogResult.Primary && !string.IsNullOrWhiteSpace(box.Text))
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

    private void IntensitySlider_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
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

    private void MicVolumeSlider_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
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

    private void SoundVolumeSlider_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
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
        DispatcherQueue.TryEnqueue(() =>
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
        DispatcherQueue.TryEnqueue(() => StatusText.Text = msg);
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

    private void OnAppWindowClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (_disposed) return;
        _disposed = true;

        if (_appWindow.Presenter is OverlappedPresenter p && p.State == OverlappedPresenterState.Restored)
        {
            _config.WindowWidth = _appWindow.Size.Width;
            _config.WindowHeight = _appWindow.Size.Height;
        }
        CancelAllDelays();
        SaveConfig();
        _hotkeys.Dispose();
        _audio.Dispose();
    }
}
