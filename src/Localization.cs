using System.IO;
using System.Text.Json;

namespace SoundboardVB;

public sealed record LanguageOption(string Code, string DisplayName)
{
    public override string ToString() => DisplayName;
}

/// <summary>
/// Lightweight built-in + external JSON multi-language manager (NativeAOT-safe via source generator).
/// Drop any &lt;code&gt;.json file into a "lang/" folder next to the exe to add a new language.
/// </summary>
public sealed class Localization
{
    private readonly Dictionary<string, Dictionary<string, string>> _packs = new(StringComparer.OrdinalIgnoreCase);
    private string _currentCode = "zh-CN";

    public string CurrentCode => _currentCode;
    public List<LanguageOption> AvailableLanguages { get; } = new();

    public Localization()
    {
        RegisterBuiltIn("zh-CN", "中文", ZhCn);
        RegisterBuiltIn("en-US", "English", EnUs);
        LoadExternalPacks();
    }

    private void RegisterBuiltIn(string code, string name, Dictionary<string, string> entries)
    {
        _packs[code] = entries;
        AvailableLanguages.Add(new LanguageOption(code, name));
    }

    private void LoadExternalPacks()
    {
        try
        {
            string langDir = Path.Combine(AppContext.BaseDirectory, "lang");
            if (!Directory.Exists(langDir)) return;

            foreach (string file in Directory.GetFiles(langDir, "*.json"))
            {
                try
                {
                    string json = File.ReadAllText(file);
                    var dict = JsonSerializer.Deserialize(json, AppJsonContext.Default.DictionaryStringString);
                    if (dict == null || dict.Count == 0) continue;

                    string code = Path.GetFileNameWithoutExtension(file);
                    string displayName = dict.TryGetValue("_name", out var n) && !string.IsNullOrWhiteSpace(n)
                        ? n
                        : code;

                    if (_packs.ContainsKey(code))
                    {
                        foreach (var kv in dict)
                        {
                            _packs[code][kv.Key] = kv.Value;
                        }
                    }
                    else
                    {
                        _packs[code] = dict;
                        AvailableLanguages.Add(new LanguageOption(code, displayName));
                    }
                }
                catch
                {
                    // Skip invalid language files.
                }
            }
        }
        catch
        {
            // Ignore IO errors when probing optional lang folder.
        }
    }

    public void SetLanguage(string? code)
    {
        if (!string.IsNullOrWhiteSpace(code) && _packs.ContainsKey(code))
        {
            _currentCode = code;
        }
        else
        {
            _currentCode = "zh-CN";
        }
    }

    public string this[string key]
    {
        get
        {
            if (_packs.TryGetValue(_currentCode, out var active) && active.TryGetValue(key, out var val))
                return val;
            if (_packs.TryGetValue("en-US", out var fallback) && fallback.TryGetValue(key, out val))
                return val;
            if (_packs.TryGetValue("zh-CN", out var zh) && zh.TryGetValue(key, out val))
                return val;
            return key;
        }
    }

    public string Format(string key, params object[] args)
    {
        try
        {
            return string.Format(this[key], args);
        }
        catch (FormatException)
        {
            string fallback = EnUs.TryGetValue(key, out var en) ? en : key;
            return string.Format(fallback, args);
        }
    }

    public string EffectName(VoiceEffectMode mode) => this[$"Effect_{mode}"];

    private static readonly Dictionary<string, string> ZhCn = new()
    {
        ["_name"] = "中文",
        ["WindowTitle"] = "音频控制板 VB",
        ["OutputLabel"] = "输出:",
        ["Refresh"] = "刷新",
        ["Passthrough"] = "直通",
        ["GainLabel"] = "增益",
        ["VolumeLabel"] = "音量",
        ["EffectLabel"] = "变音",
        ["IntensityLabel"] = "程度",
        ["DelayLabel"] = "延迟",
        ["SecondsUnit"] = "秒",
        ["Stop"] = "停止",
        ["MenuStop"] = "停止",
        ["MenuChange"] = "更换音频...",
        ["MenuRename"] = "重命名...",
        ["MenuClear"] = "清除",
        ["EmptySlotTip"] = "点击选择音频（支持拖入）",
        ["PickAudioTitle"] = "选择音频文件",
        ["AudioFilter"] = "音频文件|*.wav;*.mp3;*.m4a;*.aac;*.flac;*.wma;*.aiff;*.aif|所有文件|*.*",
        ["Unnamed"] = "未命名",
        ["RenameTitle"] = "重命名",
        ["Ok"] = "确定",
        ["Ready"] = "就绪",
        ["NoOutput"] = "未检测到输出设备",
        ["NonVbHint"] = "非 VB-Audio: {0}",
        ["Bound"] = "已绑定: {0}",
        ["Cleared"] = "已清除",
        ["Refreshed"] = "已刷新设备",
        ["Waiting"] = "等待 {0}s: {1}",
        ["PlayingStatus"] = "播放中({0}) | {1}{2}",
        ["IdleStatus"] = "{0}{1}",
        ["MicOn"] = "直通:开",
        ["MicOff"] = "直通:关",
        ["FxPart"] = " | 变音:{0}",
        ["Effect_None"] = "原声",
        ["Effect_EarRape"] = "炸麦",
        ["Effect_Helium"] = "氦气",
        ["Effect_Sf6"] = "SF6 (六氟化硫)",
        ["Effect_Robot"] = "机器人",
        ["Effect_Radio"] = "对讲机",
        ["MenuHotKey"] = "绑定快捷键...",
        ["HotKeyTitle"] = "绑定快捷键",
        ["HotKeyPrompt"] = "请按下要绑定的组合键（Esc 取消）。快捷键在后台也有效。",
        ["HotKeyNone"] = "未绑定",
        ["Clear"] = "清除",
        ["Cancel"] = "取消",
        ["HotKeyNeedAudio"] = "请先为该按钮选择音频",
        ["HotKeyBound"] = "已绑定快捷键 {0}: {1}",
        ["HotKeyCleared"] = "已清除快捷键",
        ["HotKeyInUse"] = "{0} 已被「{1}」使用",
        ["HotKeyRegisterFailed"] = "快捷键 {0} 注册失败（可能被其他程序占用）",
        ["HotKeyStartupFail"] = "{0} 个快捷键注册失败（可能被其他程序占用）",
        ["Monitor"] = "语音包监听",
        ["MenuEffect"] = "变声",
        ["EffectFollow"] = "跟随全局",
        ["MenuStyle"] = "文字样式...",
        ["TextColor"] = "文字颜色（可输入 #RRGGBB）",
        ["OutlineColor"] = "描边颜色",
        ["OutlineWidth"] = "描边粗细",
        ["ApplyAll"] = "应用到所有按钮",
        ["DefaultStyle"] = "默认",
        ["Info"] = "设置",
        ["CustomName"] = "程序名称（留空使用默认）",
        ["CustomIcon"] = "程序图标",
        ["ChooseIcon"] = "选择图片...",
        ["ResetDefault"] = "恢复默认",
        ["IconLoadFailed"] = "无法加载图标: {0}",
        ["CreateShortcut"] = "创建快捷方式（桌面和程序文件夹）",
        ["ShortcutNote"] = "exe 文件本身的图标不会改变；快捷方式使用自定义图标。",
        ["ShortcutDone"] = "已更新 {0} 个快捷方式",
        ["ShortcutFailed"] = "快捷方式更新失败: {0}",
        ["Version"] = "版本",
        ["RelativePath"] = "使用相对路径",
        ["RelativeTip"] = "音频路径相对于程序所在文件夹保存；把程序和音频一起移动后仍然可用。",
        ["RelativeOn"] = "已切换为相对路径",
        ["RelativeOff"] = "已切换为绝对路径",
        ["Close"] = "关闭",
        ["MonitorTip"] = "把按钮声音同时从本机播放设备播出（不含麦克风，带按钮的变声效果）",
        ["MonitorOn"] = "语音包监听已开启: {0}",
        ["MonitorOff"] = "语音包监听已关闭",
        ["MicMonitor"] = "麦克风侦听",
        ["MicMonitorTip"] = "在本机听到自己的麦克风（带变音效果）。请戴耳机，避免啸叫",
        ["MicMonitorOn"] = "麦克风侦听已开启: {0}",
        ["MicMonitorOff"] = "麦克风侦听已关闭",
        ["MicMonitorNoDevice"] = "没有可用的输入或监听设备",
        ["MicMonitorFailed"] = "无法开启麦克风侦听: {0}",
        ["MonitorNoDevice"] = "未找到可用的监听设备（需要 VB 以外的播放设备）",
        ["MonitorFailed"] = "无法开启监听: {0}",
    };

    private static readonly Dictionary<string, string> EnUs = new()
    {
        ["_name"] = "English",
        ["WindowTitle"] = "Soundboard VB",
        ["OutputLabel"] = "Out:",
        ["Refresh"] = "Refresh",
        ["Passthrough"] = "Pass",
        ["GainLabel"] = "Gain",
        ["VolumeLabel"] = "Vol",
        ["EffectLabel"] = "FX",
        ["IntensityLabel"] = "Amt",
        ["DelayLabel"] = "Delay",
        ["SecondsUnit"] = "s",
        ["Stop"] = "Stop",
        ["MenuStop"] = "Stop",
        ["MenuChange"] = "Replace audio...",
        ["MenuRename"] = "Rename...",
        ["MenuClear"] = "Clear",
        ["EmptySlotTip"] = "Click to pick audio (or drag & drop)",
        ["PickAudioTitle"] = "Select Audio File",
        ["AudioFilter"] = "Audio Files|*.wav;*.mp3;*.m4a;*.aac;*.flac;*.wma;*.aiff;*.aif|All Files|*.*",
        ["Unnamed"] = "Untitled",
        ["RenameTitle"] = "Rename",
        ["Ok"] = "OK",
        ["Ready"] = "Ready",
        ["NoOutput"] = "No output device found",
        ["NonVbHint"] = "Non-VB: {0}",
        ["Bound"] = "Assigned: {0}",
        ["Cleared"] = "Cleared",
        ["Refreshed"] = "Devices refreshed",
        ["Waiting"] = "Wait {0}s: {1}",
        ["PlayingStatus"] = "Playing({0}) | {1}{2}",
        ["IdleStatus"] = "{0}{1}",
        ["MicOn"] = "Pass:ON",
        ["MicOff"] = "Pass:OFF",
        ["FxPart"] = " | FX:{0}",
        ["Effect_None"] = "Clean",
        ["Effect_EarRape"] = "EarRape",
        ["Effect_Helium"] = "Helium",
        ["Effect_Sf6"] = "SF6",
        ["Effect_Robot"] = "Robot",
        ["Effect_Radio"] = "Radio",
        ["MenuHotKey"] = "Bind hotkey...",
        ["HotKeyTitle"] = "Bind Hotkey",
        ["HotKeyPrompt"] = "Press the key combination to bind (Esc to cancel). Works in the background too.",
        ["HotKeyNone"] = "Not bound",
        ["Clear"] = "Clear",
        ["Cancel"] = "Cancel",
        ["HotKeyNeedAudio"] = "Assign an audio file to this pad first",
        ["HotKeyBound"] = "Hotkey {0} bound: {1}",
        ["HotKeyCleared"] = "Hotkey cleared",
        ["HotKeyInUse"] = "{0} is already used by \"{1}\"",
        ["HotKeyRegisterFailed"] = "Could not register {0} (maybe used by another app)",
        ["HotKeyStartupFail"] = "{0} hotkey(s) failed to register (maybe used by another app)",
        ["Monitor"] = "Pad monitor",
        ["MenuEffect"] = "Voice effect",
        ["EffectFollow"] = "Follow global",
        ["MenuStyle"] = "Text style...",
        ["TextColor"] = "Text color (#RRGGBB allowed)",
        ["OutlineColor"] = "Outline color",
        ["OutlineWidth"] = "Outline width",
        ["ApplyAll"] = "Apply to all pads",
        ["DefaultStyle"] = "Default",
        ["Info"] = "Settings",
        ["CustomName"] = "App name (empty = default)",
        ["CustomIcon"] = "App icon",
        ["ChooseIcon"] = "Choose image...",
        ["ResetDefault"] = "Reset",
        ["IconLoadFailed"] = "Cannot load icon: {0}",
        ["CreateShortcut"] = "Create shortcuts (desktop and app folder)",
        ["ShortcutNote"] = "The exe keeps its own icon; shortcuts use your custom icon.",
        ["ShortcutDone"] = "{0} shortcut(s) updated",
        ["ShortcutFailed"] = "Shortcut update failed: {0}",
        ["Version"] = "Version",
        ["RelativePath"] = "Use relative paths",
        ["RelativeTip"] = "Audio paths are saved relative to the app folder, so app and audio can be moved together.",
        ["RelativeOn"] = "Switched to relative paths",
        ["RelativeOff"] = "Switched to absolute paths",
        ["Close"] = "Close",
        ["MonitorTip"] = "Also play pad sounds on your local playback device (no mic; includes pad voice effects)",
        ["MonitorOn"] = "Monitor on: {0}",
        ["MonitorOff"] = "Monitor off",
        ["MicMonitor"] = "Mic listen",
        ["MicMonitorTip"] = "Hear your own mic locally (with voice effect). Use headphones to avoid feedback",
        ["MicMonitorOn"] = "Mic listening on: {0}",
        ["MicMonitorOff"] = "Mic listening off",
        ["MicMonitorNoDevice"] = "no input or monitor device available",
        ["MicMonitorFailed"] = "Cannot listen to mic: {0}",
        ["MonitorNoDevice"] = "No monitor device found (needs a non-VB playback device)",
        ["MonitorFailed"] = "Cannot start monitor: {0}",
    };
}
