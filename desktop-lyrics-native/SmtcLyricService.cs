using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Windows.Media.Control;

namespace DesktopLyricsNative;

internal sealed class SmtcLyricService : IDisposable
{
    public readonly record struct LyricLine(TimeSpan Time, string Text);

    private readonly IntPtr _hwnd;
    private readonly HttpClient _http = new();
    private readonly string _logPath;

    private GlobalSystemMediaTransportControlsSessionManager? _smtcManager;
    private GlobalSystemMediaTransportControlsSession? _currentSession;

    private readonly object _lock = new();
    private List<LyricLine> _lyrics = new();
    private string _title = "等待播放音乐...";
    private string _artist = "打开 QQ音乐 即可自动同步 (Ctrl+Alt+L 解锁/锁定)";
    private string _statusMessage = string.Empty;
    private string _currentTrackKey = string.Empty;
    private TimeSpan _basePosition = TimeSpan.Zero;
    private DateTime _baseTimestamp = DateTime.UtcNow;
    private bool _isPlaying;

    private static readonly Regex LrcRegex = new(@"\[(\d{2}):(\d{2})(?:\.(\d{2,3}))?\]", RegexOptions.Compiled);

    public string LogPath => _logPath;

    public SmtcLyricService(IntPtr hwnd)
    {
        _hwnd = hwnd;
        _logPath = Path.Combine(AppContext.BaseDirectory, "desktop-lyrics.log");
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36");
    }

    public void Log(string message)
    {
        try
        {
            var line = $"[{DateTime.Now:HH:mm:ss.fff}] {message}";
            File.AppendAllText(_logPath, line + Environment.NewLine, Encoding.UTF8);
        }
        catch
        {
        }
    }

    public void OpenLogFile()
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

    public async Task InitAsync()
    {
        try
        {
            _smtcManager = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
            _smtcManager.SessionsChanged += (_, _) => _ = AttachBestSessionAsync();
            _smtcManager.CurrentSessionChanged += (_, _) => _ = AttachBestSessionAsync();
            await AttachBestSessionAsync();
        }
        catch (Exception ex)
        {
            Log($"SMTC 初始化失败: {ex}");
            lock (_lock)
            {
                _title = "SMTC 初始化失败";
                _artist = ex.Message;
            }
            NotifyUi();
        }
    }

    public void GetSnapshot(out string title, out string artist, out string statusMessage, out bool isPlaying, out TimeSpan position, out IReadOnlyList<LyricLine> lyrics)
    {
        lock (_lock)
        {
            title = _title;
            artist = _artist;
            statusMessage = _statusMessage;
            isPlaying = _isPlaying;
            position = _isPlaying ? _basePosition + (DateTime.UtcNow - _baseTimestamp) : _basePosition;
            lyrics = _lyrics;
        }
    }

    public async Task PrevAsync()
    {
        if (_currentSession != null)
        {
            Log("点击: 上一曲");
            await _currentSession.TrySkipPreviousAsync();
        }
    }

    public async Task TogglePlayPauseAsync()
    {
        if (_currentSession != null)
        {
            Log("点击: 播放/暂停");
            await _currentSession.TryTogglePlayPauseAsync();
        }
    }

    public async Task NextAsync()
    {
        if (_currentSession != null)
        {
            Log("点击: 下一曲");
            await _currentSession.TrySkipNextAsync();
        }
    }

    private void NotifyUi()
    {
        if (_hwnd != IntPtr.Zero)
            NativeMethods.PostMessageW(_hwnd, NativeMethods.WM_APP_STATE_CHANGED, IntPtr.Zero, IntPtr.Zero);
    }

    private async Task AttachBestSessionAsync()
    {
        if (_smtcManager == null) return;

        var sessions = _smtcManager.GetSessions();
        Log($"检测到 {sessions.Count} 个 SMTC 会话");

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
            lock (_lock)
            {
                _title = "等待播放音乐...";
                _artist = "打开 QQ音乐 即可自动同步";
                _isPlaying = false;
                _lyrics = new();
                _statusMessage = string.Empty;
            }
            NotifyUi();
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
        => _ = SyncMediaPropertiesAsync();

    private void Session_PlaybackInfoChanged(GlobalSystemMediaTransportControlsSession sender, PlaybackInfoChangedEventArgs args)
        => SyncPlaybackState();

    private void Session_TimelinePropertiesChanged(GlobalSystemMediaTransportControlsSession sender, TimelinePropertiesChangedEventArgs args)
        => SyncTimeline();

    private void SyncPlaybackState()
    {
        if (_currentSession == null) return;
        var info = _currentSession.GetPlaybackInfo();
        var timeline = _currentSession.GetTimelineProperties();
        lock (_lock)
        {
            _isPlaying = info.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
            _basePosition = timeline.Position;
            _baseTimestamp = DateTime.UtcNow;
        }
        NotifyUi();
    }

    private void SyncTimeline()
    {
        if (_currentSession == null) return;
        var timeline = _currentSession.GetTimelineProperties();
        lock (_lock)
        {
            _basePosition = timeline.Position;
            _baseTimestamp = DateTime.UtcNow;
        }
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

            lock (_lock)
            {
                _currentTrackKey = key;
                _title = title;
                _artist = string.IsNullOrEmpty(artist) ? "未知歌手" : artist;
                _lyrics = new();
                _statusMessage = "正在搜索歌词...";
            }
            SyncTimeline();
            var durationSec = (int)Math.Round(_currentSession.GetTimelineProperties().EndTime.TotalSeconds);
            NotifyUi();

            await LoadLyricsAsync(title, artist, album, durationSec);
        }
        catch (Exception ex)
        {
            Log($"读取 SMTC 媒体信息异常: {ex.Message}");
        }
    }

    private async Task LoadLyricsAsync(string title, string artist, string album, int durationSec)
    {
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
            lock (_lock)
            {
                _lyrics = new();
                _statusMessage = "暂无歌词";
            }
            NotifyUi();
            return;
        }

        var parsed = ParseLrc(lrcText);
        Log($"歌词解析完成: 共 {parsed.Count} 行");
        lock (_lock)
        {
            _lyrics = parsed;
            _statusMessage = parsed.Count == 0 ? "纯音乐 / 无同步歌词" : string.Empty;
        }
        NotifyUi();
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

                foreach (var file in Directory.EnumerateFiles(dir, "*.lrc", SearchOption.AllDirectories))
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

            using var searchReq = new HttpRequestMessage(HttpMethod.Get, searchUrl);
            searchReq.Headers.Referrer = new Uri("https://y.qq.com/");

            using var searchResp = await _http.SendAsync(searchReq);
            if (!searchResp.IsSuccessStatusCode) return null;

            using var doc = JsonDocument.Parse(ExtractJson(await searchResp.Content.ReadAsStringAsync()));
            var list = doc.RootElement.GetProperty("data").GetProperty("song").GetProperty("list");
            if (list.GetArrayLength() == 0) return null;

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
            if (!lrcResp.IsSuccessStatusCode) return null;

            using var lrcDoc = JsonDocument.Parse(ExtractJson(await lrcResp.Content.ReadAsStringAsync()));
            if (!lrcDoc.RootElement.TryGetProperty("lyric", out var lyricProp)) return null;

            var base64 = lyricProp.GetString();
            return string.IsNullOrEmpty(base64) ? null : Encoding.UTF8.GetString(Convert.FromBase64String(base64));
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
            var json = await _http.GetStringAsync($"https://lrclib.net/api/search?q={query}");
            using var doc = JsonDocument.Parse(json);
            foreach (var item in doc.RootElement.EnumerateArray())
            {
                if (item.TryGetProperty("syncedLyrics", out var synced) && synced.ValueKind == JsonValueKind.String)
                    return synced.GetString();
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

    public void Dispose()
    {
        _http.Dispose();
    }
}
