namespace SimpleVideoEditor.Media.Tests;

/// <summary>The test videos. Every picture carries its own number, and there is a beep at every whole second.</summary>
internal static class Films
{
    public static string Folder = "";
    public static string At(string name) => Path.Combine(Folder, name);
    public static IEnumerable<string> All => Directory.EnumerateFiles(Folder).Order(StringComparer.Ordinal);

    /// <summary>How loud every beep is, from 0 to 1.</summary>
    public const double Loud = 0.5;

    /// <summary>The number drawn into picture i.</summary>
    public static int NumberAt(MediaInfo video, int i) => Path.GetFileName(video.File) switch
    {
        "trimmed.mp4" => 105 + i,
        "macreel.mp4" => i < 45 ? 105 + i : i < 105 ? 306 + i - 45 : 210 + i - 105,
        "uneven.mp4" => (int)Math.Round(video.Frames.At(i) * 30),
        _ => i,
    };

    /// <summary>When each beep begins, in the video's own time.</summary>
    public static IEnumerable<double> BeepsOf(MediaInfo video)
    {
        var name = Path.GetFileName(video.File);
        if (!video.HasSound) return [];
        if (name == "macreel.mp4") return [0.5, 2.3, 3.3, 3.5];
        var (first, step) = name switch { "trimmed.mp4" or "late.mp4" => (0.5, 1), "fast60.mp4" or "big.mp4" => (0, 0.5), "fragmented.mp4" => (0.0667, 1), _ => (0.0, 1.0) };
        return Enumerable.Range(0, 1000).Select(i => first + i * step).TakeWhile(t => t < video.Duration);
    }

    /// <summary>The number in a picture: 16 black or white cells across the top quarter.</summary>
    public static int Number(Picture p)
    {
        var n = 0;
        for (var i = 0; i < 16; i++) n = n << 1 | (p.Pixels[(p.Height / 8 * p.Width + p.Width * i / 16 + p.Width / 32) * 4 + 1] > 128 ? 1 : 0);
        return n;
    }

    /// <summary>When each beep begins, from all of a video's sound.</summary>
    public static List<double> Beeps(IEnumerable<(double At, float[] Samples)> sound, int rate, int channels)
    {
        var found = new List<double>();
        var quiet = 1.0;        // seconds since the last loud sample
        foreach (var (at, samples) in sound)
            for (var i = 0; i + channels <= samples.Length; i += channels)
            {
                if (Math.Abs(samples[i]) > 0.02f)
                {
                    if (quiet > 0.2) found.Add(at + i / channels / (double)rate);
                    quiet = 0;
                }
                else quiet += 1.0 / rate;
            }
        return found;
    }
}
