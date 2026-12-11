using System.Runtime.InteropServices;
using static DesktopLyricsNative.DxInterop;
using static DesktopLyricsNative.NativeMethods;

namespace DesktopLyricsNative;

internal sealed unsafe class SlideshowMirrorWnd : IDisposable
{
    private const uint TIMER_MIRROR = 201;
    private static readonly WndProcDelegate _wndProc = WndProc;
    private static bool _classRegistered;
    private static readonly Dictionary<IntPtr, SlideshowMirrorWnd> _instances = new();

    private readonly AppSettings _settings;
    private readonly Action _onExitRequested;
    private readonly D2DRenderer _d2d = new();
    private readonly Random _rng = new();
    private readonly int _winW;
    private readonly int _winH;

    private IReadOnlyList<string> _files;
    private IntPtr _hwnd;
    private IntPtr _hintFmt;

    private IntPtr _bmpCur, _bmpPrev;
    private int _bmpCurW, _bmpCurH, _bmpPrevW, _bmpPrevH;
    private int _fileIndex = -1;
    private long _lastSwitchTick;
    private long _fadeStartTick;
    private bool _kbZoomIn = true;
    private float _kbStartX, _kbEndX, _kbStartY, _kbEndY;
    private float _prevScale = 1.08f, _prevShiftX, _prevShiftY;

    public SlideshowMirrorWnd(ScreenHelper.MonitorInfo monitor, AppSettings settings, IReadOnlyList<string> files, Action onExitRequested)
    {
        _settings = settings;
        _files = files;
        _onExitRequested = onExitRequested;
        _winW = monitor.Width;
        _winH = monitor.Height;

        IntPtr hInstance = GetModuleHandleW(null);
        const string cls = "DesktopLyricsMirrorD2D";
        if (!_classRegistered)
        {
            var wc = new WNDCLASSEXW
            {
                cbSize = (uint)Marshal.SizeOf<WNDCLASSEXW>(),
                lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_wndProc),
                hInstance = hInstance,
                hCursor = LoadCursorW(IntPtr.Zero, IDC_ARROW),
                lpszClassName = cls
            };
            RegisterClassExW(ref wc);
            _classRegistered = true;
        }

        _hwnd = CreateWindowExW(
            WS_EX_NOREDIRECTIONBITMAP | WS_EX_TOPMOST | WS_EX_TOOLWINDOW,
            cls, "DesktopLyrics Mirror",
            WS_POPUP | WS_VISIBLE,
            monitor.Left, monitor.Top, _winW, _winH,
            IntPtr.Zero, IntPtr.Zero, hInstance, IntPtr.Zero);

        if (_hwnd != IntPtr.Zero)
        {
            _instances[_hwnd] = this;
            if (_d2d.Initialize(_hwnd, _winW, _winH))
            {
                _hintFmt = _d2d.CreateTextFormat("Microsoft YaHei UI", 12f, false, false);
                AdvanceSlide();
                SetTimer(_hwnd, (UIntPtr)TIMER_MIRROR, 16, IntPtr.Zero);
            }
        }
    }

    public void SetFiles(IReadOnlyList<string> files)
    {
        _files = files;
        _fileIndex = -1;
        AdvanceSlide();
    }

    private void AdvanceSlide()
    {
        if (_files.Count == 0 || !_d2d.IsInitialized) return;

        if (_settings.SlideshowShuffle && _files.Count > 1)
        {
            int next;
            do { next = _rng.Next(_files.Count); } while (next == _fileIndex);
            _fileIndex = next;
        }
        else
        {
            _fileIndex = (_fileIndex + 1) % _files.Count;
        }

        IntPtr newBmp = _d2d.LoadBitmapFromFile(_files[_fileIndex], _winW, _winH, out int nw, out int nh);
        if (newBmp == IntPtr.Zero) return;

        SafeRelease(ref _bmpPrev);
        _bmpPrev = _bmpCur;
        _bmpPrevW = _bmpCurW;
        _bmpPrevH = _bmpCurH;
        _prevScale = _kbZoomIn ? 1.18f : 1.08f;
        _prevShiftX = _kbEndX;
        _prevShiftY = _kbEndY;

        _bmpCur = newBmp;
        _bmpCurW = nw;
        _bmpCurH = nh;

        _kbZoomIn = _rng.Next(2) == 0;
        float maxX = Math.Max(12f, _winW * 0.025f);
        float maxY = Math.Max(10f, _winH * 0.025f);
        _kbStartX = (float)(_rng.NextDouble() * 2 - 1) * maxX;
        _kbEndX = (float)(_rng.NextDouble() * 2 - 1) * maxX;
        _kbStartY = (float)(_rng.NextDouble() * 2 - 1) * maxY;
        _kbEndY = (float)(_rng.NextDouble() * 2 - 1) * maxY;

        _lastSwitchTick = Environment.TickCount64;
        _fadeStartTick = _lastSwitchTick;
    }

    private void Render()
    {
        if (!_d2d.IsInitialized) return;

        long now = Environment.TickCount64;
        long intervalMs = Math.Clamp(_settings.SlideshowIntervalSeconds, 5, 300) * 1000L;
        if (now - _lastSwitchTick >= intervalMs)
            AdvanceSlide();

        float fadeT = Math.Clamp((now - _fadeStartTick) / 1200f, 0f, 1f);
        float kbT = Math.Clamp((now - _lastSwitchTick) / (intervalMs + 1500f), 0f, 1f);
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

        _d2d.BeginDraw(D2D1_COLOR_F.FromArgb(255, 17, 17, 17));
        if (_bmpPrev != IntPtr.Zero && fadeT < 1f)
            _d2d.DrawSlideshowBitmap(_bmpPrev, _bmpPrevW, _bmpPrevH, _winW, _winH, _settings.SlideshowFit, 1f - fadeT, _prevScale, _prevShiftX, _prevShiftY);
        if (_bmpCur != IntPtr.Zero)
            _d2d.DrawSlideshowBitmap(_bmpCur, _bmpCurW, _bmpCurH, _winW, _winH, _settings.SlideshowFit, fadeT, curScale, curShiftX, curShiftY);

        byte ovAlpha = (byte)Math.Clamp((int)Math.Round(_settings.SlideshowOverlayOpacity * 255), 20, 220);
        _d2d.FillRoundedRect(0, 0, _winW, _winH, 0, D2D1_COLOR_F.FromArgb(ovAlpha, 0, 0, 0));
        _d2d.DrawText("沉浸轮播 · Esc 退出", _hintFmt, _winW - 160f, _winH - 34f, 145f, 24f,
            D2D1_COLOR_F.FromArgb(140, 255, 255, 255), new D2D1_COLOR_F(0, 0, 0, 0));
        _d2d.EndDraw();
    }

    private static IntPtr WndProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        if (_instances.TryGetValue(hWnd, out var self))
        {
            if (msg == WM_TIMER && wParam.ToInt64() == TIMER_MIRROR)
            {
                self.Render();
                return IntPtr.Zero;
            }
            if (msg == 0x0100 /* WM_KEYDOWN */ && wParam.ToInt64() == 0x1B /* VK_ESCAPE */)
            {
                self._onExitRequested();
                return IntPtr.Zero;
            }
        }
        return DefWindowProcW(hWnd, msg, wParam, lParam);
    }

    public void Dispose()
    {
        if (_hwnd != IntPtr.Zero)
        {
            KillTimer(_hwnd, (UIntPtr)TIMER_MIRROR);
            _instances.Remove(_hwnd);
            DestroyWindow(_hwnd);
            _hwnd = IntPtr.Zero;
        }
        SafeRelease(ref _bmpCur);
        SafeRelease(ref _bmpPrev);
        SafeRelease(ref _hintFmt);
        _d2d.Dispose();
    }
}
