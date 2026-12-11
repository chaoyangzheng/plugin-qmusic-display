using System.Windows;
using System.Windows.Input;

namespace DesktopLyrics;

/// <summary>Picture-only fullscreen window for the additional screens in immersive mode.</summary>
public partial class SlideshowMirrorWindow : Window
{
    private readonly AppSettings _settings;
    private readonly Action _onExitRequested;

    public SlideshowMirrorWindow(
        System.Windows.Forms.Screen targetScreen,
        AppSettings settings,
        IReadOnlyList<string> files,
        Action onExitRequested)
    {
        InitializeComponent();
        _settings = settings;
        _onExitRequested = onExitRequested;

        Loaded += (_, _) =>
        {
            ScreenHelper.PlaceOnScreen(this, targetScreen);
            SlideshowBg.Start(_settings, files);
        };
        Closed += (_, _) => SlideshowBg.Stop();
    }

    public void ApplySettings() => SlideshowBg.ApplySettings();

    public void SetFiles(IReadOnlyList<string> files) => SlideshowBg.SetFiles(files);

    private void Window_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            _onExitRequested();
            e.Handled = true;
        }
    }
}
