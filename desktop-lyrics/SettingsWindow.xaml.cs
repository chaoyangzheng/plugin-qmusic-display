using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace DesktopLyrics;

public partial class SettingsWindow : Window
{
    private static readonly string[] ImageExtensions = [".jpg", ".jpeg", ".png", ".webp", ".bmp"];
    private readonly AppSettings _settings;

    public bool StartSlideshowRequested { get; private set; }
    public bool ResetPlacementRequested { get; private set; }

    public SettingsWindow(AppSettings settings)
    {
        InitializeComponent();
        _settings = settings;
        LoadFromSettings();
    }

    private void LoadFromSettings()
    {
        FolderPathBox.Text = _settings.SlideshowFolder;
        UpdateImageCount(_settings.SlideshowFolder);

        EffectCombo.SelectedIndex = _settings.SlideshowEffect == "Fade" ? 1 : 0;
        OrderCombo.SelectedIndex = _settings.SlideshowShuffle ? 0 : 1;

        var fitItem = FitCombo.Items.OfType<ComboBoxItem>().FirstOrDefault(i => i.Tag?.ToString() == _settings.SlideshowFit);
        FitCombo.SelectedItem = fitItem ?? FitCombo.Items[0];

        var targetTag = _settings.SlideshowIntervalSeconds.ToString();
        var matched = IntervalCombo.Items.OfType<ComboBoxItem>().FirstOrDefault(i => i.Tag?.ToString() == targetTag);
        IntervalCombo.SelectedItem = matched ?? IntervalCombo.Items[2];

        var durTag = _settings.SlideshowDurationMinutes.ToString();
        var matchedDur = DurationCombo.Items.OfType<ComboBoxItem>().FirstOrDefault(i => i.Tag?.ToString() == durTag);
        DurationCombo.SelectedItem = matchedDur ?? DurationCombo.Items[2];

        OverlaySlider.Value = Math.Clamp(_settings.SlideshowOverlayOpacity, 0.1, 0.85);
        OpacityLabel.Text = $"{(int)Math.Round(OverlaySlider.Value * 100)}%";
        PreventSleepCheck.IsChecked = _settings.PreventSleepInSlideshow;
        ExitOnLockCheck.IsChecked = _settings.ExitSlideshowOnLock;
        EnableHotkeyCheck.IsChecked = _settings.EnableGlobalHotkey;

        var dockItem = TaskbarDockModeCombo.Items.OfType<ComboBoxItem>()
            .FirstOrDefault(i => i.Tag?.ToString() == _settings.TaskbarPlayerDockMode);
        TaskbarDockModeCombo.SelectedItem = dockItem ?? TaskbarDockModeCombo.Items[0];

        var alignItem = TaskbarAlignCombo.Items.OfType<ComboBoxItem>()
            .FirstOrDefault(i => i.Tag?.ToString() == _settings.TaskbarPlayerAlign);
        TaskbarAlignCombo.SelectedItem = alignItem ?? TaskbarAlignCombo.Items[0];

        TaskbarShowTitleCheck.IsChecked = _settings.TaskbarPlayerShowTitle;

        FontFamilyCombo.SelectedIndex = Math.Clamp(_settings.FontIndex, 0, FontFamilyCombo.Items.Count - 1);
        TextThemeCombo.SelectedIndex = _settings.IsDarkText ? 0 : 1;
        FontScaleSlider.Value = Math.Clamp(_settings.FontScale, 0.7, 2.2);
        FontScaleLabel.Text = $"{(int)Math.Round(FontScaleSlider.Value * 100)}%";

        PopulateScreens();
    }

    private void PopulateScreens()
    {
        ScreensPanel.Children.Clear();
        var allScreens = System.Windows.Forms.Screen.AllScreens;
        var saved = _settings.SelectedScreens ?? new List<string>();

        for (int i = 0; i < allScreens.Length; i++)
        {
            var s = allScreens[i];
            bool isChecked = saved.Count > 0
                ? saved.Contains(s.DeviceName)
                : s.Primary;

            var label = ScreenHelper.Describe(s, i);
            var cb = new System.Windows.Controls.CheckBox
            {
                Content = label,
                Tag = s.DeviceName,
                IsChecked = isChecked,
                Foreground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(219, 222, 225)),
                Margin = new Thickness(0, 2, 0, 2)
            };
            ScreensPanel.Children.Add(cb);
        }

        LyricsScreenCombo.Items.Clear();
        for (int i = 0; i < allScreens.Length; i++)
        {
            var item = new ComboBoxItem { Content = ScreenHelper.Describe(allScreens[i], i), Tag = allScreens[i].DeviceName };
            LyricsScreenCombo.Items.Add(item);
            if (allScreens[i].DeviceName == _settings.LyricsScreen || (string.IsNullOrEmpty(_settings.LyricsScreen) && allScreens[i].Primary))
                LyricsScreenCombo.SelectedItem = item;
        }
        if (LyricsScreenCombo.SelectedItem == null && LyricsScreenCombo.Items.Count > 0)
            LyricsScreenCombo.SelectedIndex = 0;

        TaskbarScreenCombo.Items.Clear();
        var autoItem = new ComboBoxItem { Content = "自动跟随歌词所在屏幕（默认）", Tag = string.Empty };
        TaskbarScreenCombo.Items.Add(autoItem);
        if (string.IsNullOrEmpty(_settings.TaskbarPlayerScreen))
            TaskbarScreenCombo.SelectedItem = autoItem;

        for (int i = 0; i < allScreens.Length; i++)
        {
            var item = new ComboBoxItem { Content = ScreenHelper.Describe(allScreens[i], i), Tag = allScreens[i].DeviceName };
            TaskbarScreenCombo.Items.Add(item);
            if (string.Equals(allScreens[i].DeviceName, _settings.TaskbarPlayerScreen, StringComparison.OrdinalIgnoreCase))
                TaskbarScreenCombo.SelectedItem = item;
        }
        if (TaskbarScreenCombo.SelectedItem == null)
            TaskbarScreenCombo.SelectedItem = autoItem;
    }

    private void RefreshScreensBtn_Click(object sender, RoutedEventArgs e) => PopulateScreens();

    private void ResetLyricsPosBtn_Click(object sender, RoutedEventArgs e)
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
        ResetPlacementRequested = true;
        System.Windows.MessageBox.Show(this, "已重置悬浮窗位置/大小及沉浸歌词居中。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private void BrowseFolderBtn_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFolderDialog
        {
            Title = "选择轮播图片文件夹"
        };
        if (!string.IsNullOrEmpty(FolderPathBox.Text) && Directory.Exists(FolderPathBox.Text))
            dlg.InitialDirectory = FolderPathBox.Text;

        if (dlg.ShowDialog(this) == true)
        {
            FolderPathBox.Text = dlg.FolderName;
            UpdateImageCount(dlg.FolderName);
        }
    }

    private void UpdateImageCount(string folder)
    {
        if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
        {
            ImageCountText.Text = "未选择有效文件夹";
            return;
        }

        try
        {
            int count = Directory.EnumerateFiles(folder, "*.*", SearchOption.AllDirectories)
                .Count(f => ImageExtensions.Contains(Path.GetExtension(f).ToLowerInvariant()));
            ImageCountText.Text = count > 0
                ? $"已扫描到 {count} 张图片"
                : "该文件夹下未找到支持的图片（jpg/png/webp/bmp）";
        }
        catch (Exception ex)
        {
            ImageCountText.Text = $"扫描失败: {ex.Message}";
        }
    }

    private void OverlaySlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (OpacityLabel != null)
            OpacityLabel.Text = $"{(int)Math.Round(e.NewValue * 100)}%";
    }

    private void FontScaleSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (FontScaleLabel != null)
            FontScaleLabel.Text = $"{(int)Math.Round(e.NewValue * 100)}%";
    }

    private void ApplyToSettings()
    {
        _settings.SlideshowFolder = FolderPathBox.Text.Trim();
        _settings.SlideshowEffect = (EffectCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "KenBurns";
        _settings.SlideshowShuffle = ((OrderCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "Shuffle") == "Shuffle";
        _settings.SlideshowFit = (FitCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "Smart";
        if (int.TryParse((IntervalCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString(), out int sec))
            _settings.SlideshowIntervalSeconds = sec;
        if (int.TryParse((DurationCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString(), out int durMin))
            _settings.SlideshowDurationMinutes = durMin;
        _settings.SlideshowOverlayOpacity = OverlaySlider.Value;
        _settings.PreventSleepInSlideshow = PreventSleepCheck.IsChecked == true;
        _settings.ExitSlideshowOnLock = ExitOnLockCheck.IsChecked == true;
        _settings.EnableGlobalHotkey = EnableHotkeyCheck.IsChecked == true;
        _settings.SelectedScreens = ScreensPanel.Children
            .OfType<System.Windows.Controls.CheckBox>()
            .Where(c => c.IsChecked == true && c.Tag is string)
            .Select(c => (string)c.Tag)
            .ToList();
        _settings.LyricsScreen = (LyricsScreenCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? string.Empty;
        _settings.TaskbarPlayerScreen = (TaskbarScreenCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? string.Empty;
        _settings.TaskbarPlayerDockMode = (TaskbarDockModeCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "AutoAbove";
        _settings.TaskbarPlayerAlign = (TaskbarAlignCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "Right";
        _settings.TaskbarPlayerShowTitle = TaskbarShowTitleCheck.IsChecked == true;
        _settings.FontIndex = Math.Max(0, FontFamilyCombo.SelectedIndex);
        _settings.IsDarkText = ((TextThemeCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "Dark") == "Dark";
        _settings.FontScale = Math.Round(FontScaleSlider.Value, 2);
        _settings.Save();
    }

    private void SaveBtn_Click(object sender, RoutedEventArgs e)
    {
        ApplyToSettings();
        DialogResult = true;
        Close();
    }

    private void SaveAndStartBtn_Click(object sender, RoutedEventArgs e)
    {
        ApplyToSettings();
        StartSlideshowRequested = true;
        DialogResult = true;
        Close();
    }

    private void CancelBtn_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }
}
