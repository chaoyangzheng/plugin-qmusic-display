using System.Runtime.InteropServices;
using static DesktopLyricsNative.NativeMethods;

namespace DesktopLyricsNative;

internal static unsafe class Program
{
    private const int HOTKEY_ID = 9001;
    private const uint TIMER_ID = 1;
    private const uint TIMER_INTERVAL_MS = 33;
    private const uint TRAY_ICON_ID = 1001;

    private const uint IDM_TOGGLE_LOCK = 1;
    private const uint IDM_TOGGLE_VISIBLE = 2;
    private const uint IDM_PREV = 3;
    private const uint IDM_PLAY_PAUSE = 4;
    private const uint IDM_NEXT = 5;
    private const uint IDM_TOGGLE_THEME = 6;
    private const uint IDM_NEXT_FONT = 7;
    private const uint IDM_OPEN_LOG = 8;
    private const uint IDM_EXIT = 9;

    private static readonly WndProcDelegate _wndProcDelegate = WndProc;
    private static IntPtr _hwnd;
    private static IntPtr _gdipToken;
    private static IntPtr _trayIcon;
    private static uint _wmTaskbarCreated;
    private static bool _isHidden;
    private static SmtcLyricService? _service;

    // Window state (in physical pixels)
    private static int _winW = 620;
    private static int _winH = 640;
    private static float _dpiScale = 1.0f;

    // UI state
    private static bool _isClickThrough;
    private static bool _isHoveringHeader;
    private static bool _isMouseOverWindow = true;
    private static bool _isDarkText = true;
    private static float _fontScale = 1.0f;
    private static int _fontIndex = 0;
    private static readonly (string Name, string Label)[] BuiltInFonts =
    {
        ("Microsoft YaHei", "雅黑"),
        ("DengXian", "等线"),
        ("KaiTi", "楷体"),
        ("SimHei", "黑体"),
        ("SimSun", "宋体"),
        ("Microsoft YaHei UI", "雅黑UI")
    };
    private static bool _needsRedraw = true;

    // Scroll & lyric state
    private static int _activeIndex = -1;
    private static float _currentScrollY;
    private static float _targetScrollY;
    private static List<float> _lineHeights = new();
    private static List<float> _lineOffsets = new();
    private static IReadOnlyList<SmtcLyricService.LyricLine> _cachedLyrics = Array.Empty<SmtcLyricService.LyricLine>();
    private static float _cachedLayoutScale = -1;
    private static int _cachedLayoutWidth = -1;

    // Drag-resize state
    private static int _resizeMode; // 0=none, 1=bottom, 2=right
    private static POINT _resizeStartPt;
    private static int _resizeStartW;
    private static int _resizeStartH;

    // Cached DIBSection for zero-allocation rendering
    private static IntPtr _memDc;
    private static IntPtr _dibBmp;
    private static IntPtr _oldBmp;
    private static uint* _dibBits;
    private static int _dibW;
    private static int _dibH;

    // Button hit rects (in window-local pixels)
    private static RectF _btnLock, _btnFontDown, _btnFontUp, _btnFontFamily, _btnTheme, _btnLog, _btnClose;
    private static RectF _btnPrev, _btnPlayPause, _btnNext;
    private static RectF _headerHoverRect;

    [STAThread]
    static void Main()
    {
        SetProcessDpiAwarenessContext(DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2);

        var gdipInput = new GdiplusStartupInput { GdiplusVersion = 1 };
        if (GdiplusStartup(out _gdipToken, ref gdipInput, IntPtr.Zero) != 0)
            return;

        IntPtr hInstance = GetModuleHandleW(null);
        string className = "DesktopLyricsNativeWnd";

        var wc = new WNDCLASSEXW
        {
            cbSize = (uint)Marshal.SizeOf<WNDCLASSEXW>(),
            lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_wndProcDelegate),
            hInstance = hInstance,
            hCursor = LoadCursorW(IntPtr.Zero, IDC_ARROW),
            lpszClassName = className
        };
        RegisterClassExW(ref wc);

        int screenW = GetSystemMetrics(SM_CXSCREEN);
        int screenH = GetSystemMetrics(SM_CYSCREEN);
        int initX = (screenW - _winW) / 2;
        int initY = (screenH - _winH) / 2;

        _hwnd = CreateWindowExW(
            WS_EX_LAYERED | WS_EX_TOPMOST | WS_EX_TOOLWINDOW,
            className,
            "DesktopLyrics",
            WS_POPUP | WS_VISIBLE,
            initX, initY, _winW, _winH,
            IntPtr.Zero, IntPtr.Zero, hInstance, IntPtr.Zero);

        if (_hwnd == IntPtr.Zero)
        {
            GdiplusShutdown(_gdipToken);
            return;
        }

        uint dpi = GetDpiForWindow(_hwnd);
        _dpiScale = dpi > 0 ? dpi / 96.0f : 1.0f;
        if (_dpiScale > 1.01f)
        {
            _winW = (int)(620 * _dpiScale);
            _winH = (int)(640 * _dpiScale);
            SetWindowPos(_hwnd, IntPtr.Zero, (screenW - _winW) / 2, (screenH - _winH) / 2, _winW, _winH, 0x0014);
        }

        _service = new SmtcLyricService(_hwnd);
        _service.Log("=== DesktopLyricsNative (NativeAOT) 启动 ===");

        _wmTaskbarCreated = RegisterWindowMessageW("TaskbarCreated");
        InitTrayIcon();

        if (!RegisterHotKey(_hwnd, HOTKEY_ID, MOD_CONTROL | MOD_ALT, VK_L))
            _service.Log("警告: 全局热键 Ctrl+Alt+L 注册失败");
        else
            _service.Log("全局热键 Ctrl+Alt+L 注册成功");

        _ = _service.InitAsync();
        SetTimer(_hwnd, (UIntPtr)TIMER_ID, TIMER_INTERVAL_MS, IntPtr.Zero);
        RenderAndPresent();

        while (GetMessageW(out var msg, IntPtr.Zero, 0, 0) > 0)
        {
            TranslateMessage(ref msg);
            DispatchMessageW(ref msg);
        }

        RemoveTrayIcon();
        KillTimer(_hwnd, (UIntPtr)TIMER_ID);
        UnregisterHotKey(_hwnd, HOTKEY_ID);
        ReleaseDib();
        _service.Dispose();
        GdiplusShutdown(_gdipToken);
    }

    private static IntPtr WndProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        if (_wmTaskbarCreated != 0 && msg == _wmTaskbarCreated)
        {
            AddTrayIcon();
            return IntPtr.Zero;
        }

        switch (msg)
        {
            case WM_TRAYICON:
                {
                    uint mouseMsg = (uint)(lParam.ToInt64() & 0xFFFF);
                    if (mouseMsg == WM_RBUTTONUP)
                    {
                        ShowTrayMenu();
                    }
                    else if (mouseMsg == WM_LBUTTONDBLCLK)
                    {
                        if (_isHidden)
                        {
                            _isHidden = false;
                            ShowWindow(_hwnd, SW_SHOWNA);
                        }
                        SetClickThrough(!_isClickThrough);
                    }
                    return IntPtr.Zero;
                }

            case WM_APP_STATE_CHANGED:
                _needsRedraw = true;
                return IntPtr.Zero;

            case WM_HOTKEY:
                if (wParam.ToInt32() == HOTKEY_ID)
                {
                    SetClickThrough(!_isClickThrough);
                }
                return IntPtr.Zero;

            case WM_TIMER:
                OnTimer();
                return IntPtr.Zero;

            case WM_MOUSEWHEEL:
                if (!_isClickThrough)
                {
                    short delta = (short)((wParam.ToInt64() >> 16) & 0xFFFF);
                    _fontScale = Math.Clamp(_fontScale + (delta > 0 ? 0.08f : -0.08f), 0.7f, 2.2f);
                    _cachedLayoutScale = -1;
                    _needsRedraw = true;
                    RenderAndPresent();
                }
                return IntPtr.Zero;

            case WM_MOUSEMOVE:
                if (_resizeMode != 0)
                {
                    GetCursorPos(out var pt);
                    int newW = _winW;
                    int newH = _winH;
                    if (_resizeMode == 1)
                        newH = Math.Max((int)(280 * _dpiScale), _resizeStartH + (pt.Y - _resizeStartPt.Y));
                    else if (_resizeMode == 2)
                        newW = Math.Max((int)(360 * _dpiScale), _resizeStartW + (pt.X - _resizeStartPt.X));

                    if (newW != _winW || newH != _winH)
                    {
                        _winW = newW;
                        _winH = newH;
                        _cachedLayoutWidth = -1;
                        _needsRedraw = true;
                        RenderAndPresent();
                    }
                    return IntPtr.Zero;
                }
                if (!_isClickThrough)
                {
                    int x = (short)(lParam.ToInt64() & 0xFFFF);
                    int y = (short)((lParam.ToInt64() >> 16) & 0xFFFF);
                    UpdateHoverCursor(x, y);
                }
                return IntPtr.Zero;

            case WM_LBUTTONDOWN:
                {
                    int x = (short)(lParam.ToInt64() & 0xFFFF);
                    int y = (short)((lParam.ToInt64() >> 16) & 0xFFFF);
                    if (HandleButtonClick(x, y))
                        return IntPtr.Zero;

                    if (!_isClickThrough)
                    {
                        int edge = (int)(12 * _dpiScale);
                        if (y >= _winH - edge)
                        {
                            _resizeMode = 1;
                            GetCursorPos(out _resizeStartPt);
                            _resizeStartW = _winW;
                            _resizeStartH = _winH;
                            SetCapture(hWnd);
                            return IntPtr.Zero;
                        }
                        if (x >= _winW - edge)
                        {
                            _resizeMode = 2;
                            GetCursorPos(out _resizeStartPt);
                            _resizeStartW = _winW;
                            _resizeStartH = _winH;
                            SetCapture(hWnd);
                            return IntPtr.Zero;
                        }

                        ReleaseCapture();
                        DefWindowProcW(hWnd, WM_NCLBUTTONDOWN, (IntPtr)HTCAPTION, IntPtr.Zero);
                    }
                    return IntPtr.Zero;
                }

            case WM_LBUTTONUP:
                if (_resizeMode != 0)
                {
                    _resizeMode = 0;
                    ReleaseCapture();
                }
                return IntPtr.Zero;

            case WM_DPICHANGED:
                {
                    uint newDpi = (uint)(wParam.ToInt64() & 0xFFFF);
                    _dpiScale = newDpi > 0 ? newDpi / 96.0f : 1.0f;
                    _cachedLayoutScale = -1;
                    _needsRedraw = true;
                    return IntPtr.Zero;
                }

            case WM_DESTROY:
                PostQuitMessage(0);
                return IntPtr.Zero;
        }
        return DefWindowProcW(hWnd, msg, wParam, lParam);
    }

    private static void UpdateHoverCursor(int x, int y)
    {
        int edge = (int)(12 * _dpiScale);
        if (y >= _winH - edge)
            SetCursor(LoadCursorW(IntPtr.Zero, IDC_SIZENS));
        else if (x >= _winW - edge)
            SetCursor(LoadCursorW(IntPtr.Zero, IDC_SIZEWE));
        else if (Hit(x, y, _btnLock) || Hit(x, y, _btnFontDown) || Hit(x, y, _btnFontUp) ||
                 Hit(x, y, _btnFontFamily) || Hit(x, y, _btnTheme) || Hit(x, y, _btnLog) || Hit(x, y, _btnClose) ||
                 Hit(x, y, _btnPrev) || Hit(x, y, _btnPlayPause) || Hit(x, y, _btnNext))
            SetCursor(LoadCursorW(IntPtr.Zero, IDC_HAND));
        else
            SetCursor(LoadCursorW(IntPtr.Zero, IDC_ARROW));
    }

    private static bool HandleButtonClick(int x, int y)
    {
        if (_isHoveringHeader)
        {
            if (Hit(x, y, _btnPrev)) { _ = _service?.PrevAsync(); return true; }
            if (Hit(x, y, _btnPlayPause)) { _ = _service?.TogglePlayPauseAsync(); return true; }
            if (Hit(x, y, _btnNext)) { _ = _service?.NextAsync(); return true; }
        }

        if (!_isClickThrough)
        {
            if (Hit(x, y, _btnLock)) { SetClickThrough(true); return true; }
            if (Hit(x, y, _btnFontDown))
            {
                _fontScale = Math.Clamp(_fontScale - 0.1f, 0.7f, 2.2f);
                _cachedLayoutScale = -1;
                _needsRedraw = true;
                RenderAndPresent();
                return true;
            }
            if (Hit(x, y, _btnFontUp))
            {
                _fontScale = Math.Clamp(_fontScale + 0.1f, 0.7f, 2.2f);
                _cachedLayoutScale = -1;
                _needsRedraw = true;
                RenderAndPresent();
                return true;
            }
            if (Hit(x, y, _btnFontFamily))
            {
                _fontIndex = (_fontIndex + 1) % BuiltInFonts.Length;
                _cachedLayoutScale = -1;
                _needsRedraw = true;
                RenderAndPresent();
                _service?.Log($"切换字体为: {BuiltInFonts[_fontIndex].Name}");
                return true;
            }
            if (Hit(x, y, _btnTheme))
            {
                _isDarkText = !_isDarkText;
                _needsRedraw = true;
                RenderAndPresent();
                return true;
            }
            if (Hit(x, y, _btnLog)) { _service?.OpenLogFile(); return true; }
            if (Hit(x, y, _btnClose)) { DestroyWindow(_hwnd); return true; }
        }
        return false;
    }

    private static bool Hit(int x, int y, RectF r)
        => r.Width > 0 && x >= r.X && x <= r.X + r.Width && y >= r.Y && y <= r.Y + r.Height;

    private static void SetClickThrough(bool enable)
    {
        _isClickThrough = enable;
        ApplyClickThroughStyle(enable && !_isHoveringHeader);
        _needsRedraw = true;
        RenderAndPresent();
        _service?.Log($"鼠标穿透状态切换为: {enable}");
    }

    private static void InitTrayIcon()
    {
        _trayIcon = CreateTrayIconHandle();
        AddTrayIcon();
    }

    private static void AddTrayIcon()
    {
        var nid = new NOTIFYICONDATAW
        {
            cbSize = (uint)Marshal.SizeOf<NOTIFYICONDATAW>(),
            hWnd = _hwnd,
            uID = TRAY_ICON_ID,
            uFlags = NIF_MESSAGE | NIF_ICON | NIF_TIP,
            uCallbackMessage = WM_TRAYICON,
            hIcon = _trayIcon
        };
        const string tip = "DesktopLyrics (双击切换锁定 / 右键菜单)";
        for (int i = 0; i < tip.Length && i < 127; i++)
            nid.szTip[i] = tip[i];

        Shell_NotifyIconW(NIM_ADD, ref nid);
    }

    private static void RemoveTrayIcon()
    {
        var nid = new NOTIFYICONDATAW
        {
            cbSize = (uint)Marshal.SizeOf<NOTIFYICONDATAW>(),
            hWnd = _hwnd,
            uID = TRAY_ICON_ID
        };
        Shell_NotifyIconW(NIM_DELETE, ref nid);
        if (_trayIcon != IntPtr.Zero)
        {
            DestroyIcon(_trayIcon);
            _trayIcon = IntPtr.Zero;
        }
    }

    private static IntPtr CreateTrayIconHandle()
    {
        const int size = 32;
        const int pixelFormat32bppArgb = 0x26200A;
        if (GdipCreateBitmapFromScan0(size, size, 0, pixelFormat32bppArgb, IntPtr.Zero, out var bmp) != 0)
            return IntPtr.Zero;

        IntPtr g = IntPtr.Zero;
        IntPtr bgBrush = IntPtr.Zero;
        IntPtr textBrush = IntPtr.Zero;
        IntPtr ff = IntPtr.Zero;
        IntPtr font = IntPtr.Zero;
        IntPtr fmt = IntPtr.Zero;
        IntPtr path = IntPtr.Zero;
        IntPtr hIcon = IntPtr.Zero;

        try
        {
            if (GdipGetImageGraphicsContext(bmp, out g) == 0)
            {
                GdipSetSmoothingMode(g, 4);
                GdipSetTextRenderingHint(g, 4);

                GdipCreateSolidFill(0xFF1DB954, out bgBrush);
                GdipCreatePath(0, out path);
                float d = 10f;
                GdipAddPathArc(path, 1, 1, d, d, 180, 90);
                GdipAddPathArc(path, size - 1 - d, 1, d, d, 270, 90);
                GdipAddPathArc(path, size - 1 - d, size - 1 - d, d, d, 0, 90);
                GdipAddPathArc(path, 1, size - 1 - d, d, d, 90, 90);
                GdipClosePathFigure(path);
                GdipFillPath(g, bgBrush, path);

                if (GdipCreateFontFamilyFromName("Microsoft YaHei", IntPtr.Zero, out ff) == 0 &&
                    GdipCreateFont(ff, 15f, 1, 2, out font) == 0 &&
                    GdipCreateStringFormat(0, 0, out fmt) == 0 &&
                    GdipCreateSolidFill(0xFFFFFFFF, out textBrush) == 0)
                {
                    GdipSetStringFormatAlign(fmt, 1);
                    GdipSetStringFormatLineAlign(fmt, 1);
                    var rect = new RectF(0, 1, size, size);
                    GdipDrawString(g, "词", 1, font, ref rect, fmt, textBrush);
                }

                GdipCreateHICONFromBitmap(bmp, out hIcon);
            }
        }
        finally
        {
            if (textBrush != IntPtr.Zero) GdipDeleteBrush(textBrush);
            if (fmt != IntPtr.Zero) GdipDeleteStringFormat(fmt);
            if (font != IntPtr.Zero) GdipDeleteFont(font);
            if (ff != IntPtr.Zero) GdipDeleteFontFamily(ff);
            if (path != IntPtr.Zero) GdipDeletePath(path);
            if (bgBrush != IntPtr.Zero) GdipDeleteBrush(bgBrush);
            if (g != IntPtr.Zero) GdipDeleteGraphics(g);
            GdipDisposeImage(bmp);
        }

        return hIcon;
    }

    private static void ShowTrayMenu()
    {
        IntPtr menu = CreatePopupMenu();
        if (menu == IntPtr.Zero) return;

        try
        {
            uint lockFlags = MF_STRING | (_isClickThrough ? MF_CHECKED : 0);
            uint visibleFlags = MF_STRING | (!_isHidden ? MF_CHECKED : 0);

            AppendMenuW(menu, lockFlags, (UIntPtr)IDM_TOGGLE_LOCK, _isClickThrough ? "解锁窗口 (Ctrl+Alt+L)" : "锁定穿透 (Ctrl+Alt+L)");
            AppendMenuW(menu, visibleFlags, (UIntPtr)IDM_TOGGLE_VISIBLE, _isHidden ? "显示歌词" : "隐藏歌词");
            AppendMenuW(menu, MF_SEPARATOR, UIntPtr.Zero, null);
            AppendMenuW(menu, MF_STRING, (UIntPtr)IDM_PREV, "上一曲");
            AppendMenuW(menu, MF_STRING, (UIntPtr)IDM_PLAY_PAUSE, "播放 / 暂停");
            AppendMenuW(menu, MF_STRING, (UIntPtr)IDM_NEXT, "下一曲");
            AppendMenuW(menu, MF_SEPARATOR, UIntPtr.Zero, null);
            AppendMenuW(menu, MF_STRING, (UIntPtr)IDM_TOGGLE_THEME, _isDarkText ? "切换浅色文字" : "切换深色文字");
            AppendMenuW(menu, MF_STRING, (UIntPtr)IDM_NEXT_FONT, $"切换字体 (当前: {BuiltInFonts[_fontIndex].Label})");
            AppendMenuW(menu, MF_STRING, (UIntPtr)IDM_OPEN_LOG, "打开运行日志");
            AppendMenuW(menu, MF_SEPARATOR, UIntPtr.Zero, null);
            AppendMenuW(menu, MF_STRING, (UIntPtr)IDM_EXIT, "退出");

            GetCursorPos(out var pt);
            SetForegroundWindow(_hwnd);
            uint cmd = TrackPopupMenuEx(menu, TPM_RIGHTBUTTON | TPM_RETURNCMD | TPM_NONOTIFY, pt.X, pt.Y, _hwnd, IntPtr.Zero);
            PostMessageW(_hwnd, 0, IntPtr.Zero, IntPtr.Zero);

            switch (cmd)
            {
                case IDM_TOGGLE_LOCK:
                    if (_isHidden)
                    {
                        _isHidden = false;
                        ShowWindow(_hwnd, SW_SHOWNA);
                    }
                    SetClickThrough(!_isClickThrough);
                    break;
                case IDM_TOGGLE_VISIBLE:
                    _isHidden = !_isHidden;
                    ShowWindow(_hwnd, _isHidden ? SW_HIDE : SW_SHOWNA);
                    break;
                case IDM_PREV:
                    _ = _service?.PrevAsync();
                    break;
                case IDM_PLAY_PAUSE:
                    _ = _service?.TogglePlayPauseAsync();
                    break;
                case IDM_NEXT:
                    _ = _service?.NextAsync();
                    break;
                case IDM_TOGGLE_THEME:
                    _isDarkText = !_isDarkText;
                    _needsRedraw = true;
                    RenderAndPresent();
                    break;
                case IDM_NEXT_FONT:
                    _fontIndex = (_fontIndex + 1) % BuiltInFonts.Length;
                    _cachedLayoutScale = -1;
                    _needsRedraw = true;
                    RenderAndPresent();
                    _service?.Log($"切换字体为: {BuiltInFonts[_fontIndex].Name}");
                    break;
                case IDM_OPEN_LOG:
                    _service?.OpenLogFile();
                    break;
                case IDM_EXIT:
                    DestroyWindow(_hwnd);
                    break;
            }
        }
        finally
        {
            DestroyMenu(menu);
        }
    }

    private static void ApplyClickThroughStyle(bool transparent)
    {
        int exStyle = GetWindowLongW(_hwnd, GWL_EXSTYLE) | WS_EX_LAYERED | WS_EX_TOPMOST | WS_EX_TOOLWINDOW;
        if (transparent)
            exStyle |= WS_EX_TRANSPARENT;
        else
            exStyle &= ~WS_EX_TRANSPARENT;
        SetWindowLongW(_hwnd, GWL_EXSTYLE, exStyle);
    }

    private static void OnTimer()
    {
        if (_service == null) return;

        // Check window & header hover via GetCursorPos (works even when click-through!)
        if (GetCursorPos(out var pt) && GetWindowRect(_hwnd, out var winRect))
        {
            bool overWindow = pt.X >= winRect.Left && pt.X <= winRect.Right &&
                              pt.Y >= winRect.Top && pt.Y <= winRect.Bottom;
            if (!_isClickThrough && overWindow != _isMouseOverWindow)
            {
                _isMouseOverWindow = overWindow;
                _needsRedraw = true;
            }

            float lx = pt.X - winRect.Left;
            float ly = pt.Y - winRect.Top;
            bool inside = lx >= _headerHoverRect.X - 16 * _dpiScale &&
                          lx <= _headerHoverRect.X + _headerHoverRect.Width + 16 * _dpiScale &&
                          ly >= _headerHoverRect.Y - 8 * _dpiScale &&
                          ly <= _headerHoverRect.Y + _headerHoverRect.Height + 6 * _dpiScale;

            if (inside != _isHoveringHeader)
            {
                _isHoveringHeader = inside;
                if (_isClickThrough)
                    ApplyClickThroughStyle(!inside);
                _needsRedraw = true;
            }
        }

        _service.GetSnapshot(out _, out _, out _, out _, out var pos, out var lyrics);

        if (!ReferenceEquals(lyrics, _cachedLyrics))
        {
            _cachedLyrics = lyrics;
            _cachedLayoutScale = -1;
            _activeIndex = -1;
            _currentScrollY = 0;
            _targetScrollY = 0;
            _needsRedraw = true;
        }

        if (lyrics.Count > 0)
        {
            int newIndex = -1;
            for (int i = 0; i < lyrics.Count; i++)
            {
                if (lyrics[i].Time <= pos)
                    newIndex = i;
                else
                    break;
            }

            if (newIndex != _activeIndex)
            {
                _activeIndex = newIndex;
                _needsRedraw = true;
            }
        }

        float diff = _targetScrollY - _currentScrollY;
        if (Math.Abs(diff) > 0.5f)
        {
            _currentScrollY += diff * 0.24f;
            _needsRedraw = true;
        }
        else if (Math.Abs(diff) > 0.01f)
        {
            _currentScrollY = _targetScrollY;
            _needsRedraw = true;
        }

        if (_needsRedraw)
        {
            _needsRedraw = false;
            RenderAndPresent();
        }
    }

    private static void EnsureDib(int w, int h)
    {
        if (_memDc != IntPtr.Zero && _dibW == w && _dibH == h)
            return;

        ReleaseDib();

        IntPtr screenDc = GetDC(IntPtr.Zero);
        _memDc = CreateCompatibleDC(screenDc);

        var bmi = new BITMAPINFO();
        bmi.bmiHeader.biSize = (uint)Marshal.SizeOf<BITMAPINFOHEADER>();
        bmi.bmiHeader.biWidth = w;
        bmi.bmiHeader.biHeight = -h; // top-down
        bmi.bmiHeader.biPlanes = 1;
        bmi.bmiHeader.biBitCount = 32;
        bmi.bmiHeader.biCompression = 0; // BI_RGB

        _dibBmp = CreateDIBSection(_memDc, ref bmi, 0, out void* bits, IntPtr.Zero, 0);
        _oldBmp = SelectObject(_memDc, _dibBmp);
        _dibBits = (uint*)bits;
        _dibW = w;
        _dibH = h;

        ReleaseDC(IntPtr.Zero, screenDc);
    }

    private static void ReleaseDib()
    {
        if (_memDc != IntPtr.Zero)
        {
            if (_oldBmp != IntPtr.Zero) SelectObject(_memDc, _oldBmp);
            if (_dibBmp != IntPtr.Zero) DeleteObject(_dibBmp);
            DeleteDC(_memDc);
            _memDc = IntPtr.Zero;
            _dibBmp = IntPtr.Zero;
            _oldBmp = IntPtr.Zero;
            _dibBits = null;
        }
    }

    private static void RenderAndPresent()
    {
        if (_service == null || _winW <= 0 || _winH <= 0) return;

        EnsureDib(_winW, _winH);
        if (_dibBits == null) return;

        new Span<uint>(_dibBits, _winW * _winH).Clear();

        _service.GetSnapshot(out var title, out var artist, out var statusMsg, out var isPlaying, out _, out var lyrics);

        if (GdipCreateFromHDC(_memDc, out IntPtr g) != 0) return;
        GdipSetSmoothingMode(g, 4); // AntiAlias
        GdipSetTextRenderingHint(g, 3); // AntiAlias (smoother CJK on transparent ARGB)

        float s = _dpiScale;
        float pad = 16 * s;

        string currentFontName = BuiltInFonts[_fontIndex].Name;
        if (GdipCreateFontFamilyFromName(currentFontName, IntPtr.Zero, out IntPtr fontFamily) != 0 || fontFamily == IntPtr.Zero)
        {
            GdipCreateFontFamilyFromName("Microsoft YaHei", IntPtr.Zero, out fontFamily);
        }
        GdipCreateFontFamilyFromName("Microsoft YaHei", IntPtr.Zero, out IntPtr uiFontFamily);
        GdipCreateStringFormat(0, 0, out IntPtr centerFmt);
        GdipSetStringFormatAlign(centerFmt, 1); // Center
        GdipSetStringFormatLineAlign(centerFmt, 1); // Center

        GdipCreateStringFormat(0, 0, out IntPtr topCenterFmt);
        GdipSetStringFormatAlign(topCenterFmt, 1); // Center
        GdipSetStringFormatLineAlign(topCenterFmt, 0); // Near (Top)

        // 1. Unlocked background + border + top control bar (auto-hide when mouse leaves window)
        float yCursor = 14 * s;
        if (!_isClickThrough && (_isMouseOverWindow || _resizeMode != 0))
        {
            FillRoundedRect(g, 6 * s, 6 * s, _winW - 12 * s, _winH - 12 * s, 12 * s, 0x28000000, 0x60FFFFFF, 1.0f * s);
            DrawControlBar(g, uiFontFamily != IntPtr.Zero ? uiFontFamily : fontFamily, centerFmt, s, ref yCursor);
        }
        else
        {
            _btnLock = _btnFontDown = _btnFontUp = _btnFontFamily = _btnTheme = _btnLog = _btnClose = default;
            yCursor += 36 * s;
        }

        // 2. Media controls (hover-revealed) + Title + Artist
        float headerTop = yCursor;
        float mediaBarH = 28 * s;
        if (_isHoveringHeader)
        {
            DrawMediaBar(g, uiFontFamily != IntPtr.Zero ? uiFontFamily : fontFamily, centerFmt, s, yCursor, isPlaying);
        }
        else
        {
            _btnPrev = _btnPlayPause = _btnNext = default;
        }
        yCursor += mediaBarH + 6 * s;

        float titleSize = 20f * _fontScale * s;
        float artistSize = 13.5f * _fontScale * s;

        GdipCreateFont(fontFamily, titleSize, 1 /* Bold */, 2 /* Pixel */, out IntPtr titleFont);
        GdipCreateFont(fontFamily, artistSize, 0 /* Regular */, 2 /* Pixel */, out IntPtr artistFont);

        uint titleColor = _isDarkText ? 0xFF222222 : 0xFFFFFFFF;
        uint artistColor = _isDarkText ? 0xFF666666 : 0xFFC8C8C8;
        uint haloColor = _isDarkText ? 0xB0FFFFFF : 0xB0000000;

        float textW = _winW - 2 * pad;
        float titleH = titleSize * 1.45f;
        float artistH = artistSize * 1.45f;

        DrawTextWithHalo(g, title, titleFont, new RectF(pad, yCursor, textW, titleH), topCenterFmt, titleColor, haloColor, s);
        yCursor += titleH;
        DrawTextWithHalo(g, artist, artistFont, new RectF(pad, yCursor, textW, artistH), topCenterFmt, artistColor, haloColor, s);
        yCursor += artistH + 10 * s;

        _headerHoverRect = new RectF((_winW - 240 * s) / 2f, headerTop, 240 * s, yCursor - headerTop);

        GdipDeleteFont(titleFont);
        GdipDeleteFont(artistFont);

        // 3. Lyric area
        float lyricTop = yCursor;
        float lyricBottom = _winH - 16 * s;
        float lyricH = Math.Max(60 * s, lyricBottom - lyricTop);

        float inactiveSize = 16f * _fontScale * s;
        float activeSize = 20f * _fontScale * s;
        GdipCreateFont(fontFamily, inactiveSize, 0, 2, out IntPtr inactiveFont);
        GdipCreateFont(fontFamily, activeSize, 1, 2, out IntPtr activeFont);

        if (lyrics.Count == 0)
        {
            if (!string.IsNullOrEmpty(statusMsg))
            {
                uint msgColor = _isDarkText ? 0xFF555555 : 0xFFDDDDDD;
                DrawTextWithHalo(g, statusMsg, inactiveFont, new RectF(pad, lyricTop + lyricH * 0.25f, textW, inactiveSize * 1.6f), topCenterFmt, msgColor, haloColor, s);
            }
        }
        else
        {
            EnsureLyricLayout(g, lyrics, inactiveFont, activeFont, textW, s);

            float topPadActual = Math.Max(20 * s, lyricH * 0.18f);
            if (_activeIndex >= 0 && _activeIndex < _lineOffsets.Count)
            {
                float lineCenterInContent = topPadActual + _lineOffsets[_activeIndex] + _lineHeights[_activeIndex] * 0.5f;
                _targetScrollY = Math.Max(0, lineCenterInContent - lyricH * 0.30f);
            }
            GdipSetClipRect(g, pad, lyricTop, textW, lyricH, 0);

            uint inactiveColor = _isDarkText ? 0xFF414141 : 0xFFEBEBEB;
            uint activeColor = 0xFFFF6A33;

            for (int i = 0; i < lyrics.Count; i++)
            {
                float ly = lyricTop + topPadActual + _lineOffsets[i] - _currentScrollY;
                float lh = _lineHeights[i];
                if (ly + lh < lyricTop || ly > lyricBottom) continue;

                bool isAct = i == _activeIndex;
                DrawTextWithHalo(
                    g,
                    lyrics[i].Text,
                    isAct ? activeFont : inactiveFont,
                    new RectF(pad, ly, textW, lh),
                    topCenterFmt,
                    isAct ? activeColor : inactiveColor,
                    haloColor,
                    s);
            }

            GdipResetClip(g);

            // Apply smooth top & bottom alpha fade directly to DIBSection pixels
            ApplyVerticalFade((int)lyricTop, (int)lyricBottom, _winW, _winH);
        }

        GdipDeleteFont(inactiveFont);
        GdipDeleteFont(activeFont);
        GdipDeleteStringFormat(centerFmt);
        GdipDeleteStringFormat(topCenterFmt);
        if (uiFontFamily != IntPtr.Zero) GdipDeleteFontFamily(uiFontFamily);
        if (fontFamily != IntPtr.Zero) GdipDeleteFontFamily(fontFamily);
        GdipDeleteGraphics(g);

        // Present layered window
        GetWindowRect(_hwnd, out var rect);
        var dstPt = new POINT { X = rect.Left, Y = rect.Top };
        var size = new SIZE { CX = _winW, CY = _winH };
        var srcPt = new POINT { X = 0, Y = 0 };
        var blend = new BLENDFUNCTION
        {
            BlendOp = AC_SRC_OVER,
            BlendFlags = 0,
            SourceConstantAlpha = 255,
            AlphaFormat = AC_SRC_ALPHA
        };

        IntPtr screenDc = GetDC(IntPtr.Zero);
        UpdateLayeredWindow(_hwnd, screenDc, ref dstPt, ref size, _memDc, ref srcPt, 0, ref blend, ULW_ALPHA);
        ReleaseDC(IntPtr.Zero, screenDc);
    }

    private static void EnsureLyricLayout(IntPtr g, IReadOnlyList<SmtcLyricService.LyricLine> lyrics, IntPtr inactiveFont, IntPtr activeFont, float textW, float s)
    {
        if (Math.Abs(_cachedLayoutScale - _fontScale) < 0.001f && _cachedLayoutWidth == (int)textW && _lineHeights.Count == lyrics.Count)
            return;

        _cachedLayoutScale = _fontScale;
        _cachedLayoutWidth = (int)textW;
        _lineHeights = new List<float>(lyrics.Count);
        _lineOffsets = new List<float>(lyrics.Count);

        GdipCreateStringFormat(0, 0, out IntPtr measureFmt);
        GdipSetStringFormatAlign(measureFmt, 1);

        float y = 0;
        float gap = 10 * s;
        var layoutRect = new RectF(0, 0, textW, 1000 * s);

        for (int i = 0; i < lyrics.Count; i++)
        {
            // Measure with activeFont so active line expansion never clips
            GdipMeasureString(g, lyrics[i].Text, lyrics[i].Text.Length, activeFont, ref layoutRect, measureFmt, out var box, out _, out _);
            float h = Math.Max(22 * _fontScale * s, box.Height + 4 * s);
            _lineOffsets.Add(y);
            _lineHeights.Add(h);
            y += h + gap;
        }

        GdipDeleteStringFormat(measureFmt);
    }

    private static void ApplyVerticalFade(int topY, int bottomY, int width, int height)
    {
        int yStart = Math.Clamp(topY, 0, height);
        int yEnd = Math.Clamp(bottomY, 0, height);
        int areaH = yEnd - yStart;
        if (areaH <= 10) return;

        int topFadeH = Math.Max(1, (int)(areaH * 0.15f));
        int bottomFadeH = Math.Max(1, (int)(areaH * 0.22f));

        for (int y = yStart; y < yStart + topFadeH && y < yEnd; y++)
        {
            float factor = (y - yStart) / (float)topFadeH;
            ScaleRowAlpha(y, width, factor);
        }

        for (int y = yEnd - bottomFadeH; y < yEnd; y++)
        {
            if (y < yStart) continue;
            float factor = (yEnd - y) / (float)bottomFadeH;
            ScaleRowAlpha(y, width, factor);
        }
    }

    private static void ScaleRowAlpha(int y, int width, float factor)
    {
        if (factor >= 0.999f) return;
        uint* row = _dibBits + y * width;
        uint scale = (uint)(Math.Clamp(factor, 0f, 1f) * 256f);
        for (int x = 0; x < width; x++)
        {
            uint px = row[x];
            if (px == 0) continue;
            uint a = (((px >> 24) & 0xFF) * scale) >> 8;
            uint r = (((px >> 16) & 0xFF) * scale) >> 8;
            uint g = (((px >> 8) & 0xFF) * scale) >> 8;
            uint b = ((px & 0xFF) * scale) >> 8;
            row[x] = (a << 24) | (r << 16) | (g << 8) | b;
        }
    }

    private static void DrawControlBar(IntPtr g, IntPtr fontFamily, IntPtr centerFmt, float s, ref float yCursor)
    {
        float barW = Math.Min(_winW - 24 * s, 496 * s);
        float barH = 28 * s;
        float barX = (_winW - barW) / 2f;
        float barY = yCursor;

        FillRoundedRect(g, barX, barY, barW, barH, 8 * s, 0xCC222222, 0, 0);

        GdipCreateFont(fontFamily, 11 * s, 0, 2, out IntPtr btnFont);

        float x = barX + 8 * s;
        DrawText(g, "拖动", btnFont, new RectF(x, barY, 30 * s, barH), centerFmt, 0xFFCCCCCC);
        x += 34 * s;

        _btnLock = new RectF(x, barY + 3 * s, 138 * s, barH - 6 * s);
        FillRoundedRect(g, _btnLock.X, _btnLock.Y, _btnLock.Width, _btnLock.Height, 5 * s, 0xFFFF6A33, 0, 0);
        DrawText(g, "🔒 锁定 (Ctrl+Alt+L)", btnFont, _btnLock, centerFmt, 0xFFFFFFFF);
        x += _btnLock.Width + 6 * s;

        _btnFontDown = DrawPillBtn(g, btnFont, centerFmt, x, barY + 3 * s, 28 * s, barH - 6 * s, "A-", 0xFF444444, s);
        x += 32 * s;
        _btnFontUp = DrawPillBtn(g, btnFont, centerFmt, x, barY + 3 * s, 28 * s, barH - 6 * s, "A+", 0xFF444444, s);
        x += 32 * s;
        _btnFontFamily = DrawPillBtn(g, btnFont, centerFmt, x, barY + 3 * s, 68 * s, barH - 6 * s, $"字:{BuiltInFonts[_fontIndex].Label}", 0xFF444444, s);
        x += 72 * s;
        _btnTheme = DrawPillBtn(g, btnFont, centerFmt, x, barY + 3 * s, 40 * s, barH - 6 * s, "换色", 0xFF444444, s);
        x += 44 * s;
        _btnLog = DrawPillBtn(g, btnFont, centerFmt, x, barY + 3 * s, 40 * s, barH - 6 * s, "日志", 0xFF444444, s);
        x += 44 * s;
        _btnClose = DrawPillBtn(g, btnFont, centerFmt, x, barY + 3 * s, 26 * s, barH - 6 * s, "✕", 0xFF444444, s);

        GdipDeleteFont(btnFont);
        yCursor += barH + 8 * s;
    }

    private static void DrawMediaBar(IntPtr g, IntPtr fontFamily, IntPtr centerFmt, float s, float y, bool isPlaying)
    {
        float barW = 114 * s;
        float barH = 28 * s;
        float barX = (_winW - barW) / 2f;

        FillRoundedRect(g, barX, y, barW, barH, 14 * s, 0xC0222222, 0, 0);
        GdipCreateFont(fontFamily, 13 * s, 0, 2, out IntPtr iconFont);

        _btnPrev = new RectF(barX + 6 * s, y, 32 * s, barH);
        _btnPlayPause = new RectF(barX + 41 * s, y, 32 * s, barH);
        _btnNext = new RectF(barX + 76 * s, y, 32 * s, barH);

        DrawText(g, "⏮", iconFont, _btnPrev, centerFmt, 0xFFFFFFFF);
        DrawText(g, isPlaying ? "⏸" : "▶", iconFont, _btnPlayPause, centerFmt, 0xFFFF6A33);
        DrawText(g, "⏭", iconFont, _btnNext, centerFmt, 0xFFFFFFFF);

        GdipDeleteFont(iconFont);
    }

    private static RectF DrawPillBtn(IntPtr g, IntPtr font, IntPtr fmt, float x, float y, float w, float h, string text, uint bgColor, float s)
    {
        var rect = new RectF(x, y, w, h);
        FillRoundedRect(g, x, y, w, h, 4 * s, bgColor, 0, 0);
        DrawText(g, text, font, rect, fmt, 0xFFFFFFFF);
        return rect;
    }

    private static void DrawTextWithHalo(IntPtr g, string text, IntPtr font, RectF rect, IntPtr fmt, uint color, uint haloColor, float s)
    {
        float d = Math.Max(1.0f, 1.0f * s);
        var shadowRect = new RectF(rect.X + d, rect.Y + d, rect.Width, rect.Height);
        DrawText(g, text, font, shadowRect, fmt, haloColor);
        DrawText(g, text, font, rect, fmt, color);
    }

    private static void DrawText(IntPtr g, string text, IntPtr font, RectF rect, IntPtr fmt, uint color)
    {
        GdipCreateSolidFill(color, out IntPtr brush);
        GdipDrawString(g, text, text.Length, font, ref rect, fmt, brush);
        GdipDeleteBrush(brush);
    }

    private static void FillRoundedRect(IntPtr g, float x, float y, float w, float h, float r, uint fillColor, uint borderColor, float borderWidth)
    {
        float d = r * 2;
        GdipCreatePath(0, out IntPtr path);
        GdipAddPathArc(path, x, y, d, d, 180, 90);
        GdipAddPathArc(path, x + w - d, y, d, d, 270, 90);
        GdipAddPathArc(path, x + w - d, y + h - d, d, d, 0, 90);
        GdipAddPathArc(path, x, y + h - d, d, d, 90, 90);
        GdipClosePathFigure(path);

        if (fillColor != 0)
        {
            GdipCreateSolidFill(fillColor, out IntPtr brush);
            GdipFillPath(g, brush, path);
            GdipDeleteBrush(brush);
        }

        if (borderColor != 0 && borderWidth > 0)
        {
            GdipCreatePen1(borderColor, borderWidth, 2, out IntPtr pen);
            GdipDrawPath(g, pen, path);
            GdipDeletePen(pen);
        }

        GdipDeletePath(path);
    }
}
