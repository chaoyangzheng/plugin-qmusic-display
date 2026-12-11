## 变更说明（Changelog）

### v0.2.0
- **NativeAOT 升级 GPU 硬件加速渲染**：全面迁移至 `Direct2D + DirectWrite + DirectComposition`，支持与 WPF 同源的文字渲染、GPU `OpacityMask` 上下渐隐与 `D2D1GaussianBlur` 模糊衬底，内存占用较 WPF 低约 60%，单文件约 7.26 MB。
- **沉浸图片轮播模式**：支持选择本地图片文件夹、随机/顺序轮播、Ken Burns 缩放平移 + 淡入淡出、5 种图片适配模式（智能/等比填充/模糊背景/留黑边/拉伸）、暗色遮罩浓度调节与防息屏。
- **多屏幕与单份歌词控制**：支持 `PerMonitorV2` 真实物理分辨率识别与多屏勾选，可指定歌词仅显示在单一屏幕，其余屏幕纯轮播图片；沉浸模式下支持按住 `Ctrl` 拖动歌词位置与调整歌词框宽高。
- **交互与体验优化**：新增启动窗口位置与尺寸记忆（含防飞屏校验）、轮播总时长自动退出（默认 1 小时）、系统锁屏自动退出、全局快捷键 `Ctrl+Alt+L` 可配置开关、移除双击退出，并修复多维度歌词匹配及快捷键锁定穿透状态问题。

---

## 打包文件说明（Assets）

| 文件名 | 适用场景与说明 | 运行环境要求 |
| :--- | :--- | :--- |
| `DesktopLyrics-WPF-win-x64.exe` | **WPF 轻量单文件版（约 24 MB）**：DirectWrite 渲染与硬件加速外发光阴影 | Windows 10/11 x64 + 需已安装 **.NET 10 桌面运行时** |
| `DesktopLyrics-WPF-SelfContained-win-x64.exe` | **WPF 独立完整单文件版（约 189 MB）**：内置完整 `.NET 10` + WPF 运行时，开箱即用 | Windows 10/11 x64（免安装 `.NET` 运行时） |
| `DesktopLyricsNative.exe` | **NativeAOT D2D 绿色单文件版（推荐，约 7.3 MB）**：Direct2D/DirectWrite GPU 硬件加速，低内存免运行环境 | Windows 10 (19041+) / Windows 11 x64（免安装 `.NET` 运行时） |
| `DesktopLyricsNative-win-x64.zip` | **NativeAOT 单文件压缩包**：内含 `DesktopLyricsNative.exe` | 解压后运行，同上 |
| `Source code (zip / tar.gz)` | **仓库源码快照**：包含 `desktop-lyrics`（WPF 版）与 `desktop-lyrics-native`（NativeAOT D2D 版）完整源码 | 自行编译需 `.NET 10 SDK`（NativeAOT 另需 MSVC 工具链） |
