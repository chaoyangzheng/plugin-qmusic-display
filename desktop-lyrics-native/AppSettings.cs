using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace DesktopLyricsNative;

internal sealed class AppSettings
{
    public string SlideshowFolder { get; set; } = string.Empty;
    public bool SlideshowShuffle { get; set; } = true;
    public int SlideshowIntervalSeconds { get; set; } = 15;
    public int SlideshowDurationMinutes { get; set; } = 60;
    public string SlideshowEffect { get; set; } = "KenBurns";
    public string SlideshowFit { get; set; } = "Smart";
    public double SlideshowOverlayOpacity { get; set; } = 0.42;
    public bool PreventSleepInSlideshow { get; set; } = true;
    public bool ExitSlideshowOnLock { get; set; } = true;
    public bool EnableGlobalHotkey { get; set; } = true;
    public List<string> SelectedScreens { get; set; } = new();
    public string LyricsScreen { get; set; } = string.Empty;
    public double SlideshowLyricsOffsetX { get; set; } = 0;
    public double SlideshowLyricsOffsetY { get; set; } = 0;
    public double SlideshowLyricsWidth { get; set; } = 860;
    public double SlideshowLyricsHeight { get; set; } = 520;

    public double FontScale { get; set; } = 1.0;
    public int FontIndex { get; set; } = 0;
    public bool IsDarkText { get; set; } = true;

    public double? WindowLeft { get; set; }
    public double? WindowTop { get; set; }
    public double? WindowWidth { get; set; }
    public double? WindowHeight { get; set; }

    private static string SettingsPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "DesktopLyrics",
        "settings.json");

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(SettingsPath))
            {
                var json = File.ReadAllText(SettingsPath);
                return JsonSerializer.Deserialize(json, AppSettingsJsonContext.Default.AppSettings) ?? new AppSettings();
            }
        }
        catch
        {
            // Ignore corrupted settings
        }
        return new AppSettings();
    }

    public void Save()
    {
        try
        {
            var dir = Path.GetDirectoryName(SettingsPath);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);

            var json = JsonSerializer.Serialize(this, AppSettingsJsonContext.Default.AppSettings);
            File.WriteAllText(SettingsPath, json);
        }
        catch
        {
            // Ignore write errors
        }
    }
}

[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(AppSettings))]
internal partial class AppSettingsJsonContext : JsonSerializerContext
{
}
