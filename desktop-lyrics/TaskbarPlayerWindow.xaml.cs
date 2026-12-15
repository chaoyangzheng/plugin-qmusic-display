using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;

namespace DesktopLyrics;

public partial class TaskbarPlayerWindow : Window
{
    private const int GWL_EXSTYLE = -20;
    private const int WS_EX_TOOLWINDOW = 0x00000080;
    private const int WS_EX_NOACTIVATE = 0x08000000;

    private const int WM_MOUSEACTIVATE = 0x0021;
    private const int MA_NOACTIVATE = 3;
    private const int WM_DISPLAYCHANGE = 0x007E;
    private const int WM_DPICHANGED = 0x02E0;

    private static readonly IntPtr HWND_TOPMOST = new(-1);
    private const uint SWP_NOSIZE = 0x0001;
    private const uint SWP_NOMOVE = 0x0002;
    private const uint SWP_NOACTIVATE = 0x0010;
    private const uint SWP_SHOWWINDOW = 0x0040;

    private const int FullBarDipWidth = 236;
    private const int CompactBarDipWidth = 104;
    private const int BarDipHeight = 34;

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left, Top, Right, Bottom;
        public int Width => Right - Left;
        public int Height => Bottom - Top;
    }

    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindow(string? lpClassName, string? lpWindowName);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindowEx(IntPtr hwndParent, IntPtr hwndChildAfter, string? lpszClass, string? lpszWindow);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

    [DllImport("user32.dll")]
    private static extern bool IsWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll")]
    private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint uFlags);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hWnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern uint RegisterWindowMessage(string lpString);

    public sealed record TaskbarInfo(IntPtr Hwnd, System.Windows.Forms.Screen Screen, bool IsPrimary);

    public sealed class PlayerActions
    {
        public required Action OnPrev { get; init; }
        public required Action OnPlayPause { get; init; }
        public required Action OnNext { get; init; }
        public required Action OnToggleLyricsVisible { get; init; }
        public required Func<bool> IsLyricsVisible { get; init; }
        public required Action OnToggleLock { get; init; }
        public required Func<bool> IsLocked { get; init; }
        public required Action OnToggleSlideshow { get; init; }
        public required Func<bool> IsSlideshowActive { get; init; }
        public required Action<double> OnAdjustFontScale { get; init; }
        public required Action OnResetFontScale { get; init; }
        public required Func<double> GetFontScale { get; init; }
        public required (string Name, string Label)[] BuiltInFonts { get; init; }
        public required Func<int> GetFontIndex { get; init; }
        public required Action<int> OnSelectFontIndex { get; init; }
        public required Action OnToggleTheme { get; init; }
        public required Func<bool> IsDarkText { get; init; }
        public required Action OnOpenSettings { get; init; }
        public required Action OnOpenLog { get; init; }
        public required Action OnExit { get; init; }
        public required Func<string?> GetLyricsScreenDeviceName { get; init; }
        public required Action<string> Log { get; init; }
    }

    private readonly AppSettings _settings;
    private readonly PlayerActions _actions;

    private readonly DispatcherTimer _syncTimer = new() { Interval = TimeSpan.FromMilliseconds(450) };
    private readonly uint _currentPid = (uint)Environment.ProcessId;
    private HwndSource? _hwndSource;
    private uint _wmTaskbarCreated;
    private bool _isLightTheme;
    private bool _isPlaying;
    private bool _isFloatingAboveTaskbar;
    private bool _isMouseHovering;
    private bool _effectiveShowTitle = true;
    private string _title = "等待播放...";
    private string _artist = string.Empty;
    private RECT _lastPlacedRect;
    private IntPtr _lastTaskbarHwnd;

    // Background UIA probe cache for taskbar occupied icon bounds (avoids blocking UI thread)
    private volatile IntPtr _probedTaskbarHwnd;
    private volatile int _probedContentLeft;
    private volatile int _probedContentRight;
    private volatile bool _probedHasBounds;
    private int _probeInFlight;
    private long _lastProbeTick;

    public TaskbarPlayerWindow(AppSettings settings, PlayerActions actions)
    {
        InitializeComponent();
        _settings = settings;
        _actions = actions;

        SourceInitialized += OnSourceInitialized;
        Loaded += OnLoaded;
        Closed += OnClosed;
        _syncTimer.Tick += (_, _) => SyncPositionAndVisibility();
    }

    public static List<TaskbarInfo> GetAvailableTaskbars()
    {
        var result = new List<TaskbarInfo>();

        var primaryHwnd = FindWindow("Shell_TrayWnd", null);
        if (primaryHwnd != IntPtr.Zero && IsWindow(primaryHwnd))
        {
            var screen = System.Windows.Forms.Screen.FromHandle(primaryHwnd);
            result.Add(new TaskbarInfo(primaryHwnd, screen, true));
        }

        var sb = new StringBuilder(64);
        EnumWindows((hwnd, _) =>
        {
            sb.Clear();
            if (GetClassName(hwnd, sb, sb.Capacity) > 0 && sb.ToString() == "Shell_SecondaryTrayWnd")
            {
                var screen = System.Windows.Forms.Screen.FromHandle(hwnd);
                if (result.All(r => r.Hwnd != hwnd))
                    result.Add(new TaskbarInfo(hwnd, screen, false));
            }
            return true;
        }, IntPtr.Zero);

        return result;
    }

    public void UpdateTrack(string title, string artist)
    {
        _title = string.IsNullOrWhiteSpace(title) ? "等待播放..." : title;
        _artist = artist?.Trim() ?? string.Empty;
        TrackText.Text = _title;
        RootBorder.ToolTip = string.IsNullOrEmpty(_artist)
            ? $"{_title}\n左键点歌名显示/隐藏歌词 · 右键切换模式与屏幕"
            : $"{_title} - {_artist}\n左键点歌名显示/隐藏歌词 · 右键切换模式与屏幕";
    }

    public void UpdatePlaybackState(bool isPlaying)
    {
        _isPlaying = isPlaying;
        PlayIcon.Visibility = isPlaying ? Visibility.Collapsed : Visibility.Visible;
        PauseIcon.Visibility = isPlaying ? Visibility.Visible : Visibility.Collapsed;
    }

    public void NotifyLyricsMoved()
    {
        if (!string.IsNullOrEmpty(_settings.TaskbarPlayerScreen))
            return; // User pinned a specific screen

        _lastProbeTick = 0;
        SyncPositionAndVisibility();
    }

    public void RefreshLayout()
    {
        _lastPlacedRect = default;
        _lastProbeTick = 0;
        SyncPositionAndVisibility();
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        int exStyle = GetWindowLong(hwnd, GWL_EXSTYLE);
        exStyle |= WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE;
        SetWindowLong(hwnd, GWL_EXSTYLE, exStyle);

        _wmTaskbarCreated = RegisterWindowMessage("TaskbarCreated");
        _hwndSource = HwndSource.FromHwnd(hwnd);
        _hwndSource?.AddHook(WndProc);
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        ApplySystemTaskbarTheme();
        UpdateTrack(_title, _artist);
        UpdatePlaybackState(_isPlaying);

        SystemEvents.UserPreferenceChanged += SystemEvents_UserPreferenceChanged;
        SystemEvents.DisplaySettingsChanged += SystemEvents_DisplaySettingsChanged;

        SyncPositionAndVisibility();
        _syncTimer.Start();
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        _syncTimer.Stop();
        SystemEvents.UserPreferenceChanged -= SystemEvents_UserPreferenceChanged;
        SystemEvents.DisplaySettingsChanged -= SystemEvents_DisplaySettingsChanged;
        _hwndSource?.RemoveHook(WndProc);
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WM_MOUSEACTIVATE)
        {
            handled = true;
            return new IntPtr(MA_NOACTIVATE);
        }
        if (msg == WM_DISPLAYCHANGE || msg == WM_DPICHANGED || (_wmTaskbarCreated != 0 && msg == (int)_wmTaskbarCreated))
        {
            _lastPlacedRect = default;
            _lastProbeTick = 0;
            Dispatcher.InvokeAsync(SyncPositionAndVisibility);
        }
        return IntPtr.Zero;
    }

    private void SystemEvents_UserPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        if (e.Category is UserPreferenceCategory.General or UserPreferenceCategory.Color)
            Dispatcher.InvokeAsync(ApplySystemTaskbarTheme);
    }

    private void SystemEvents_DisplaySettingsChanged(object? sender, EventArgs e)
    {
        _lastPlacedRect = default;
        _lastProbeTick = 0;
        Dispatcher.InvokeAsync(SyncPositionAndVisibility);
    }

    private void ApplySystemTaskbarTheme()
    {
        bool light = false;
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            if (key?.GetValue("SystemUsesLightTheme") is int val)
                light = val != 0;
        }
        catch
        {
            // Fallback to dark theme
        }

        _isLightTheme = light;
        if (light)
        {
            Resources["IconBrush"] = new SolidColorBrush(System.Windows.Media.Color.FromRgb(28, 28, 28));
            Resources["SubTextBrush"] = new SolidColorBrush(System.Windows.Media.Color.FromArgb(200, 40, 40, 40));
            Resources["HoverBrush"] = new SolidColorBrush(System.Windows.Media.Color.FromArgb(26, 0, 0, 0));
            Resources["PressedBrush"] = new SolidColorBrush(System.Windows.Media.Color.FromArgb(46, 0, 0, 0));
            Resources["PillHoverBgBrush"] = new SolidColorBrush(System.Windows.Media.Color.FromArgb(18, 0, 0, 0));
            Resources["CardBgBrush"] = new SolidColorBrush(System.Windows.Media.Color.FromArgb(238, 246, 246, 248));
            Resources["CardHoverBgBrush"] = new SolidColorBrush(System.Windows.Media.Color.FromArgb(248, 252, 252, 254));
            Resources["CardBorderBrush"] = new SolidColorBrush(System.Windows.Media.Color.FromArgb(42, 0, 0, 0));
        }
        else
        {
            Resources["IconBrush"] = new SolidColorBrush(System.Windows.Media.Color.FromArgb(242, 255, 255, 255));
            Resources["SubTextBrush"] = new SolidColorBrush(System.Windows.Media.Color.FromArgb(184, 255, 255, 255));
            Resources["HoverBrush"] = new SolidColorBrush(System.Windows.Media.Color.FromArgb(34, 255, 255, 255));
            Resources["PressedBrush"] = new SolidColorBrush(System.Windows.Media.Color.FromArgb(56, 255, 255, 255));
            Resources["PillHoverBgBrush"] = new SolidColorBrush(System.Windows.Media.Color.FromArgb(24, 255, 255, 255));
            Resources["CardBgBrush"] = new SolidColorBrush(System.Windows.Media.Color.FromArgb(236, 32, 32, 36));
            Resources["CardHoverBgBrush"] = new SolidColorBrush(System.Windows.Media.Color.FromArgb(246, 42, 42, 48));
            Resources["CardBorderBrush"] = new SolidColorBrush(System.Windows.Media.Color.FromArgb(46, 255, 255, 255));
        }
        ApplySurfaceAppearance();
    }

    private void ApplySurfaceAppearance()
    {
        if (_isFloatingAboveTaskbar)
        {
            RootBorder.Background = (System.Windows.Media.Brush)Resources[_isMouseHovering ? "CardHoverBgBrush" : "CardBgBrush"];
            RootBorder.BorderBrush = (System.Windows.Media.Brush)Resources["CardBorderBrush"];
        }
        else
        {
            RootBorder.Background = (System.Windows.Media.Brush)Resources[_isMouseHovering ? "PillHoverBgBrush" : "PillBgBrush"];
            RootBorder.BorderBrush = System.Windows.Media.Brushes.Transparent;
        }
    }

    private void ApplyVisualWidth(bool showTitle)
    {
        _effectiveShowTitle = showTitle;
        TitlePanel.Visibility = showTitle ? Visibility.Visible : Visibility.Collapsed;
        Width = showTitle ? FullBarDipWidth : CompactBarDipWidth;
        Height = BarDipHeight;
    }

    private TaskbarInfo? ResolveTargetTaskbar()
    {
        var taskbars = GetAvailableTaskbars();
        if (taskbars.Count == 0) return null;

        string? desiredDevice = !string.IsNullOrEmpty(_settings.TaskbarPlayerScreen)
            ? _settings.TaskbarPlayerScreen
            : _actions.GetLyricsScreenDeviceName();

        if (!string.IsNullOrEmpty(desiredDevice))
        {
            var matched = taskbars.FirstOrDefault(t =>
                string.Equals(t.Screen.DeviceName, desiredDevice, StringComparison.OrdinalIgnoreCase));
            if (matched != null)
                return matched;
        }

        return taskbars.FirstOrDefault(t => t.IsPrimary) ?? taskbars[0];
    }

    private void TriggerAsyncTaskbarProbe(IntPtr taskbarHwnd, RECT tbRect, int rightAnchor)
    {
        long now = Environment.TickCount64;
        if (_probedTaskbarHwnd == taskbarHwnd && now - _lastProbeTick < 1200)
            return;
        if (Interlocked.CompareExchange(ref _probeInFlight, 1, 0) != 0)
            return;

        _lastProbeTick = now;
        Task.Run(() =>
        {
            try
            {
                var root = AutomationElement.FromHandle(taskbarHwnd);
                if (root == null) return;

                var condition = new OrCondition(
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button),
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.ListItem));
                var items = root.FindAll(TreeScope.Descendants, condition);

                int minLeft = int.MaxValue;
                int maxRight = int.MinValue;
                bool found = false;

                foreach (AutomationElement el in items)
                {
                    Rect r;
                    try { r = el.Current.BoundingRectangle; } catch { continue; }
                    if (r.IsEmpty || r.Width <= 4 || r.Height <= 4) continue;
                    // Ignore container-wide elements
                    if (r.Width > tbRect.Width * 0.55) continue;
                    // Ignore items inside the right tray/clock area
                    if (r.Left >= rightAnchor - 8) continue;
                    // Must sit vertically inside the taskbar
                    if (r.Top < tbRect.Top - 4 || r.Bottom > tbRect.Bottom + 4) continue;

                    int l = (int)Math.Floor(r.Left);
                    int rt = (int)Math.Ceiling(r.Right);
                    if (l < minLeft) minLeft = l;
                    if (rt > maxRight) maxRight = rt;
                    found = true;
                }

                _probedTaskbarHwnd = taskbarHwnd;
                _probedContentLeft = found ? minLeft : tbRect.Left;
                _probedContentRight = found ? maxRight : tbRect.Left;
                _probedHasBounds = found;
            }
            catch
            {
                // Ignore UIA transient errors during Explorer layout updates
            }
            finally
            {
                Interlocked.Exchange(ref _probeInFlight, 0);
            }
        });
    }

    private void SyncPositionAndVisibility()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;

        var target = ResolveTargetTaskbar();
        if (target == null || !IsWindowVisible(target.Hwnd) || !GetWindowRect(target.Hwnd, out var tbRect))
        {
            if (Visibility == Visibility.Visible) Visibility = Visibility.Hidden;
            return;
        }

        // Check whether taskbar is actually visible on screen (handles auto-hide taskbar)
        var screenBounds = target.Screen.Bounds;
        var tbDrawingRect = System.Drawing.Rectangle.FromLTRB(tbRect.Left, tbRect.Top, tbRect.Right, tbRect.Bottom);
        var visibleInter = System.Drawing.Rectangle.Intersect(screenBounds, tbDrawingRect);
        bool taskbarVisibleOnScreen = visibleInter.Width >= 100 && visibleInter.Height >= 20;

        bool hiddenByFullscreen = _actions.IsSlideshowActive() || IsFullscreenAppCoveringScreen(target.Screen, target.Hwnd);

        if (!taskbarVisibleOnScreen || hiddenByFullscreen)
        {
            if (Visibility == Visibility.Visible) Visibility = Visibility.Hidden;
            return;
        }

        uint dpi = GetDpiForWindow(target.Hwnd);
        double dpiScale = dpi > 0 ? dpi / 96.0 : 1.0;

        int rightAnchor = tbRect.Right - (int)Math.Round(110 * dpiScale);
        if (target.IsPrimary)
        {
            var trayNotify = FindWindowEx(target.Hwnd, IntPtr.Zero, "TrayNotifyWnd", null);
            if (trayNotify != IntPtr.Zero && GetWindowRect(trayNotify, out var trayRect) && trayRect.Width > 0)
                rightAnchor = trayRect.Left;
        }
        else
        {
            var clockBtn = FindWindowEx(target.Hwnd, IntPtr.Zero, "ClockButton", null);
            if (clockBtn != IntPtr.Zero && GetWindowRect(clockBtn, out var clockRect) && clockRect.Width > 0)
                rightAnchor = clockRect.Left;
        }

        string dockMode = string.IsNullOrWhiteSpace(_settings.TaskbarPlayerDockMode)
            ? "AutoAbove"
            : _settings.TaskbarPlayerDockMode;
        bool alignLeft = string.Equals(_settings.TaskbarPlayerAlign, "Left", StringComparison.OrdinalIgnoreCase);

        int fullW = (int)Math.Round(FullBarDipWidth * dpiScale);
        int compactW = (int)Math.Round(CompactBarDipWidth * dpiScale);
        int desiredInBarW = _settings.TaskbarPlayerShowTitle ? fullW : compactW;

        bool floatAbove;
        bool showTitle = _settings.TaskbarPlayerShowTitle;

        if (string.Equals(dockMode, "AlwaysAbove", StringComparison.OrdinalIgnoreCase))
        {
            floatAbove = true;
        }
        else if (string.Equals(dockMode, "InTaskbar", StringComparison.OrdinalIgnoreCase))
        {
            floatAbove = false;
        }
        else
        {
            // AutoAbove: probe taskbar content bounds and avoid overlap automatically
            TriggerAsyncTaskbarProbe(target.Hwnd, tbRect, rightAnchor);

            if (_probedTaskbarHwnd == target.Hwnd && _probedHasBounds)
            {
                int margin = (int)Math.Round(18 * dpiScale);
                int freeSpace = alignLeft
                    ? _probedContentLeft - tbRect.Left - margin
                    : rightAnchor - _probedContentRight - margin;

                if (freeSpace >= desiredInBarW)
                {
                    floatAbove = false;
                }
                else if (freeSpace >= compactW)
                {
                    floatAbove = false;
                    showTitle = false; // Auto-compact to pure buttons inside taskbar to avoid overlap
                }
                else
                {
                    floatAbove = true; // Taskbar is full -> cleanly dock above taskbar with card background
                    showTitle = _settings.TaskbarPlayerShowTitle;
                }
            }
            else
            {
                // Before first probe completes, default to safe above-taskbar if narrow screen, else inside
                floatAbove = tbRect.Width < 1800 && target.IsPrimary;
            }
        }

        if (floatAbove != _isFloatingAboveTaskbar)
        {
            _isFloatingAboveTaskbar = floatAbove;
            ApplySurfaceAppearance();
        }
        if (showTitle != _effectiveShowTitle)
        {
            ApplyVisualWidth(showTitle);
        }

        int barW = showTitle ? fullW : compactW;
        int barH = Math.Min((int)Math.Round(BarDipHeight * dpiScale), Math.Max(26, tbRect.Height - 4));
        int offsetPx = (int)Math.Round(_settings.TaskbarPlayerOffsetX * dpiScale);

        int x, y;
        if (floatAbove)
        {
            int gapAbove = (int)Math.Round(6 * dpiScale);
            int edgeMargin = (int)Math.Round(12 * dpiScale);
            x = alignLeft
                ? tbRect.Left + edgeMargin + offsetPx
                : tbRect.Right - barW - edgeMargin + offsetPx;
            y = tbRect.Top - barH - gapAbove;
            if (y < screenBounds.Top + 4)
                y = tbRect.Bottom + gapAbove; // Top-mounted taskbar fallback
        }
        else
        {
            x = alignLeft
                ? tbRect.Left + (int)Math.Round(12 * dpiScale) + offsetPx
                : rightAnchor - barW - (int)Math.Round(10 * dpiScale) + offsetPx;
            y = tbRect.Top + (tbRect.Height - barH) / 2;
        }

        // Clamp safely inside target screen horizontal bounds
        int minX = tbRect.Left + 4;
        int maxX = Math.Max(minX, tbRect.Right - barW - 4);
        x = Math.Clamp(x, minX, maxX);

        if (Visibility != Visibility.Visible)
            Visibility = Visibility.Visible;

        var newRect = new RECT { Left = x, Top = y, Right = x + barW, Bottom = y + barH };
        bool rectChanged = newRect.Left != _lastPlacedRect.Left || newRect.Top != _lastPlacedRect.Top ||
                           newRect.Right != _lastPlacedRect.Right || newRect.Bottom != _lastPlacedRect.Bottom ||
                           target.Hwnd != _lastTaskbarHwnd;

        if (rectChanged)
        {
            if (target.Hwnd != _lastTaskbarHwnd)
                SetWindowPos(hwnd, HWND_TOPMOST, x, y, barW, barH, SWP_NOACTIVATE);

            SetWindowPos(hwnd, HWND_TOPMOST, x, y, barW, barH, SWP_NOACTIVATE | SWP_SHOWWINDOW);
            _lastPlacedRect = newRect;
            _lastTaskbarHwnd = target.Hwnd;
        }
        else
        {
            SetWindowPos(hwnd, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
        }
    }

    private bool IsFullscreenAppCoveringScreen(System.Windows.Forms.Screen targetScreen, IntPtr taskbarHwnd)
    {
        var fg = GetForegroundWindow();
        if (fg == IntPtr.Zero || fg == taskbarHwnd) return false;

        GetWindowThreadProcessId(fg, out uint pid);
        if (pid == _currentPid) return false;

        var sb = new StringBuilder(64);
        if (GetClassName(fg, sb, sb.Capacity) > 0)
        {
            var cls = sb.ToString();
            if (cls is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd" or "Windows.UI.Core.CoreWindow")
                return false;
        }

        if (!GetWindowRect(fg, out var r)) return false;
        var b = targetScreen.Bounds;
        return r.Left <= b.Left + 2 && r.Top <= b.Top + 2 && r.Right >= b.Right - 2 && r.Bottom >= b.Bottom - 2;
    }

    private void PrevBtn_Click(object sender, RoutedEventArgs e) => _actions.OnPrev();
    private void PlayPauseBtn_Click(object sender, RoutedEventArgs e) => _actions.OnPlayPause();
    private void NextBtn_Click(object sender, RoutedEventArgs e) => _actions.OnNext();
    private void TitlePanel_MouseLeftButtonUp(object sender, System.Windows.Input.MouseButtonEventArgs e) => _actions.OnToggleLyricsVisible();

    private void RootBorder_MouseEnter(object sender, System.Windows.Input.MouseEventArgs e)
    {
        _isMouseHovering = true;
        ApplySurfaceAppearance();
    }

    private void RootBorder_MouseLeave(object sender, System.Windows.Input.MouseEventArgs e)
    {
        _isMouseHovering = false;
        ApplySurfaceAppearance();
    }

    private void Window_MouseRightButtonUp(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        ShowContextMenu();
        e.Handled = true;
    }

    public void ShowContextMenu()
    {
        var menu = new System.Windows.Forms.ContextMenuStrip();

        // 1. Primary lyrics & mode toggles
        var toggleLock = new System.Windows.Forms.ToolStripMenuItem(_actions.IsLocked()
            ? "解锁歌词位置（可拖动/缩放 Ctrl+Alt+L）"
            : "锁定歌词穿透（Ctrl+Alt+L）")
        {
            Checked = _actions.IsLocked()
        };
        toggleLock.Click += (_, _) => _actions.OnToggleLock();
        menu.Items.Add(toggleLock);

        var toggleLyrics = new System.Windows.Forms.ToolStripMenuItem("显示桌面歌词")
        {
            Checked = _actions.IsLyricsVisible()
        };
        toggleLyrics.Click += (_, _) => _actions.OnToggleLyricsVisible();
        menu.Items.Add(toggleLyrics);

        var toggleSlideshow = new System.Windows.Forms.ToolStripMenuItem(_actions.IsSlideshowActive()
            ? "退出沉浸图片轮播"
            : "进入沉浸图片轮播")
        {
            Checked = _actions.IsSlideshowActive()
        };
        toggleSlideshow.Click += (_, _) => _actions.OnToggleSlideshow();
        menu.Items.Add(toggleSlideshow);

        menu.Items.Add(new System.Windows.Forms.ToolStripSeparator());

        // 2. Lyrics appearance submenu (replaces removed top control bar)
        var appearanceMenu = new System.Windows.Forms.ToolStripMenuItem("歌词外观");
        int fontPct = (int)Math.Round(_actions.GetFontScale() * 100);
        var fontUp = new System.Windows.Forms.ToolStripMenuItem($"放大字号 A+（当前 {fontPct}%）");
        fontUp.Click += (_, _) => _actions.OnAdjustFontScale(0.1);
        var fontDown = new System.Windows.Forms.ToolStripMenuItem("缩小字号 A-");
        fontDown.Click += (_, _) => _actions.OnAdjustFontScale(-0.1);
        var fontReset = new System.Windows.Forms.ToolStripMenuItem("重置字号 (100%)");
        fontReset.Click += (_, _) => _actions.OnResetFontScale();

        var fontSubMenu = new System.Windows.Forms.ToolStripMenuItem("切换字体");
        int curFontIdx = _actions.GetFontIndex();
        for (int i = 0; i < _actions.BuiltInFonts.Length; i++)
        {
            int idx = i;
            var (_, label) = _actions.BuiltInFonts[i];
            var fi = new System.Windows.Forms.ToolStripMenuItem(label) { Checked = idx == curFontIdx };
            fi.Click += (_, _) => _actions.OnSelectFontIndex(idx);
            fontSubMenu.DropDownItems.Add(fi);
        }

        var themeItem = new System.Windows.Forms.ToolStripMenuItem(_actions.IsDarkText()
            ? "切换浅色文字（当前: 深色）"
            : "切换深色文字（当前: 浅色）");
        themeItem.Click += (_, _) => _actions.OnToggleTheme();

        appearanceMenu.DropDownItems.Add(fontUp);
        appearanceMenu.DropDownItems.Add(fontDown);
        appearanceMenu.DropDownItems.Add(fontReset);
        appearanceMenu.DropDownItems.Add(new System.Windows.Forms.ToolStripSeparator());
        appearanceMenu.DropDownItems.Add(fontSubMenu);
        appearanceMenu.DropDownItems.Add(themeItem);
        menu.Items.Add(appearanceMenu);

        // 3. Taskbar bar docking submenu
        var dockMenu = new System.Windows.Forms.ToolStripMenuItem("任务栏播控条位置");

        var screenMenu = new System.Windows.Forms.ToolStripMenuItem("显示屏幕");
        var followItem = new System.Windows.Forms.ToolStripMenuItem("自动跟随歌词所在屏幕（默认）")
        {
            Checked = string.IsNullOrEmpty(_settings.TaskbarPlayerScreen)
        };
        followItem.Click += (_, _) =>
        {
            _settings.TaskbarPlayerScreen = string.Empty;
            _settings.Save();
            _actions.Log("任务栏播控条切换为: 自动跟随歌词所在屏幕");
            RefreshLayout();
        };
        screenMenu.DropDownItems.Add(followItem);
        screenMenu.DropDownItems.Add(new System.Windows.Forms.ToolStripSeparator());

        var taskbars = GetAvailableTaskbars();
        var allScreens = System.Windows.Forms.Screen.AllScreens;
        foreach (var tb in taskbars)
        {
            int idx = Array.FindIndex(allScreens, s => s.DeviceName == tb.Screen.DeviceName);
            string label = idx >= 0 ? ScreenHelper.Describe(tb.Screen, idx) : tb.Screen.DeviceName;
            var devName = tb.Screen.DeviceName;
            var item = new System.Windows.Forms.ToolStripMenuItem(label)
            {
                Checked = string.Equals(_settings.TaskbarPlayerScreen, devName, StringComparison.OrdinalIgnoreCase)
            };
            item.Click += (_, _) =>
            {
                _settings.TaskbarPlayerScreen = devName;
                _settings.Save();
                _actions.Log($"任务栏播控条固定至显示器: {label}");
                RefreshLayout();
            };
            screenMenu.DropDownItems.Add(item);
        }
        dockMenu.DropDownItems.Add(screenMenu);

        var modeMenu = new System.Windows.Forms.ToolStripMenuItem("防重合停靠模式");
        void AddModeItem(string text, string tag)
        {
            var mi = new System.Windows.Forms.ToolStripMenuItem(text)
            {
                Checked = string.Equals(_settings.TaskbarPlayerDockMode, tag, StringComparison.OrdinalIgnoreCase)
            };
            mi.Click += (_, _) =>
            {
                _settings.TaskbarPlayerDockMode = tag;
                _settings.Save();
                RefreshLayout();
            };
            modeMenu.DropDownItems.Add(mi);
        }
        AddModeItem("智能避让（有空位放任务栏内，铺满时上浮）", "AutoAbove");
        AddModeItem("始终贴靠任务栏正上方（永不重合）", "AlwaysAbove");
        AddModeItem("始终嵌入任务栏内部", "InTaskbar");
        dockMenu.DropDownItems.Add(modeMenu);

        var alignRight = new System.Windows.Forms.ToolStripMenuItem("停靠在右侧（托盘侧）")
        {
            Checked = !string.Equals(_settings.TaskbarPlayerAlign, "Left", StringComparison.OrdinalIgnoreCase)
        };
        alignRight.Click += (_, _) =>
        {
            _settings.TaskbarPlayerAlign = "Right";
            _settings.TaskbarPlayerOffsetX = 0;
            _settings.Save();
            RefreshLayout();
        };
        var alignLeft = new System.Windows.Forms.ToolStripMenuItem("停靠在左侧")
        {
            Checked = string.Equals(_settings.TaskbarPlayerAlign, "Left", StringComparison.OrdinalIgnoreCase)
        };
        alignLeft.Click += (_, _) =>
        {
            _settings.TaskbarPlayerAlign = "Left";
            _settings.TaskbarPlayerOffsetX = 0;
            _settings.Save();
            RefreshLayout();
        };
        dockMenu.DropDownItems.Add(alignRight);
        dockMenu.DropDownItems.Add(alignLeft);

        var showTitleItem = new System.Windows.Forms.ToolStripMenuItem("显示歌名（宽模式）")
        {
            Checked = _settings.TaskbarPlayerShowTitle
        };
        showTitleItem.Click += (_, _) =>
        {
            _settings.TaskbarPlayerShowTitle = !_settings.TaskbarPlayerShowTitle;
            _settings.Save();
            RefreshLayout();
        };
        dockMenu.DropDownItems.Add(showTitleItem);

        var offsetMenu = new System.Windows.Forms.ToolStripMenuItem($"水平位置微调 (当前 {_settings.TaskbarPlayerOffsetX:+#;-#;0}px)");
        void AddOffsetItem(string text, int delta, bool reset = false)
        {
            var mi = new System.Windows.Forms.ToolStripMenuItem(text);
            mi.Click += (_, _) =>
            {
                _settings.TaskbarPlayerOffsetX = reset ? 0 : _settings.TaskbarPlayerOffsetX + delta;
                _settings.Save();
                RefreshLayout();
            };
            offsetMenu.DropDownItems.Add(mi);
        }
        AddOffsetItem("向左微调 24px", -24);
        AddOffsetItem("向右微调 24px", 24);
        AddOffsetItem("向左大幅移动 80px", -80);
        AddOffsetItem("向右大幅移动 80px", 80);
        offsetMenu.DropDownItems.Add(new System.Windows.Forms.ToolStripSeparator());
        AddOffsetItem("重置偏移 (0px)", 0, reset: true);
        dockMenu.DropDownItems.Add(offsetMenu);

        menu.Items.Add(dockMenu);
        menu.Items.Add(new System.Windows.Forms.ToolStripSeparator());

        var openSettings = new System.Windows.Forms.ToolStripMenuItem("设置...");
        openSettings.Click += (_, _) => _actions.OnOpenSettings();
        menu.Items.Add(openSettings);

        var openLog = new System.Windows.Forms.ToolStripMenuItem("打开运行日志");
        openLog.Click += (_, _) => _actions.OnOpenLog();
        menu.Items.Add(openLog);

        menu.Items.Add(new System.Windows.Forms.ToolStripSeparator());

        var exitItem = new System.Windows.Forms.ToolStripMenuItem("退出");
        exitItem.Click += (_, _) => _actions.OnExit();
        menu.Items.Add(exitItem);

        menu.Show(System.Windows.Forms.Control.MousePosition);
    }
}
