using System.Globalization;
using System.Text.RegularExpressions;

namespace SimpleVideoEditor;

public static class Clock
{
    /// <summary>1:05, 1:02:03 or, with tenths, 1:05.4</summary>
    public static string Text(double seconds, bool tenths = false)
    {
        if (!double.IsFinite(seconds)) return "–";
        var v = Math.Max(0, seconds);
        var t = tenths ? (long)Math.Floor(v * 10 + 1e-6) : (long)Math.Round(v, MidpointRounding.AwayFromZero) * 10;
        var s = t / 10;
        var text = s >= 3600 ? $"{s / 3600}:{s / 60 % 60:00}:{s % 60:00}" : $"{s / 60}:{s % 60:00}";
        return tenths ? $"{text}.{t % 10}" : text;
    }

    /// <summary>With hundredths, for finding an exact frame.</summary>
    public static string Exact(double seconds)
    {
        if (!double.IsFinite(seconds)) return "–";
        var h = (long)Math.Round(Math.Max(0, seconds) * 100, MidpointRounding.AwayFromZero);
        return $"{Text(h / 100)}.{h % 100:00}";
    }

    /// <summary>0.25, 1 or 1.5, in the person's own number format.</summary>
    public static string Number(double value) => value.ToString("0.##", CultureInfo.CurrentCulture);
}

/// <summary>Reads names like "Video name [youtubeID] 1080p [clip 39m37s-1h7m0s].mp4".</summary>
public sealed partial record ClipName
{
    public string Title { get; }
    public string? VideoId { get; }
    public double? ClipStart { get; }
    public string? ClipLabel { get; }

    [GeneratedRegex(@"\s*\[clip ([0-9hms]+)-([0-9hms]+)\]")] private static partial Regex ClipPart();
    [GeneratedRegex(@"\s*\[([A-Za-z0-9_\-]{11})\]")] private static partial Regex IdPart();
    [GeneratedRegex(@"\s+\d{3,4}p\d*\s*$")] private static partial Regex QualityPart();

    public ClipName(string path)
    {
        // Downloaders write ⧸ where a title has a slash, which file names can't hold.
        var name = Path.GetFileNameWithoutExtension(path).Replace('⧸', '/');
        if (ClipPart().Match(name) is { Success: true } clip)
        {
            double a = Seconds(clip.Groups[1].Value), b = Seconds(clip.Groups[2].Value);
            ClipStart = a;
            ClipLabel = $"{Clock.Text(a)} – {Clock.Text(b)}";
            name = name.Remove(clip.Index, clip.Length);
        }
        if (IdPart().Match(name) is { Success: true } id)
        {
            VideoId = id.Groups[1].Value;
            name = name.Remove(id.Index, id.Length);
        }
        if (QualityPart().Match(name) is { Success: true } quality) name = name.Remove(quality.Index, quality.Length);
        // Some files are named by nothing but an ID.
        Title = name.Trim() is { Length: > 0 } title ? title : Path.GetFileNameWithoutExtension(path);
    }

    private static double Seconds(string text)
    {
        double total = 0, n = 0;
        foreach (var c in text)
        {
            if (char.IsAsciiDigit(c)) { n = n * 10 + (c - '0'); continue; }
            total += n * (c == 'h' ? 3600 : c == 'm' ? 60 : 1);
            n = 0;
        }
        return total;
    }

    /// <summary>Pieces of the same video together, in the order they were played; videos in the order they arrived.</summary>
    public static List<string> InOrder(IEnumerable<string> paths, Func<string, DateTime>? modified = null)
    {
        modified ??= p => File.Exists(p) ? File.GetLastWriteTimeUtc(p) : DateTime.MinValue;
        var items = paths.Select(p =>
        {
            var name = new ClipName(p);
            return (Path: p, Key: name.VideoId ?? p, At: name.ClipStart ?? 0, Date: modified(p));
        }).ToList();
        var first = items.GroupBy(i => i.Key).ToDictionary(g => g.Key, g => g.Min(i => i.Date));
        return [.. items.OrderBy(i => first[i.Key]).ThenBy(i => i.Key, StringComparer.Ordinal).ThenBy(i => i.At).Select(i => i.Path)];
    }
}
