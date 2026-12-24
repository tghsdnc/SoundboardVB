# SoundboardVB

Windows 上的 VB-Cable 音频控制板（**WinUI 3 / .NET 10 / NativeAOT**，x64）。把音效和你的麦克风送进虚拟声卡，让语音软件或游戏里的对方听到。

<a href="https://github.com/tghsdnc/SoundboardVB/tree/main"><img src="https://img.shields.io/badge/Switch-main%20WPF-blue" alt="main WPF"></a>
<a href="https://github.com/tghsdnc/SoundboardVB/tree/winui3"><img src="https://img.shields.io/badge/Branch-winui3-green" alt="winui3"></a>

> **已知360等杀软使用NativeAOT版本会报银狐病毒,详情见下文**  

## 功能

- **音效按钮**：点击或拖入音频（wav、mp3、m4a、aac、flac、wma、aiff），按钮数量随窗口大小变化，支持延迟播放。
- **全局快捷键**：右键按钮绑定，在后台、游戏中也能触发。
- **变音**：原声、炸麦、氦气、SF6、机器人、对讲机；可单独给某个按钮指定。
- **直通**：麦克风送到虚拟声卡。
- **麦克风侦听**：在本机听到带变音的自己。
- **语音包监听**：在本机听到按钮音效。
- **外观**：按钮文字颜色与描边（GPU 叠层描边），自定义程序名称和图标；可创建使用自定义图标的快捷方式（通过 NativeAOT 兼容的 COM vtable 实现）。
- **相对路径模式**：在“设置”里切换，便于整个文件夹搬移。
- **多语言**：内置中文、English，可用 `lang/*.json` 扩展。

## 下载

在 [Releases](https://github.com/tghsdnc/SoundboardVB/releases/latest) 或 Actions 构建产物中下载压缩包，**完整解压到一个可写文件夹**后运行 `SoundboardVB.exe`（WinUI 3 非打包应用需要同目录下的 `resources.pri` 和运行库文件，`config.json` 也会生成在同目录）。

| 压缩包 | 说明 |
|---|---|
| `SoundboardVB-win11-x64-nativeaot-*.zip` | Windows 11 NativeAOT 版（自带全部运行时，解压即用，启动快） |
| `SoundboardVB-win10-x64-nativeaot-*.zip` | Windows 10 NativeAOT 版（兼容 Win10 1809+，自带全部运行时，解压即用） |
| `SoundboardVB-win-x64-net10-*.zip` | .NET 10 通用版（非 AOT，自带 Windows App Runtime，需先安装 [.NET 10 Desktop Runtime (x64)](https://dotnet.microsoft.com/download/dotnet/10.0)） |

仅支持 Windows x64（WinUI 3 程序，没有 macOS / Linux 版本）。

> **杀毒软件误报说明**：本程序开源且无付费代码签名证书，部分国产杀软可能对 NativeAOT 生成的未签名可执行文件产生启发式误报（如误报“银狐”等）。可自行查看源码或通过 GitHub Actions 重新构建，或在杀软中将程序目录加入信任区。

## 使用

1. 安装 [VB-Audio Virtual Cable](https://vb-audio.com/Cable/)。
2. 在本程序的“输出”里选择 `CABLE Input`。
3. 在语音软件或游戏里把麦克风设为 `CABLE Output`。
4. 需要说话时打开“直通”并选择你的麦克风。

侦听麦克风时请戴耳机，避免啸叫。

## 添加语言

在 exe 所在目录新建 `lang` 文件夹，放入以语言代码命名的 JSON 文件，重启程序后即可在语言下拉框中选择。

```
SoundboardVB.exe
lang\
  ja-JP.json
```

`lang\ja-JP.json` 最小示例：

```json
{
  "_name": "日本語",
  "WindowTitle": "VB オーディオボード",
  "OutputLabel": "出力:",
  "Refresh": "更新",
  "Passthrough": "スルー",
  "Stop": "停止"
}
```

- `_name` 是下拉框里显示的名称，省略时显示文件名。
- 只需写想翻译的键，缺少的键按 English、中文依次回退。
- 文件名为 `zh-CN.json` 或 `en-US.json` 时，会覆盖内置文字。
- 占位符 `{0}`、`{1}` 请原样保留。
- 文件需为 UTF-8；无法解析的文件会被忽略。
- 全部键名见完整示例 [`lang/ja-JP.json`](lang/ja-JP.json)。
- 少数音频引擎的状态提示目前固定为中文，暂不能翻译。

## 构建

需要 .NET 10 SDK 与 Visual Studio「使用 C++ 的桌面开发」工作负载（NativeAOT 链接需要）：

```powershell
# Win11 NativeAOT
dotnet publish src/SoundboardVB.csproj -c Release -r win-x64 -p:Platform=x64 -p:TargetFramework=net10.0-windows10.0.22621.0 -p:TargetPlatformMinVersion=10.0.22000.0 -p:PublishAot=true -p:SelfContained=true -o out/win11

# Win10 NativeAOT
dotnet publish src/SoundboardVB.csproj -c Release -r win-x64 -p:Platform=x64 -p:TargetFramework=net10.0-windows10.0.19041.0 -p:TargetPlatformMinVersion=10.0.17763.0 -p:PublishAot=true -p:SelfContained=true -o out/win10

# .NET 10 通用版（框架依赖）
dotnet publish src/SoundboardVB.csproj -c Release -r win-x64 -p:Platform=x64 -p:TargetFramework=net10.0-windows10.0.19041.0 -p:TargetPlatformMinVersion=10.0.17763.0 -p:PublishAot=false -p:SelfContained=false -o out/net10
```

推送到 `main` 会自动触发 GitHub Actions 编译并上传 Artifacts；推送 `v*` 标签会自动创建 Release 并上传三个版本的压缩包。

## 许可证

本项目以 [GNU General Public License v3.0](LICENSE) 发布：可以自由使用、修改和分发；分发本程序或其修改版时，需要同样以 GPL v3 提供对应源码。软件不附带任何担保。

依赖库 [NAudio](https://github.com/naudio/NAudio) 使用 MIT 许可证。
