using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Win11DynamicIsland.Core;

namespace Win11DynamicIsland.Services;

public sealed record LyricLine(TimeSpan? Time, string Text);

public sealed class Lyrics
{
    public List<LyricLine> Lines { get; } = new();
    public bool Synced { get; init; }
}

/// <summary>Song lyrics from lrclib.net, cached on disk.</summary>
public sealed partial class LyricsService
{
    [GeneratedRegex(@"^\[(\d+):(\d+(?:[.,]\d+)?)\](.*)$")]
    private static partial Regex LrcLine();

    public async Task<Lyrics?> GetAsync(string artist, string title, string album, TimeSpan duration)
    {
        var l = await FetchAsync(artist, title, album, duration);
        // YouTube videos are often titled "Artist - Song" while the "artist" is the channel
        if (l == null)
        {
            var dash = title.IndexOf(" - ", StringComparison.Ordinal);
            if (dash > 0)
                l = await FetchAsync(title[..dash].Trim(), CleanTitle(title[(dash + 3)..]), "", duration);
        }
        return l;
    }

    private static string CleanTitle(string t)
    {
        // "Song (Official Video)" → "Song"
        var cut = t.IndexOfAny(new[] { '(', '[' });
        return (cut > 0 ? t[..cut] : t).Trim();
    }

    private async Task<Lyrics?> FetchAsync(string artist, string title, string album, TimeSpan duration)
    {
        if (string.IsNullOrWhiteSpace(title)) return null;
        var key = Hash(artist.Trim().ToLowerInvariant() + "|" + title.Trim().ToLowerInvariant());
        var file = Path.Combine(AppPaths.LyricsDir, key + ".lrc");
        var none = Path.Combine(AppPaths.LyricsDir, key + ".none");

        try
        {
            if (File.Exists(file)) return Parse(await File.ReadAllTextAsync(file));
            if (File.Exists(none) && DateTime.Now - File.GetLastWriteTime(none) < TimeSpan.FromDays(3)) return null;
        }
        catch { }

        string? raw = null;
        try
        {
            var q = $"artist_name={Uri.EscapeDataString(artist)}&track_name={Uri.EscapeDataString(title)}";
            if (!string.IsNullOrEmpty(album)) q += $"&album_name={Uri.EscapeDataString(album)}";
            if (duration > TimeSpan.FromSeconds(5)) q += $"&duration={(int)Math.Round(duration.TotalSeconds)}";
            using var resp = await Net.Http.GetAsync("https://lrclib.net/api/get?" + q);
            if (resp.IsSuccessStatusCode)
                raw = Pick(await resp.Content.ReadAsStringAsync());

            if (raw == null)
            {
                var sq = $"track_name={Uri.EscapeDataString(title)}&artist_name={Uri.EscapeDataString(artist)}";
                var json = await Net.Http.GetStringAsync("https://lrclib.net/api/search?" + sq);
                using var doc = JsonDocument.Parse(json);
                foreach (var item in doc.RootElement.EnumerateArray())
                {
                    raw = Pick(item.GetRawText());
                    if (raw != null && raw.StartsWith('[')) break;
                }
            }
        }
        catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.NotFound) { }
        catch (Exception ex)
        {
            Log.Warn("Lyrics failed to load: " + ex.Message);
            return null; // network unavailable: do not cache "no lyrics"
        }

        try
        {
            Directory.CreateDirectory(AppPaths.LyricsDir);
            if (raw == null) await File.WriteAllTextAsync(none, "");
            else await File.WriteAllTextAsync(file, raw);
        }
        catch { }
        return raw == null ? null : Parse(raw);
    }

    private static string? Pick(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var r = doc.RootElement;
        if (r.TryGetProperty("syncedLyrics", out var s) && s.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(s.GetString()))
            return s.GetString();
        if (r.TryGetProperty("plainLyrics", out var p) && p.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(p.GetString()))
            return p.GetString();
        return null;
    }

    private static Lyrics Parse(string raw)
    {
        var lines = raw.Replace("\r", "").Split('\n');
        var synced = lines.Any(l => LrcLine().IsMatch(l.Trim()));
        var result = new Lyrics { Synced = synced };
        foreach (var l in lines)
        {
            var t = l.Trim();
            if (synced)
            {
                var m = LrcLine().Match(t);
                if (!m.Success) continue;
                var min = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
                var sec = double.Parse(m.Groups[2].Value.Replace(',', '.'), CultureInfo.InvariantCulture);
                var text = m.Groups[3].Value.Trim();
                result.Lines.Add(new LyricLine(TimeSpan.FromSeconds(min * 60 + sec), text.Length == 0 ? "·" : text));
            }
            else
            {
                result.Lines.Add(new LyricLine(null, t));
            }
        }
        return result;
    }

    private static string Hash(string s) => Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(s)))[..16];
}
