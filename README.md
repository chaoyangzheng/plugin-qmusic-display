# plugin-qmusic-display (DesktopLyrics)

基于 Windows 系统级媒体传输控件（**SMTC**）与透明悬浮窗实现的 QQ 音乐桌面歌词工具，无需破解客户端即可实时同步播放进度。

## 目录结构

* `desktop-lyrics/`：**WPF 原型版**（用于快速功能验证与迭代，目标框架 `.NET 10`）
* `desktop-lyrics-native/`：**NativeAOT 原生渲染版**（Win32 `UpdateLayeredWindow` + GDI+ 平面接口，零运行时依赖、单文件 ~8 MB、私有内存 ~19 MB）
* `docs/qqmusic-desktop-api-research.md`：QQ 音乐 Windows 桌面端接口调研与技术方案总结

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
* **个性化调节**：支持 `A-` / `A+` 及鼠标滚轮缩放字号、一键切换深色/浅色文字、一键循环切换 Windows 自带字体（微软雅黑、等线、楷体、黑体、宋体、微软雅黑 UI）。
* **运行日志**：自动写入程序同目录下的 `desktop-lyrics.log`，点击控制条 **日志** 按钮可直接打开排查。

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
