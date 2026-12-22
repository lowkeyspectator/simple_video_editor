namespace SimpleVideoEditor.Media.Tests;

/// <summary>The test videos. Every picture carries its own number, and there is a beep at every whole second.</summary>
internal static class Films
{
    public static string Folder = "";
    public static string At(string name) => Path.Combine(Folder, name);
    public static IEnumerable<string> All => Directory.EnumerateFiles(Folder).Order(StringComparer.Ordinal);
    /// <summary>A video that one of our apps for other systems made. Those are in the repository.</summary>
    public static string Other(string name) => Path.GetFullPath(Path.Combine(Folder, "..", "windows", "Tests", "videos", "others", name));

    /// <summary>What the engine finds out about a file.</summary>
    public static MediaInfo Open(string file) => new Opener(Path.Combine(Path.GetTempPath(), "sve-facts")).Open(file, gpus, default);
    private static readonly Gpus gpus = new();

    /// <summary>How loud a video's beeps are, from 0 to 1. The one with a single channel holds the sum of both.</summary>
    public static double Loud(MediaInfo video) => Path.GetFileName(video.File) == "mono44.mp4" ? 0.86 : 0.607;

    /// <summary>The number drawn into picture i.</summary>
    public static int NumberAt(MediaInfo video, int i) => Path.GetFileName(video.File) switch
    {
        "trimmed.mp4" => 105 + i,
        "macreel.mp4" => i < 45 ? 105 + i : i < 105 ? 306 + i - 45 : 210 + i - 105,
        "uneven.mp4" => (int)Math.Round(video.Frames.At(i) * 30),
        "fast60.mp4" or "big.mp4" => Math.Max(0, i - 1),        // the first number comes twice
        _ => i,
    };

    /// <summary>When each beep begins, in the video's own time.</summary>
    public static IEnumerable<double> BeepsOf(MediaInfo video)
    {
        var name = Path.GetFileName(video.File);
        if (!video.HasSound) return [];
        // The last one lost its first milliseconds where the video was put together.
        if (name == "macreel.mp4") return [0.5, 2.3, 3.3, 3.5085];
        // Making sound twice as fast without changing its pitch moves it about a little.
        if (name is "fast60.mp4" or "big.mp4") return [0, 0.4874, 0.9884, 1.4854, 1.9868, 2.4827, 2.9892, 3.4801, 3.9894, 4.4897, 4.9867, 5.4871, 5.9840, 6.4880, 6.9814, 7.4903, 7.9909, 8.4880, 8.9884, 9.4854];
        // The note that its sound begins earlier was lost when it was cut into fragments.
        if (name == "fragmented.mp4") return Enumerable.Range(0, 20).Select(i => i + 0.0667);
        double first = name is "trimmed.mp4" or "late.mp4" ? 0.5 : 0, end = name == "early.mp4" ? 13.9 : video.Duration;
        return Enumerable.Range(0, 1000).Select(i => first + i).TakeWhile(t => t < end - 0.02);
    }

    /// <summary>Where a video was put together from others, so that a bit of a beep can be left from what was cut off.</summary>
    public static double[] SeamsOf(MediaInfo video) => Path.GetFileName(video.File) == "macreel.mp4" ? [1.5, 3.5] : [];

    /// <summary>The number in a picture: 16 black or white cells across the top quarter.</summary>
    public static int Number(Picture p)
    {
        var n = 0;
        for (var i = 0; i < 16; i++) n = n << 1 | (p.Pixels[(p.Height / 8 * p.Width + p.Width * i / 16 + p.Width / 32) * 4 + 1] > 128 ? 1 : 0);
        return n;
    }
}
