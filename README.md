# plugin-qmusic-display (DesktopLyrics)

基于 Windows 系统级媒体传输控件（**SMTC**）与透明悬浮窗实现的 QQ 音乐桌面歌词工具，无需破解客户端即可实时同步播放进度。

## 目录结构

* `desktop-lyrics/`：**WPF 原型版**（用于快速功能验证与迭代，目标框架 `.NET 10`）
* `desktop-lyrics-native/`：**NativeAOT 原生渲染版**（Win32 `UpdateLayeredWindow` + GDI+ 平面接口，零运行时依赖、单文件 ~7 MB、私有内存 ~19 MB）
* `docs/qqmusic-desktop-api-research.md`：QQ 音乐 Windows 桌面端接口调研与技术方案总结

---

## 运行效果截图

| 解锁编辑态（拖动 / 调字号 / 换色 / 换字体） | 锁定穿透态（全透明 + 上下渐隐 + 高亮） | 锁定态悬停歌名（浮现播控按钮） |
| :---: | :---: | :---: |
| ![解锁编辑态](docs/images/preview-unlocked.png) | ![锁定穿透态](docs/images/preview-locked.png) | ![锁定态悬停播控](docs/images/preview-hover-controls.png) |

---

## 核心功能

* **SMTC 自动同步**：通过 `GlobalSystemMediaTransportControlsSessionManager` 监听 QQ 音乐（并兼容其他支持 SMTC 的播放器），采用“事件校准 + 本地高频定时器插值”实现平滑滚动。
* **多源歌词匹配与版本自适应回退**：
  * 优先扫描本地 QQ 音乐歌词缓存（`*.qrc` / `*.lrc`），并尝试经典 3DES + Zlib QRC 解密；
  * 若遇客户端版本升级导致本地加密/压缩格式不兼容，自动记录日志并无缝回退到 QQ 音乐在线接口（`client_search_cp` / `fcg_query_lyric_new.fcg`）及 `lrclib.net` 兜底。
* **透明穿透与全局热键**：
  * 启动默认解锁，可按住拖动位置，并支持拖动下边框/右边框调整窗口宽高；
  * 点击 **锁定** 或按下 **`Ctrl + Alt + L`** 切换全透明鼠标穿透模式；
  * 锁定状态下将鼠标悬停到歌名上方区域，会自动浮现 **`⏮` 上一曲 / `▶/⏸` 播放暂停 / `⏭` 下一曲** 控件并临时允许点击。
* **系统托盘驻留与快捷控制**：
  * 启动后在右下角系统托盘驻留图标，支持右键菜单快捷切换锁定/解锁、显示/隐藏歌词、上一曲/播放暂停/下一曲、深浅色、字体、打开日志及退出程序。
* **个性化调节**：支持 `A-` / `A+` 及鼠标滚轮缩放字号、一键切换深色/浅色文字、一键循环切换 Windows 自带字体（微软雅黑、等线、楷体、黑体、宋体、微软雅黑 UI）。
* **运行日志**：自动写入程序同目录下的 `desktop-lyrics.log`，点击控制条 **日志** 按钮或托盘菜单可直接打开排查。

---

## WPF 版与 NativeAOT 版界面差异说明

两个版本核心逻辑一致，但由于底层渲染管线不同，**实际界面观感与交互细节存在一定差异**：

> **版本选择建议**：如果机器性能充足、**没有运行压力，优先推荐使用 WPF 版**（基于 DirectWrite 渲染与硬件加速外发光阴影，文字边缘和观感更柔和细腻）；如果追求极致低内存占用或需要免安装运行时的绿色单文件分发，则推荐使用 NativeAOT 原生版。

| 对比项 | WPF 原型版（`desktop-lyrics`） | NativeAOT 原生版（`desktop-lyrics-native`） |
| :--- | :--- | :--- |
| **渲染机制** | WPF 硬件加速窗口（`AllowsTransparency` + `OpacityMask`） | Win32 `UpdateLayeredWindow` + GDI+ 逐像素 Alpha 混合 |
| **文字抗锯齿与阴影** | DirectWrite 渲染，使用 WPF `DropShadowEffect` 外发光/阴影 | GDI+ `AntiAliasGridFit` 渲染，通过逐像素 Alpha 边缘渐隐实现上下淡出 |
| **控制条与缩放** | XAML 原生控件按钮，窗口边缘采用 WPF `ResizeGrip` 调大小 | 自绘圆角胶囊控制条，下/右边缘 `12px` 热区拖动调大小 |
| **系统托盘菜单** | 使用 WinForms `NotifyIcon`（系统默认应用图标，含锁定/换色/日志/退出） | 原生 `Shell_NotifyIconW`（自绘绿底「词」图标，双击切换锁定，右键含完整播控与设置） |
| **资源占用与分发** | 依赖本地 `.NET 10` 桌面运行时 | 零运行时依赖，单文件 `.exe` 即可运行，内存与冷启动开销更低 |

---

## 运行与发布

### 1. WPF 版（`desktop-lyrics`）
需要安装 **.NET 10 SDK**：
```powershell
dotnet run --project desktop-lyrics/DesktopLyrics.csproj -c Release
```

### 2. NativeAOT 原生版（`desktop-lyrics-native`）
需要安装 Visual Studio C++ 生成工具（MSVC 链接器），发布为单文件绿色版：
```powershell
dotnet publish desktop-lyrics-native/DesktopLyricsNative.csproj -c Release -r win-x64
```
发布后的单文件可执行程序位于：
`desktop-lyrics-native/bin/Release/net10.0-windows10.0.19041.0/win-x64/publish/DesktopLyricsNative.exe`
（仅需分发此 `.exe` 文件即可，目标电脑无需安装任何 .NET 运行时，`.pdb` 调试符号无需分发。）
