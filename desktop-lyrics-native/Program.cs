using System.IO;
using System.Runtime.InteropServices;
using static DesktopLyricsNative.DxInterop;
using static DesktopLyricsNative.NativeMethods;

namespace DesktopLyricsNative;

internal static unsafe class Program
{
    private const int HOTKEY_ID = 9001;
    private const uint TIMER_ID = 1;
    private const uint TRAY_ICON_ID = 1001;

    private const uint WM_KEYDOWN = 0x0100;
    private const uint WM_WTSSESSION_CHANGE = 0x02B1;
    private const int WTS_SESSION_LOCK = 0x7;
    private const int VK_ESCAPE = 0x1B;
    private const int VK_CONTROL = 0x11;

    private const uint ES_CONTINUOUS = 0x80000000;
    private const uint ES_DISPLAY_REQUIRED = 0x00000002;

    private const uint IDM_TOGGLE_LOCK = 1;
    private const uint IDM_TOGGLE_VISIBLE = 2;
    private const uint IDM_TOGGLE_SLIDESHOW = 3;
    private const uint IDM_SETTINGS = 4;
    private const uint IDM_PREV = 5;
    private const uint IDM_PLAY_PAUSE = 6;
    private const uint IDM_NEXT = 7;
    private const uint IDM_TOGGLE_THEME = 8;
    private const uint IDM_NEXT_FONT = 9;
    private const uint IDM_OPEN_LOG = 10;
    private const uint IDM_EXIT = 11;

    private static readonly WndProcDelegate _wndProcDelegate = WndProc;
    private static readonly D2DRenderer _d2d = new();
    private static readonly Random _rng = new();
    private static readonly List<SlideshowMirrorWnd> _mirrors = new();

    private static IntPtr _hwnd;
    private static IntPtr _trayIcon;
    private static uint _wmTaskbarCreated;
    private static bool _isHidden;
    private static bool _isHotkeyRegistered;
    private static SmtcLyricService? _service;
    private static AppSettings _settings = new();

    // Window state (in physical pixels)
    private static int _winW = 620;
    private static int _winH = 640;
    private static float _dpiScale = 1.0f;
    private static RECT _savedFloatRect;
    private static bool _savedClickThrough;
    private static bool _savedDarkText;

    // UI state
    private static bool _isClickThrough;
    private static bool _isHoveringHeader;
    private static long _headerLeaveTick;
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
    private static int _cachedLayoutFontIdx = -1;

    // DirectWrite cached formats
    private static IntPtr _fmtUi, _fmtTitle, _fmtArtist, _fmtLyric, _fmtLyricActive, _fmtCtrl;
    private static int _fmtFontIdx = -1;
    private static float _fmtScale = -1f;
    private static float _fmtDpi = -1f;

    // Float window drag-resize state
    private static int _resizeMode; // 0=none, 1=bottom, 2=right
    private static POINT _resizeStartPt;
    private static int _resizeStartW;
    private static int _resizeStartH;

    // Slideshow state
    private static bool _isSlideshowMode;
    private static List<string> _slideshowFiles = new();
    private static int _slideIdx = -1;
    private static IntPtr _bmpCur, _bmpPrev;
    private static int _bmpCurW, _bmpCurH, _bmpPrevW, _bmpPrevH;
    private static long _slideStartTick, _slideFadeTick, _slideshowModeStartTick;
    private static bool _kbZoomIn = true;
    private static float _kbStartX, _kbEndX, _kbStartY, _kbEndY;
    private static float _prevKbScale = 1.08f, _prevKbShiftX, _prevKbShiftY;

    // Slideshow Ctrl-drag / Ctrl-resize lyrics box state
    private static int _lyricsActionMode; // 0=none, 1=drag, 2=resizeRight, 3=resizeBottom, 4=resizeCorner
    private static POINT _lyricsActionStartPt;
    private static float _lyricsActionStartX, _lyricsActionStartY, _lyricsActionStartW, _lyricsActionStartH;

    // Button hit rects (in window-local physical pixels)
    private static RectF _btnLock, _btnFontDown, _btnFontUp, _btnFontFamily, _btnTheme, _btnSlideshow, _btnSettings, _btnLog, _btnClose;
    private static RectF _btnPrev, _btnPlayPause, _btnNext;
    private static RectF _headerHoverRect;
    private static RectF _lyricsBoxRect, _lyricsRightEdgeRect, _lyricsBottomEdgeRect, _lyricsCornerRect;

    [STAThread]
    static void Main()
    {
        SetProcessDpiAwarenessContext(DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2);
        _settings = AppSettings.Load();
        _fontScale = Math.Clamp((float)_settings.FontScale, 0.7f, 2.2f);
        _fontIndex = Math.Clamp(_settings.FontIndex, 0, BuiltInFonts.Length - 1);
        _isDarkText = _settings.IsDarkText;

        IntPtr hInstance = GetModuleHandleW(null);
        const string className = "DesktopLyricsNativeD2DWnd";

        var wc = new WNDCLASSEXW
        {
            cbSize = (uint)Marshal.SizeOf<WNDCLASSEXW>(),
            lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_wndProcDelegate),
            hInstance = hInstance,
            hCursor = LoadCursorW(IntPtr.Zero, IDC_ARROW),
            lpszClassName = className
        };
        RegisterClassExW(ref wc);

        RestoreInitialPlacement(out int initX, out int initY);

        _hwnd = CreateWindowExW(
            WS_EX_NOREDIRECTIONBITMAP | WS_EX_TOPMOST | WS_EX_TOOLWINDOW,
            className,
            "DesktopLyrics",
            WS_POPUP | WS_VISIBLE,
            initX, initY, _winW, _winH,
            IntPtr.Zero, IntPtr.Zero, hInstance, IntPtr.Zero);

        if (_hwnd == IntPtr.Zero) return;

        uint dpi = GetDpiForWindow(_hwnd);
        _dpiScale = dpi > 0 ? dpi / 96.0f : 1.0f;

        _service = new SmtcLyricService(_hwnd);
        if (!_d2d.Initialize(_hwnd, _winW, _winH))
        {
            _service.Log($"D2D 初始化失败: {_d2d.LastError}");
            DestroyWindow(_hwnd);
            return;
        }

        _service.Log("=== DesktopLyricsNative (Direct2D + DirectWrite + DirectComposition) 启动 ===");

        _wmTaskbarCreated = RegisterWindowMessageW("TaskbarCreated");
        InitTrayIcon();
        WTSRegisterSessionNotification(_hwnd, 0);
        ApplyHotkeySetting();

        _ = _service.InitAsync();
        SetTimer(_hwnd, (UIntPtr)TIMER_ID, 33, IntPtr.Zero);
        RenderFrame();

        while (GetMessageW(out var msg, IntPtr.Zero, 0, 0) > 0)
        {
            TranslateMessage(ref msg);
            DispatchMessageW(ref msg);
        }

        if (_isSlideshowMode)
            SetThreadExecutionState(ES_CONTINUOUS);
        CloseMirrors();
        ReleaseSlideBitmaps();
        ReleaseTextFormats();
        WTSUnRegisterSessionNotification(_hwnd);
        RemoveTrayIcon();
        KillTimer(_hwnd, (UIntPtr)TIMER_ID);
        if (_isHotkeyRegistered) UnregisterHotKey(_hwnd, HOTKEY_ID);
        _service.Dispose();
        _d2d.Dispose();
    }

    private static void RestoreInitialPlacement(out int initX, out int initY)
    {
        int screenW = GetSystemMetrics(SM_CXSCREEN);
        int screenH = GetSystemMetrics(SM_CYSCREEN);
        float primaryDpi = GetSystemMetrics(SM_CXSCREEN) > 0 ? 1.0f : 1.0f;

        // AppSettings stores WPF DIPs; convert roughly on primary or clamp safely
        if (_settings.WindowWidth is >= 360 and <= 3840)
            _winW = (int)_settings.WindowWidth.Value;
        if (_settings.WindowHeight is >= 280 and <= 2160)
            _winH = (int)_settings.WindowHeight.Value;

        initX = (screenW - _winW) / 2;
        initY = (screenH - _winH) / 2;

        if (_settings.WindowLeft is double l && _settings.WindowTop is double t)
        {
            var monitors = ScreenHelper.GetAllMonitors();
            int candX = (int)l;
            int candY = (int)t;
            bool visible = monitors.Any(m =>
            {
                int ix1 = Math.Max(m.Left, candX);
                int iy1 = Math.Max(m.Top, candY);
                int ix2 = Math.Min(m.Left + m.Width, candX + _winW);
                int iy2 = Math.Min(m.Top + m.Height, candY + _winH);
                return (ix2 - ix1) >= 80 && (iy2 - iy1) >= 80;
            });
            if (visible)
            {
                initX = candX;
                initY = candY;
            }
        }
        _ = primaryDpi;
    }

    private static void SaveFloatPlacement()
    {
        if (_isSlideshowMode) return;
        if (GetWindowRect(_hwnd, out var rc))
        {
            _settings.WindowLeft = rc.Left;
            _settings.WindowTop = rc.Top;
            _settings.WindowWidth = rc.Right - rc.Left;
            _settings.WindowHeight = rc.Bottom - rc.Top;
            _settings.Save();
        }
    }

    private static void ApplyHotkeySetting()
    {
        if (_settings.EnableGlobalHotkey && !_isHotkeyRegistered)
        {
            if (RegisterHotKey(_hwnd, HOTKEY_ID, MOD_CONTROL | MOD_ALT, VK_L))
            {
                _isHotkeyRegistered = true;
                _service?.Log("全局热键 Ctrl+Alt+L 注册成功");
            }
            else
            {
                _service?.Log("警告: 全局热键 Ctrl+Alt+L 注册失败");
            }
        }
        else if (!_settings.EnableGlobalHotkey && _isHotkeyRegistered)
        {
            UnregisterHotKey(_hwnd, HOTKEY_ID);
            _isHotkeyRegistered = false;
            _service?.Log("已关闭全局热键 Ctrl+Alt+L");
        }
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
                    if (mouseMsg == WM_RBUTTONUP) ShowTrayMenu();
                    else if (mouseMsg == WM_LBUTTONDBLCLK)
                    {
                        if (_isHidden) { _isHidden = false; ShowWindow(_hwnd, SW_SHOWNA); }
                        if (_isSlideshowMode) ExitSlideshowMode();
                        else SetClickThrough(!_isClickThrough);
                    }
                    return IntPtr.Zero;
                }

            case WM_WTSSESSION_CHANGE:
                if (wParam.ToInt32() == WTS_SESSION_LOCK && _settings.ExitSlideshowOnLock && _isSlideshowMode)
                {
                    _service?.Log("检测到系统锁屏，自动退出沉浸轮播模式");
                    ExitSlideshowMode();
                }
                return IntPtr.Zero;

            case WM_KEYDOWN:
                if (_isSlideshowMode && wParam.ToInt64() == VK_ESCAPE)
                {
                    ExitSlideshowMode();
                    return IntPtr.Zero;
                }
                return IntPtr.Zero;

            case WM_APP_STATE_CHANGED:
                _needsRedraw = true;
                return IntPtr.Zero;

            case WM_HOTKEY:
                if (wParam.ToInt32() == HOTKEY_ID)
                {
                    if (_isSlideshowMode) ExitSlideshowMode();
                    else SetClickThrough(!_isClickThrough);
                }
                return IntPtr.Zero;

            case WM_TIMER:
                OnTimer();
                return IntPtr.Zero;

            case WM_MOUSEWHEEL:
                if (!_isClickThrough && (!_isSlideshowMode || IsCtrlPressed()))
                {
                    short delta = (short)((wParam.ToInt64() >> 16) & 0xFFFF);
                    _fontScale = Math.Clamp(_fontScale + (delta > 0 ? 0.08f : -0.08f), 0.7f, 2.2f);
                    _settings.FontScale = Math.Round(_fontScale, 2);
                    _settings.Save();
                    _cachedLayoutScale = -1;
                    _needsRedraw = true;
                    RenderFrame();
                }
                return IntPtr.Zero;

            case WM_MOUSEMOVE:
                {
                    int x = (short)(lParam.ToInt64() & 0xFFFF);
                    int y = (short)((lParam.ToInt64() >> 16) & 0xFFFF);
                    if (_lyricsActionMode != 0 && _isSlideshowMode)
                    {
                        GetCursorPos(out var pt);
                        int dx = pt.X - _lyricsActionStartPt.X;
                        int dy = pt.Y - _lyricsActionStartPt.Y;
                        if (_lyricsActionMode == 1)
                        {
                            _settings.SlideshowLyricsOffsetX = _lyricsActionStartX + dx;
                            _settings.SlideshowLyricsOffsetY = _lyricsActionStartY + dy;
                        }
                        else
                        {
                            if (_lyricsActionMode is 2 or 4)
                                _settings.SlideshowLyricsWidth = Math.Clamp(_lyricsActionStartW + dx, 280, Math.Max(400, _winW - 40));
                            if (_lyricsActionMode is 3 or 4)
                                _settings.SlideshowLyricsHeight = Math.Clamp(_lyricsActionStartH + dy, 160, Math.Max(240, _winH - 120));
                            _cachedLayoutWidth = -1;
                        }
                        _needsRedraw = true;
                        return IntPtr.Zero;
                    }
                    if (_resizeMode != 0)
                    {
                        GetCursorPos(out var pt);
                        int newW = _winW, newH = _winH;
                        if (_resizeMode == 1) newH = Math.Max((int)(280 * _dpiScale), _resizeStartH + (pt.Y - _resizeStartPt.Y));
                        else if (_resizeMode == 2) newW = Math.Max((int)(360 * _dpiScale), _resizeStartW + (pt.X - _resizeStartPt.X));
                        if (newW != _winW || newH != _winH)
                        {
                            _winW = newW; _winH = newH;
                            SetWindowPos(_hwnd, IntPtr.Zero, 0, 0, _winW, _winH, 0x0016 /* NOMOVE|NOZORDER|NOACTIVATE */);
                            _d2d.Resize(_winW, _winH);
                            _cachedLayoutWidth = -1;
                            _needsRedraw = true;
                            RenderFrame();
                        }
                        return IntPtr.Zero;
                    }
                    if (!_isClickThrough) UpdateHoverCursor(x, y);
                    return IntPtr.Zero;
                }

            case WM_LBUTTONDOWN:
                {
                    int x = (short)(lParam.ToInt64() & 0xFFFF);
                    int y = (short)((lParam.ToInt64() >> 16) & 0xFFFF);
                    if (HandleButtonClick(x, y)) return IntPtr.Zero;

                    if (_isSlideshowMode && IsCtrlPressed())
                    {
                        GetCursorPos(out _lyricsActionStartPt);
                        _lyricsActionStartX = (float)_settings.SlideshowLyricsOffsetX;
                        _lyricsActionStartY = (float)_settings.SlideshowLyricsOffsetY;
                        _lyricsActionStartW = (float)_settings.SlideshowLyricsWidth;
                        _lyricsActionStartH = (float)_settings.SlideshowLyricsHeight;

                        if (Hit(x, y, _lyricsCornerRect)) _lyricsActionMode = 4;
                        else if (Hit(x, y, _lyricsRightEdgeRect)) _lyricsActionMode = 2;
                        else if (Hit(x, y, _lyricsBottomEdgeRect)) _lyricsActionMode = 3;
                        else if (Hit(x, y, _lyricsBoxRect)) _lyricsActionMode = 1;

                        if (_lyricsActionMode != 0)
                        {
                            SetCapture(hWnd);
                            return IntPtr.Zero;
                        }
                    }

                    if (!_isSlideshowMode && !_isClickThrough)
                    {
                        int edge = (int)(12 * _dpiScale);
                        if (y >= _winH - edge)
                        {
                            _resizeMode = 1;
                            GetCursorPos(out _resizeStartPt);
                            _resizeStartW = _winW; _resizeStartH = _winH;
                            SetCapture(hWnd);
                            return IntPtr.Zero;
                        }
                        if (x >= _winW - edge)
                        {
                            _resizeMode = 2;
                            GetCursorPos(out _resizeStartPt);
                            _resizeStartW = _winW; _resizeStartH = _winH;
                            SetCapture(hWnd);
                            return IntPtr.Zero;
                        }

                        ReleaseCapture();
                        DefWindowProcW(hWnd, WM_NCLBUTTONDOWN, (IntPtr)HTCAPTION, IntPtr.Zero);
                        SaveFloatPlacement();
                    }
                    return IntPtr.Zero;
                }

            case WM_LBUTTONUP:
                if (_lyricsActionMode != 0)
                {
                    _lyricsActionMode = 0;
                    ReleaseCapture();
                    _settings.Save();
                    return IntPtr.Zero;
                }
                if (_resizeMode != 0)
                {
                    _resizeMode = 0;
                    ReleaseCapture();
                    SaveFloatPlacement();
                    return IntPtr.Zero;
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
                SaveFloatPlacement();
                PostQuitMessage(0);
                return IntPtr.Zero;
        }
        return DefWindowProcW(hWnd, msg, wParam, lParam);
    }

    private static bool IsCtrlPressed() => (GetAsyncKeyState(VK_CONTROL) & 0x8000) != 0;

    private static void UpdateHoverCursor(int x, int y)
    {
        if (_isSlideshowMode)
        {
            if (IsCtrlPressed())
            {
                if (Hit(x, y, _lyricsCornerRect)) { SetCursor(LoadCursorW(IntPtr.Zero, new IntPtr(32642 /* IDC_SIZENWSE */))); return; }
                if (Hit(x, y, _lyricsRightEdgeRect)) { SetCursor(LoadCursorW(IntPtr.Zero, IDC_SIZEWE)); return; }
                if (Hit(x, y, _lyricsBottomEdgeRect)) { SetCursor(LoadCursorW(IntPtr.Zero, IDC_SIZENS)); return; }
                if (Hit(x, y, _lyricsBoxRect)) { SetCursor(LoadCursorW(IntPtr.Zero, new IntPtr(32646 /* IDC_SIZEALL */))); return; }
            }
            if (_isHoveringHeader && (Hit(x, y, _btnPrev) || Hit(x, y, _btnPlayPause) || Hit(x, y, _btnNext)))
                SetCursor(LoadCursorW(IntPtr.Zero, IDC_HAND));
            else
                SetCursor(LoadCursorW(IntPtr.Zero, IDC_ARROW));
            return;
        }

        int edge = (int)(12 * _dpiScale);
        if (y >= _winH - edge) SetCursor(LoadCursorW(IntPtr.Zero, IDC_SIZENS));
        else if (x >= _winW - edge) SetCursor(LoadCursorW(IntPtr.Zero, IDC_SIZEWE));
        else if (Hit(x, y, _btnLock) || Hit(x, y, _btnFontDown) || Hit(x, y, _btnFontUp) ||
                 Hit(x, y, _btnFontFamily) || Hit(x, y, _btnTheme) || Hit(x, y, _btnSlideshow) ||
                 Hit(x, y, _btnSettings) || Hit(x, y, _btnLog) || Hit(x, y, _btnClose) ||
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

        if (!_isSlideshowMode && !_isClickThrough)
        {
            if (Hit(x, y, _btnLock)) { SetClickThrough(true); return true; }
            if (Hit(x, y, _btnFontDown)) { AdjustFontScale(-0.1f); return true; }
            if (Hit(x, y, _btnFontUp)) { AdjustFontScale(0.1f); return true; }
            if (Hit(x, y, _btnFontFamily)) { CycleFontFamily(); return true; }
            if (Hit(x, y, _btnTheme)) { ToggleTheme(); return true; }
            if (Hit(x, y, _btnSlideshow)) { EnterSlideshowMode(); return true; }
            if (Hit(x, y, _btnSettings)) { OpenSettings(); return true; }
            if (Hit(x, y, _btnLog)) { _service?.OpenLogFile(); return true; }
            if (Hit(x, y, _btnClose)) { DestroyWindow(_hwnd); return true; }
        }
        return false;
    }

    private static void AdjustFontScale(float delta)
    {
        _fontScale = Math.Clamp(_fontScale + delta, 0.7f, 2.2f);
        _settings.FontScale = Math.Round(_fontScale, 2);
        _settings.Save();
        _cachedLayoutScale = -1;
        _needsRedraw = true;
        RenderFrame();
    }

    private static void CycleFontFamily()
    {
        _fontIndex = (_fontIndex + 1) % BuiltInFonts.Length;
        _settings.FontIndex = _fontIndex;
        _settings.Save();
        _cachedLayoutFontIdx = -1;
        _needsRedraw = true;
        RenderFrame();
        _service?.Log($"切换字体为: {BuiltInFonts[_fontIndex].Name}");
    }

    private static void ToggleTheme()
    {
        _isDarkText = !_isDarkText;
        _settings.IsDarkText = _isDarkText;
        _settings.Save();
        _needsRedraw = true;
        RenderFrame();
    }

    private static void OpenSettings()
    {
        var (saved, startSlideshow) = SettingsDialog.Show(_hwnd, _settings, () =>
        {
            if (!_isSlideshowMode)
            {
                int sx = GetSystemMetrics(SM_CXSCREEN);
                int sy = GetSystemMetrics(SM_CYSCREEN);
                _winW = 620; _winH = 640;
                SetWindowPos(_hwnd, IntPtr.Zero, (sx - _winW) / 2, (sy - _winH) / 2, _winW, _winH, 0x0014);
                _d2d.Resize(_winW, _winH);
                _cachedLayoutWidth = -1;
                _needsRedraw = true;
                RenderFrame();
            }
        });

        if (saved)
        {
            ApplyHotkeySetting();
            if (_isSlideshowMode)
            {
                LoadSlideshowFiles();
                _cachedLayoutWidth = -1;
                SetThreadExecutionState(_settings.PreventSleepInSlideshow ? ES_CONTINUOUS | ES_DISPLAY_REQUIRED : ES_CONTINUOUS);
                foreach (var m in _mirrors) m.SetFiles(_slideshowFiles);
                _needsRedraw = true;
            }
            else if (startSlideshow)
            {
                EnterSlideshowMode();
            }
        }
    }

    private static bool Hit(int x, int y, RectF r)
        => r.Width > 0 && x >= r.X && x <= r.X + r.Width && y >= r.Y && y <= r.Y + r.Height;

    private static void SetClickThrough(bool enable)
    {
        if (enable && _isSlideshowMode)
        {
            _service?.Log("沉浸轮播模式下不支持锁定穿透，已忽略");
            return;
        }
        _isClickThrough = enable;
        ApplyClickThroughStyle(enable && !_isHoveringHeader);
        _needsRedraw = true;
        RenderFrame();
        _service?.Log($"鼠标穿透状态切换为: {enable}");
    }

    private static void ApplyClickThroughStyle(bool transparent)
    {
        int exStyle = GetWindowLongW(_hwnd, GWL_EXSTYLE) | WS_EX_NOREDIRECTIONBITMAP | WS_EX_TOPMOST | WS_EX_TOOLWINDOW;
        if (transparent) exStyle |= WS_EX_TRANSPARENT;
        else exStyle &= ~WS_EX_TRANSPARENT;
        SetWindowLongW(_hwnd, GWL_EXSTYLE, exStyle);
    }

    private static void EnterSlideshowMode()
    {
        if (!LoadSlideshowFiles())
        {
            OpenSettings();
            return;
        }

        GetWindowRect(_hwnd, out _savedFloatRect);
        _savedClickThrough = _isClickThrough;
        _savedDarkText = _isDarkText;

        _isSlideshowMode = true;
        _isClickThrough = false;
        _isHoveringHeader = false;
        ApplyClickThroughStyle(false);

        var monitors = ScreenHelper.GetAllMonitors();
        var targets = (_settings.SelectedScreens is { Count: > 0 })
            ? monitors.Where(m => _settings.SelectedScreens.Contains(m.DeviceName)).ToList()
            : new List<ScreenHelper.MonitorInfo>();
        if (targets.Count == 0)
            targets.Add(ScreenHelper.GetMonitorForWindow(_hwnd));

        var lyricsMonitor = targets.FirstOrDefault(m => m.DeviceName == _settings.LyricsScreen) ?? targets[0];
        _winW = lyricsMonitor.Width;
        _winH = lyricsMonitor.Height;
        SetWindowPos(_hwnd, new IntPtr(-1), lyricsMonitor.Left, lyricsMonitor.Top, _winW, _winH, 0x0040 /* SWP_SHOWWINDOW */);
        _d2d.Resize(_winW, _winH);

        _isDarkText = false;
        _cachedLayoutWidth = -1;
        _slideIdx = -1;
        AdvanceSlide();
        _slideshowModeStartTick = Environment.TickCount64;

        CloseMirrors();
        foreach (var m in targets.Where(m => m.DeviceName != lyricsMonitor.DeviceName))
            _mirrors.Add(new SlideshowMirrorWnd(m, _settings, _slideshowFiles, ExitSlideshowMode));

        if (_settings.PreventSleepInSlideshow)
            SetThreadExecutionState(ES_CONTINUOUS | ES_DISPLAY_REQUIRED);

        SetTimer(_hwnd, (UIntPtr)TIMER_ID, 16, IntPtr.Zero);
        _needsRedraw = true;
        _service?.Log($"进入沉浸图片轮播模式: 屏幕={targets.Count}个, 图片={_slideshowFiles.Count}张");
    }

    private static void ExitSlideshowMode()
    {
        if (!_isSlideshowMode) return;
        _isSlideshowMode = false;
        SetThreadExecutionState(ES_CONTINUOUS);
        CloseMirrors();
        ReleaseSlideBitmaps();

        _winW = Math.Max(360, _savedFloatRect.Right - _savedFloatRect.Left);
        _winH = Math.Max(280, _savedFloatRect.Bottom - _savedFloatRect.Top);
        SetWindowPos(_hwnd, new IntPtr(-1), _savedFloatRect.Left, _savedFloatRect.Top, _winW, _winH, 0x0010);
        _d2d.Resize(_winW, _winH);

        _isDarkText = _savedDarkText;
        _cachedLayoutWidth = -1;
        SetTimer(_hwnd, (UIntPtr)TIMER_ID, 33, IntPtr.Zero);
        SetClickThrough(_savedClickThrough);
        _service?.Log("退出沉浸图片轮播模式");
    }

    private static void CloseMirrors()
    {
        foreach (var m in _mirrors) m.Dispose();
        _mirrors.Clear();
    }

    private static bool LoadSlideshowFiles()
    {
        _slideshowFiles = new List<string>();
        var folder = _settings.SlideshowFolder;
        if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder)) return false;

        string[] exts = [".jpg", ".jpeg", ".png", ".webp", ".bmp"];
        try
        {
            _slideshowFiles = Directory.EnumerateFiles(folder, "*.*", SearchOption.AllDirectories)
                .Where(f => exts.Contains(Path.GetExtension(f).ToLowerInvariant()))
                .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
        catch { return false; }
        return _slideshowFiles.Count > 0;
    }

    private static void AdvanceSlide()
    {
        if (_slideshowFiles.Count == 0 || !_d2d.IsInitialized) return;
        if (_settings.SlideshowShuffle && _slideshowFiles.Count > 1)
        {
            int next;
            do { next = _rng.Next(_slideshowFiles.Count); } while (next == _slideIdx);
            _slideIdx = next;
        }
        else
        {
            _slideIdx = (_slideIdx + 1) % _slideshowFiles.Count;
        }

        IntPtr newBmp = _d2d.LoadBitmapFromFile(_slideshowFiles[_slideIdx], _winW, _winH, out int nw, out int nh);
        if (newBmp == IntPtr.Zero) return;

        SafeRelease(ref _bmpPrev);
        _bmpPrev = _bmpCur; _bmpPrevW = _bmpCurW; _bmpPrevH = _bmpCurH;
        _prevKbScale = _kbZoomIn ? 1.18f : 1.08f;
        _prevKbShiftX = _kbEndX; _prevKbShiftY = _kbEndY;

        _bmpCur = newBmp; _bmpCurW = nw; _bmpCurH = nh;
        _kbZoomIn = _rng.Next(2) == 0;
        float maxX = Math.Max(12f, _winW * 0.025f);
        float maxY = Math.Max(10f, _winH * 0.025f);
        _kbStartX = (float)(_rng.NextDouble() * 2 - 1) * maxX;
        _kbEndX = (float)(_rng.NextDouble() * 2 - 1) * maxX;
        _kbStartY = (float)(_rng.NextDouble() * 2 - 1) * maxY;
        _kbEndY = (float)(_rng.NextDouble() * 2 - 1) * maxY;

        _slideStartTick = Environment.TickCount64;
        _slideFadeTick = _slideStartTick;
    }

    private static void ReleaseSlideBitmaps()
    {
        SafeRelease(ref _bmpCur);
        SafeRelease(ref _bmpPrev);
    }

    private static void OnTimer()
    {
        if (_service == null) return;

        if (_isSlideshowMode)
        {
            long now = Environment.TickCount64;
            if (_settings.SlideshowDurationMinutes > 0 && now - _slideshowModeStartTick >= _settings.SlideshowDurationMinutes * 60_000L)
            {
                _service.Log("轮播总时长已到，自动退出沉浸模式");
                ExitSlideshowMode();
                return;
            }
            long intervalMs = Math.Clamp(_settings.SlideshowIntervalSeconds, 5, 300) * 1000L;
            if (now - _slideStartTick >= intervalMs) AdvanceSlide();
            _needsRedraw = true;
        }

        if (GetCursorPos(out var pt) && GetWindowRect(_hwnd, out var winRect))
        {
            bool overWindow = pt.X >= winRect.Left && pt.X <= winRect.Right &&
                              pt.Y >= winRect.Top && pt.Y <= winRect.Bottom;
            if (!_isSlideshowMode && !_isClickThrough && overWindow != _isMouseOverWindow)
            {
                _isMouseOverWindow = overWindow;
                _needsRedraw = true;
            }

            float lx = pt.X - winRect.Left;
            float ly = pt.Y - winRect.Top;
            bool inside = lx >= _headerHoverRect.X - 40 * _dpiScale &&
                          lx <= _headerHoverRect.X + _headerHoverRect.Width + 40 * _dpiScale &&
                          ly >= _headerHoverRect.Y - 20 * _dpiScale &&
                          ly <= _headerHoverRect.Y + _headerHoverRect.Height + 14 * _dpiScale;

            if (inside)
            {
                _headerLeaveTick = 0;
                if (!_isHoveringHeader)
                {
                    _isHoveringHeader = true;
                    if (_isClickThrough && !_isSlideshowMode) ApplyClickThroughStyle(false);
                    _needsRedraw = true;
                }
            }
            else if (_isHoveringHeader)
            {
                if (_headerLeaveTick == 0) _headerLeaveTick = Environment.TickCount64;
                else if (Environment.TickCount64 - _headerLeaveTick >= 200)
                {
                    _isHoveringHeader = false;
                    _headerLeaveTick = 0;
                    if (_isClickThrough && !_isSlideshowMode) ApplyClickThroughStyle(true);
                    _needsRedraw = true;
                }
            }
        }

        _service.GetSnapshot(out _, out _, out _, out _, out var pos, out var lyrics);
        if (!ReferenceEquals(lyrics, _cachedLyrics))
        {
            _cachedLyrics = lyrics;
            _activeIndex = -1;
            _cachedLayoutWidth = -1;
            _needsRedraw = true;
        }

        int newIndex = -1;
        for (int i = 0; i < lyrics.Count; i++)
        {
            if (lyrics[i].Time <= pos) newIndex = i;
            else break;
        }

        if (newIndex != _activeIndex && newIndex >= 0 && newIndex < _lineOffsets.Count)
        {
            _activeIndex = newIndex;
            float scrollAreaH = _isSlideshowMode
                ? Math.Clamp((float)_settings.SlideshowLyricsHeight, 160, _winH - 120)
                : Math.Max(80f, _winH - 150f * _dpiScale);
            float activeCenter = _lineOffsets[_activeIndex] + _lineHeights[_activeIndex] * 0.5f;
            _targetScrollY = Math.Max(0f, activeCenter - scrollAreaH * 0.30f);
            _needsRedraw = true;
        }

        float diff = _targetScrollY - _currentScrollY;
        if (Math.Abs(diff) > 0.5f)
        {
            _currentScrollY += diff * 0.22f;
            _needsRedraw = true;
        }

        if (_needsRedraw) RenderFrame();
    }

    private static void EnsureTextFormats()
    {
        if (_fmtFontIdx == _fontIndex && Math.Abs(_fmtScale - _fontScale) < 0.001f && Math.Abs(_fmtDpi - _dpiScale) < 0.001f)
            return;

        ReleaseTextFormats();
        string fontName = BuiltInFonts[_fontIndex].Name;
        float s = _dpiScale * _fontScale;
        _fmtUi = _d2d.CreateTextFormat("Microsoft YaHei UI", 11.5f * _dpiScale, false, true);
        _fmtCtrl = _d2d.CreateTextFormat("Segoe UI Symbol", 13f * _dpiScale, false, true);
        _fmtTitle = _d2d.CreateTextFormat(fontName, 20f * s, true, true);
        _fmtArtist = _d2d.CreateTextFormat(fontName, 13.5f * s, false, true);
        _fmtLyric = _d2d.CreateTextFormat(fontName, 16f * s, false, true);
        _fmtLyricActive = _d2d.CreateTextFormat(fontName, 20f * s, true, true);

        _fmtFontIdx = _fontIndex;
        _fmtScale = _fontScale;
        _fmtDpi = _dpiScale;
    }

    private static void ReleaseTextFormats()
    {
        SafeRelease(ref _fmtUi);
        SafeRelease(ref _fmtCtrl);
        SafeRelease(ref _fmtTitle);
        SafeRelease(ref _fmtArtist);
        SafeRelease(ref _fmtLyric);
        SafeRelease(ref _fmtLyricActive);
        _fmtFontIdx = -1;
    }

    private static void RenderFrame()
    {
        if (!_d2d.IsInitialized || _service == null) return;
        _needsRedraw = false;
        EnsureTextFormats();

        _service.GetSnapshot(out var title, out var artist, out var statusMsg, out var isPlaying, out _, out var lyrics);

        _d2d.BeginDraw(_isSlideshowMode ? D2D1_COLOR_F.FromArgb(255, 17, 17, 17) : new D2D1_COLOR_F(0, 0, 0, 0));

        if (_isSlideshowMode)
        {
            long now = Environment.TickCount64;
            long intervalMs = Math.Clamp(_settings.SlideshowIntervalSeconds, 5, 300) * 1000L;
            float fadeT = Math.Clamp((now - _slideFadeTick) / 1200f, 0f, 1f);
            float kbT = Math.Clamp((now - _slideStartTick) / (intervalMs + 1500f), 0f, 1f);
            float easeKb = 0.5f - 0.5f * MathF.Cos(kbT * MathF.PI);

            float curScale = 1f, curShiftX = 0f, curShiftY = 0f;
            if (_settings.SlideshowEffect == "KenBurns")
            {
                float s0 = _kbZoomIn ? 1.08f : 1.18f;
                float s1 = _kbZoomIn ? 1.18f : 1.08f;
                curScale = s0 + (s1 - s0) * easeKb;
                curShiftX = _kbStartX + (_kbEndX - _kbStartX) * easeKb;
                curShiftY = _kbStartY + (_kbEndY - _kbStartY) * easeKb;
            }

            if (_bmpPrev != IntPtr.Zero && fadeT < 1f)
                _d2d.DrawSlideshowBitmap(_bmpPrev, _bmpPrevW, _bmpPrevH, _winW, _winH, _settings.SlideshowFit, 1f - fadeT, _prevKbScale, _prevKbShiftX, _prevKbShiftY);
            if (_bmpCur != IntPtr.Zero)
                _d2d.DrawSlideshowBitmap(_bmpCur, _bmpCurW, _bmpCurH, _winW, _winH, _settings.SlideshowFit, fadeT, curScale, curShiftX, curShiftY);

            byte ovAlpha = (byte)Math.Clamp((int)Math.Round(_settings.SlideshowOverlayOpacity * 255), 20, 220);
            _d2d.FillRoundedRect(0, 0, _winW, _winH, 0, D2D1_COLOR_F.FromArgb(ovAlpha, 0, 0, 0));
            _d2d.DrawText("沉浸轮播 · 按住 Ctrl 拖动或缩放歌词 · Esc 退出", _fmtUi, _winW - 320f * _dpiScale, _winH - 34f * _dpiScale, 300f * _dpiScale, 24f * _dpiScale,
                D2D1_COLOR_F.FromArgb(140, 255, 255, 255), new D2D1_COLOR_F(0, 0, 0, 0));
        }

        float pad = 16f * _dpiScale;
        float boxW, boxX, boxY, scrollTop, scrollH;

        if (_isSlideshowMode)
        {
            boxW = Math.Clamp((float)_settings.SlideshowLyricsWidth, 280, _winW - 40);
            float scH = Math.Clamp((float)_settings.SlideshowLyricsHeight, 160, _winH - 120);
            float headerH = 92f * _dpiScale;
            float totalH = headerH + scH;
            boxX = (_winW - boxW) * 0.5f + (float)_settings.SlideshowLyricsOffsetX;
            boxY = (_winH - totalH) * 0.5f + (float)_settings.SlideshowLyricsOffsetY;

            _lyricsBoxRect = new RectF(boxX, boxY, boxW, totalH);
            _lyricsRightEdgeRect = new RectF(boxX + boxW - 12, boxY, 16, totalH);
            _lyricsBottomEdgeRect = new RectF(boxX, boxY + totalH - 12, boxW, 16);
            _lyricsCornerRect = new RectF(boxX + boxW - 16, boxY + totalH - 16, 20, 20);

            if (IsCtrlPressed())
            {
                _d2d.FillRoundedRect(boxX, boxY, boxW, totalH, 10, D2D1_COLOR_F.FromArgb(24, 0, 0, 0));
                _d2d.DrawRoundedRect(boxX, boxY, boxW, totalH, 10, 1.2f, D2D1_COLOR_F.FromArgb(110, 255, 255, 255));
                _d2d.FillRoundedRect(boxX + boxW - 12, boxY + totalH - 12, 10, 10, 2, D2D1_COLOR_F.FromArgb(170, 255, 255, 255));
            }
            scrollTop = boxY + headerH;
            scrollH = scH;
        }
        else
        {
            boxX = pad;
            boxY = pad;
            boxW = _winW - pad * 2f;

            bool showChrome = !_isClickThrough && _isMouseOverWindow;
            if (showChrome)
            {
                _d2d.FillRoundedRect(10f * _dpiScale, 10f * _dpiScale, _winW - 20f * _dpiScale, _winH - 20f * _dpiScale, 12f * _dpiScale, D2D1_COLOR_F.FromArgb(40, 0, 0, 0));
                _d2d.DrawRoundedRect(10f * _dpiScale, 10f * _dpiScale, _winW - 20f * _dpiScale, _winH - 20f * _dpiScale, 12f * _dpiScale, 1f, D2D1_COLOR_F.FromArgb(96, 255, 255, 255));
                DrawControlBar(pad);
            }
            else
            {
                _btnLock = _btnFontDown = _btnFontUp = _btnFontFamily = _btnTheme = _btnSlideshow = _btnSettings = _btnLog = _btnClose = default;
            }
            scrollTop = 148f * _dpiScale;
            scrollH = Math.Max(80f, _winH - scrollTop - 24f * _dpiScale);
        }

        // Header + media controls
        float headerY = _isSlideshowMode ? boxY + 6f * _dpiScale : 54f * _dpiScale;
        float pillW = 104f * _dpiScale;
        float pillH = 26f * _dpiScale;
        float pillX = boxX + (boxW - pillW) * 0.5f;
        if (_isHoveringHeader)
        {
            _d2d.FillRoundedRect(pillX, headerY, pillW, pillH, 13f * _dpiScale, D2D1_COLOR_F.FromArgb(204, 34, 34, 34));
            float bw = pillW / 3f;
            _btnPrev = new RectF(pillX, headerY, bw, pillH);
            _btnPlayPause = new RectF(pillX + bw, headerY, bw, pillH);
            _btnNext = new RectF(pillX + bw * 2f, headerY, bw, pillH);
            _d2d.DrawText("⏮", _fmtCtrl, _btnPrev.X, _btnPrev.Y + 3f * _dpiScale, bw, pillH, D2D1_COLOR_F.FromArgb(255, 255, 255, 255), default);
            _d2d.DrawText(isPlaying ? "⏸" : "▶", _fmtCtrl, _btnPlayPause.X, _btnPlayPause.Y + 3f * _dpiScale, bw, pillH, D2D1_COLOR_F.FromArgb(255, 255, 106, 51), default);
            _d2d.DrawText("⏭", _fmtCtrl, _btnNext.X, _btnNext.Y + 3f * _dpiScale, bw, pillH, D2D1_COLOR_F.FromArgb(255, 255, 255, 255), default);
        }
        else
        {
            _btnPrev = _btnPlayPause = _btnNext = default;
        }

        float titleY = headerY + 30f * _dpiScale;
        float artistY = titleY + 26f * _dpiScale * _fontScale;
        _headerHoverRect = new RectF(boxX + (boxW - 260f * _dpiScale) * 0.5f, headerY, 260f * _dpiScale, 82f * _dpiScale);

        D2D1_COLOR_F titleCol = _isDarkText ? D2D1_COLOR_F.FromArgb(255, 34, 34, 34) : D2D1_COLOR_F.FromArgb(255, 255, 255, 255);
        D2D1_COLOR_F artistCol = _isDarkText ? D2D1_COLOR_F.FromArgb(255, 102, 102, 102) : D2D1_COLOR_F.FromArgb(255, 210, 210, 210);
        D2D1_COLOR_F shadowCol = _isDarkText ? D2D1_COLOR_F.FromArgb(190, 255, 255, 255) : D2D1_COLOR_F.FromArgb(215, 0, 0, 0);

        _d2d.DrawText(title, _fmtTitle, boxX, titleY, boxW, 40f * _dpiScale * _fontScale, titleCol, shadowCol);
        _d2d.DrawText(artist, _fmtArtist, boxX, artistY, boxW, 28f * _dpiScale * _fontScale, artistCol, shadowCol);

        // Lyrics with GPU OpacityMask layer
        float lyricW = Math.Max(120f, boxW - 24f * _dpiScale);
        float lyricX = boxX + 12f * _dpiScale;
        RebuildLyricMetrics(lyrics, lyricW, scrollH);

        _d2d.PushFadeMaskLayer(lyricX, scrollTop, lyricW, scrollH);
        if (lyrics.Count == 0)
        {
            D2D1_COLOR_F msgCol = _isDarkText ? D2D1_COLOR_F.FromArgb(255, 70, 70, 70) : D2D1_COLOR_F.FromArgb(255, 235, 235, 235);
            _d2d.DrawText(string.IsNullOrEmpty(statusMsg) ? "暂无歌词" : statusMsg, _fmtLyric, lyricX, scrollTop + scrollH * 0.25f, lyricW, 60f * _dpiScale, msgCol, shadowCol);
        }
        else
        {
            D2D1_COLOR_F inactiveCol = _isDarkText ? D2D1_COLOR_F.FromArgb(255, 65, 65, 65) : D2D1_COLOR_F.FromArgb(230, 240, 240, 240);
            D2D1_COLOR_F activeCol = D2D1_COLOR_F.FromArgb(255, 255, 106, 51);
            for (int i = 0; i < lyrics.Count; i++)
            {
                float y = scrollTop + _lineOffsets[i] - _currentScrollY;
                float h = _lineHeights[i];
                if (y + h < scrollTop - 20f || y > scrollTop + scrollH + 20f) continue;

                bool isAct = i == _activeIndex;
                _d2d.DrawText(lyrics[i].Text, isAct ? _fmtLyricActive : _fmtLyric, lyricX, y, lyricW, h + 10f, isAct ? activeCol : inactiveCol, shadowCol);
            }
        }
        _d2d.PopLayer();

        _d2d.EndDraw();
    }

    private static void DrawControlBar(float pad)
    {
        float barH = 28f * _dpiScale;
        float barY = pad + 4f * _dpiScale;
        float gap = 4f * _dpiScale;
        float wLock = 112f * _dpiScale;
        float wSmall = 26f * _dpiScale;
        float wFont = 52f * _dpiScale;
        float wMid = 46f * _dpiScale;
        float totalW = wLock + wSmall * 2 + wFont + wMid * 4 + wSmall + gap * 8 + 14f * _dpiScale;
        float barX = Math.Max(pad, (_winW - totalW) * 0.5f);

        _d2d.FillRoundedRect(barX, barY, totalW, barH, 8f * _dpiScale, D2D1_COLOR_F.FromArgb(204, 34, 34, 34));
        float cx = barX + 7f * _dpiScale;
        float by = barY + 3f * _dpiScale;
        float bh = barH - 6f * _dpiScale;

        _btnLock = DrawBtn(cx, by, wLock, bh, "🔒 锁定 (Ctrl+Alt+L)", D2D1_COLOR_F.FromArgb(255, 255, 106, 51)); cx += wLock + gap;
        _btnFontDown = DrawBtn(cx, by, wSmall, bh, "A-", D2D1_COLOR_F.FromArgb(255, 68, 68, 68)); cx += wSmall + gap;
        _btnFontUp = DrawBtn(cx, by, wSmall, bh, "A+", D2D1_COLOR_F.FromArgb(255, 68, 68, 68)); cx += wSmall + gap;
        _btnFontFamily = DrawBtn(cx, by, wFont, bh, $"字:{BuiltInFonts[_fontIndex].Label}", D2D1_COLOR_F.FromArgb(255, 68, 68, 68)); cx += wFont + gap;
        _btnTheme = DrawBtn(cx, by, wMid, bh, "换色", D2D1_COLOR_F.FromArgb(255, 68, 68, 68)); cx += wMid + gap;
        _btnSlideshow = DrawBtn(cx, by, wMid, bh, "沉浸", D2D1_COLOR_F.FromArgb(255, 29, 185, 84)); cx += wMid + gap;
        _btnSettings = DrawBtn(cx, by, wMid, bh, "设置", D2D1_COLOR_F.FromArgb(255, 68, 68, 68)); cx += wMid + gap;
        _btnLog = DrawBtn(cx, by, wMid, bh, "日志", D2D1_COLOR_F.FromArgb(255, 68, 68, 68)); cx += wMid + gap;
        _btnClose = DrawBtn(cx, by, wSmall, bh, "✕", D2D1_COLOR_F.FromArgb(255, 68, 68, 68));
    }

    private static RectF DrawBtn(float x, float y, float w, float h, string text, D2D1_COLOR_F bg)
    {
        _d2d.FillRoundedRect(x, y, w, h, 4f * _dpiScale, bg);
        _d2d.DrawText(text, _fmtUi, x, y + 3f * _dpiScale, w, h, D2D1_COLOR_F.FromArgb(255, 255, 255, 255), default);
        return new RectF(x, y, w, h);
    }

    private static void RebuildLyricMetrics(IReadOnlyList<SmtcLyricService.LyricLine> lyrics, float maxW, float scrollH)
    {
        int wInt = (int)maxW;
        if (Math.Abs(_cachedLayoutScale - _fontScale) < 0.001f && _cachedLayoutWidth == wInt && _cachedLayoutFontIdx == _fontIndex && _lineOffsets.Count == lyrics.Count)
            return;

        _lineHeights = new List<float>(lyrics.Count);
        _lineOffsets = new List<float>(lyrics.Count);
        float topPad = Math.Clamp(scrollH * 0.15f, 16f, 72f);
        float y = topPad;

        foreach (var line in lyrics)
        {
            IntPtr layout = _d2d.CreateTextLayout(line.Text, _fmtLyricActive, maxW, 400f);
            float h = _d2d.MeasureLayoutHeight(layout);
            SafeRelease(ref layout);
            _lineOffsets.Add(y);
            _lineHeights.Add(h);
            y += h + 12f * _dpiScale;
        }

        _cachedLayoutScale = _fontScale;
        _cachedLayoutWidth = wInt;
        _cachedLayoutFontIdx = _fontIndex;
        if (_activeIndex >= 0 && _activeIndex < _lineOffsets.Count)
            _targetScrollY = Math.Max(0f, _lineOffsets[_activeIndex] + _lineHeights[_activeIndex] * 0.5f - scrollH * 0.30f);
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
        const string tip = "DesktopLyrics D2D (双击切换锁定 / 右键菜单)";
        for (int i = 0; i < tip.Length && i < 127; i++) nid.szTip[i] = tip[i];
        Shell_NotifyIconW(NIM_ADD, ref nid);
    }

    private static void RemoveTrayIcon()
    {
        var nid = new NOTIFYICONDATAW { cbSize = (uint)Marshal.SizeOf<NOTIFYICONDATAW>(), hWnd = _hwnd, uID = TRAY_ICON_ID };
        Shell_NotifyIconW(NIM_DELETE, ref nid);
        if (_trayIcon != IntPtr.Zero) { DestroyIcon(_trayIcon); _trayIcon = IntPtr.Zero; }
    }

    private static IntPtr CreateTrayIconHandle()
    {
        // Use simple GDI+ only for the one-time 32x32 tray icon HICON
        var gdipInput = new GdiplusStartupInput { GdiplusVersion = 1 };
        if (GdiplusStartup(out var token, ref gdipInput, IntPtr.Zero) != 0) return IntPtr.Zero;
        IntPtr bmp = IntPtr.Zero, g = IntPtr.Zero, bg = IntPtr.Zero, fg = IntPtr.Zero, ff = IntPtr.Zero, font = IntPtr.Zero, fmt = IntPtr.Zero, path = IntPtr.Zero, hIcon = IntPtr.Zero;
        try
        {
            if (GdipCreateBitmapFromScan0(32, 32, 0, 0x26200A, IntPtr.Zero, out bmp) == 0 && GdipGetImageGraphicsContext(bmp, out g) == 0)
            {
                GdipSetSmoothingMode(g, 4);
                GdipSetTextRenderingHint(g, 4);
                GdipCreateSolidFill(0xFF1DB954, out bg);
                GdipCreatePath(0, out path);
                GdipAddPathArc(path, 1, 1, 10, 10, 180, 90);
                GdipAddPathArc(path, 21, 1, 10, 10, 270, 90);
                GdipAddPathArc(path, 21, 21, 10, 10, 0, 90);
                GdipAddPathArc(path, 1, 21, 10, 10, 90, 90);
                GdipClosePathFigure(path);
                GdipFillPath(g, bg, path);
                if (GdipCreateFontFamilyFromName("Microsoft YaHei", IntPtr.Zero, out ff) == 0 &&
                    GdipCreateFont(ff, 15f, 1, 2, out font) == 0 &&
                    GdipCreateStringFormat(0, 0, out fmt) == 0 &&
                    GdipCreateSolidFill(0xFFFFFFFF, out fg) == 0)
                {
                    GdipSetStringFormatAlign(fmt, 1);
                    GdipSetStringFormatLineAlign(fmt, 1);
                    var r = new RectF(0, 1, 32, 32);
                    GdipDrawString(g, "词", 1, font, ref r, fmt, fg);
                }
                GdipCreateHICONFromBitmap(bmp, out hIcon);
            }
        }
        finally
        {
            if (fg != IntPtr.Zero) GdipDeleteBrush(fg);
            if (fmt != IntPtr.Zero) GdipDeleteStringFormat(fmt);
            if (font != IntPtr.Zero) GdipDeleteFont(font);
            if (ff != IntPtr.Zero) GdipDeleteFontFamily(ff);
            if (path != IntPtr.Zero) GdipDeletePath(path);
            if (bg != IntPtr.Zero) GdipDeleteBrush(bg);
            if (g != IntPtr.Zero) GdipDeleteGraphics(g);
            if (bmp != IntPtr.Zero) GdipDisposeImage(bmp);
            GdiplusShutdown(token);
        }
        return hIcon;
    }

    private static void ShowTrayMenu()
    {
        IntPtr menu = CreatePopupMenu();
        if (menu == IntPtr.Zero) return;
        try
        {
            AppendMenuW(menu, MF_STRING | (_isClickThrough ? MF_CHECKED : 0), (UIntPtr)IDM_TOGGLE_LOCK, _isClickThrough ? "解锁窗口 (Ctrl+Alt+L)" : "锁定穿透 (Ctrl+Alt+L)");
            AppendMenuW(menu, MF_STRING | (!_isHidden ? MF_CHECKED : 0), (UIntPtr)IDM_TOGGLE_VISIBLE, _isHidden ? "显示歌词" : "隐藏歌词");
            AppendMenuW(menu, MF_STRING | (_isSlideshowMode ? MF_CHECKED : 0), (UIntPtr)IDM_TOGGLE_SLIDESHOW, _isSlideshowMode ? "退出沉浸图片轮播" : "进入沉浸图片轮播");
            AppendMenuW(menu, MF_STRING, (UIntPtr)IDM_SETTINGS, "设置...");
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
                    if (_isHidden) { _isHidden = false; ShowWindow(_hwnd, SW_SHOWNA); }
                    SetClickThrough(!_isClickThrough);
                    break;
                case IDM_TOGGLE_VISIBLE:
                    _isHidden = !_isHidden;
                    ShowWindow(_hwnd, _isHidden ? SW_HIDE : SW_SHOWNA);
                    break;
                case IDM_TOGGLE_SLIDESHOW:
                    if (_isSlideshowMode) ExitSlideshowMode(); else EnterSlideshowMode();
                    break;
                case IDM_SETTINGS: OpenSettings(); break;
                case IDM_PREV: _ = _service?.PrevAsync(); break;
                case IDM_PLAY_PAUSE: _ = _service?.TogglePlayPauseAsync(); break;
                case IDM_NEXT: _ = _service?.NextAsync(); break;
                case IDM_TOGGLE_THEME: ToggleTheme(); break;
                case IDM_NEXT_FONT: CycleFontFamily(); break;
                case IDM_OPEN_LOG: _service?.OpenLogFile(); break;
                case IDM_EXIT: DestroyWindow(_hwnd); break;
            }
        }
        finally { DestroyMenu(menu); }
    }
}
