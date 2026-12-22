# SoundboardVB

VB-Cable 音频控制板（WPF / .NET 10，Windows x64）。

- 音效按钮、全局快捷键、单按钮变声、文字颜色与描边
- 麦克风直通、麦克风侦听（带变音）、语音包监听
- 绝对 / 相对路径模式（在“关于”窗口切换）

## 下载

在 Releases 页面选择一个：

| 文件 | 说明 |
|---|---|
| `...-win-x64.zip` | 自带运行时，解压即用 |
| `...-win-x64-requires-net10.zip` | 体积小，需要先安装 .NET 10 Desktop Runtime (x64) |

需要安装 VB-Audio Virtual Cable。

## 构建

```
cd src
dotnet publish SoundboardVB.csproj -c Release
```