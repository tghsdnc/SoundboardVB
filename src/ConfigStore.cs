using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace SoundboardVB;

public sealed class SoundSlotConfig
{
    public int Index { get; set; }
    public string Name { get; set; } = string.Empty;
    public string FilePath { get; set; } = string.Empty;

    /// <summary>Global hotkey text such as "Ctrl+Alt+F1"; null/empty means unbound.</summary>
    public string? HotKey { get; set; }

    /// <summary>Per-pad voice effect id; null follows the global effect.</summary>
    public string? Effect { get; set; }

    /// <summary>Label colors as #RRGGBB; null keeps the default look.</summary>
    public string? TextColor { get; set; }
    public string? OutlineColor { get; set; }
    public double OutlineThickness { get; set; } = 1.5;
}

public sealed class AppConfig
{
    public int SlotCount { get; set; } = 16;
    public string? OutputDeviceId { get; set; }
    public string? InputDeviceId { get; set; }
    public float SoundVolume { get; set; } = 1.0f;
    public float MicVolume { get; set; } = 1.0f;
    public bool MicPassthroughEnabled { get; set; } = false;
    public bool MonitorEnabled { get; set; } = false;
    public bool MicMonitorEnabled { get; set; } = false;
    public string VoiceEffect { get; set; } = "None";
    public float EffectIntensity { get; set; } = 1.0f;
    public string Language { get; set; } = "zh-CN";
    public double PlayDelaySeconds { get; set; } = 0;
    public bool UseRelativePaths { get; set; }
    public string? CustomTitle { get; set; }
    public string? CustomIconPath { get; set; }
    public string? ShortcutName { get; set; }
    public double WindowWidth { get; set; } = 520;
    public double WindowHeight { get; set; } = 360;
    public List<SoundSlotConfig> Slots { get; set; } = new();
}

[JsonSourceGenerationOptions(WriteIndented = true, ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true)]
[JsonSerializable(typeof(AppConfig))]
[JsonSerializable(typeof(SoundSlotConfig))]
[JsonSerializable(typeof(List<SoundSlotConfig>))]
[JsonSerializable(typeof(Dictionary<string, string>))]
internal sealed partial class AppJsonContext : JsonSerializerContext
{
}

public static class ConfigStore
{
    private static readonly string ConfigPath = Path.Combine(AppContext.BaseDirectory, "config.json");

    public static AppConfig Load()
    {
        try
        {
            if (File.Exists(ConfigPath))
            {
                string json = File.ReadAllText(ConfigPath);
                var cfg = JsonSerializer.Deserialize(json, AppJsonContext.Default.AppConfig);
                if (cfg != null)
                {
                    if (cfg.SlotCount < 1) cfg.SlotCount = 16;
                    if (cfg.WindowWidth < 260) cfg.WindowWidth = 520;
                    if (cfg.WindowHeight < 180) cfg.WindowHeight = 360;
                    if (cfg.PlayDelaySeconds < 0) cfg.PlayDelaySeconds = 0;
                    cfg.Slots ??= new List<SoundSlotConfig>();
                    cfg.VoiceEffect ??= "None";
                    cfg.Language ??= "zh-CN";
                    return cfg;
                }
            }
        }
        catch
        {
            // Ignore malformed config and fall back to defaults.
        }
        return new AppConfig();
    }

    public static void Save(AppConfig config)
    {
        try
        {
            string json = JsonSerializer.Serialize(config, AppJsonContext.Default.AppConfig);
            string tmp = ConfigPath + ".tmp";
            File.WriteAllText(tmp, json);
            File.Move(tmp, ConfigPath, overwrite: true);
        }
        catch
        {
            // Avoid crashing if directory is read-only.
        }
    }
}
