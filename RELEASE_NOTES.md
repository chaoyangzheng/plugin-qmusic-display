## 变更说明（Changelog）

### v0.1.2
- **NativeAOT 版新增系统托盘驻留与右键菜单**：支持绿底白字「词」托盘图标，双击快速切换锁定/解锁，右键支持锁定穿透、显示/隐藏歌词、上一曲/播放暂停/下一曲、深浅色切换、切换字体、打开日志与退出。
- **新增 WPF 双版本打包**：Release 同步提供 WPF 轻量单文件版（需 `.NET 10` 运行时）与 WPF 独立完整单文件版（免 `.NET` 运行时）。
- **文档完善**：在 `README.md` 补充程序运行效果截图、WPF 版与 NativeAOT 版界面差异对比，并明确无运行压力时优先推荐使用 WPF 版。

---

## 打包文件说明（Assets）

| 文件名 | 适用场景与说明 | 运行环境要求 |
| :--- | :--- | :--- |
| `DesktopLyrics-WPF-win-x64.exe` | **WPF 轻量单文件版（推荐，约 24 MB）**：DirectWrite 渲染与硬件加速外发光阴影，观感更柔和细腻 | Windows 10/11 x64 + 需已安装 **.NET 10 桌面运行时** |
| `DesktopLyrics-WPF-SelfContained-win-x64.exe` | **WPF 独立完整单文件版（约 189 MB）**：内置完整 `.NET 10` + WPF 运行时，开箱即用 | Windows 10/11 x64（免安装 `.NET` 运行时） |
| `DesktopLyricsNative.exe` | **NativeAOT 绿色单文件版（约 7 MB）**：极致低内存占用、冷启动快 | Windows 10 (19041+) / Windows 11 x64（免安装 `.NET` 运行时） |
| `DesktopLyricsNative-win-x64.zip` | **NativeAOT 单文件压缩包**：内含 `DesktopLyricsNative.exe`，适合网络限制直接下载 `.exe` 的场景 | 解压后运行，同上 |
| `Source code (zip / tar.gz)` | **仓库源码快照**：包含 `desktop-lyrics`（WPF 版）与 `desktop-lyrics-native`（NativeAOT 版）完整源码 | 自行编译需 `.NET 10 SDK`（NativeAOT 另需 MSVC 工具链） |
