## 变更说明（Changelog）

### v0.1.2
- **NativeAOT 版新增系统托盘驻留与右键菜单**：支持绿底白字「词」托盘图标，双击快速切换锁定/解锁，右键支持锁定穿透、显示/隐藏歌词、上一曲/播放暂停/下一曲、深浅色切换、切换字体、打开日志与退出。
- **新增 WPF 双版本打包**：Release 同步提供 WPF 轻量单文件版（需 `.NET 10` 运行时）与 WPF 独立完整单文件版（免 `.NET` 运行时）。
- **文档完善**：在 `README.md` 补充程序运行效果截图、WPF 版与 NativeAOT 版界面差异对比，并明确无运行压力时优先推荐使用 WPF 版。

### v0.1.1
- 完善 Release 变更说明与打包文件说明文档，并在自动发布工作流中为各个构建产物附加用途说明标签。
- 包含 `v0.1.0` 的全部功能与修复（SMTC 同步、本地 QRC 缓存解密与在线回退、WPF / NativeAOT 双实现）。

### v0.1.0（初始版本）
- **SMTC 播放同步**：基于 Windows 原生 `GlobalSystemMediaTransportControlsSessionManager` 监听 QQ 音乐（兼容其他支持 SMTC 的播放器）播放状态与进度，采用“事件校准 + 本地高频插值”实现平滑滚动。
- **多源歌词与版本自适应回退**：
  - 优先扫描本地 QQ 音乐歌词缓存（`*.qrc` / `*.lrc`），并尝试经典 3DES + Zlib QRC 解密；
  - 若因客户端版本升级导致本地格式不兼容，自动记录日志并无缝回退至 QQ 音乐在线接口（`client_search_cp` / `fcg_query_lyric_new.fcg`）及 `lrclib.net` 兜底。
- **双实现方案**：
  - `desktop-lyrics`：WPF 原型版（`.NET 10`）；
  - `desktop-lyrics-native`：NativeAOT 原生渲染版（Win32 `UpdateLayeredWindow` + GDI+，零运行时依赖）。
- **交互与个性化**：支持透明鼠标穿透（`Ctrl + Alt + L`）、锁定态悬停浮现播控按钮（`⏮` / `▶/⏸` / `⏭`）、字号缩放、深浅色切换与系统字体循环切换。

---

## 打包文件说明（Assets）

| 文件名 | 适用场景与说明 | 运行环境要求 |
| :--- | :--- | :--- |
| `DesktopLyrics-WPF-win-x64.exe` | **WPF 轻量单文件版（推荐，约 24 MB）**：DirectWrite 渲染与硬件加速外发光阴影，观感更柔和细腻 | Windows 10/11 x64 + 需已安装 **.NET 10 桌面运行时** |
| `DesktopLyrics-WPF-SelfContained-win-x64.exe` | **WPF 独立完整单文件版（约 189 MB）**：内置完整 `.NET 10` + WPF 运行时，开箱即用 | Windows 10/11 x64（免安装 `.NET` 运行时） |
| `DesktopLyricsNative.exe` | **NativeAOT 绿色单文件版（约 7 MB）**：极致低内存占用、冷启动快 | Windows 10 (19041+) / Windows 11 x64（免安装 `.NET` 运行时） |
| `DesktopLyricsNative-win-x64.zip` | **NativeAOT 单文件压缩包**：内含 `DesktopLyricsNative.exe`，适合网络限制直接下载 `.exe` 的场景 | 解压后运行，同上 |
| `Source code (zip / tar.gz)` | **仓库源码快照**：包含 `desktop-lyrics`（WPF 版）与 `desktop-lyrics-native`（NativeAOT 版）完整源码 | 自行编译需 `.NET 10 SDK`（NativeAOT 另需 MSVC 工具链） |
