using System.IO;
using System.Text.Json;

namespace DesktopLyrics;

public sealed class AppSettings
{
    public string SlideshowFolder { get; set; } = string.Empty;
    public bool SlideshowShuffle { get; set; } = true;
    public int SlideshowIntervalSeconds { get; set; } = 15;
    public int SlideshowDurationMinutes { get; set; } = 60; // 0 = unlimited, default 60 min (1 hour)
    public string SlideshowEffect { get; set; } = "KenBurns"; // "KenBurns" | "Fade"
    public string SlideshowFit { get; set; } = "Smart"; // "Smart" | "Cover" | "BlurContain" | "Contain" | "Stretch"
    public double SlideshowOverlayOpacity { get; set; } = 0.42;
    public bool PreventSleepInSlideshow { get; set; } = true;
    public bool ExitSlideshowOnLock { get; set; } = true;
    public bool EnableGlobalHotkey { get; set; } = true;
    public List<string> SelectedScreens { get; set; } = new();
    public string LyricsScreen { get; set; } = string.Empty; // DeviceName of the screen that shows the (single) lyrics block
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

    // Taskbar mini player bar settings
    public string TaskbarPlayerScreen { get; set; } = string.Empty; // DeviceName; empty = auto-follow lyrics window screen
    public string TaskbarPlayerDockMode { get; set; } = "AutoAbove"; // "AutoAbove" | "AlwaysAbove" | "InTaskbar"
    public string TaskbarPlayerAlign { get; set; } = "Right"; // "Right" (left of tray) | "Left"
    public bool TaskbarPlayerShowTitle { get; set; } = true;
    public int TaskbarPlayerOffsetX { get; set; } = 0;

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
                return JsonSerializer.Deserialize<AppSettings>(json) ?? new AppSettings();
            }
        }
        catch
        {
            // Fall back to defaults if settings file is corrupted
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

            var json = JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(SettingsPath, json);
        }
        catch
        {
            // Ignore write errors
        }
    }
}
