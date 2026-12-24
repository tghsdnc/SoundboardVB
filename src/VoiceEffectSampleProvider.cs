using NAudio.Wave;

namespace SoundboardVB;

public enum VoiceEffectMode
{
    None,       // 原声
    EarRape,    // 炸麦
    Helium,     // 氦气
    Sf6,        // SF6 (六氟化硫)
    Robot,      // 机器人
    Radio,      // 对讲机
    Vibrato     // 颤音
}

public static class VoiceEffectCatalog
{
    public static readonly VoiceEffectMode[] AllModes =
    {
        VoiceEffectMode.None,
        VoiceEffectMode.EarRape,
        VoiceEffectMode.Helium,
        VoiceEffectMode.Sf6,
        VoiceEffectMode.Robot,
        VoiceEffectMode.Radio,
        VoiceEffectMode.Vibrato,
    };

    public static VoiceEffectMode FromId(string? id)
    {
        if (Enum.TryParse<VoiceEffectMode>(id, ignoreCase: true, out var mode))
            return mode;

        return id switch
        {
            "炸麦" => VoiceEffectMode.EarRape,
            "氦气" => VoiceEffectMode.Helium,
            "SF6" or "FS6" => VoiceEffectMode.Sf6,
            "机器人" => VoiceEffectMode.Robot,
            "对讲机" => VoiceEffectMode.Radio,
            "颤音" => VoiceEffectMode.Vibrato,
            _ => VoiceEffectMode.None
        };
    }
}

/// <summary>
/// Ultra-lightweight, zero-allocation real-time DSP voice effect processor with adjustable intensity (0..1).
/// </summary>
public sealed class VoiceEffectSampleProvider : ISampleProvider
{
    private readonly ISampleProvider _source;
    private readonly int _channels;
    private readonly int _sampleRate;
    private readonly float[] _ringBuffer;
    private readonly int _ringMask;
    private readonly int _windowSamples;
    private int _writePos;
    private double _readPhase;
    private double _lfoPhase;

    private readonly float[] _lpState;
    private readonly float[] _hpState;
    private readonly float[] _hpPrevIn;

    private volatile int _modeInt;
    private float _intensity = 1.0f;

    public VoiceEffectMode Mode
    {
        get => (VoiceEffectMode)_modeInt;
        set => _modeInt = (int)value;
    }

    public float Intensity
    {
        get => Volatile.Read(ref _intensity);
        set => Volatile.Write(ref _intensity, Math.Clamp(value, 0f, 1f));
    }

    public WaveFormat WaveFormat => _source.WaveFormat;

    public VoiceEffectSampleProvider(ISampleProvider source, VoiceEffectMode initialMode, float initialIntensity)
    {
        _source = source;
        _channels = source.WaveFormat.Channels;
        _sampleRate = source.WaveFormat.SampleRate;
        _modeInt = (int)initialMode;
        _intensity = Math.Clamp(initialIntensity, 0f, 1f);

        const int frames = 4096;
        _ringMask = frames - 1;
        _ringBuffer = new float[frames * _channels];
        _windowSamples = Math.Clamp((int)(_sampleRate * 0.036), 256, frames / 2);

        _lpState = new float[_channels];
        _hpState = new float[_channels];
        _hpPrevIn = new float[_channels];
    }

    public int Read(float[] buffer, int offset, int count)
    {
        int read = _source.Read(buffer, offset, count);
        var mode = (VoiceEffectMode)_modeInt;
        float amt = Volatile.Read(ref _intensity);
        if (read <= 0 || mode == VoiceEffectMode.None || amt <= 0.001f)
            return read;

        int frames = read / _channels;
        float radioLpAlpha = Math.Clamp(2f * MathF.PI * 3200f / _sampleRate, 0.05f, 0.95f);
        float radioHpAlpha = Math.Clamp(1f / (1f + 2f * MathF.PI * 320f / _sampleRate), 0.70f, 0.995f);
        float sf6LpAlpha = Math.Clamp(2f * MathF.PI * (3600f - 1800f * amt) / _sampleRate, 0.05f, 0.95f);

        double heliumRatio = Math.Pow(2.0, (10.0 * amt) / 12.0); // 0 .. +10 semitones
        double sf6Ratio = Math.Pow(2.0, (-10.0 * amt) / 12.0);    // 0 .. -10 semitones
        float earGain = 1.0f + 24.0f * amt;
        float quantSteps = Math.Max(4f, 48f - 36f * amt);

        for (int f = 0; f < frames; f++)
        {
            int frameOffset = offset + f * _channels;

            int ringBase = _writePos * _channels;
            for (int c = 0; c < _channels; c++)
            {
                _ringBuffer[ringBase + c] = buffer[frameOffset + c];
            }

            switch (mode)
            {
                case VoiceEffectMode.EarRape:
                {
                    for (int c = 0; c < _channels; c++)
                    {
                        float s = buffer[frameOffset + c] * earGain;
                        if (s > 0.98f) s = 0.98f;
                        else if (s < -0.98f) s = -0.98f;
                        s = MathF.Round(s * quantSteps) / quantSteps;
                        buffer[frameOffset + c] = s;
                    }
                    break;
                }

                case VoiceEffectMode.Helium:
                {
                    ApplyPitchShift(buffer, frameOffset, pitchRatio: heliumRatio);
                    break;
                }

                case VoiceEffectMode.Sf6:
                {
                    ApplyPitchShift(buffer, frameOffset, pitchRatio: sf6Ratio);
                    for (int c = 0; c < _channels; c++)
                    {
                        float x = buffer[frameOffset + c];
                        _lpState[c] += sf6LpAlpha * (x - _lpState[c]);
                        float shaped = MathF.Tanh(_lpState[c] * (1.0f + 0.45f * amt)) * 0.98f;
                        buffer[frameOffset + c] = x * (1f - amt) + shaped * amt;
                    }
                    break;
                }

                case VoiceEffectMode.Robot:
                {
                    double mod = Math.Sin(_lfoPhase);
                    _lfoPhase += 2.0 * Math.PI * 65.0 / _sampleRate;
                    if (_lfoPhase >= 2.0 * Math.PI) _lfoPhase -= 2.0 * Math.PI;
                    float g = (float)(1.0 - amt * (0.75 - 0.75 * mod));
                    for (int c = 0; c < _channels; c++)
                    {
                        buffer[frameOffset + c] *= g;
                    }
                    break;
                }

                case VoiceEffectMode.Radio:
                {
                    for (int c = 0; c < _channels; c++)
                    {
                        float x = buffer[frameOffset + c];
                        float hp = radioHpAlpha * (_hpState[c] + x - _hpPrevIn[c]);
                        _hpPrevIn[c] = x;
                        _hpState[c] = hp;
                        _lpState[c] += radioLpAlpha * (hp - _lpState[c]);
                        float wet = MathF.Tanh(_lpState[c] * (1.5f + 2.0f * amt)) * 0.95f;
                        buffer[frameOffset + c] = x * (1f - amt) + wet * amt;
                    }
                    break;
                }
                case VoiceEffectMode.Vibrato:
                {
                    // Pitch wobble: read through a short delay whose length swings at ~6 Hz.
                    double delay = _sampleRate * (0.004 + 0.003 * amt * Math.Sin(_lfoPhase));
                    _lfoPhase += 2.0 * Math.PI * 6.0 / _sampleRate;
                    if (_lfoPhase >= 2.0 * Math.PI) _lfoPhase -= 2.0 * Math.PI;
                    for (int c = 0; c < _channels; c++)
                    {
                        buffer[frameOffset + c] = ReadInterpolated(delay, c);
                    }
                    break;
                }
            }

            _writePos = (_writePos + 1) & _ringMask;
        }

        return read;
    }

    private void ApplyPitchShift(float[] buffer, int frameOffset, double pitchRatio)
    {
        double rateDiff = (1.0 - pitchRatio) / _windowSamples;
        _readPhase += rateDiff;
        if (_readPhase < 0) _readPhase += 1.0;
        else if (_readPhase >= 1.0) _readPhase -= 1.0;

        double p1 = _readPhase;
        double p2 = p1 + 0.5;
        if (p2 >= 1.0) p2 -= 1.0;

        double delay1 = p1 * _windowSamples;
        double delay2 = p2 * _windowSamples;

        float w1 = (float)(0.5 - 0.5 * Math.Cos(2.0 * Math.PI * p1));
        float w2 = (float)(0.5 - 0.5 * Math.Cos(2.0 * Math.PI * p2));

        for (int c = 0; c < _channels; c++)
        {
            float s1 = ReadInterpolated(delay1, c);
            float s2 = ReadInterpolated(delay2, c);
            buffer[frameOffset + c] = s1 * w1 + s2 * w2;
        }
    }

    private float ReadInterpolated(double delaySamples, int channel)
    {
        double readPos = _writePos - delaySamples;
        int i0 = ((int)Math.Floor(readPos)) & _ringMask;
        int i1 = (i0 + 1) & _ringMask;
        float frac = (float)(readPos - Math.Floor(readPos));

        float v0 = _ringBuffer[i0 * _channels + channel];
        float v1 = _ringBuffer[i1 * _channels + channel];
        return v0 + (v1 - v0) * frac;
    }
}
