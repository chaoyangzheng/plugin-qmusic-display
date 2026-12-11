# QQ 音乐 Windows 桌面端接口调研与实现方案

本文档整理自前期针对 **QQ 音乐 Windows 桌面端歌词扩展能力** 的技术调研与原型实测结果。

## 1. 接口开放现状结论

**QQ 音乐未向个人开发者开放 Windows 桌面端本地接口**，也没有公开的本地 HTTP / WebSocket / IPC 控制协议。

* **官方渠道**：[QQ 音乐开发者平台](https://y.qq.com/music_developer/)主要面向企业级硬件、车机、大屏及 IoT 合作方（提供 OpenAPI / SDK / QPlay 协议），需要企业资质审核，不对个人开发者开放。
* **替代方案**：现代第三方桌面歌词工具（如 Lyricify、BetterLyrics）在 Windows 上普遍采用 **“Windows 系统级媒体控件（SMTC） + 歌词源匹配（本地缓存 / 在线接口） + 透明穿透悬浮窗”** 的组合方案，无需注入或破解客户端进程即可稳定运行。

---

## 2. 核心技术链路

### 2.1 播放状态与进度获取：Windows SMTC
新版 QQ 音乐 Windows 客户端已接入 Windows 原生 **SMTC（System Media Transport Controls）**，可通过 WinRT API `GlobalSystemMediaTransportControlsSessionManager` 监听媒体会话。

* **可获取信息**：歌名（`Title`）、歌手（`Artist`）、专辑封面、播放/暂停状态、当前进度（`Position`）与总时长（`EndTime`）。
* **平滑滚动关键点**：SMTC 不会每秒持续推送播放进度，仅在切歌、播放/暂停或拖动进度条时触发 `TimelinePropertiesChanged` 事件。
  * **标准做法**：收到 SMTC 事件时记录 `(基准进度, 系统时间戳)`，在播放状态下使用本地高频定时器（如每 `50ms`）做差值推算当前毫秒进度，遇到新事件再校准。

### 2.2 多源歌词获取与版本自适应回退
程序按以下优先级尝试获取并解析歌词，兼顾响应速度与客户端升级后的兼容性：

1. **本地缓存优先扫描**
   * 自动检索 QQ 音乐本地缓存目录（如 `QQMusicLyricNew`、`QQMusicLyric`），按歌手匹配度与最新修改时间命中 `*.qrc` 或 `*.lrc`。
2. **历史 QRC 算法尝试解密（`QrcDecrypter` / `QrcDesHelper`）**
   * 针对经典 QRC 缓存文件（含 `98 25 B0 AC` 文件头偏移处理），使用自定义位表调度的 3DES + `ZLibStream` 解压，并提取 `LyricContent` 转为标准逐行 LRC。
3. **版本不兼容自动回退在线接口**
   * 实测在本地新版 QQ 音乐客户端（`2282.16.20.25`）下，部分 `*_qm.qrc` 缓存文件会因压缩/外层格式变更导致 `ZLibStream` 解压报错（`unsupported compression method`）。
   * 当本地解密失败或抛异常时，程序记录日志并无缝回退到在线接口：
     * QQ 音乐在线检索与歌词接口（`client_search_cp`、`fcg_query_lyric_new.fcg`）
     * `lrclib.net` 兜底检索

---

## 3. UI 渲染技术栈与资源占用对比

决定桌面悬浮窗内存与 CPU 占用的核心是**渲染引擎**而非单纯的编程语言：

* **WebView2 类方案（如 Electron / Tauri）**：包含浏览器内核，空载内存通常较高（约 60~120 MB）。
* **纯原生渲染方案**：不带浏览器内核，直接调用 Windows 原生图形 API。
  * **WPF 原型版（`desktop-lyrics/`）**：基于 `.NET 10`，零第三方依赖，适合快速验证交互与视觉效果。
  * **NativeAOT 原生版（`desktop-lyrics-native/`）**：基于 Win32 `UpdateLayeredWindow` + GDI+ 平面接口 + NativeAOT 编译，无运行时依赖，单文件体积约 8 MB，运行时私有内存约 19 MB。
