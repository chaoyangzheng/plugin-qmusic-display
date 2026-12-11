using System.IO;
using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace DesktopLyrics;

internal static class QrcDecrypter
{
    private static readonly byte[] QQKey = Encoding.ASCII.GetBytes("!@#)(*$%123ZXC!@!@#)(NHL");
    private static readonly Regex QrcLineRegex = new(@"^\[(\d+),(\d+)\](.*)$", RegexOptions.Compiled);
    private static readonly Regex QrcWordTagRegex = new(@"\(\d+,\d+\)", RegexOptions.Compiled);
    private static readonly Regex LyricContentRegex = new(@"LyricContent=""([^""]*)""", RegexOptions.Compiled);

    public static string? DecryptQrcFileToLrc(string filePath)
    {
        var raw = File.ReadAllBytes(filePath);
        if (raw.Length <= 11) return null;

        // QQMusic local cache *_qm.qrc has an 11-byte magic header (98 25 B0 AC ...)
        int offset = (raw[0] == 0x98 && raw[1] == 0x25 && raw[2] == 0xB0 && raw[3] == 0xAC) ? 11 : 0;
        int encLen = raw.Length - offset;
        encLen -= encLen % 8;
        if (encLen <= 0) return null;

        byte[] data = new byte[encLen];
        byte[][][] schedule = new byte[3][][];
        for (int i = 0; i < 3; i++)
        {
            schedule[i] = new byte[16][];
            for (int j = 0; j < 16; j++)
                schedule[i][j] = new byte[6];
        }

        DESHelper.TripleDESKeySetup(QQKey, schedule, DESHelper.DECRYPT);
        var temp = new byte[8];
        for (int i = 0; i < encLen; i += 8)
        {
            DESHelper.TripleDESCrypt(raw[(offset + i)..], temp, schedule);
            Buffer.BlockCopy(temp, 0, data, i, 8);
        }

        using var compressed = new MemoryStream(data);
        using var decompressed = new MemoryStream();
        using (var zlib = new ZLibStream(compressed, CompressionMode.Decompress))
        {
            zlib.CopyTo(decompressed);
        }

        ReadOnlySpan<byte> unzip = decompressed.ToArray();
        var utf8Bom = Encoding.UTF8.GetPreamble();
        if (unzip.Length >= utf8Bom.Length && unzip[..utf8Bom.Length].SequenceEqual(utf8Bom))
            unzip = unzip[utf8Bom.Length..];

        string xmlOrText = Encoding.UTF8.GetString(unzip);

        var attrMatch = LyricContentRegex.Match(xmlOrText);
        string qrcContent = attrMatch.Success
            ? WebUtility.HtmlDecode(attrMatch.Groups[1].Value)
            : xmlOrText;

        var sb = new StringBuilder();
        foreach (var rawLine in qrcContent.Split('\n'))
        {
            var line = rawLine.Trim();
            var m = QrcLineRegex.Match(line);
            if (!m.Success) continue;

            if (!long.TryParse(m.Groups[1].Value, out long startMs)) continue;
            string cleanText = QrcWordTagRegex.Replace(m.Groups[3].Value, string.Empty).Trim();
            if (string.IsNullOrEmpty(cleanText)) continue;

            var ts = TimeSpan.FromMilliseconds(startMs);
            sb.Append('[')
              .Append(((int)ts.TotalMinutes).ToString("D2"))
              .Append(':')
              .Append(ts.Seconds.ToString("D2"))
              .Append('.')
              .Append(ts.Milliseconds.ToString("D3"))
              .Append(']')
              .AppendLine(cleanText);
        }

        return sb.Length > 0 ? sb.ToString() : null;
    }
}
