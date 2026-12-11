using System.IO;
using System.Runtime.InteropServices;
using static DesktopLyricsNative.DxInterop;
using static DesktopLyricsNative.NativeMethods;

namespace DesktopLyricsNative;

internal static unsafe class SettingsDialog
{
    private const uint WS_CHILD = 0x40000000;
    private const uint WS_TABSTOP = 0x00010000;
    private const uint WS_BORDER = 0x00800000;
    private const uint WS_VSCROLL = 0x00200000;
    private const uint WS_CAPTION = 0x00C00000;
    private const uint WS_SYSMENU = 0x00080000;

    private const uint BS_PUSHBUTTON = 0x00;
    private const uint BS_AUTOCHECKBOX = 0x03;
    private const uint ES_READONLY = 0x0800;
    private const uint ES_AUTOHSCROLL = 0x0080;
    private const uint CBS_DROPDOWNLIST = 0x0003;
    private const uint LBS_MULTIPLESEL = 0x0008;

    private const uint WM_SETFONT = 0x0030;
    private const uint BM_GETCHECK = 0x00F0;
    private const uint BM_SETCHECK = 0x00F1;
    private const uint CB_ADDSTRING = 0x0143;
    private const uint CB_GETCURSEL = 0x0147;
    private const uint CB_SETCURSEL = 0x014E;
    private const uint LB_ADDSTRING = 0x0180;
    private const uint LB_SETSEL = 0x0185;
    private const uint LB_GETSEL = 0x0187;

    private const int ID_BROWSE = 101;
    private const int ID_RESET = 102;
    private const int ID_SAVE_START = 103;
    private const int ID_SAVE = 104;
    private const int ID_CANCEL = 105;

    private static readonly WndProcDelegate _dlgProc = DlgProc;
    private static bool _classRegistered;

    private static IntPtr _dlgHwnd;
    private static IntPtr _editFolder, _lblCount, _cbEffect, _cbOrder, _cbFit, _cbInterval, _cbDuration, _cbOpacity, _chkSleep, _chkLockExit, _chkHotkey, _lbScreens, _cbLyricsScreen;
    private static List<ScreenHelper.MonitorInfo> _monitors = new();
    private static AppSettings? _settings;
    private static Action? _onResetPlacement;
    private static bool _done;
    private static bool _saved;
    private static bool _startSlideshow;

    public static (bool Saved, bool StartSlideshow) Show(IntPtr ownerHwnd, AppSettings settings, Action onResetPlacement)
    {
        _settings = settings;
        _onResetPlacement = onResetPlacement;
        _done = false;
        _saved = false;
        _startSlideshow = false;

        IntPtr hInst = GetModuleHandleW(null);
        const string cls = "DesktopLyricsSettingsDlg";
        if (!_classRegistered)
        {
            var wc = new WNDCLASSEXW
            {
                cbSize = (uint)Marshal.SizeOf<WNDCLASSEXW>(),
                lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_dlgProc),
                hInstance = hInst,
                hCursor = LoadCursorW(IntPtr.Zero, IDC_ARROW),
                hbrBackground = new IntPtr(16), // COLOR_BTNFACE + 1
                lpszClassName = cls
            };
            RegisterClassExW(ref wc);
            _classRegistered = true;
        }

        int w = 510, h = 580;
        int sx = GetSystemMetrics(SM_CXSCREEN);
        int sy = GetSystemMetrics(SM_CYSCREEN);
        _dlgHwnd = CreateWindowExW(
            0x00000100 /* WS_EX_DLGMODALFRAME */ | WS_EX_TOPMOST,
            cls, "DesktopLyrics 设置",
            unchecked((int)(WS_POPUP | WS_CAPTION | WS_SYSMENU | WS_VISIBLE)),
            (sx - w) / 2, (sy - h) / 2, w, h,
            ownerHwnd, IntPtr.Zero, hInst, IntPtr.Zero);

        if (_dlgHwnd == IntPtr.Zero) return (false, false);

        BuildControls(hInst);
        LoadValues();
        if (ownerHwnd != IntPtr.Zero) EnableWindow(ownerHwnd, false);

        while (!_done && GetMessageW(out var msg, IntPtr.Zero, 0, 0) > 0)
        {
            TranslateMessage(ref msg);
            DispatchMessageW(ref msg);
        }

        if (ownerHwnd != IntPtr.Zero) EnableWindow(ownerHwnd, true);
        if (_dlgHwnd != IntPtr.Zero)
        {
            DestroyWindow(_dlgHwnd);
            _dlgHwnd = IntPtr.Zero;
        }

        return (_saved, _startSlideshow);
    }

    private static IntPtr Ctrl(string cls, string text, uint style, int x, int y, int w, int h, int id, IntPtr hInst)
    {
        IntPtr hw = CreateWindowExW(0, cls, text, unchecked((int)(WS_CHILD | WS_VISIBLE | style)), x, y, w, h, _dlgHwnd, (IntPtr)id, hInst, IntPtr.Zero);
        SendMessageW(hw, WM_SETFONT, GetStockObject(17 /* DEFAULT_GUI_FONT */), new IntPtr(1));
        return hw;
    }

    private static void BuildControls(IntPtr hInst)
    {
        int y = 14;
        Ctrl("STATIC", "图片文件夹:", 0, 16, y, 120, 18, 0, hInst);
        y += 20;
        _editFolder = Ctrl("EDIT", "", WS_BORDER | WS_TABSTOP | ES_READONLY | ES_AUTOHSCROLL, 16, y, 368, 24, 0, hInst);
        Ctrl("BUTTON", "选择文件夹...", WS_TABSTOP | BS_PUSHBUTTON, 392, y - 1, 92, 26, ID_BROWSE, hInst);
        y += 28;
        _lblCount = Ctrl("STATIC", "未选择文件夹", 0, 16, y, 468, 18, 0, hInst);
        y += 26;

        Ctrl("STATIC", "切换动效:", 0, 16, y, 220, 18, 0, hInst);
        Ctrl("STATIC", "播放顺序:", 0, 252, y, 220, 18, 0, hInst);
        y += 20;
        _cbEffect = Ctrl("COMBOBOX", "", WS_TABSTOP | CBS_DROPDOWNLIST, 16, y, 224, 120, 0, hInst);
        _cbOrder = Ctrl("COMBOBOX", "", WS_TABSTOP | CBS_DROPDOWNLIST, 252, y, 232, 120, 0, hInst);
        y += 32;

        Ctrl("STATIC", "图片适配 (比例不一致时):", 0, 16, y, 260, 18, 0, hInst);
        Ctrl("STATIC", "暗色遮罩浓度:", 0, 290, y, 180, 18, 0, hInst);
        y += 20;
        _cbFit = Ctrl("COMBOBOX", "", WS_TABSTOP | CBS_DROPDOWNLIST, 16, y, 264, 160, 0, hInst);
        _cbOpacity = Ctrl("COMBOBOX", "", WS_TABSTOP | CBS_DROPDOWNLIST, 290, y, 194, 160, 0, hInst);
        y += 32;

        Ctrl("STATIC", "切图间隔:", 0, 16, y, 220, 18, 0, hInst);
        Ctrl("STATIC", "轮播总时长 (到期自动退出):", 0, 252, y, 230, 18, 0, hInst);
        y += 20;
        _cbInterval = Ctrl("COMBOBOX", "", WS_TABSTOP | CBS_DROPDOWNLIST, 16, y, 224, 160, 0, hInst);
        _cbDuration = Ctrl("COMBOBOX", "", WS_TABSTOP | CBS_DROPDOWNLIST, 252, y, 232, 160, 0, hInst);
        y += 34;

        _chkSleep = Ctrl("BUTTON", "沉浸轮播期间保持屏幕常亮（防止自动息屏）", WS_TABSTOP | BS_AUTOCHECKBOX, 16, y, 460, 22, 0, hInst);
        y += 24;
        _chkLockExit = Ctrl("BUTTON", "系统锁屏时自动退出沉浸轮播", WS_TABSTOP | BS_AUTOCHECKBOX, 16, y, 460, 22, 0, hInst);
        y += 24;
        _chkHotkey = Ctrl("BUTTON", "启用全局快捷键（Ctrl + Alt + L 锁定穿透 / 退出沉浸）", WS_TABSTOP | BS_AUTOCHECKBOX, 16, y, 460, 22, 0, hInst);
        y += 28;

        Ctrl("STATIC", "显示屏幕 (可多选，点击切换选中状态):", 0, 16, y, 360, 18, 0, hInst);
        y += 20;
        _lbScreens = Ctrl("LISTBOX", "", WS_BORDER | WS_TABSTOP | WS_VSCROLL | LBS_MULTIPLESEL, 16, y, 468, 72, 0, hInst);
        y += 78;

        Ctrl("STATIC", "歌词显示在 (歌词只保留一份):", 0, 16, y, 300, 18, 0, hInst);
        y += 20;
        _cbLyricsScreen = Ctrl("COMBOBOX", "", WS_TABSTOP | CBS_DROPDOWNLIST, 16, y, 468, 160, 0, hInst);
        y += 38;

        Ctrl("BUTTON", "重置位置与大小", WS_TABSTOP | BS_PUSHBUTTON, 16, y, 114, 28, ID_RESET, hInst);
        Ctrl("BUTTON", "保存并进入沉浸", WS_TABSTOP | BS_PUSHBUTTON, 194, y, 126, 28, ID_SAVE_START, hInst);
        Ctrl("BUTTON", "保存", WS_TABSTOP | BS_PUSHBUTTON, 328, y, 74, 28, ID_SAVE, hInst);
        Ctrl("BUTTON", "取消", WS_TABSTOP | BS_PUSHBUTTON, 410, y, 74, 28, ID_CANCEL, hInst);
    }

    private static void LoadValues()
    {
        if (_settings == null) return;

        SetWindowTextW(_editFolder, _settings.SlideshowFolder);
        UpdateCount(_settings.SlideshowFolder);

        SendMessageW(_cbEffect, CB_ADDSTRING, IntPtr.Zero, "Ken Burns（缩放平移 + 淡入淡出）");
        SendMessageW(_cbEffect, CB_ADDSTRING, IntPtr.Zero, "纯淡入淡出");
        SendMessageW(_cbEffect, CB_SETCURSEL, new IntPtr(_settings.SlideshowEffect == "Fade" ? 1 : 0), IntPtr.Zero);

        SendMessageW(_cbOrder, CB_ADDSTRING, IntPtr.Zero, "随机播放");
        SendMessageW(_cbOrder, CB_ADDSTRING, IntPtr.Zero, "顺序播放");
        SendMessageW(_cbOrder, CB_SETCURSEL, new IntPtr(_settings.SlideshowShuffle ? 0 : 1), IntPtr.Zero);

        string[] fitLabels = ["智能（比例接近填充，大差异模糊衬底）", "等比填充（铺满裁剪）", "完整显示 + 模糊背景", "完整显示（留黑边）", "拉伸铺满"];
        string[] fitTags = ["Smart", "Cover", "BlurContain", "Contain", "Stretch"];
        foreach (var l in fitLabels) SendMessageW(_cbFit, CB_ADDSTRING, IntPtr.Zero, l);
        int fitIdx = Array.IndexOf(fitTags, _settings.SlideshowFit);
        SendMessageW(_cbFit, CB_SETCURSEL, new IntPtr(fitIdx >= 0 ? fitIdx : 0), IntPtr.Zero);

        int[] opVals = [20, 35, 42, 55, 70, 85];
        foreach (var v in opVals) SendMessageW(_cbOpacity, CB_ADDSTRING, IntPtr.Zero, $"{v}%");
        int curOp = (int)Math.Round(_settings.SlideshowOverlayOpacity * 100);
        int opIdx = Array.IndexOf(opVals, opVals.OrderBy(v => Math.Abs(v - curOp)).First());
        SendMessageW(_cbOpacity, CB_SETCURSEL, new IntPtr(opIdx), IntPtr.Zero);

        int[] ivVals = [8, 12, 15, 20, 30, 60];
        foreach (var v in ivVals) SendMessageW(_cbInterval, CB_ADDSTRING, IntPtr.Zero, $"{v} 秒");
        int ivIdx = Array.IndexOf(ivVals, _settings.SlideshowIntervalSeconds);
        SendMessageW(_cbInterval, CB_SETCURSEL, new IntPtr(ivIdx >= 0 ? ivIdx : 2), IntPtr.Zero);

        int[] durVals = [15, 30, 60, 120, 180, 0];
        string[] durLabels = ["15 分钟", "30 分钟", "1 小时（默认）", "2 小时", "3 小时", "不限制"];
        foreach (var l in durLabels) SendMessageW(_cbDuration, CB_ADDSTRING, IntPtr.Zero, l);
        int durIdx = Array.IndexOf(durVals, _settings.SlideshowDurationMinutes);
        SendMessageW(_cbDuration, CB_SETCURSEL, new IntPtr(durIdx >= 0 ? durIdx : 2), IntPtr.Zero);

        SendMessageW(_chkSleep, BM_SETCHECK, new IntPtr(_settings.PreventSleepInSlideshow ? 1 : 0), IntPtr.Zero);
        SendMessageW(_chkLockExit, BM_SETCHECK, new IntPtr(_settings.ExitSlideshowOnLock ? 1 : 0), IntPtr.Zero);
        SendMessageW(_chkHotkey, BM_SETCHECK, new IntPtr(_settings.EnableGlobalHotkey ? 1 : 0), IntPtr.Zero);

        _monitors = ScreenHelper.GetAllMonitors();
        int lyricIdx = 0;
        for (int i = 0; i < _monitors.Count; i++)
        {
            var m = _monitors[i];
            string desc = m.Describe(i);
            SendMessageW(_lbScreens, LB_ADDSTRING, IntPtr.Zero, desc);
            bool sel = _settings.SelectedScreens.Count > 0 ? _settings.SelectedScreens.Contains(m.DeviceName) : m.IsPrimary;
            SendMessageW(_lbScreens, LB_SETSEL, new IntPtr(sel ? 1 : 0), new IntPtr(i));

            SendMessageW(_cbLyricsScreen, CB_ADDSTRING, IntPtr.Zero, desc);
            if (m.DeviceName == _settings.LyricsScreen || (string.IsNullOrEmpty(_settings.LyricsScreen) && m.IsPrimary))
                lyricIdx = i;
        }
        if (_monitors.Count > 0)
            SendMessageW(_cbLyricsScreen, CB_SETCURSEL, new IntPtr(lyricIdx), IntPtr.Zero);
    }

    private static void SaveValues()
    {
        if (_settings == null) return;

        var buf = stackalloc char[512];
        int len = GetWindowTextW(_editFolder, buf, 512);
        _settings.SlideshowFolder = len > 0 ? new string(buf, 0, len).Trim() : string.Empty;

        _settings.SlideshowEffect = (int)SendMessageW(_cbEffect, CB_GETCURSEL, IntPtr.Zero, IntPtr.Zero) == 1 ? "Fade" : "KenBurns";
        _settings.SlideshowShuffle = (int)SendMessageW(_cbOrder, CB_GETCURSEL, IntPtr.Zero, IntPtr.Zero) == 0;

        string[] fitTags = ["Smart", "Cover", "BlurContain", "Contain", "Stretch"];
        int fitIdx = (int)SendMessageW(_cbFit, CB_GETCURSEL, IntPtr.Zero, IntPtr.Zero);
        _settings.SlideshowFit = fitTags[Math.Clamp(fitIdx, 0, fitTags.Length - 1)];

        int[] opVals = [20, 35, 42, 55, 70, 85];
        int opIdx = (int)SendMessageW(_cbOpacity, CB_GETCURSEL, IntPtr.Zero, IntPtr.Zero);
        _settings.SlideshowOverlayOpacity = opVals[Math.Clamp(opIdx, 0, opVals.Length - 1)] / 100.0;

        int[] ivVals = [8, 12, 15, 20, 30, 60];
        int ivIdx = (int)SendMessageW(_cbInterval, CB_GETCURSEL, IntPtr.Zero, IntPtr.Zero);
        _settings.SlideshowIntervalSeconds = ivVals[Math.Clamp(ivIdx, 0, ivVals.Length - 1)];

        int[] durVals = [15, 30, 60, 120, 180, 0];
        int durIdx = (int)SendMessageW(_cbDuration, CB_GETCURSEL, IntPtr.Zero, IntPtr.Zero);
        _settings.SlideshowDurationMinutes = durVals[Math.Clamp(durIdx, 0, durVals.Length - 1)];

        _settings.PreventSleepInSlideshow = (int)SendMessageW(_chkSleep, BM_GETCHECK, IntPtr.Zero, IntPtr.Zero) == 1;
        _settings.ExitSlideshowOnLock = (int)SendMessageW(_chkLockExit, BM_GETCHECK, IntPtr.Zero, IntPtr.Zero) == 1;
        _settings.EnableGlobalHotkey = (int)SendMessageW(_chkHotkey, BM_GETCHECK, IntPtr.Zero, IntPtr.Zero) == 1;

        var selScreens = new List<string>();
        for (int i = 0; i < _monitors.Count; i++)
        {
            if ((int)SendMessageW(_lbScreens, LB_GETSEL, new IntPtr(i), IntPtr.Zero) > 0)
                selScreens.Add(_monitors[i].DeviceName);
        }
        _settings.SelectedScreens = selScreens;

        int lyricIdx = (int)SendMessageW(_cbLyricsScreen, CB_GETCURSEL, IntPtr.Zero, IntPtr.Zero);
        if (lyricIdx >= 0 && lyricIdx < _monitors.Count)
            _settings.LyricsScreen = _monitors[lyricIdx].DeviceName;

        _settings.Save();
    }

    private static void UpdateCount(string folder)
    {
        if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
        {
            SetWindowTextW(_lblCount, "未选择有效文件夹");
            return;
        }
        try
        {
            string[] exts = [".jpg", ".jpeg", ".png", ".webp", ".bmp"];
            int count = Directory.EnumerateFiles(folder, "*.*", SearchOption.AllDirectories)
                .Count(f => exts.Contains(Path.GetExtension(f).ToLowerInvariant()));
            SetWindowTextW(_lblCount, count > 0 ? $"已扫描到 {count} 张图片" : "该文件夹下未找到支持的图片");
        }
        catch
        {
            SetWindowTextW(_lblCount, "扫描文件夹失败");
        }
    }

    private static string? PickFolder(IntPtr owner)
    {
        var clsid = CLSID_FileOpenDialog;
        var iid = IID_IFileOpenDialog;
        if (CoCreateInstance(ref clsid, IntPtr.Zero, 1, ref iid, out IntPtr dlg) < 0 || dlg == IntPtr.Zero)
            return null;

        try
        {
            // IFileOpenDialog: SetOptions(slot 9) with FOS_PICKFOLDERS(0x20), Show(slot 3), GetResult(slot 20), IShellItem::GetDisplayName(slot 5)
            ((delegate* unmanaged[Stdcall]<IntPtr, uint, int>)Slot(dlg, 9))(dlg, 0x20 | 0x40);
            if (((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int>)Slot(dlg, 3))(dlg, owner) == 0)
            {
                IntPtr item = IntPtr.Zero;
                if (((delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)Slot(dlg, 20))(dlg, &item) == 0 && item != IntPtr.Zero)
                {
                    char* psz = null;
                    if (((delegate* unmanaged[Stdcall]<IntPtr, uint, char**, int>)Slot(item, 5))(item, 0x80058000 /* SIGDN_FILESYSPATH */, &psz) == 0 && psz != null)
                    {
                        string path = new(psz);
                        Marshal.FreeCoTaskMem((IntPtr)psz);
                        SafeRelease(ref item);
                        return path;
                    }
                    SafeRelease(ref item);
                }
            }
        }
        finally
        {
            SafeRelease(ref dlg);
        }
        return null;
    }

    private static IntPtr DlgProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        if (msg == WM_COMMAND)
        {
            int id = (int)(wParam.ToInt64() & 0xFFFF);
            if (id == ID_BROWSE)
            {
                var p = PickFolder(hWnd);
                if (!string.IsNullOrEmpty(p))
                {
                    SetWindowTextW(_editFolder, p);
                    UpdateCount(p);
                }
                return IntPtr.Zero;
            }
            if (id == ID_RESET && _settings != null)
            {
                _settings.SlideshowLyricsOffsetX = 0;
                _settings.SlideshowLyricsOffsetY = 0;
                _settings.SlideshowLyricsWidth = 860;
                _settings.SlideshowLyricsHeight = 520;
                _settings.WindowLeft = null;
                _settings.WindowTop = null;
                _settings.WindowWidth = null;
                _settings.WindowHeight = null;
                _settings.Save();
                _onResetPlacement?.Invoke();
                return IntPtr.Zero;
            }
            if (id == ID_SAVE_START)
            {
                SaveValues();
                _saved = true;
                _startSlideshow = true;
                _done = true;
                return IntPtr.Zero;
            }
            if (id == ID_SAVE)
            {
                SaveValues();
                _saved = true;
                _done = true;
                return IntPtr.Zero;
            }
            if (id == ID_CANCEL)
            {
                _done = true;
                return IntPtr.Zero;
            }
        }
        else if (msg == 0x0010 /* WM_CLOSE */)
        {
            _done = true;
            return IntPtr.Zero;
        }
        return DefWindowProcW(hWnd, msg, wParam, lParam);
    }
}
