using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace SoundboardVB;

public sealed record AudioDeviceInfo(string Id, string Name, bool IsVbAudio)
{
    public override string ToString() => Name;
}

public sealed class AudioEngine : IDisposable
{
    private readonly object _lock = new();
    private WasapiOut? _output;
    private MixingSampleProvider? _mixer;
    private VoiceEffectSampleProvider? _effectProvider;
    // Final mix: the global-effect chain plus pads that carry their own effect.
    private MixingSampleProvider? _outMixer;
    private WaveFormat _mixerFormat = WaveFormat.CreateIeeeFloatWaveFormat(48000, 2);
    private string? _outputDeviceId;

    private WasapiCapture? _micCapture;
    private BufferedWaveProvider? _micBuffer;
    private ISampleProvider? _micPipeline;
    private VolumeSampleProvider? _micVolumeProvider;
    private string? _inputDeviceId;
    private bool _micEnabled;

    private float _soundVolume = 1.0f;
    private float _micVolume = 1.0f;
    private VoiceEffectMode _voiceEffect = VoiceEffectMode.None;
    private float _effectIntensity = 1.0f;

    private readonly List<ClipHandle> _activeClips = new();
    private bool _disposed;

    // Local monitor: a second output (headphones/speakers) that only carries the pad sounds.
    private WasapiOut? _monOutput;
    private MixingSampleProvider? _monMixer;
    private WaveFormat _monFormat = WaveFormat.CreateIeeeFloatWaveFormat(48000, 2);
    private bool _monitorEnabled;

    // Mic self-monitoring: its own buffer and voice effect feeding the monitor mixer.
    private bool _micMonitorEnabled;
    private BufferedWaveProvider? _monMicBuffer;
    private VolumeSampleProvider? _monMicVolume;
    private VoiceEffectSampleProvider? _monMicEffect;

    public event Action<int, bool>? SlotPlayingChanged;
    public event Action<string>? StatusMessage;

    public bool IsMicPassthroughActive => _micEnabled && _micCapture != null;

    public bool MonitorEnabled => _monitorEnabled;
    public string? MonitorDeviceName { get; private set; }

    /// <summary>
    /// Turns the local monitor on/off. Returns false on failure; <paramref name="error"/> is null when no
    /// suitable monitor device exists, otherwise it holds the exception message.
    /// </summary>
    public bool TrySetMonitor(bool enabled, out string? error)
    {
        error = null;
        lock (_lock)
        {
            _monitorEnabled = enabled;
            if (!enabled)
            {
                foreach (var clip in _activeClips) clip.Monitor?.Cancel();
                DisposeMonitorIfUnusedInternal();
                return true;
            }

            try
            {
                if (ResolveMonitorDevice() == null)
                {
                    _monitorEnabled = false;
                    return false;
                }

                EnsureMonitorInitializedInternal();
                return true;
            }
            catch (Exception ex)
            {
                _monitorEnabled = false;
                DisposeMonitorIfUnusedInternal();
                error = ex.Message;
                return false;
            }
        }
    }

    public VoiceEffectMode VoiceEffect
    {
        get => _voiceEffect;
        set
        {
            _voiceEffect = value;
            lock (_lock)
            {
                if (_effectProvider != null)
                {
                    _effectProvider.Mode = value;
                }
                foreach (var c in _activeClips)
                {
                    if (c.Monitor is { FollowsGlobal: true } m) m.Effect.Mode = value;
                }
                if (_monMicEffect != null)
                {
                    _monMicEffect.Mode = value;
                }
            }
        }
    }

    public float EffectIntensity
    {
        get => _effectIntensity;
        set
        {
            _effectIntensity = Math.Clamp(value, 0f, 1f);
            lock (_lock)
            {
                if (_effectProvider != null)
                {
                    _effectProvider.Intensity = _effectIntensity;
                }
                foreach (var c in _activeClips)
                {
                    if (c.Effect != null) c.Effect.Intensity = _effectIntensity;
                    if (c.Monitor != null) c.Monitor.Effect.Intensity = _effectIntensity;
                }
                if (_monMicEffect != null)
                {
                    _monMicEffect.Intensity = _effectIntensity;
                }
            }
        }
    }

    public float SoundVolume
    {
        get => _soundVolume;
        set
        {
            _soundVolume = Math.Clamp(value, 0f, 2f);
            lock (_lock)
            {
                foreach (var clip in _activeClips)
                {
                    clip.VolumeProvider.Volume = _soundVolume;
                    clip.Monitor?.SetVolume(_soundVolume);
                }
            }
        }
    }

    public float MicVolume
    {
        get => _micVolume;
        set
        {
            _micVolume = Math.Clamp(value, 0f, 2f);
            lock (_lock)
            {
                if (_micVolumeProvider != null)
                {
                    _micVolumeProvider.Volume = _micVolume;
                }
                if (_monMicVolume != null)
                {
                    _monMicVolume.Volume = _micVolume;
                }
            }
        }
    }

    public static List<AudioDeviceInfo> GetOutputDevices()
    {
        var result = new List<AudioDeviceInfo>();
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            foreach (var dev in enumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
            {
                using (dev)
                {
                    string name = dev.FriendlyName;
                    bool isVb = name.Contains("CABLE Input", StringComparison.OrdinalIgnoreCase)
                             || name.Contains("VB-Audio", StringComparison.OrdinalIgnoreCase);
                    result.Add(new AudioDeviceInfo(dev.ID, name, isVb));
                }
            }
        }
        catch
        {
            // Return empty list if audio subsystem is unavailable.
        }
        return result;
    }

    public static List<AudioDeviceInfo> GetInputDevices()
    {
        var result = new List<AudioDeviceInfo>();
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            foreach (var dev in enumerator.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active))
            {
                using (dev)
                {
                    string name = dev.FriendlyName;
                    bool isVb = name.Contains("CABLE Output", StringComparison.OrdinalIgnoreCase)
                             || name.Contains("VB-Audio", StringComparison.OrdinalIgnoreCase);
                    result.Add(new AudioDeviceInfo(dev.ID, name, isVb));
                }
            }
        }
        catch
        {
            // Return empty list if audio subsystem is unavailable.
        }
        return result;
    }

    public void SetOutputDevice(string? deviceId)
    {
        if (string.Equals(_outputDeviceId, deviceId, StringComparison.OrdinalIgnoreCase))
            return;

        bool restoreMic;
        string? inputId;
        lock (_lock)
        {
            restoreMic = _micEnabled;
            inputId = _inputDeviceId;
            StopAllClipsInternal();
            StopMicInternal();
            DisposeMonitorInternal();
            DisposeOutputInternal();
            _outputDeviceId = deviceId;
        }

        if (restoreMic && !string.IsNullOrEmpty(inputId))
        {
            SetMicPassthrough(true, inputId);
        }
        else if (_micMonitorEnabled)
        {
            lock (_lock)
            {
                try { RestartMicInternal(); }
                catch { _micMonitorEnabled = false; RecoverMicInternal(); }
            }
        }
    }

    public void SetMicPassthrough(bool enabled, string? inputDeviceId)
    {
        lock (_lock)
        {
            _micEnabled = enabled;
            if (!string.IsNullOrEmpty(inputDeviceId)) _inputDeviceId = inputDeviceId;

            if (enabled && string.IsNullOrEmpty(_inputDeviceId))
            {
                _micEnabled = false;
                StatusMessage?.Invoke("请先选择一个输入设备");
                return;
            }

            if (enabled && string.IsNullOrEmpty(_outputDeviceId))
            {
                _micEnabled = false;
                StatusMessage?.Invoke("请先选择 VB-Audio 输出设备");
                return;
            }

            try
            {
                RestartMicInternal();
                StatusMessage?.Invoke(enabled ? "输入直通 VB 通道已开启" : "输入直通已关闭");
            }
            catch (Exception ex)
            {
                _micEnabled = false;
                RecoverMicInternal();
                StatusMessage?.Invoke($"无法开启输入直通: {ex.Message}");
            }
        }
    }

    public bool MicMonitorEnabled => _micMonitorEnabled;

    /// <summary>
    /// Hear your own mic (with the voice effect) on the local monitor device. Independent of passthrough.
    /// Returns false on failure; <paramref name="error"/> is null when there is no input or monitor device.
    /// </summary>
    public bool TrySetMicMonitor(bool enabled, string? inputDeviceId, out string? error)
    {
        error = null;
        lock (_lock)
        {
            if (!string.IsNullOrEmpty(inputDeviceId)) _inputDeviceId = inputDeviceId;
            _micMonitorEnabled = enabled;

            if (enabled && (string.IsNullOrEmpty(_inputDeviceId) || ResolveMonitorDevice() == null))
            {
                _micMonitorEnabled = false;
                return false;
            }

            try
            {
                RestartMicInternal();
                DisposeMonitorIfUnusedInternal();
                return true;
            }
            catch (Exception ex)
            {
                _micMonitorEnabled = false;
                RecoverMicInternal();
                error = ex.Message;
                return false;
            }
        }
    }

    /// <summary>Rebuilds the capture and both mic branches according to the current flags.</summary>
    private void RestartMicInternal()
    {
        StopMicInternal();
        StartMicInternal();
        StopOutputIfIdleInternal();
    }

    /// <summary>After a failed start: bring back whatever is still enabled, or switch the mic off completely.</summary>
    private void RecoverMicInternal()
    {
        try
        {
            RestartMicInternal();
        }
        catch
        {
            _micEnabled = false;
            _micMonitorEnabled = false;
            StopMicInternal();
            StopOutputIfIdleInternal();
        }
        DisposeMonitorIfUnusedInternal();
    }

    private void StartMicInternal()
    {
        if ((!_micEnabled && !_micMonitorEnabled) || string.IsNullOrEmpty(_inputDeviceId)) return;

        using var enumerator = new MMDeviceEnumerator();
        var captureDevice = enumerator.GetDevice(_inputDeviceId);

        var capture = new WasapiCapture(captureDevice)
        {
            ShareMode = AudioClientShareMode.Shared
        };
        capture.DataAvailable += OnMicDataAvailable;
        capture.RecordingStopped += OnMicRecordingStopped;
        _micCapture = capture;

        if (_micEnabled)
        {
            EnsureOutputInitializedInternal();
            if (_mixer == null) throw new InvalidOperationException("输出设备不可用");

            var buffer = CreateMicBuffer(capture.WaveFormat);
            var volumeProvider = new VolumeSampleProvider(AdaptFormat(buffer.ToSampleProvider(), _mixerFormat))
            {
                Volume = _micVolume
            };

            _micBuffer = buffer;
            _micPipeline = volumeProvider;
            _micVolumeProvider = volumeProvider;
            _mixer.AddMixerInput(_micPipeline);
        }

        if (_micMonitorEnabled)
        {
            EnsureMonitorInitializedInternal();
            AttachMicMonitorInternal();
        }

        capture.StartRecording();
        if (_micEnabled) EnsureOutputPlayingInternal();
        if (_micMonitorEnabled) EnsureMonitorPlayingInternal();
    }

    private static BufferedWaveProvider CreateMicBuffer(WaveFormat format) => new(format)
    {
        BufferDuration = TimeSpan.FromMilliseconds(250),
        DiscardOnBufferOverflow = true,
        ReadFully = true
    };

    /// <summary>mic -> volume -> voice effect -> monitor mixer. Safe to call repeatedly.</summary>
    private void AttachMicMonitorInternal()
    {
        if (!_micMonitorEnabled || _micCapture == null || _monMixer == null || _monMicBuffer != null) return;

        var buffer = CreateMicBuffer(_micCapture.WaveFormat);
        var volume = new VolumeSampleProvider(AdaptFormat(buffer.ToSampleProvider(), _monFormat))
        {
            Volume = _micVolume
        };
        var effect = new VoiceEffectSampleProvider(volume, _voiceEffect, _effectIntensity);

        _monMixer.AddMixerInput(effect);
        _monMicVolume = volume;
        _monMicEffect = effect;
        _monMicBuffer = buffer;
    }

    private void DisposeMonitorIfUnusedInternal()
    {
        if (_micMonitorEnabled) return;
        if (_monitorEnabled && _activeClips.Count > 0) return;
        DisposeMonitorInternal();
    }

    private void OnMicDataAvailable(object? sender, WaveInEventArgs e)
    {
        if (e.BytesRecorded <= 0) return;

        _micBuffer?.AddSamples(e.Buffer, 0, e.BytesRecorded);
        _monMicBuffer?.AddSamples(e.Buffer, 0, e.BytesRecorded);
    }

    private void OnMicRecordingStopped(object? sender, StoppedEventArgs e)
    {
        if (e.Exception != null)
        {
            StatusMessage?.Invoke($"输入设备断开: {e.Exception.Message}");
        }
    }

    public bool PlayFile(int slotIndex, string filePath, VoiceEffectMode? effectOverride = null)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !System.IO.File.Exists(filePath))
        {
            StatusMessage?.Invoke("找不到音频文件");
            return false;
        }

        if (string.IsNullOrEmpty(_outputDeviceId))
        {
            StatusMessage?.Invoke("请先选择 VB-Audio 输出设备");
            return false;
        }

        AudioFileReader? reader = null;
        try
        {
            lock (_lock)
            {
                EnsureOutputInitializedInternal();
                if (_mixer == null) return false;

                reader = new AudioFileReader(filePath);
                ISampleProvider provider = AdaptFormat(reader, _mixerFormat);
                var volumeProvider = new VolumeSampleProvider(provider)
                {
                    Volume = _soundVolume
                };

                var handle = new ClipHandle(slotIndex, reader, volumeProvider);
                ISampleProvider clipOutput = volumeProvider;
                if (effectOverride is VoiceEffectMode own)
                {
                    handle.Effect = new VoiceEffectSampleProvider(volumeProvider, own, _effectIntensity);
                    clipOutput = handle.Effect;
                }
                var managed = new ManagedClipSampleProvider(clipOutput, handle, OnClipFinished);
                handle.MixerInput = managed;

                // A monitor failure must never block the main (VB) playback.
                handle.Monitor = TryCreateMonitorClipInternal(filePath, effectOverride);

                _activeClips.Add(handle);
                (effectOverride == null ? _mixer : _outMixer!).AddMixerInput(managed);
                EnsureOutputPlayingInternal();
                EnsureMonitorPlayingInternal();

                reader = null; // Ownership transferred to ClipHandle.
            }

            SlotPlayingChanged?.Invoke(slotIndex, true);
            return true;
        }
        catch (Exception ex)
        {
            reader?.Dispose();
            StatusMessage?.Invoke($"播放失败: {ex.Message}");
            return false;
        }
    }

    public void StopSlot(int slotIndex)
    {
        bool stoppedAny = false;
        lock (_lock)
        {
            for (int i = _activeClips.Count - 1; i >= 0; i--)
            {
                var clip = _activeClips[i];
                if (clip.SlotIndex == slotIndex)
                {
                    clip.Cancel();
                    if (clip.MixerInput != null)
                    {
                        _mixer?.RemoveMixerInput(clip.MixerInput); _outMixer?.RemoveMixerInput(clip.MixerInput);
                    }
                    clip.DisposeReader();
                    _activeClips.RemoveAt(i);
                    stoppedAny = true;
                }
            }
            if (stoppedAny)
            {
                ScheduleIdleStopCheck();
            }
        }

        if (stoppedAny)
        {
            SlotPlayingChanged?.Invoke(slotIndex, false);
        }
    }

    public void StopAll()
    {
        List<int> affectedSlots;
        lock (_lock)
        {
            affectedSlots = StopAllClipsInternal();
            ScheduleIdleStopCheck();
        }

        foreach (int slot in affectedSlots)
        {
            SlotPlayingChanged?.Invoke(slot, false);
        }
    }

    public int GetActiveClipCount()
    {
        lock (_lock)
        {
            return _activeClips.Count;
        }
    }

    private void OnClipFinished(ClipHandle handle)
    {
        bool stillPlayingSlot;
        lock (_lock)
        {
            _activeClips.Remove(handle);
            handle.DisposeReader();
            stillPlayingSlot = _activeClips.Exists(c => c.SlotIndex == handle.SlotIndex);
            ScheduleIdleStopCheck();
        }

        SlotPlayingChanged?.Invoke(handle.SlotIndex, stillPlayingSlot);
    }

    private void ScheduleIdleStopCheck()
    {
        if (_activeClips.Count > 0) return;

        // Stop WasapiOut on the thread pool so we never block the audio callback thread.
        Task.Run(() =>
        {
            lock (_lock)
            {
                // The monitor stream only matters while pads are playing; release it even if the mic keeps the main output alive.
                DisposeMonitorIfUnusedInternal();
                StopOutputIfIdleInternal();
            }
        });
    }

    private void EnsureOutputInitializedInternal()
    {
        if (_output != null && _mixer != null) return;
        if (string.IsNullOrEmpty(_outputDeviceId)) return;

        using var enumerator = new MMDeviceEnumerator();
        var device = enumerator.GetDevice(_outputDeviceId);

        int sampleRate = device.AudioClient.MixFormat.SampleRate;
        int channels = device.AudioClient.MixFormat.Channels;
        if (channels < 1) channels = 2;
        if (channels > 2) channels = 2;

        _mixerFormat = WaveFormat.CreateIeeeFloatWaveFormat(sampleRate, channels);
        _mixer = new MixingSampleProvider(_mixerFormat)
        {
            ReadFully = true
        };
        _effectProvider = new VoiceEffectSampleProvider(_mixer, _voiceEffect, _effectIntensity);
        _outMixer = new MixingSampleProvider(_mixerFormat) { ReadFully = true };
        _outMixer.AddMixerInput((ISampleProvider)_effectProvider);

        WasapiOut output;
        try
        {
            output = new WasapiOut(device, AudioClientShareMode.Shared, useEventSync: true, latency: 60);
            output.Init(_outMixer);
        }
        catch
        {
            output = new WasapiOut(device, AudioClientShareMode.Shared, useEventSync: false, latency: 80);
            output.Init(_outMixer);
        }

        _output = output;
    }

    private void EnsureOutputPlayingInternal()
    {
        if (_output != null && _output.PlaybackState != PlaybackState.Playing)
        {
            _output.Play();
        }
    }

    private void StopOutputIfIdleInternal()
    {
        if (_activeClips.Count == 0 && !_micEnabled && _output != null)
        {
            DisposeOutputInternal();
            TrimWorkingSet();
        }
    }

    private List<int> StopAllClipsInternal()
    {
        var slots = new HashSet<int>();
        for (int i = _activeClips.Count - 1; i >= 0; i--)
        {
            var clip = _activeClips[i];
            clip.Cancel();
            if (clip.MixerInput != null)
            {
                _mixer?.RemoveMixerInput(clip.MixerInput); _outMixer?.RemoveMixerInput(clip.MixerInput);
            }
            clip.DisposeReader();
            slots.Add(clip.SlotIndex);
        }
        _activeClips.Clear();
        return slots.ToList();
    }

    private void StopMicInternal()
    {
        var capture = _micCapture;
        _micCapture = null;

        if (_micPipeline != null && _mixer != null)
        {
            _mixer.RemoveMixerInput(_micPipeline);
        }
        _micPipeline = null;
        _micVolumeProvider = null;
        _micBuffer = null;

        if (_monMicEffect != null && _monMixer != null)
        {
            _monMixer.RemoveMixerInput(_monMicEffect);
        }
        _monMicEffect = null;
        _monMicVolume = null;
        _monMicBuffer = null;

        if (capture != null)
        {
            capture.DataAvailable -= OnMicDataAvailable;
            capture.RecordingStopped -= OnMicRecordingStopped;
            try { capture.StopRecording(); } catch { }
            capture.Dispose();
        }
    }

    private void DisposeOutputInternal()
    {
        var output = _output;
        _output = null;
        _mixer = null;
        _effectProvider = null;
        _outMixer = null;

        if (output != null)
        {
            try { output.Stop(); } catch { }
            output.Dispose();
        }
    }

    // ---- Local monitor (pad sounds only, no mic) ----

    /// <summary>Default playback device if it is not the VB output; otherwise the first non-VB device that is not the output.</summary>
    private AudioDeviceInfo? ResolveMonitorDevice()
    {
        try
        {
            string? defaultId = null;
            using (var enumerator = new MMDeviceEnumerator())
            {
                try
                {
                    using var def = enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
                    defaultId = def.ID;
                }
                catch
                {
                    // No default render device.
                }
            }

            var devices = GetOutputDevices();
            bool Usable(AudioDeviceInfo d) =>
                !d.IsVbAudio && !string.Equals(d.Id, _outputDeviceId, StringComparison.OrdinalIgnoreCase);

            return devices.FirstOrDefault(d => Usable(d) && string.Equals(d.Id, defaultId, StringComparison.OrdinalIgnoreCase))
                   ?? devices.FirstOrDefault(Usable);
        }
        catch
        {
            return null;
        }
    }

    private void EnsureMonitorInitializedInternal()
    {
        if (_monOutput != null && _monMixer != null) return;

        var info = ResolveMonitorDevice() ?? throw new InvalidOperationException("No monitor device");

        using var enumerator = new MMDeviceEnumerator();
        var device = enumerator.GetDevice(info.Id);

        int sampleRate = device.AudioClient.MixFormat.SampleRate;
        int channels = Math.Clamp(device.AudioClient.MixFormat.Channels, 1, 2);

        var format = WaveFormat.CreateIeeeFloatWaveFormat(sampleRate, channels);
        var mixer = new MixingSampleProvider(format) { ReadFully = true };

        WasapiOut output;
        try
        {
            output = new WasapiOut(device, AudioClientShareMode.Shared, useEventSync: true, latency: 60);
            output.Init(mixer);
        }
        catch
        {
            output = new WasapiOut(device, AudioClientShareMode.Shared, useEventSync: false, latency: 80);
            output.Init(mixer);
        }

        _monFormat = format;
        _monMixer = mixer;
        _monOutput = output;
        MonitorDeviceName = info.Name;

        // A freshly created monitor mixer needs the mic branch again (no-op if mic monitoring is off).
        AttachMicMonitorInternal();
    }

    private void EnsureMonitorPlayingInternal()
    {
        if (_monOutput != null && _monOutput.PlaybackState != PlaybackState.Playing)
        {
            _monOutput.Play();
        }
    }

    private MonitorClip? TryCreateMonitorClipInternal(string filePath, VoiceEffectMode? effectOverride)
    {
        if (!_monitorEnabled) return null;

        AudioFileReader? monReader = null;
        try
        {
            EnsureMonitorInitializedInternal();
            if (_monMixer == null) return null;

            monReader = new AudioFileReader(filePath);
            var volume = new VolumeSampleProvider(AdaptFormat(monReader, _monFormat))
            {
                Volume = _soundVolume
            };

            var effect = new VoiceEffectSampleProvider(volume, effectOverride ?? _voiceEffect, _effectIntensity);
            var clip = new MonitorClip(monReader, volume, effect, effectOverride == null);
            _monMixer.AddMixerInput(clip);
            return clip;
        }
        catch
        {
            monReader?.Dispose();
            return null;
        }
    }

    private void DisposeMonitorInternal()
    {
        var output = _monOutput;
        _monOutput = null;
        _monMixer = null;
        _monMicEffect = null;
        _monMicVolume = null;
        _monMicBuffer = null;

        if (output != null)
        {
            try { output.Stop(); } catch { }
            output.Dispose();
        }
    }

    private static ISampleProvider AdaptFormat(ISampleProvider source, WaveFormat target)
    {
        ISampleProvider current = source;

        // Channel conversion
        if (current.WaveFormat.Channels != target.Channels)
        {
            if (current.WaveFormat.Channels == 1 && target.Channels == 2)
            {
                current = new MonoToStereoSampleProvider(current);
            }
            else if (current.WaveFormat.Channels == 2 && target.Channels == 1)
            {
                current = new StereoToMonoSampleProvider(current);
            }
            else if (current.WaveFormat.Channels > 2)
            {
                current = new DownmixToStereoSampleProvider(current);
                if (target.Channels == 1)
                {
                    current = new StereoToMonoSampleProvider(current);
                }
            }
        }

        // Sample rate conversion
        if (current.WaveFormat.SampleRate != target.SampleRate)
        {
            current = new WdlResamplingSampleProvider(current, target.SampleRate);
        }

        return current;
    }

    public static void TrimWorkingSet()
    {
        try
        {
            GC.Collect(2, GCCollectionMode.Optimized, false);
            GC.WaitForPendingFinalizers();
            SetProcessWorkingSetSize(System.Diagnostics.Process.GetCurrentProcess().Handle, (IntPtr)(-1), (IntPtr)(-1));
        }
        catch
        {
            // Best-effort memory trim.
        }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetProcessWorkingSetSize(IntPtr hProcess, IntPtr dwMinimumWorkingSetSize, IntPtr dwMaximumWorkingSetSize);

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        lock (_lock)
        {
            _micEnabled = false;
            _micMonitorEnabled = false;
            StopAllClipsInternal();
            StopMicInternal();
            DisposeMonitorInternal();
            DisposeOutputInternal();
        }
    }

    /// <summary>A second, independent decode of a clip that feeds the local monitor mixer.</summary>
    private sealed class MonitorClip : ISampleProvider
    {
        private readonly VolumeSampleProvider _volume;
        private AudioFileReader? _reader;
        private int _cancelled;

        public WaveFormat WaveFormat => _volume.WaveFormat;

        public VoiceEffectSampleProvider Effect { get; }
        public bool FollowsGlobal { get; }

        public MonitorClip(AudioFileReader reader, VolumeSampleProvider volume, VoiceEffectSampleProvider effect, bool followsGlobal)
        {
            _reader = reader;
            _volume = volume;
            Effect = effect;
            FollowsGlobal = followsGlobal;
        }

        public void SetVolume(float volume) => _volume.Volume = volume;

        public void Cancel() => Interlocked.Exchange(ref _cancelled, 1);

        public void Dispose()
        {
            Cancel();
            Interlocked.Exchange(ref _reader, null)?.Dispose();
        }

        public int Read(float[] buffer, int offset, int count)
        {
            if (Volatile.Read(ref _cancelled) != 0)
            {
                Dispose();
                return 0;
            }

            int read;
            try
            {
                read = Effect.Read(buffer, offset, count);
            }
            catch
            {
                read = 0;
            }

            // MixingSampleProvider drops an input as soon as it returns fewer samples than requested.
            if (read < count)
            {
                Dispose();
            }

            return read;
        }
    }

    private sealed class ClipHandle
    {
        public int SlotIndex { get; }
        public VolumeSampleProvider VolumeProvider { get; }
        public ISampleProvider? MixerInput { get; set; }
        public MonitorClip? Monitor { get; set; }
        public VoiceEffectSampleProvider? Effect { get; set; }

        private AudioFileReader? _reader;
        private int _cancelled;

        public bool IsCancelled => Interlocked.CompareExchange(ref _cancelled, 0, 0) != 0;

        public ClipHandle(int slotIndex, AudioFileReader reader, VolumeSampleProvider volumeProvider)
        {
            SlotIndex = slotIndex;
            _reader = reader;
            VolumeProvider = volumeProvider;
        }

        public void Cancel()
        {
            Interlocked.Exchange(ref _cancelled, 1);
            Monitor?.Cancel();
        }

        public void DisposeReader()
        {
            var r = Interlocked.Exchange(ref _reader, null);
            r?.Dispose();
            Monitor?.Dispose();
        }
    }

    private sealed class ManagedClipSampleProvider : ISampleProvider
    {
        private readonly ISampleProvider _source;
        private readonly ClipHandle _handle;
        private readonly Action<ClipHandle> _onFinished;
        private int _finished;

        public WaveFormat WaveFormat => _source.WaveFormat;

        public ManagedClipSampleProvider(ISampleProvider source, ClipHandle handle, Action<ClipHandle> onFinished)
        {
            _source = source;
            _handle = handle;
            _onFinished = onFinished;
        }

        public int Read(float[] buffer, int offset, int count)
        {
            if (_handle.IsCancelled || Interlocked.CompareExchange(ref _finished, 0, 0) != 0)
            {
                return 0;
            }

            int read;
            try
            {
                read = _source.Read(buffer, offset, count);
            }
            catch
            {
                read = 0;
            }

            // NAudio's MixingSampleProvider removes an input immediately when Read() returns
            // fewer samples than requested, without calling Read() again for EOF (0).
            if (read < count)
            {
                if (Interlocked.Exchange(ref _finished, 1) == 0)
                {
                    _onFinished(_handle);
                }
            }

            return read;
        }
    }

    private sealed class DownmixToStereoSampleProvider : ISampleProvider
    {
        private readonly ISampleProvider _source;
        private readonly int _srcChannels;
        private float[] _scratch = Array.Empty<float>();

        public WaveFormat WaveFormat { get; }

        public DownmixToStereoSampleProvider(ISampleProvider source)
        {
            _source = source;
            _srcChannels = source.WaveFormat.Channels;
            WaveFormat = WaveFormat.CreateIeeeFloatWaveFormat(source.WaveFormat.SampleRate, 2);
        }

        public int Read(float[] buffer, int offset, int count)
        {
            int frames = count / 2;
            int srcSamplesNeeded = frames * _srcChannels;
            if (_scratch.Length < srcSamplesNeeded)
            {
                _scratch = new float[srcSamplesNeeded];
            }

            int srcRead = _source.Read(_scratch, 0, srcSamplesNeeded);
            int framesRead = srcRead / _srcChannels;

            for (int i = 0; i < framesRead; i++)
            {
                int srcIdx = i * _srcChannels;
                buffer[offset + i * 2] = _scratch[srcIdx];
                buffer[offset + i * 2 + 1] = _scratch[srcIdx + 1];
            }

            return framesRead * 2;
        }
    }
}
