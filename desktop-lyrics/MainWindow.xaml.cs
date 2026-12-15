using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using Windows.Media.Control;

namespace DesktopLyrics;

public partial class MainWindow : Window
{
    private const int GWL_EXSTYLE = -20;
    private const int WS_EX_TRANSPARENT = 0x00000020;
    private const int WS_EX_TOOLWINDOW = 0x00000080;

    private const int WM_HOTKEY = 0x0312;
    private const int HOTKEY_ID = 9001;
    private const uint MOD_ALT = 0x0001;
    private const uint MOD_CONTROL = 0x0002;
    private const uint VK_L = 0x4C;

    [DllImport("user32.dll")]
    private static extern int GetWindowLong(IntPtr hwnd, int index);

    [DllImport("user32.dll")]
    private static extern int SetWindowLong(IntPtr hwnd, int index, int newStyle);

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X;
        public int Y;
    }

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out POINT lpPoint);

    [DllImport("user32.dll")]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll")]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    [DllImport("kernel32.dll")]
    private static extern uint SetThreadExecutionState(uint esFlags);

    private const uint ES_CONTINUOUS = 0x80000000;
    private const uint ES_DISPLAY_REQUIRED = 0x00000002;

    private record LyricLine(TimeSpan Time, string Text);

    private readonly HttpClient _http = new();
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(50) };
    private readonly string _logPath;

    private GlobalSystemMediaTransportControlsSessionManager? _smtcManager;
    private GlobalSystemMediaTransportControlsSession? _currentSession;

    private List<LyricLine> _lyrics = new();
    private readonly List<TextBlock> _lyricBlocks = new();
    private int _activeIndex = -1;
    private double _targetScrollOffset;

    private string _currentTrackKey = string.Empty;
    private TimeSpan _basePosition = TimeSpan.Zero;
    private DateTime _baseTimestamp = DateTime.UtcNow;
    private bool _isPlaying;

    // Start unlocked so user can drag position immediately, then press Ctrl+Alt+L or use taskbar menu to lock
    private bool _isClickThrough = false;
    private bool _isMouseOverWindow = true;
    private bool _isDarkText = true;
    private double _fontScale = 1.0;
    private int _fontIndex = 0;
    private static readonly (string Name, string Label)[] BuiltInFonts =
    {
        ("Microsoft YaHei", "雅黑"),
        ("DengXian", "等线"),
        ("KaiTi", "楷体"),
        ("SimHei", "黑体"),
        ("SimSun", "宋体"),
        ("Microsoft YaHei UI", "雅黑UI")
    };

    private const double BaseTitleFontSize = 20.0;
    private const double BaseArtistFontSize = 13.5;
    private const double BaseLyricInactiveFontSize = 16.0;
    private const double BaseLyricActiveFontSize = 20.0;
    private System.Windows.Forms.NotifyIcon? _trayIcon;
    private System.Windows.Forms.ToolStripMenuItem? _clickThroughMenuItem;
    private System.Windows.Forms.ToolStripMenuItem? _slideshowMenuItem;
    private HwndSource? _hwndSource;
    private TaskbarPlayerWindow? _taskbarBar;

    private readonly AppSettings _settings;
    private readonly List<SlideshowMirrorWindow> _mirrorWindows = new();
    private readonly DispatcherTimer _slideshowDurationTimer = new();
    private readonly DispatcherTimer _placementSaveTimer = new() { Interval = TimeSpan.FromMilliseconds(300) };
    private List<string> _slideshowFiles = new();
    private bool _isSlideshowMode;
    private bool _isHotkeyRegistered;
    private bool _isWindowPlacementReady;
    private bool _isCtrlOverlayVisible;
    private ScreenHelper.RECT _savedRect;
    private bool _savedClickThrough;
    private bool _savedDarkText;
    private bool _isDraggingSlideshowLyrics;
    private System.Windows.Point _lyricsDragStartScreen;
    private double _lyricsDragStartX;
    private double _lyricsDragStartY;

    private static readonly Regex LrcRegex = new(@"\[(\d{2}):(\d{2})(?:\.(\d{2,3}))?\]", RegexOptions.Compiled);

    public MainWindow()
    {
        InitializeComponent();
        _settings = AppSettings.Load();
        _fontScale = Math.Clamp(_settings.FontScale, 0.7, 2.2);
        _fontIndex = Math.Clamp(_settings.FontIndex, 0, BuiltInFonts.Length - 1);
        _isDarkText = _settings.IsDarkText;

        _logPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "desktop-lyrics.log");
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36");

        SourceInitialized += (_, _) => RestoreWindowPlacement();
        Loaded += MainWindow_Loaded;
        Closed += MainWindow_Closed;
        LocationChanged += (_, _) =>
        {
            SchedulePlacementSave();
            _taskbarBar?.NotifyLyricsMoved();
        };
        SizeChanged += (_, _) => SchedulePlacementSave();
        _placementSaveTimer.Tick += (_, _) =>
        {
            _placementSaveTimer.Stop();
            SaveWindowPlacement();
        };
        LyricScrollViewer.SizeChanged += (_, _) =>
        {
            double topPad = Math.Clamp(LyricScrollViewer.ActualHeight * 0.15, 16, 72);
            double bottomPad = Math.Max(120, LyricScrollViewer.ActualHeight * 0.55);
            LyricPanel.Margin = new Thickness(0, topPad, 0, bottomPad);
            UpdateTargetScrollOffset();
        };
        _timer.Tick += Timer_Tick;
    }

    private void Log(string message)
    {
        try
        {
            var line = $"[{DateTime.Now:HH:mm:ss.fff}] {message}";
            File.AppendAllText(_logPath, line + Environment.NewLine, Encoding.UTF8);
        }
        catch
        {
            // Ignore log write errors
        }
    }

    private async void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        Log("=== DesktopLyrics 启动 ===");
        Log($"日志文件: {_logPath}");

        var hwnd = new WindowInteropHelper(this).Handle;
        _hwndSource = HwndSource.FromHwnd(hwnd);
        _hwndSource?.AddHook(WndProc);
        ApplyHotkeySetting();

        _slideshowDurationTimer.Tick += (_, _) =>
        {
            _slideshowDurationTimer.Stop();
            if (_isSlideshowMode)
            {
                Log("轮播总时长已到，自动退出沉浸模式");
                ExitSlideshowMode();
            }
        };
        SystemEvents.SessionSwitch += SystemEvents_SessionSwitch;

        InitTrayIcon();
        InitTaskbarPlayerBar();
        _isWindowPlacementReady = true;
        ApplySavedPreferences();
        SetClickThrough(_isClickThrough);
        await InitSmtcAsync();
        _timer.Start();
    }

    private void InitTaskbarPlayerBar()
    {
        _taskbarBar = new TaskbarPlayerWindow(_settings, new TaskbarPlayerWindow.PlayerActions
        {
            OnPrev = () => _ = SkipPreviousAsync(),
            OnPlayPause = () => _ = TogglePlayPauseAsync(),
            OnNext = () => _ = SkipNextAsync(),
            OnToggleLyricsVisible = ToggleLyricsVisibility,
            IsLyricsVisible = () => IsVisible,
            OnToggleLock = () =>
            {
                if (!IsVisible) Show();
                if (_isSlideshowMode) ExitSlideshowMode();
                else SetClickThrough(!_isClickThrough);
            },
            IsLocked = () => _isClickThrough,
            OnToggleSlideshow = ToggleSlideshowMode,
            IsSlideshowActive = () => _isSlideshowMode,
            OnAdjustFontScale = AdjustFontScale,
            OnResetFontScale = ResetFontScale,
            GetFontScale = () => _fontScale,
            BuiltInFonts = BuiltInFonts,
            GetFontIndex = () => _fontIndex,
            OnSelectFontIndex = SelectFontIndex,
            OnToggleTheme = ToggleTheme,
            IsDarkText = () => _isDarkText,
            OnOpenSettings = OpenSettingsDialog,
            OnOpenLog = OpenLogFile,
            OnExit = Close,
            GetLyricsScreenDeviceName = GetCurrentLyricsScreenDeviceName,
            Log = Log
        });
        _taskbarBar.Show();
    }

    private string? GetCurrentLyricsScreenDeviceName()
    {
        try
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd == IntPtr.Zero) return null;
            return System.Windows.Forms.Screen.FromHandle(hwnd).DeviceName;
        }
        catch
        {
            return null;
        }
    }

    private void ToggleLyricsVisibility()
    {
        if (IsVisible)
            Hide();
        else
            Show();
    }

    private void MainWindow_Closed(object? sender, EventArgs e)
    {
        if (!_isSlideshowMode)
            SaveWindowPlacement();
        _timer.Stop();
        _slideshowDurationTimer.Stop();
        SystemEvents.SessionSwitch -= SystemEvents_SessionSwitch;
        SlideshowBg.Stop();
        CloseMirrorWindows();
        if (_isSlideshowMode)
            SetThreadExecutionState(ES_CONTINUOUS);
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd != IntPtr.Zero && _isHotkeyRegistered)
        {
            UnregisterHotKey(hwnd, HOTKEY_ID);
            _isHotkeyRegistered = false;
        }
        _hwndSource?.RemoveHook(WndProc);
        try { _taskbarBar?.Close(); } catch { }
        _taskbarBar = null;
        _trayIcon?.Dispose();
        _http.Dispose();
        Log("=== DesktopLyrics 退出 ===");
    }

    private void SystemEvents_SessionSwitch(object sender, SessionSwitchEventArgs e)
    {
        if (e.Reason == SessionSwitchReason.SessionLock && _settings.ExitSlideshowOnLock)
        {
            Dispatcher.InvokeAsync(() =>
            {
                if (_isSlideshowMode)
                {
                    Log("检测到系统锁屏，自动退出沉浸轮播模式");
                    ExitSlideshowMode();
                }
            });
        }
    }

    private void ApplyHotkeySetting()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;

        if (_settings.EnableGlobalHotkey && !_isHotkeyRegistered)
        {
            if (RegisterHotKey(hwnd, HOTKEY_ID, MOD_CONTROL | MOD_ALT, VK_L))
            {
                _isHotkeyRegistered = true;
                Log("全局热键 Ctrl+Alt+L 注册成功");
            }
            else
            {
                Log("警告: 全局热键 Ctrl+Alt+L 注册失败（可能被其他程序占用）");
            }
        }
        else if (!_settings.EnableGlobalHotkey && _isHotkeyRegistered)
        {
            UnregisterHotKey(hwnd, HOTKEY_ID);
            _isHotkeyRegistered = false;
            Log("已关闭全局热键 Ctrl+Alt+L");
        }
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WM_HOTKEY && wParam.ToInt32() == HOTKEY_ID)
        {
            // In immersive slideshow the window must stay interactive (controls, drag, exit),
            // so the global hotkey acts as a global "exit immersive mode" instead of lock/unlock.
            if (_isSlideshowMode)
                ExitSlideshowMode();
            else
                SetClickThrough(!_isClickThrough);
            handled = true;
        }
        return IntPtr.Zero;
    }

    private void InitTrayIcon()
    {
        var menu = new System.Windows.Forms.ContextMenuStrip();

        _clickThroughMenuItem = new System.Windows.Forms.ToolStripMenuItem("锁定位置（鼠标穿透 Ctrl+Alt+L）")
        {
            Checked = _isClickThrough
        };
        _clickThroughMenuItem.Click += (_, _) => SetClickThrough(!_isClickThrough);

        var visibleItem = new System.Windows.Forms.ToolStripMenuItem("显示 / 隐藏桌面歌词");
        visibleItem.Click += (_, _) => ToggleLyricsVisibility();

        var themeItem = new System.Windows.Forms.ToolStripMenuItem("切换文字颜色（深色/浅色）");
        themeItem.Click += (_, _) => ToggleTheme();

        _slideshowMenuItem = new System.Windows.Forms.ToolStripMenuItem("进入沉浸图片轮播");
        _slideshowMenuItem.Click += (_, _) => ToggleSlideshowMode();

        var settingsItem = new System.Windows.Forms.ToolStripMenuItem("设置...");
        settingsItem.Click += (_, _) => OpenSettingsDialog();

        var logItem = new System.Windows.Forms.ToolStripMenuItem("打开运行日志");
        logItem.Click += (_, _) => OpenLogFile();

        var exitItem = new System.Windows.Forms.ToolStripMenuItem("退出");
        exitItem.Click += (_, _) => Close();

        menu.Items.Add(_clickThroughMenuItem);
        menu.Items.Add(visibleItem);
        menu.Items.Add(_slideshowMenuItem);
        menu.Items.Add(settingsItem);
        menu.Items.Add(themeItem);
        menu.Items.Add(logItem);
        menu.Items.Add(new System.Windows.Forms.ToolStripSeparator());
        menu.Items.Add(exitItem);

        _trayIcon = new System.Windows.Forms.NotifyIcon
        {
            Icon = System.Drawing.SystemIcons.Application,
            Text = "桌面歌词 (双击锁定/解锁 · 右键菜单)",
            ContextMenuStrip = menu,
            Visible = true
        };
        _trayIcon.DoubleClick += (_, _) => Dispatcher.Invoke(() =>
        {
            if (!IsVisible) Show();
            if (_isSlideshowMode) ExitSlideshowMode();
            else SetClickThrough(!_isClickThrough);
        });
    }

    private void SetClickThrough(bool enable)
    {
        if (enable && _isSlideshowMode)
        {
            // Locking (WS_EX_TRANSPARENT) during slideshow would make the whole fullscreen window
            // swallow no clicks at all (hover un-lock is disabled there) -> playback controls dead.
            Log("沉浸轮播模式下不支持锁定穿透，已忽略");
            return;
        }

        _isClickThrough = enable;
        if (_clickThroughMenuItem != null)
            _clickThroughMenuItem.Checked = enable;

        ApplyClickThroughStyle(enable);

        UpdateChromeVisibility();
        ResizeMode = enable ? ResizeMode.NoResize : ResizeMode.CanResizeWithGrip;
        Log($"鼠标穿透状态切换为: {enable}");
    }

    private void UpdateChromeVisibility()
    {
        bool showChrome = !_isSlideshowMode && !_isClickThrough && _isMouseOverWindow;
        DragBorder.Visibility = showChrome ? Visibility.Visible : Visibility.Hidden;
        BottomResizeThumb.Visibility = showChrome ? Visibility.Visible : Visibility.Hidden;
        RightResizeThumb.Visibility = showChrome ? Visibility.Visible : Visibility.Hidden;
    }

    private void ApplyClickThroughStyle(bool transparent)
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;

        int exStyle = GetWindowLong(hwnd, GWL_EXSTYLE) | WS_EX_TOOLWINDOW;
        if (transparent)
            exStyle |= WS_EX_TRANSPARENT;
        else
            exStyle &= ~WS_EX_TRANSPARENT;
        SetWindowLong(hwnd, GWL_EXSTYLE, exStyle);
    }

    private void ToggleTheme()
    {
        _isDarkText = !_isDarkText;
        _settings.IsDarkText = _isDarkText;
        _settings.Save();
        ApplyTextTheme();
    }

    private void RestoreWindowPlacement()
    {
        if (_settings.WindowWidth is >= 360 and <= 3840)
            Width = _settings.WindowWidth.Value;
        if (_settings.WindowHeight is >= 280 and <= 2160)
            Height = _settings.WindowHeight.Value;

        if (_settings.WindowLeft is double left && _settings.WindowTop is double top)
        {
            var source = PresentationSource.FromVisual(this);
            double dpiX = source?.CompositionTarget?.TransformToDevice.M11 ?? 1.0;
            double dpiY = source?.CompositionTarget?.TransformToDevice.M22 ?? 1.0;
            var rect = new System.Drawing.Rectangle(
                (int)(left * dpiX),
                (int)(top * dpiY),
                (int)(Width * dpiX),
                (int)(Height * dpiY));

            bool visibleOnAnyScreen = System.Windows.Forms.Screen.AllScreens.Any(s =>
            {
                var inter = System.Drawing.Rectangle.Intersect(s.WorkingArea, rect);
                return inter.Width >= 80 && inter.Height >= 80;
            });

            if (visibleOnAnyScreen)
            {
                Left = left;
                Top = top;
            }
        }
    }

    private void SchedulePlacementSave()
    {
        if (!_isWindowPlacementReady || _isSlideshowMode || WindowState != WindowState.Normal)
            return;
        _placementSaveTimer.Stop();
        _placementSaveTimer.Start();
    }

    private void SaveWindowPlacement()
    {
        if (_isSlideshowMode || WindowState != WindowState.Normal) return;
        _settings.WindowLeft = Math.Round(Left, 1);
        _settings.WindowTop = Math.Round(Top, 1);
        _settings.WindowWidth = Math.Round(Width, 1);
        _settings.WindowHeight = Math.Round(Height, 1);
        _settings.Save();
    }

    private void ApplySavedPreferences()
    {
        var (fontName, _) = BuiltInFonts[_fontIndex];
        var ff = new System.Windows.Media.FontFamily(fontName);
        TitleText.FontFamily = ff;
        ArtistText.FontFamily = ff;
        foreach (var tb in _lyricBlocks)
            tb.FontFamily = ff;
        ApplyFontSizes();
        ApplyTextTheme();
    }

    private void OpenLogFile()
    {
        try
        {
            if (!File.Exists(_logPath))
                File.WriteAllText(_logPath, string.Empty);
            Process.Start(new ProcessStartInfo("notepad.exe", _logPath) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Log($"打开日志失败: {ex.Message}");
        }
    }

    private void Window_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (!_isSlideshowMode && !_isClickThrough && e.ButtonState == MouseButtonState.Pressed)
        {
            DragMove();
            SaveWindowPlacement();
        }
    }

    private void LyricsHostGrid_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (!_isSlideshowMode || e.ButtonState != MouseButtonState.Pressed)
            return;

        if ((Keyboard.Modifiers & ModifierKeys.Control) == 0)
            return;

        _isDraggingSlideshowLyrics = true;
        _lyricsDragStartScreen = PointToScreen(e.GetPosition(this));
        _lyricsDragStartX = LyricsHostTrans.X;
        _lyricsDragStartY = LyricsHostTrans.Y;
        LyricsHostGrid.CaptureMouse();
        e.Handled = true;
    }

    private void LyricsHostGrid_MouseMove(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (!_isDraggingSlideshowLyrics) return;

        var cur = PointToScreen(e.GetPosition(this));
        var source = PresentationSource.FromVisual(this);
        double dpiX = source?.CompositionTarget?.TransformFromDevice.M11 ?? 1.0;
        double dpiY = source?.CompositionTarget?.TransformFromDevice.M22 ?? 1.0;
        LyricsHostTrans.X = _lyricsDragStartX + (cur.X - _lyricsDragStartScreen.X) * dpiX;
        LyricsHostTrans.Y = _lyricsDragStartY + (cur.Y - _lyricsDragStartScreen.Y) * dpiY;
    }

    private void LyricsHostGrid_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_isDraggingSlideshowLyrics) return;

        _isDraggingSlideshowLyrics = false;
        LyricsHostGrid.ReleaseMouseCapture();
        _settings.SlideshowLyricsOffsetX = LyricsHostTrans.X;
        _settings.SlideshowLyricsOffsetY = LyricsHostTrans.Y;
        _settings.Save();
        e.Handled = true;
    }

    private void Window_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (_isSlideshowMode)
        {
            if (e.Key == Key.Escape)
            {
                ExitSlideshowMode();
                e.Handled = true;
                return;
            }
            if (e.Key == Key.Space)
            {
                _ = TogglePlayPauseAsync();
                e.Handled = true;
                return;
            }
            if (e.Key == Key.Left)
            {
                _ = SkipPreviousAsync();
                e.Handled = true;
                return;
            }
            if (e.Key == Key.Right)
            {
                _ = SkipNextAsync();
                e.Handled = true;
                return;
            }
            UpdateSlideshowCtrlOverlay();
        }
    }

    private void Window_PreviewKeyUp(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (_isSlideshowMode)
            UpdateSlideshowCtrlOverlay();
    }

    private void UpdateSlideshowCtrlOverlay()
    {
        bool show = _isSlideshowMode && (Keyboard.Modifiers & ModifierKeys.Control) != 0;
        if (show == _isCtrlOverlayVisible) return;
        _isCtrlOverlayVisible = show;

        var vis = show ? Visibility.Visible : Visibility.Collapsed;
        LyricsGuideBorder.Visibility = vis;
        LyricsRightResizeThumb.Visibility = vis;
        LyricsBottomResizeThumb.Visibility = vis;
        LyricsCornerResizeThumb.Visibility = vis;
        LyricsHostGrid.Cursor = show ? System.Windows.Input.Cursors.SizeAll : null;
    }

    private void LyricsRightResizeThumb_DragDelta(object sender, DragDeltaEventArgs e)
    {
        if (!_isSlideshowMode) return;
        double curW = double.IsNaN(LyricsHostGrid.Width) ? LyricsHostGrid.ActualWidth : LyricsHostGrid.Width;
        LyricsHostGrid.Width = Math.Clamp(curW + e.HorizontalChange, 280, Math.Max(400, ActualWidth - 40));
    }

    private void LyricsBottomResizeThumb_DragDelta(object sender, DragDeltaEventArgs e)
    {
        if (!_isSlideshowMode) return;
        double curH = double.IsNaN(LyricScrollViewer.Height) ? LyricScrollViewer.ActualHeight : LyricScrollViewer.Height;
        double nextH = Math.Clamp(curH + e.VerticalChange, 160, Math.Max(240, ActualHeight - 120));
        LyricScrollViewer.Height = nextH;
        LyricScrollViewer.MaxHeight = nextH;
    }

    private void LyricsCornerResizeThumb_DragDelta(object sender, DragDeltaEventArgs e)
    {
        LyricsRightResizeThumb_DragDelta(sender, e);
        LyricsBottomResizeThumb_DragDelta(sender, e);
    }

    private void LyricsResizeThumb_DragCompleted(object sender, DragCompletedEventArgs e)
    {
        if (!_isSlideshowMode) return;
        _settings.SlideshowLyricsWidth = Math.Round(double.IsNaN(LyricsHostGrid.Width) ? LyricsHostGrid.ActualWidth : LyricsHostGrid.Width, 1);
        _settings.SlideshowLyricsHeight = Math.Round(double.IsNaN(LyricScrollViewer.Height) ? LyricScrollViewer.ActualHeight : LyricScrollViewer.Height, 1);
        _settings.Save();
    }

    private void BottomResizeThumb_DragDelta(object sender, DragDeltaEventArgs e)
    {
        Height = Math.Max(MinHeight, Height + e.VerticalChange);
    }

    private void RightResizeThumb_DragDelta(object sender, DragDeltaEventArgs e)
    {
        Width = Math.Max(MinWidth, Width + e.HorizontalChange);
    }

    private void ResizeThumb_DragCompleted(object sender, DragCompletedEventArgs e) => SaveWindowPlacement();

    private void Window_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (!_isClickThrough)
        {
            AdjustFontScale(e.Delta > 0 ? 0.08 : -0.08);
            e.Handled = true;
        }
    }

    private void AdjustFontScale(double delta)
    {
        _fontScale = Math.Clamp(Math.Round(_fontScale + delta, 2), 0.7, 2.2);
        _settings.FontScale = _fontScale;
        _settings.Save();
        ApplyFontSizes();
        Log($"字体缩放调整为: {_fontScale:F2}x");
    }

    private void ResetFontScale()
    {
        _fontScale = 1.0;
        _settings.FontScale = 1.0;
        _settings.Save();
        ApplyFontSizes();
        Log("字体缩放已重置为 1.00x");
    }

    private void UpdateTargetScrollOffset()
    {
        if (_activeIndex < 0 || _activeIndex >= _lyricBlocks.Count) return;

        var activeBlock = _lyricBlocks[_activeIndex];
        var transform = activeBlock.TransformToAncestor(LyricPanel);
        var pos = transform.Transform(new System.Windows.Point(0, 0));
        double yInScrollViewer = LyricPanel.Margin.Top + pos.Y;
        _targetScrollOffset = Math.Max(0, yInScrollViewer - (LyricScrollViewer.ActualHeight * 0.30) + (activeBlock.ActualHeight / 2));
    }

    private void SelectFontIndex(int index)
    {
        _fontIndex = Math.Clamp(index, 0, BuiltInFonts.Length - 1);
        _settings.FontIndex = _fontIndex;
        _settings.Save();
        var (fontName, _) = BuiltInFonts[_fontIndex];

        var ff = new System.Windows.Media.FontFamily(fontName);
        TitleText.FontFamily = ff;
        ArtistText.FontFamily = ff;
        foreach (var tb in _lyricBlocks)
            tb.FontFamily = ff;

        ApplyFontSizes();
        Log($"切换字体为: {fontName}");
    }

    private void ApplyFontSizes()
    {
        TitleText.FontSize = BaseTitleFontSize * _fontScale;
        ArtistText.FontSize = BaseArtistFontSize * _fontScale;

        for (int i = 0; i < _lyricBlocks.Count; i++)
        {
            bool isActive = i == _activeIndex;
            _lyricBlocks[i].FontSize = (isActive ? BaseLyricActiveFontSize : BaseLyricInactiveFontSize) * _fontScale;
        }

        if (_activeIndex >= 0 && _activeIndex < _lyricBlocks.Count)
        {
            Dispatcher.InvokeAsync(UpdateTargetScrollOffset, DispatcherPriority.Loaded);
        }
    }

    private async Task SkipPreviousAsync()
    {
        if (_currentSession != null)
        {
            Log("点击: 上一曲");
            await _currentSession.TrySkipPreviousAsync();
        }
    }

    private async Task TogglePlayPauseAsync()
    {
        if (_currentSession != null)
        {
            Log("点击: 播放/暂停");
            await _currentSession.TryTogglePlayPauseAsync();
        }
    }

    private async Task SkipNextAsync()
    {
        if (_currentSession != null)
        {
            Log("点击: 下一曲");
            await _currentSession.TrySkipNextAsync();
        }
    }

    private async Task InitSmtcAsync()
    {
        try
        {
            _smtcManager = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
            _smtcManager.SessionsChanged += (_, _) => Dispatcher.InvokeAsync(AttachBestSessionAsync);
            _smtcManager.CurrentSessionChanged += (_, _) => Dispatcher.InvokeAsync(AttachBestSessionAsync);
            await AttachBestSessionAsync();
        }
        catch (Exception ex)
        {
            Log($"SMTC 初始化失败: {ex}");
            TitleText.Text = "SMTC 初始化失败";
            ArtistText.Text = ex.Message;
        }
    }

    private async Task AttachBestSessionAsync()
    {
        if (_smtcManager == null) return;

        var sessions = _smtcManager.GetSessions();
        Log($"检测到 {sessions.Count} 个 SMTC 会话: {string.Join(", ", sessions.Select(s => s.SourceAppUserModelId))}");

        var session = sessions.FirstOrDefault(s =>
            s.SourceAppUserModelId.Contains("QQMusic", StringComparison.OrdinalIgnoreCase))
            ?? _smtcManager.GetCurrentSession();

        if (_currentSession != null && _currentSession != session)
        {
            _currentSession.MediaPropertiesChanged -= Session_MediaPropertiesChanged;
            _currentSession.PlaybackInfoChanged -= Session_PlaybackInfoChanged;
            _currentSession.TimelinePropertiesChanged -= Session_TimelinePropertiesChanged;
        }

        _currentSession = session;
        if (_currentSession == null)
        {
            TitleText.Text = "等待播放音乐...";
            ArtistText.Text = "打开 QQ音乐 即可自动同步";
            _isPlaying = false;
            _taskbarBar?.UpdateTrack("等待播放...", string.Empty);
            _taskbarBar?.UpdatePlaybackState(false);
            return;
        }

        Log($"绑定会话: {_currentSession.SourceAppUserModelId}");
        _currentSession.MediaPropertiesChanged += Session_MediaPropertiesChanged;
        _currentSession.PlaybackInfoChanged += Session_PlaybackInfoChanged;
        _currentSession.TimelinePropertiesChanged += Session_TimelinePropertiesChanged;

        SyncPlaybackState();
        await SyncMediaPropertiesAsync();
    }

    private void Session_MediaPropertiesChanged(GlobalSystemMediaTransportControlsSession sender, MediaPropertiesChangedEventArgs args)
        => Dispatcher.InvokeAsync(SyncMediaPropertiesAsync);

    private void Session_PlaybackInfoChanged(GlobalSystemMediaTransportControlsSession sender, PlaybackInfoChangedEventArgs args)
        => Dispatcher.InvokeAsync(SyncPlaybackState);

    private void Session_TimelinePropertiesChanged(GlobalSystemMediaTransportControlsSession sender, TimelinePropertiesChangedEventArgs args)
        => Dispatcher.InvokeAsync(SyncTimeline);

    private void SyncPlaybackState()
    {
        if (_currentSession == null) return;
        var info = _currentSession.GetPlaybackInfo();
        _isPlaying = info.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
        _taskbarBar?.UpdatePlaybackState(_isPlaying);
        SyncTimeline();
    }

    private void SyncTimeline()
    {
        if (_currentSession == null) return;
        var timeline = _currentSession.GetTimelineProperties();
        _basePosition = timeline.Position;
        _baseTimestamp = DateTime.UtcNow;
    }

    private async Task SyncMediaPropertiesAsync()
    {
        if (_currentSession == null) return;
        try
        {
            var props = await _currentSession.TryGetMediaPropertiesAsync();
            var title = props.Title?.Trim() ?? string.Empty;
            var artist = props.Artist?.Trim() ?? string.Empty;
            var album = props.AlbumTitle?.Trim() ?? string.Empty;
            var key = $"{title}|{artist}";

            Log($"SMTC 媒体信息: Title='{title}', Artist='{artist}', Album='{album}'");
            if (string.IsNullOrEmpty(title) || key == _currentTrackKey) return;
            _currentTrackKey = key;

            TitleText.Text = title;
            ArtistText.Text = string.IsNullOrEmpty(artist) ? "未知歌手" : artist;
            _taskbarBar?.UpdateTrack(title, artist);
            SyncTimeline();
            var durationSec = (int)Math.Round(_currentSession.GetTimelineProperties().EndTime.TotalSeconds);

            await LoadLyricsAsync(title, artist, album, durationSec);
        }
        catch (Exception ex)
        {
            Log($"读取 SMTC 媒体信息异常: {ex.Message}");
        }
    }

    private async Task LoadLyricsAsync(string title, string artist, string album, int durationSec)
    {
        SetPlaceholderLyrics("正在搜索歌词...");

        var cleanTitle = Regex.Replace(title, @"\s*[\(（].*?[\)）]", "").Trim();
        var cleanArtist = Regex.Replace(artist, @"[/、&]", " ").Trim();

        string? lrcText = TryReadLocalCache(title, cleanTitle, artist)
                       ?? await FetchFromQqMusicAsync(title, cleanTitle, artist, cleanArtist, album, durationSec)
                       ?? (string.IsNullOrEmpty(cleanArtist) ? null : await FetchFromQqMusicAsync(title, cleanTitle, artist, string.Empty, album, durationSec))
                       ?? await FetchFromLrcLibAsync(cleanTitle, cleanArtist)
                       ?? (string.IsNullOrEmpty(cleanArtist) ? null : await FetchFromLrcLibAsync(cleanTitle, string.Empty));

        if (string.IsNullOrWhiteSpace(lrcText))
        {
            Log($"未找到任何歌词: '{title}' - '{artist}'");
            SetPlaceholderLyrics("暂无歌词（可点击上方“📄 日志”排查）");
            return;
        }

        var parsed = ParseLrc(lrcText);
        Log($"歌词解析完成: 共 {parsed.Count} 行");
        if (parsed.Count == 0)
        {
            SetPlaceholderLyrics("纯音乐 / 无同步歌词");
            return;
        }

        _lyrics = parsed;
        _activeIndex = -1;
        RenderLyricLines();
    }

    private string? TryReadLocalCache(string title, string cleanTitle, string artist)
    {
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        var candidateDirs = new[]
        {
            Path.Combine(appData, "Tencent", "QQMusic", "QQMusicCache", "QQMusicLyricNew"),
            Path.Combine(appData, "Tencent", "QQMusic", "QQMusicCache", "QQMusicLyric"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyMusic), "QQMusic"),
            @"C:\QQMusicCache\QQMusicLyricNew",
            @"D:\QQMusicCache\QQMusicLyricNew",
            @"E:\QQMusicCache\QQMusicLyricNew"
        };

        var primaryArtist = artist.Split(new[] { '/', '、', '&' }, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.Trim() ?? string.Empty;

        foreach (var dir in candidateDirs)
        {
            if (!Directory.Exists(dir)) continue;
            try
            {
                var qrcMatches = Directory.EnumerateFiles(dir, "*.qrc", SearchOption.AllDirectories)
                    .Where(f =>
                    {
                        var name = Path.GetFileNameWithoutExtension(f);
                        return name.Contains(title, StringComparison.OrdinalIgnoreCase) ||
                               (!string.IsNullOrEmpty(cleanTitle) && name.Contains(cleanTitle, StringComparison.OrdinalIgnoreCase));
                    })
                    .OrderByDescending(f => !string.IsNullOrEmpty(primaryArtist) && Path.GetFileNameWithoutExtension(f).Contains(primaryArtist, StringComparison.OrdinalIgnoreCase))
                    .ThenByDescending(File.GetLastWriteTimeUtc);

                foreach (var qrcFile in qrcMatches)
                {
                    try
                    {
                        var decrypted = QrcDecrypter.DecryptQrcFileToLrc(qrcFile);
                        if (!string.IsNullOrWhiteSpace(decrypted))
                        {
                            Log($"命中本地 QRC 缓存: {qrcFile}");
                            return decrypted;
                        }
                    }
                    catch (Exception ex)
                    {
                        Log($"本地 QRC 解密失败（可能格式已更新，自动回退在线接口）: {qrcFile} -> {ex.Message}");
                    }
                }

                var lrcFiles = Directory.EnumerateFiles(dir, "*.lrc", SearchOption.AllDirectories);
                foreach (var file in lrcFiles)
                {
                    var name = Path.GetFileNameWithoutExtension(file);
                    if (name.Contains(title, StringComparison.OrdinalIgnoreCase) ||
                        (!string.IsNullOrEmpty(cleanTitle) && name.Contains(cleanTitle, StringComparison.OrdinalIgnoreCase)))
                    {
                        Log($"命中本地 LRC 缓存: {file}");
                        return File.ReadAllText(file, Encoding.UTF8);
                    }
                }
            }
            catch (Exception ex)
            {
                Log($"扫描本地目录 {dir} 失败: {ex.Message}");
            }
        }
        return null;
    }

    private async Task<string?> FetchFromQqMusicAsync(string rawTitle, string cleanTitle, string rawArtist, string searchArtist, string album, int durationSec)
    {
        try
        {
            var query = Uri.EscapeDataString($"{cleanTitle} {searchArtist}".Trim());
            var searchUrl = $"https://c.y.qq.com/soso/fcgi-bin/client_search_cp?w={query}&format=json&p=1&n=10";
            Log($"请求 QQ音乐搜索: {searchUrl}");

            using var searchReq = new HttpRequestMessage(HttpMethod.Get, searchUrl);
            searchReq.Headers.Referrer = new Uri("https://y.qq.com/");

            using var searchResp = await _http.SendAsync(searchReq);
            var searchBody = await searchResp.Content.ReadAsStringAsync();
            Log($"QQ音乐搜索状态: {(int)searchResp.StatusCode}, 长度: {searchBody.Length}");
            if (!searchResp.IsSuccessStatusCode) return null;

            using var doc = JsonDocument.Parse(ExtractJson(searchBody));
            var list = doc.RootElement.GetProperty("data").GetProperty("song").GetProperty("list");
            if (list.GetArrayLength() == 0)
            {
                Log("QQ音乐搜索结果为空");
                return null;
            }

            JsonElement bestItem = list[0];
            int bestScore = int.MinValue;
            foreach (var item in list.EnumerateArray())
            {
                int score = ScoreSongCandidate(item, rawTitle, cleanTitle, rawArtist, album, durationSec);
                if (score > bestScore)
                {
                    bestScore = score;
                    bestItem = item;
                }
            }

            var songMid = bestItem.GetProperty("songmid").GetString();
            var songName = bestItem.GetProperty("songname").GetString();
            var interval = bestItem.TryGetProperty("interval", out var iv) ? iv.GetInt32() : 0;
            Log($"QQ音乐匹配歌曲: {songName} (songmid={songMid}, 时长={interval}s, 得分={bestScore}, SMTC时长={durationSec}s)");
            if (string.IsNullOrEmpty(songMid)) return null;

            var lrcUrl = $"https://c.y.qq.com/lyric/fcgi-bin/fcg_query_lyric_new.fcg?songmid={songMid}&format=json&nobase64=0";
            using var lrcReq = new HttpRequestMessage(HttpMethod.Get, lrcUrl);
            lrcReq.Headers.Referrer = new Uri("https://y.qq.com/portal/player.html");

            using var lrcResp = await _http.SendAsync(lrcReq);
            var lrcBody = await lrcResp.Content.ReadAsStringAsync();
            Log($"QQ音乐歌词接口状态: {(int)lrcResp.StatusCode}, 长度: {lrcBody.Length}");
            if (!lrcResp.IsSuccessStatusCode) return null;

            using var lrcDoc = JsonDocument.Parse(ExtractJson(lrcBody));
            if (!lrcDoc.RootElement.TryGetProperty("lyric", out var lyricProp))
            {
                Log($"QQ音乐歌词响应无 lyric 字段: {lrcBody[..Math.Min(200, lrcBody.Length)]}");
                return null;
            }

            var base64 = lyricProp.GetString();
            if (string.IsNullOrEmpty(base64)) return null;

            return Encoding.UTF8.GetString(Convert.FromBase64String(base64));
        }
        catch (Exception ex)
        {
            Log($"QQ音乐接口异常: {ex.Message}");
            return null;
        }
    }

    private static int ScoreSongCandidate(JsonElement item, string rawTitle, string cleanTitle, string rawArtist, string album, int durationSec)
    {
        int score = 0;
        var songName = item.TryGetProperty("songname", out var sn) ? sn.GetString() ?? string.Empty : string.Empty;
        var songClean = Regex.Replace(songName, @"\s*[\(（].*?[\)）]", "").Trim();

        if (string.Equals(songName, rawTitle, StringComparison.OrdinalIgnoreCase))
            score += 100;
        else if (string.Equals(songClean, cleanTitle, StringComparison.OrdinalIgnoreCase))
            score += 40;
        else if (songName.Contains(cleanTitle, StringComparison.OrdinalIgnoreCase))
            score += 10;
        else
            score -= 60;

        string[] variantKeywords = ["DJ", "Remix", "Live", "伴奏", "翻唱", "铃声", "版"];
        bool rawHasVariant = variantKeywords.Any(k => rawTitle.Contains(k, StringComparison.OrdinalIgnoreCase));
        if (!rawHasVariant && variantKeywords.Any(k => songName.Contains(k, StringComparison.OrdinalIgnoreCase)))
            score -= 70;

        if (!string.IsNullOrEmpty(rawArtist) && item.TryGetProperty("singer", out var singers) && singers.ValueKind == JsonValueKind.Array)
        {
            var artistTokens = rawArtist.Split(['/', '、', '&', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            bool anySingerMatch = false;
            foreach (var s in singers.EnumerateArray())
            {
                var name = s.TryGetProperty("name", out var n) ? n.GetString() ?? string.Empty : string.Empty;
                if (artistTokens.Any(t => name.Contains(t, StringComparison.OrdinalIgnoreCase) || t.Contains(name, StringComparison.OrdinalIgnoreCase)))
                {
                    anySingerMatch = true;
                    break;
                }
            }
            score += anySingerMatch ? 60 : -50;
        }

        if (!string.IsNullOrEmpty(album) && item.TryGetProperty("albumname", out var an))
        {
            var albumName = an.GetString() ?? string.Empty;
            if (string.Equals(albumName, album, StringComparison.OrdinalIgnoreCase))
                score += 50;
            else if (albumName.Contains(album, StringComparison.OrdinalIgnoreCase))
                score += 20;
        }

        if (durationSec > 0 && item.TryGetProperty("interval", out var iv))
        {
            int interval = iv.GetInt32();
            if (interval > 0)
            {
                int diff = Math.Abs(interval - durationSec);
                if (diff <= 2) score += 80;
                else if (diff <= 5) score += 40;
                else if (diff > 15) score -= 50;
            }
        }

        return score;
    }

    private async Task<string?> FetchFromLrcLibAsync(string title, string artist)
    {
        try
        {
            var query = Uri.EscapeDataString($"{title} {artist}".Trim());
            var url = $"https://lrclib.net/api/search?q={query}";
            Log($"请求 LRCLIB: {url}");
            var json = await _http.GetStringAsync(url);
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.GetArrayLength() == 0)
            {
                Log("LRCLIB 搜索结果为空");
                return null;
            }

            foreach (var item in doc.RootElement.EnumerateArray())
            {
                if (item.TryGetProperty("syncedLyrics", out var synced) && synced.ValueKind == JsonValueKind.String)
                {
                    Log("LRCLIB 命中同步歌词");
                    return synced.GetString();
                }
            }
            return null;
        }
        catch (Exception ex)
        {
            Log($"LRCLIB 异常: {ex.Message}");
            return null;
        }
    }

    private static string ExtractJson(string raw)
    {
        raw = raw.Trim();
        if (raw.StartsWith('{') || raw.StartsWith('[')) return raw;
        int start = raw.IndexOf('{');
        int end = raw.LastIndexOf('}');
        return (start >= 0 && end > start) ? raw[start..(end + 1)] : raw;
    }

    private static List<LyricLine> ParseLrc(string rawLrc)
    {
        var result = new List<LyricLine>();
        foreach (var rawLine in rawLrc.Split('\n'))
        {
            var matches = LrcRegex.Matches(rawLine.Trim());
            if (matches.Count == 0) continue;

            var text = LrcRegex.Replace(rawLine.Trim(), string.Empty).Trim();
            if (string.IsNullOrEmpty(text)) continue;

            foreach (Match m in matches)
            {
                int min = int.Parse(m.Groups[1].Value);
                int sec = int.Parse(m.Groups[2].Value);
                int ms = 0;
                if (m.Groups[3].Success)
                {
                    var frac = m.Groups[3].Value;
                    ms = frac.Length == 2 ? int.Parse(frac) * 10 : int.Parse(frac);
                }
                result.Add(new LyricLine(new TimeSpan(0, 0, min, sec, ms), text));
            }
        }
        return result.OrderBy(l => l.Time).ToList();
    }

    private void SetPlaceholderLyrics(string message)
    {
        _lyrics.Clear();
        _activeIndex = -1;
        _lyricBlocks.Clear();
        LyricPanel.Children.Clear();

        var tb = CreateLyricTextBlock(message, isActive: false);
        _lyricBlocks.Add(tb);
        LyricPanel.Children.Add(tb);
    }

    private void RenderLyricLines()
    {
        _lyricBlocks.Clear();
        LyricPanel.Children.Clear();

        foreach (var line in _lyrics)
        {
            var tb = CreateLyricTextBlock(line.Text, isActive: false);
            _lyricBlocks.Add(tb);
            LyricPanel.Children.Add(tb);
        }
        ApplyTextTheme();
    }

    private TextBlock CreateLyricTextBlock(string text, bool isActive)
    {
        return new TextBlock
        {
            Text = text,
            FontFamily = new System.Windows.Media.FontFamily(BuiltInFonts[_fontIndex].Name),
            FontSize = (isActive ? BaseLyricActiveFontSize : BaseLyricInactiveFontSize) * _fontScale,
            FontWeight = isActive ? FontWeights.SemiBold : FontWeights.Normal,
            TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 6, 0, 6),
            Foreground = GetLineBrush(isActive),
            Effect = CreateShadowEffect()
        };
    }

    private System.Windows.Media.Brush GetLineBrush(bool isActive)
    {
        if (isActive)
            return new SolidColorBrush(System.Windows.Media.Color.FromRgb(255, 106, 51));

        return _isDarkText
            ? new SolidColorBrush(System.Windows.Media.Color.FromRgb(65, 65, 65))
            : new SolidColorBrush(System.Windows.Media.Color.FromRgb(235, 235, 235));
    }

    private DropShadowEffect CreateShadowEffect()
    {
        return new DropShadowEffect
        {
            Color = _isDarkText ? Colors.White : Colors.Black,
            BlurRadius = 5,
            ShadowDepth = 0,
            Opacity = 0.75
        };
    }

    private void ApplyTextTheme()
    {
        var titleColor = _isDarkText ? System.Windows.Media.Color.FromRgb(34, 34, 34) : Colors.White;
        var artistColor = _isDarkText ? System.Windows.Media.Color.FromRgb(102, 102, 102) : System.Windows.Media.Color.FromRgb(200, 200, 200);

        TitleText.Foreground = new SolidColorBrush(titleColor);
        TitleText.Effect = CreateShadowEffect();
        ArtistText.Foreground = new SolidColorBrush(artistColor);
        ArtistText.Effect = CreateShadowEffect();

        for (int i = 0; i < _lyricBlocks.Count; i++)
        {
            _lyricBlocks[i].Foreground = GetLineBrush(i == _activeIndex);
            _lyricBlocks[i].Effect = CreateShadowEffect();
        }
    }

    private void UpdateHeaderHoverState()
    {
        if (!IsVisible || ActualWidth <= 0 || _isClickThrough || _isSlideshowMode || !GetCursorPos(out var pt))
            return;

        try
        {
            var winTopLeft = PointToScreen(new System.Windows.Point(0, 0));
            var winBottomRight = PointToScreen(new System.Windows.Point(ActualWidth, ActualHeight));
            bool overWindow = pt.X >= winTopLeft.X && pt.X <= winBottomRight.X &&
                              pt.Y >= winTopLeft.Y && pt.Y <= winBottomRight.Y;
            if (overWindow != _isMouseOverWindow)
            {
                _isMouseOverWindow = overWindow;
                UpdateChromeVisibility();
            }
        }
        catch
        {
            // Ignore if visual is not yet connected to PresentationSource
        }
    }

    private void Timer_Tick(object? sender, EventArgs e)
    {
        UpdateHeaderHoverState();
        if (_isSlideshowMode)
            UpdateSlideshowCtrlOverlay();

        if (_lyrics.Count > 0)
        {
            var currentPos = _isPlaying
                ? _basePosition + (DateTime.UtcNow - _baseTimestamp)
                : _basePosition;

            int newIndex = -1;
            for (int i = 0; i < _lyrics.Count; i++)
            {
                if (_lyrics[i].Time <= currentPos)
                    newIndex = i;
                else
                    break;
            }

            if (newIndex != _activeIndex && newIndex >= 0 && newIndex < _lyricBlocks.Count)
            {
                if (_activeIndex >= 0 && _activeIndex < _lyricBlocks.Count)
                {
                    _lyricBlocks[_activeIndex].Foreground = GetLineBrush(false);
                    _lyricBlocks[_activeIndex].FontSize = BaseLyricInactiveFontSize * _fontScale;
                    _lyricBlocks[_activeIndex].FontWeight = FontWeights.Normal;
                }

                _activeIndex = newIndex;
                var activeBlock = _lyricBlocks[_activeIndex];
                activeBlock.Foreground = GetLineBrush(true);
                activeBlock.FontSize = BaseLyricActiveFontSize * _fontScale;
                activeBlock.FontWeight = FontWeights.SemiBold;

                UpdateTargetScrollOffset();
            }
        }

        double currentOffset = LyricScrollViewer.VerticalOffset;
        double diff = _targetScrollOffset - currentOffset;
        if (Math.Abs(diff) > 0.5)
        {
            LyricScrollViewer.ScrollToVerticalOffset(currentOffset + diff * 0.22);
        }
    }

    private void OpenSettingsDialog()
    {
        var win = new SettingsWindow(_settings)
        {
            Owner = IsVisible ? this : null
        };
        if (win.ShowDialog() == true)
        {
            _fontScale = Math.Clamp(_settings.FontScale, 0.7, 2.2);
            _fontIndex = Math.Clamp(_settings.FontIndex, 0, BuiltInFonts.Length - 1);
            if (!_isSlideshowMode)
                _isDarkText = _settings.IsDarkText;
            ApplySavedPreferences();
            ApplyHotkeySetting();
            _taskbarBar?.RefreshLayout();
            if (win.ResetPlacementRequested && !_isSlideshowMode)
            {
                Width = 620;
                Height = 640;
                Left = (SystemParameters.PrimaryScreenWidth - Width) / 2;
                Top = (SystemParameters.PrimaryScreenHeight - Height) / 2;
            }
            if (_isSlideshowMode)
            {
                LoadSlideshowFiles();
                SlideshowBg.ApplySettings();
                SlideshowBg.SetFiles(_slideshowFiles);
                ApplySlideshowDurationTimer();
                LyricsHostTrans.X = _settings.SlideshowLyricsOffsetX;
                LyricsHostTrans.Y = _settings.SlideshowLyricsOffsetY;
                LyricsHostGrid.Width = Math.Clamp(_settings.SlideshowLyricsWidth, 280, 1800);
                double h = Math.Clamp(_settings.SlideshowLyricsHeight, 160, 1200);
                LyricScrollViewer.Height = h;
                LyricScrollViewer.MaxHeight = h;
                foreach (var mirror in _mirrorWindows)
                {
                    mirror.ApplySettings();
                    mirror.SetFiles(_slideshowFiles);
                }
                SetThreadExecutionState(_settings.PreventSleepInSlideshow ? ES_CONTINUOUS | ES_DISPLAY_REQUIRED : ES_CONTINUOUS);
            }
            else if (win.StartSlideshowRequested)
            {
                EnterSlideshowMode();
            }
        }
    }

    private void ToggleSlideshowMode()
    {
        if (_isSlideshowMode)
            ExitSlideshowMode();
        else
            EnterSlideshowMode();
    }

    private void EnterSlideshowMode()
    {
        if (!LoadSlideshowFiles())
        {
            OpenSettingsDialog();
            return;
        }

        _savedRect = ScreenHelper.GetRect(this);
        _savedClickThrough = _isClickThrough;
        _savedDarkText = _isDarkText;

        _isSlideshowMode = true;
        // The immersive window must always be interactive: drop any lock/click-through state while it is active
        _isClickThrough = false;
        if (_clickThroughMenuItem != null)
            _clickThroughMenuItem.Checked = false;
        if (_slideshowMenuItem != null)
            _slideshowMenuItem.Checked = true;

        ApplyClickThroughStyle(false);
        ResizeMode = ResizeMode.NoResize;
        RootGrid.Margin = new Thickness(0);

        var allScreens = System.Windows.Forms.Screen.AllScreens;
        var targetScreens = (_settings.SelectedScreens is { Count: > 0 })
            ? allScreens.Where(s => _settings.SelectedScreens.Contains(s.DeviceName)).ToList()
            : new List<System.Windows.Forms.Screen>();
        if (targetScreens.Count == 0)
            targetScreens.Add(System.Windows.Forms.Screen.FromHandle(new WindowInteropHelper(this).Handle));

        // Lyrics are shown exactly once: on the chosen lyrics screen (if it is selected), otherwise the first selected screen
        var lyricsScreen = targetScreens.FirstOrDefault(s => s.DeviceName == _settings.LyricsScreen) ?? targetScreens[0];
        ScreenHelper.PlaceOnScreen(this, lyricsScreen);

        SlideshowLayer.Visibility = Visibility.Visible;
        LyricsHostGrid.MaxWidth = 1800;
        LyricsHostGrid.Width = Math.Clamp(_settings.SlideshowLyricsWidth, 280, 1800);
        LyricsHostGrid.VerticalAlignment = VerticalAlignment.Center;
        LyricsHostGrid.HorizontalAlignment = System.Windows.HorizontalAlignment.Center;
        double savedH = Math.Clamp(_settings.SlideshowLyricsHeight, 160, 1200);
        LyricScrollViewer.Height = savedH;
        LyricScrollViewer.MaxHeight = savedH;
        LyricsHostGrid.Margin = new Thickness(24);
        LyricsHostGrid.Cursor = null;
        UpdateSlideshowCtrlOverlay();
        LyricsHostTrans.X = _settings.SlideshowLyricsOffsetX;
        LyricsHostTrans.Y = _settings.SlideshowLyricsOffsetY;

        // Force light text with dark shadow over dark-masked slideshow background
        _isDarkText = false;
        ApplyTextTheme();
        UpdateChromeVisibility();

        CloseMirrorWindows();
        foreach (var screen in targetScreens.Where(s => s.DeviceName != lyricsScreen.DeviceName))
        {
            var mirror = new SlideshowMirrorWindow(screen, _settings, _slideshowFiles, ExitSlideshowMode);
            _mirrorWindows.Add(mirror);
            mirror.Show();
        }

        if (_settings.PreventSleepInSlideshow)
            SetThreadExecutionState(ES_CONTINUOUS | ES_DISPLAY_REQUIRED);

        SlideshowBg.Start(_settings, _slideshowFiles);
        ApplySlideshowDurationTimer();
        Focus();
        Log($"进入沉浸图片轮播模式: 屏幕={targetScreens.Count}个(歌词在 {lyricsScreen.DeviceName} {lyricsScreen.Bounds.Width}x{lyricsScreen.Bounds.Height}), 图片={_slideshowFiles.Count}张, 动效={_settings.SlideshowEffect}, 适配={_settings.SlideshowFit}, 间隔={_settings.SlideshowIntervalSeconds}s, 总时长={(_settings.SlideshowDurationMinutes > 0 ? _settings.SlideshowDurationMinutes + "分钟" : "不限制")}");
    }

    private void ApplySlideshowDurationTimer()
    {
        _slideshowDurationTimer.Stop();
        if (_settings.SlideshowDurationMinutes > 0)
        {
            _slideshowDurationTimer.Interval = TimeSpan.FromMinutes(_settings.SlideshowDurationMinutes);
            _slideshowDurationTimer.Start();
        }
    }

    private void CloseMirrorWindows()
    {
        foreach (var mirror in _mirrorWindows)
        {
            try { mirror.Close(); } catch { }
        }
        _mirrorWindows.Clear();
    }

    private void ExitSlideshowMode()
    {
        if (!_isSlideshowMode) return;

        _slideshowDurationTimer.Stop();
        SlideshowBg.Stop();
        SetThreadExecutionState(ES_CONTINUOUS);
        CloseMirrorWindows();

        _isSlideshowMode = false;
        UpdateSlideshowCtrlOverlay();
        if (_slideshowMenuItem != null)
            _slideshowMenuItem.Checked = false;

        SlideshowLayer.Visibility = Visibility.Collapsed;

        LyricsHostGrid.Width = double.NaN;
        LyricsHostGrid.MaxWidth = double.PositiveInfinity;
        LyricsHostGrid.VerticalAlignment = VerticalAlignment.Stretch;
        LyricsHostGrid.HorizontalAlignment = System.Windows.HorizontalAlignment.Stretch;
        LyricScrollViewer.Height = double.NaN;
        LyricScrollViewer.MaxHeight = double.PositiveInfinity;
        LyricsHostGrid.Margin = new Thickness(0);
        LyricsHostGrid.Cursor = null;
        LyricsHostTrans.X = 0;
        LyricsHostTrans.Y = 0;

        RootGrid.Margin = new Thickness(10);
        ScreenHelper.PlaceExact(this, _savedRect.Left, _savedRect.Top, _savedRect.Width, _savedRect.Height);

        _isDarkText = _savedDarkText;
        ApplyTextTheme();
        SetClickThrough(_savedClickThrough);
        Log("退出沉浸图片轮播模式");
    }

    private bool LoadSlideshowFiles()
    {
        _slideshowFiles = new List<string>();

        var folder = _settings.SlideshowFolder;
        if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
            return false;

        string[] exts = [".jpg", ".jpeg", ".png", ".webp", ".bmp"];
        try
        {
            _slideshowFiles = Directory.EnumerateFiles(folder, "*.*", SearchOption.AllDirectories)
                .Where(f => exts.Contains(Path.GetExtension(f).ToLowerInvariant()))
                .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
        catch (Exception ex)
        {
            Log($"扫描轮播图片目录失败: {ex.Message}");
            return false;
        }

        return _slideshowFiles.Count > 0;
    }
}
