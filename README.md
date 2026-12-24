# SoundboardVB

Windows 上的 VB-Cable 音频控制板（WPF / .NET 10，x64）。把音效和你的麦克风送进虚拟声卡，让语音软件或游戏里的对方听到。

<a href="https://github.com/tghsdnc/SoundboardVB/tree/main"><img src="https://img.shields.io/badge/分支-main_WPF-blue" alt="main WPF"></a>
<a href="https://github.com/tghsdnc/SoundboardVB/tree/winui3"><img src="https://img.shields.io/badge/切换到-winui3-green" alt="winui3"></a>



## 功能

- **音效按钮**：点击或拖入音频（wav、mp3、m4a、aac、flac、wma、aiff），按钮数量随窗口大小变化，支持延迟播放。
- **全局快捷键**：右键按钮绑定，在后台、游戏中也能触发。
- **变音**：原声、炸麦、氦气、SF6、机器人、对讲机、颤音；可单独给某个按钮指定。
- **直通**：麦克风送到虚拟声卡。
- **麦克风侦听**：在本机听到带变音的自己。
- **语音包监听**：在本机听到按钮音效。
- **外观**：按钮文字颜色与描边，自定义程序名称和图标；可创建使用自定义图标的快捷方式（exe 本身的图标不变）。
- **相对路径模式**：在“设置”里切换，便于整个文件夹搬移。
- **多语言**：内置中文、English，可用 JSON 扩展。

## 下载

在 [Releases](https://github.com/tghsdnc/SoundboardVB/releases/latest) 下载 exe，直接运行，无需安装。

| 文件 | 说明 |
|---|---|
| `SoundboardVB-版本-win-x64.exe` | 自带运行时 |
| `SoundboardVB-版本-win-x64-requires-net10.exe` | 体积小，需先安装 [.NET 10 Desktop Runtime (x64)](https://dotnet.microsoft.com/download/dotnet/10.0) |

仅支持 Windows（WPF 程序，没有 macOS / Linux 版本）。建议把 exe 放在单独的可写文件夹里，配置 `config.json` 会生成在它旁边。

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

需要 .NET 10 SDK（或更新版本）。

```
cd src
dotnet publish SoundboardVB.csproj -c Release
dotnet publish SoundboardVB.csproj -c Release --self-contained false -p:EnableCompressionInSingleFile=false
```

推送 `v*` 标签会由 GitHub Actions 自动构建并发布。

## 许可证

本项目以 [GNU General Public License v3.0](LICENSE) 发布：可以自由使用、修改和分发；分发本程序或其修改版时，需要同样以 GPL v3 提供对应源码。软件不附带任何担保。

依赖库 [NAudio](https://github.com/naudio/NAudio) 使用 MIT 许可证。
