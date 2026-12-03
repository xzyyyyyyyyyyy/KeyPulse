<div align="center">

<img src="docs/icon.png" width="96" alt="KeyPulse 图标">

# KeyPulse

**按随机毫秒间隔自动按键、点击的 Windows 连点器。**

小窗置顶、后台发送、并行多键，单个 exe，无需安装。

[![CI](https://github.com/xzyyyyyyyyyyy/KeyPulse/actions/workflows/ci.yml/badge.svg)](https://github.com/xzyyyyyyyyyyy/KeyPulse/actions/workflows/ci.yml)
[![Release](https://img.shields.io/github/v/release/xzyyyyyyyyyyy/KeyPulse?label=下载)](https://github.com/xzyyyyyyyyyyy/KeyPulse/releases/latest)
[![License: MIT](https://img.shields.io/badge/license-MIT-black.svg)](LICENSE)
![Windows 10/11](https://img.shields.io/badge/Windows-10%20%7C%2011-black)

[下载](#下载) · [使用](#快速上手) · [功能](#功能) · [构建](#从源码构建) · [English](#english)

<img src="docs/screenshot.png" width="760" alt="KeyPulse 主界面：动作列表和设置">

</div>

## 下载

到 [Releases](https://github.com/xzyyyyyyyyyyy/KeyPulse/releases/latest) 下载 `KeyPulse.exe`，双击即可运行。

- 系统要求：Windows 10 1903 及以上，或 Windows 11（自带 .NET Framework 4.8，无需另装运行库）。
- 程序没有代码签名，第一次打开时 SmartScreen 可能拦一下：点「更多信息」→「仍要运行」。
- 每个版本都附带 `SHA256SUMS.txt`，可用 `Get-FileHash KeyPulse.exe` 核对。

## 快速上手

1. 按住右上角的黑色准星，拖到要操作的窗口上松开（或点旁边的 ▾ 从列表里选）。
2. 点「+ 按键」，然后直接按下想要的键；在右边填最短和最长间隔，比如 `200 – 600` 毫秒。
3. 点左下角「开始」，或在任何窗口里按 `F9`。再按一次停止。

想一边玩一边看状态，点标题栏的 ⤡ 进入小窗模式，它会自动置顶。

<img src="docs/screenshot-mini.png" width="300" alt="小窗模式">

## 功能

**按键与间隔**
- 每一行都有自己的随机间隔（最短–最长毫秒），每次都重新抽取。
- 动作：单击、双击、按下、抬起；支持 Ctrl / Shift / Alt / Win 组合键。
- 鼠标：左、右、中、侧键 1/2、滚轮上下，可固定点击位置。
- 「批量」一次输入多个键，例如 `1 2 3 Q E F1 Ctrl+F2`。
- 「录制」（默认 `F8`）把你的键盘鼠标操作和间隔直接录成动作列表。

**运行方式**
- **并行**（默认）：每一行各自循环、互不等待，适合几个技能各有冷却。
- **顺序**：从上到下依次执行。
- **随机**：每轮打乱顺序。
- **更像真人的节奏**（默认开启）：间隔更多落在区间中部，而不是平均分布。
- 按住时长随机、整体速度 25%–400%、循环次数、启动延迟、定时停止。

**发送方式**
- **后台发送**：目标窗口不在最前面也能收到按键。文本框类控件直接输入字符。
- **前台模拟**：用系统级输入模拟真实键盘，兼容性最好；可设置只在目标窗口处于最前面时发送。
- 个别游戏不接受后台按键，这时换成前台模拟即可。

**其他**
- 全局快捷键可自定义，在任何窗口里都能用。
- 小窗模式、窗口置顶、撤销 / 重做、拖动排序。
- 多套方案，自动保存，可导入导出。
- 目标程序以管理员身份运行时，可一键以管理员身份重启 KeyPulse。

设置和方案保存在 `%APPDATA%\KeyPulse`，删除这个文件夹即可恢复默认。

## 从源码构建

需要 [.NET SDK 8](https://dotnet.microsoft.com/download) 或 Visual Studio 2022（项目目标框架是 .NET Framework 4.8）。

```powershell
git clone https://github.com/xzyyyyyyyyyyy/KeyPulse.git
cd KeyPulse
dotnet build KeyPulse.sln -c Release
# 输出：src/KeyPulse/bin/Release/net48/KeyPulse.exe
```

在 Linux / macOS 上也能交叉编译（项目已开启 `EnableWindowsTargeting`），但只能在 Windows 上运行。

### 目录结构

```
src/KeyPulse/
  Core/         输入发送、全局键盘鼠标钩子、计时运行器、窗口查找、存储
  ViewModels/   界面状态与命令（MVVM）
  Controls/     键帽按钮、数字输入等自定义控件
  Themes/       颜色、字体与控件样式
tools/          图标生成脚本
docs/           README 用到的图片
```

### 发布新版本

1. 在 `CHANGELOG.md` 写好新版本的条目，并把 `src/KeyPulse/KeyPulse.csproj` 里的 `<Version>` 改成同一个版本号，推送到 `main`。
2. 在 GitHub 上新建 Release，标签填版本号（例如 `v1.1.0`），发布。
3. GitHub Actions 会在 Windows 上编译，把 `KeyPulse.exe`、zip 包和 `SHA256SUMS.txt` 附加到这个 Release，并填入更新日志。

如果要给已有的 Release 重新附加文件，在 Actions 页面手动运行 Release 工作流即可。

## 参与贡献

欢迎提 Issue 和 Pull Request，详见 [CONTRIBUTING.md](CONTRIBUTING.md)。

## 免责声明

KeyPulse 是通用的输入自动化工具。很多在线游戏和平台禁止使用自动化程序，请在使用前确认相关规则，后果由使用者自行承担。

## 许可证

[MIT](LICENSE)

---

## English

**KeyPulse** is a small Windows auto key presser / auto clicker that fires each key at a **random interval** you choose (e.g. 200–600 ms).

- Per-row random intervals; click, double-click, key down, key up; modifier combos; mouse buttons and wheel.
- Run modes: **parallel** (default, every row loops on its own timer), sequential, shuffled.
- "Human-like rhythm" (on by default) biases intervals toward the middle of the range.
- **Background mode** posts input to the chosen window even when it is not focused; **foreground mode** uses `SendInput`.
- Global hotkeys (F9 start/stop, F8 record), recorder, batch add, profiles, compact always-on-top mini window.
- Single ~220 KB exe, Windows 10/11, .NET Framework 4.8. Download it from [Releases](https://github.com/xzyyyyyyyyyyy/KeyPulse/releases/latest).

Build with `dotnet build KeyPulse.sln -c Release`. Licensed under MIT.
