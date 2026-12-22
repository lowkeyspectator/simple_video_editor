namespace SimpleVideoEditor;

/// <summary>The shape of the finished picture.</summary>
public enum Shape { Automatic, Wide, Tall, Square, Portrait }

public static class Shapes
{
    public static double? Ratio(this Shape shape) => shape switch
    {
        Shape.Wide => 16 / 9.0,
        Shape.Tall => 9 / 16.0,
        Shape.Square => 1,
        Shape.Portrait => 4 / 5.0,
        _ => null,
    };

    public static string Name(this Shape shape) => shape switch
    {
        Shape.Wide => "16:9",
        Shape.Tall => "9:16",
        Shape.Square => "1:1",
        Shape.Portrait => "4:5",
        _ => "Auto",
    };
}

public sealed record ExportSettings
{
    public static readonly int[] Heights = [2160, 1440, 1080, 720, 480];
    public static readonly int[] Rates = [24, 25, 30, 50, 60];
    public static readonly ExportSettings Original = new();

    /// <summary>The picture's shorter side. Null copies the original picture and sound untouched.</summary>
    public int? Height { get; init; }
    /// <summary>Null keeps the footage's own frame rate.</summary>
    public int? Fps { get; init; }
    public Shape Shape { get; init; }
    /// <summary>Crop to fill the shape instead of adding black bars.</summary>
    public bool Fill { get; init; }
    /// <summary>HEVC is smaller; H.264 plays everywhere.</summary>
    public bool Smaller { get; init; }

    public bool IsOriginal => Height is null;

    /// <summary>
    /// Bits a second for the picture: enough that compressing it a second time doesn't show, but no more than makes
    /// sense for the footage. Small sizes are for sending, so they stay small.
    /// </summary>
    public int PictureBits(int width, int height, int fps, double footage)
    {
        var side = Math.Min(width, height);
        double bits;
        if (side <= 480) bits = fps > 30 ? 2_000_000 : 1_500_000;
        else if (side <= 720) bits = fps > 30 ? 5_000_000 : 3_500_000;
        else
        {
            bits = 12_000_000 * Math.Pow(width * (double)height / (1920 * 1080), 0.9) * Math.Pow(fps / 30.0, 0.585);
            if (footage > 0) bits = Math.Min(bits, Math.Max(footage * 8 * 2.5, bits / 3));
        }
        if (Smaller) bits *= 0.65;
        return (int)Math.Min(bits, 120_000_000);
    }

    public const int SoundBits = 192_000;
}

/// <summary>The choices in the export window, and what they add up to.</summary>
public sealed class ExportChoice : Observable
{
    private readonly Reel reel;

    public ExportChoice(Reel reel, bool canBeSmaller)
    {
        this.reel = reel;
        CanBeSmaller = canBeSmaller;
        Height = AllowsOriginal ? 0 : 1080;
    }

    /// <summary>0 is the original.</summary>
    public int Height { get; set { if (Set(ref field, value)) Update(); } }
    /// <summary>0 is the footage's own.</summary>
    public int Fps { get; set { if (Set(ref field, value)) Update(); } }
    public Shape Shape { get; set { if (Set(ref field, value)) Update(); } }
    public bool Fill { get; set { if (Set(ref field, value)) Update(); } }
    public bool Smaller { get; set { if (Set(ref field, value)) Update(); } }

    public bool CanBeSmaller { get; }
    public bool AllowsOriginal => reel.Obstacles.Count == 0 && reel.Extras is null;
    public bool Converts => Height != 0;
    public bool HasShape => Shape != Shape.Automatic;
    public IEnumerable<int> Heights => ExportSettings.Heights.Where(h => h <= Math.Max(1080, reel.ShortSide));
    /// <summary>The frame rate it has unless another one is chosen, and what to call that choice.</summary>
    public int Usual => reel.Rate;
    public string UsualName => reel.Recorded == Usual ? $"Same as footage ({Usual})" : $"Best for this footage ({Usual})";

    public ExportSettings Settings => Height == 0 ? ExportSettings.Original : new()
    {
        Height = Height, Fps = Fps == 0 ? null : Fps, Shape = Shape, Fill = Fill && HasShape, Smaller = Smaller && CanBeSmaller,
    };

    /// <summary>Roughly how big the file will be.</summary>
    public long Bytes
    {
        get
        {
            if (Height == 0) return reel.Bytes;
            var settings = Settings;
            var (width, height) = reel.Size(settings);
            var bits = settings.PictureBits(width, height, reel.RateFor(settings), reel.Flow) + (reel.HasSound ? ExportSettings.SoundBits : 0);
            return (long)(reel.Duration * bits / 8);
        }
    }

    public string Summary => $"{Clock.Text(reel.Duration)}  ·  About {FileSize.Text(Bytes)}";

    /// <summary>What to know about this choice before exporting.</summary>
    public string Note
    {
        get
        {
            var lines = new List<string>();
            if (reel.Obstacles.Count > 0)
            {
                var (title, why) = reel.Obstacles[0];
                var more = reel.Obstacles.Count - 1;
                lines.Add(more == 0
                    ? $"Original isn't available because “{title}” has {why}."
                    : $"Original isn't available because “{title}” has {why}, and {more} more {(more == 1 ? "clip doesn't" : "clips don't")} match either.");
            }
            if (reel.Extras is { } extras)
                lines.Add(lines.Count == 0 ? $"Original isn't available because an untouched copy can't hold {extras}." : $"An untouched copy can't hold {extras} either.");
            if (Height == 0)
            {
                lines.Add("Fastest. Copies your picture and sound as they are, and only makes a few pictures next to each cut again.");
                if (reel.Rare is { } kind) lines.Add($"It stays {kind} like your footage, which older devices and some apps can't play.");
                return string.Join(" ", lines);
            }
            if (Fps > reel.Recorded) lines.Add($"Your footage is {reel.Recorded} fps, so {Fps} fps repeats frames and won't look smoother.");
            if (Smaller && CanBeSmaller) lines.Add("Uses HEVC, which older devices and some apps can't play.");
            if (reel.Hdr) lines.Add("HDR footage gets normal colours, so it looks right on every screen.");
            if (reel.Silent.Count > 0)
            {
                var who = reel.Silent.Count == 1 ? $"“{reel.Silent[0].Title}”" : $"{reel.Silent.Count} clips";
                lines.Add($"{who} will have no sound, because this PC can't play {string.Join(" or ", reel.Silent.Select(s => s.Kind).Distinct())}.{(AllowsOriginal ? " Original keeps it." : "")}");
            }
            return string.Join(" ", lines);
        }
    }

    public static string Name(int height) => height switch { 0 => "Original", 2160 => "4K", _ => $"{height}p" };
    public static string Detail(int height) => height switch
    {
        0 => "No quality loss",
        2160 => "Sharpest",
        1440 => "Very sharp",
        1080 => "Best for sharing",
        720 => "Smaller file",
        _ => "Smallest file",
    };

    private void Update()
    {
        Changed(nameof(Converts));
        Changed(nameof(HasShape));
        Changed(nameof(Bytes));
        Changed(nameof(Summary));
        Changed(nameof(Note));
    }
}

public static class FileSize
{
    /// <summary>As File Explorer shows it: 1 KB is 1024 bytes.</summary>
    public static string Text(long bytes)
    {
        string[] units = ["bytes", "KB", "MB", "GB", "TB"];
        double v = Math.Max(0, bytes);
        var u = 0;
        while (v >= 1024 && u < units.Length - 1) { v /= 1024; u++; }
        return v.ToString(u == 0 || v >= 100 ? "0" : v >= 10 ? "0.#" : "0.##", System.Globalization.CultureInfo.CurrentCulture) + " " + units[u];
    }
}
