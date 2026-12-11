using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace DesktopLyrics;

/// <summary>
/// Shared slideshow renderer (used by the main window and every mirror window):
/// picture rotation, crossfade, Ken Burns, and image-vs-screen aspect handling.
/// </summary>
public partial class SlideshowBackground : System.Windows.Controls.UserControl
{
    private enum FitMode { Cover, Contain, BlurContain, Stretch }

    private sealed record LoadedSlide(BitmapSource Foreground, BitmapSource? Backdrop, FitMode Fit);

    private readonly DispatcherTimer _timer = new();
    private readonly Random _rng = new();
    private AppSettings? _settings;
    private IReadOnlyList<string> _files = Array.Empty<string>();
    private int _index = -1;
    private bool _useA = true;
    private bool _running;
    private int _loadVersion;

    public SlideshowBackground()
    {
        InitializeComponent();
        _timer.Tick += async (_, _) => await AdvanceAsync();
    }

    public void Start(AppSettings settings, IReadOnlyList<string> files)
    {
        _settings = settings;
        _files = files;
        _index = -1;
        _running = true;
        ApplySettings();
        _timer.Start();
        _ = AdvanceAsync();
    }

    public void SetFiles(IReadOnlyList<string> files)
    {
        _files = files;
        _index = -1;
        if (_running)
            _ = AdvanceAsync();
    }

    /// <summary>Re-reads overlay opacity / interval from settings (fit mode and effect apply on the next picture).</summary>
    public void ApplySettings()
    {
        if (_settings == null) return;

        byte alpha = (byte)Math.Clamp((int)Math.Round(_settings.SlideshowOverlayOpacity * 255), 20, 220);
        Overlay.Background = new SolidColorBrush(System.Windows.Media.Color.FromArgb(alpha, 0, 0, 0));
        _timer.Interval = TimeSpan.FromSeconds(Math.Clamp(_settings.SlideshowIntervalSeconds, 5, 300));
    }

    public void Stop()
    {
        _running = false;
        _timer.Stop();
        _loadVersion++;

        foreach (var img in new[] { FgA, FgB, BgA, BgB })
            img.Source = null;
        SlideA.BeginAnimation(OpacityProperty, null);
        SlideB.BeginAnimation(OpacityProperty, null);
        SlideA.Opacity = 0;
        SlideB.Opacity = 0;
    }

    private async Task AdvanceAsync()
    {
        if (!_running || _settings == null || _files.Count == 0) return;

        if (_settings.SlideshowShuffle && _files.Count > 1)
        {
            int next;
            do
            {
                next = _rng.Next(_files.Count);
            } while (next == _index);
            _index = next;
        }
        else
        {
            _index = (_index + 1) % _files.Count;
        }

        string path = _files[_index];
        int version = ++_loadVersion;

        var dpi = VisualTreeHelper.GetDpi(this);
        double viewW = (ActualWidth > 0 ? ActualWidth : SystemParameters.PrimaryScreenWidth) * dpi.DpiScaleX;
        double viewH = (ActualHeight > 0 ? ActualHeight : SystemParameters.PrimaryScreenHeight) * dpi.DpiScaleY;
        string fitSetting = _settings.SlideshowFit;

        var slide = await Task.Run(() => LoadSlide(path, viewW, viewH, fitSetting));
        if (slide == null || !_running || version != _loadVersion) return;

        ShowSlide(slide);
    }

    private static FitMode ResolveFit(string setting, double imageAspect, double viewAspect)
    {
        switch (setting)
        {
            case "Cover": return FitMode.Cover;
            case "Contain": return FitMode.Contain;
            case "BlurContain": return FitMode.BlurContain;
            case "Stretch": return FitMode.Stretch;
            default:
                // Smart: nearly the same ratio -> crop to fill; otherwise keep the whole picture over a blurred backdrop
                double ratio = imageAspect > viewAspect ? imageAspect / viewAspect : viewAspect / imageAspect;
                return ratio <= 1.3 ? FitMode.Cover : FitMode.BlurContain;
        }
    }

    private static LoadedSlide? LoadSlide(string path, double viewW, double viewH, string fitSetting)
    {
        try
        {
            var uri = new Uri(path);
            var decoder = BitmapDecoder.Create(uri, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
            int iw = decoder.Frames[0].PixelWidth;
            int ih = decoder.Frames[0].PixelHeight;
            if (iw <= 0 || ih <= 0 || viewW <= 0 || viewH <= 0) return null;

            var fit = ResolveFit(fitSetting, (double)iw / ih, viewW / viewH);

            // Decode no larger than needed (+20% headroom for Ken Burns zoom) to keep memory low
            bool fills = fit is FitMode.Cover or FitMode.Stretch;
            double scale = fills ? Math.Max(viewW / iw, viewH / ih) : Math.Min(viewW / iw, viewH / ih);
            scale = Math.Min(scale * 1.2, 1.0);
            int decodeWidth = Math.Max(64, (int)Math.Round(iw * scale));

            var fg = new BitmapImage();
            fg.BeginInit();
            fg.UriSource = uri;
            fg.DecodePixelWidth = decodeWidth;
            fg.CacheOption = BitmapCacheOption.OnLoad;
            fg.EndInit();
            fg.Freeze();

            BitmapImage? bg = null;
            if (fit == FitMode.BlurContain)
            {
                // A tiny decode stretched to the screen looks like a heavy blur at almost zero cost
                bg = new BitmapImage();
                bg.BeginInit();
                bg.UriSource = uri;
                bg.DecodePixelWidth = 48;
                bg.CacheOption = BitmapCacheOption.OnLoad;
                bg.EndInit();
                bg.Freeze();
            }

            return new LoadedSlide(fg, bg, fit);
        }
        catch
        {
            return null;
        }
    }

    private void ShowSlide(LoadedSlide loaded)
    {
        var incoming = _useA ? SlideA : SlideB;
        var outgoing = _useA ? SlideB : SlideA;
        var fgImage = _useA ? FgA : FgB;
        var bgImage = _useA ? BgA : BgB;
        var scale = _useA ? ScaleA : ScaleB;
        var trans = _useA ? TransA : TransB;
        _useA = !_useA;

        fgImage.Source = loaded.Foreground;
        fgImage.Stretch = loaded.Fit switch
        {
            FitMode.Cover => Stretch.UniformToFill,
            FitMode.Stretch => Stretch.Fill,
            _ => Stretch.Uniform
        };
        bgImage.Source = loaded.Backdrop;
        bgImage.Visibility = loaded.Backdrop != null ? Visibility.Visible : Visibility.Collapsed;

        System.Windows.Controls.Panel.SetZIndex(incoming, 2);
        System.Windows.Controls.Panel.SetZIndex(outgoing, 1);

        incoming.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromSeconds(1.2))
        {
            EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }
        });
        outgoing.BeginAnimation(OpacityProperty, new DoubleAnimation(outgoing.Opacity, 0, TimeSpan.FromSeconds(1.2)));

        if (_settings?.SlideshowEffect == "KenBurns")
        {
            StartKenBurns(scale, trans);
        }
        else
        {
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            trans.BeginAnimation(TranslateTransform.XProperty, null);
            trans.BeginAnimation(TranslateTransform.YProperty, null);
            scale.ScaleX = 1.0;
            scale.ScaleY = 1.0;
            trans.X = 0;
            trans.Y = 0;
        }
    }

    private void StartKenBurns(ScaleTransform scale, TranslateTransform trans)
    {
        int intervalSec = _settings?.SlideshowIntervalSeconds ?? 15;
        var duration = TimeSpan.FromSeconds(Math.Max(6, intervalSec + 1.5));
        var ease = new SineEase { EasingMode = EasingMode.EaseInOut };

        // Min scale 1.08 guarantees >= 4% overscan per edge, strictly larger than 2.5% max translation -> zero black borders
        bool zoomIn = _rng.Next(2) == 0;
        double s0 = zoomIn ? 1.08 : 1.18;
        double s1 = zoomIn ? 1.18 : 1.08;
        double maxX = Math.Max(12, ActualWidth * 0.025);
        double maxY = Math.Max(10, ActualHeight * 0.025);

        scale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(s0, s1, duration) { EasingFunction = ease });
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(s0, s1, duration) { EasingFunction = ease });
        trans.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation((_rng.NextDouble() * 2 - 1) * maxX, (_rng.NextDouble() * 2 - 1) * maxX, duration) { EasingFunction = ease });
        trans.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation((_rng.NextDouble() * 2 - 1) * maxY, (_rng.NextDouble() * 2 - 1) * maxY, duration) { EasingFunction = ease });
    }
}
