using SimpleVideoEditor.Mp4;

namespace SimpleVideoEditor;

/// <summary>One clip, matched with the file its footage is in.</summary>
/// <param name="Start">In the file's own time, as is End.</param>
/// <param name="At">Where the clip begins in the finished video.</param>
public readonly record struct Piece(Shot Shot, MediaInfo Source, double Start, double End, double At)
{
    public double Length => End - Start;
    public double Duration => Length / Shot.Pace;
    public Part Part => new(Source.File, Start, End, Shot.Pace, Shot.Loudness);
}

/// <summary>A clip that rules out an untouched copy, and why: "a different size", "a changed speed".</summary>
public readonly record struct Obstacle(string Title, string Why);

/// <summary>All the clips laid end to end, and what they have in common.</summary>
public sealed class Reel
{
    public IReadOnlyList<Piece> Pieces { get; }
    public double Duration { get; }
    /// <summary>Most of the footage is taller than it is wide.</summary>
    public bool Upright { get; }
    /// <summary>The longer side of the biggest picture that faces the way the finished video does.</summary>
    public int LongSide { get; }
    /// <summary>The frame rate most of the footage already has, so it doesn't stutter.</summary>
    public int Rate { get; }
    public bool HasSound { get; }
    /// <summary>Roughly how big an untouched copy is.</summary>
    public long Bytes { get; }
    /// <summary>Bytes a second of the richest footage. Nothing is gained by going far beyond it.</summary>
    public double Flow { get; }
    /// <summary>Empty when the clips can be joined without changing anything.</summary>
    public IReadOnlyList<Obstacle> Obstacles { get; }

    public IEnumerable<double> Starts => Pieces.Select(p => p.At);
    /// <summary>The finished video's shorter side when its size is left alone.</summary>
    public int ShortSide => Even(LongSide * 9 / 16.0);

    /// <param name="places">Where each clip's footage is now.</param>
    public Reel(IReadOnlyList<Shot> shots, IReadOnlyDictionary<Guid, Footage> places, IReadOnlyDictionary<string, MediaInfo> files)
    {
        if (shots.Count == 0) throw EditorException.Empty();
        var missing = shots.Where(s => !places.ContainsKey(s.Id)).Select(s => s.Title).ToList();
        if (missing.Count > 0) throw EditorException.Missing(missing);

        var pieces = new List<Piece>(shots.Count);
        var rates = new Dictionary<int, double>();
        var obstacles = new List<Obstacle>();
        double at = 0, upright = 0, bytes = 0;
        foreach (var shot in shots)
        {
            var place = places[shot.Id];
            var source = files[place.File];
            double start = Math.Max(0, shot.Start - place.Offset), end = Math.Min(source.Duration, shot.End - place.Offset);
            if (end - start < 0.001) throw EditorException.NoVideo(shot.Title);
            var piece = new Piece(shot, source, start, end, at);
            pieces.Add(piece);
            at += piece.Duration;
            bytes += source.Flow * piece.Length;
            upright += source.Upright ? piece.Length : -piece.Length;
            var rate = (int)Math.Round(source.Frames.Rate);
            rates[rate] = rates.GetValueOrDefault(rate) + piece.Length;

        }
        var first = pieces[0].Source.Movie;
        var heard = pieces.Select(p => p.Source.Movie).FirstOrDefault(m => m?.Sound is not null);
        foreach (var (shot, source) in pieces.Select(p => (p.Shot, p.Source)))
        {
            var why = source.Movie is not { } movie ? "a file type that can't be copied as it is"
                : first is not null && Splicer.Obstacle(first, movie, heard) is { } reason ? reason       // without an index, the first clip already rules it out
                : shot.Pace != 1 ? "a changed speed" : shot.Loudness != 1 ? "a changed volume" : null;
            if (why is not null && !obstacles.Exists(o => o.Title == shot.Title)) obstacles.Add(new(shot.Title, why));
        }
        Pieces = pieces;
        Duration = at;
        Upright = upright > 0;
        Bytes = (long)bytes;
        Obstacles = obstacles;
        HasSound = pieces.Exists(p => p.Source.HasSound);
        Flow = pieces.Max(p => p.Source.Flow);
        Rate = Math.Clamp(rates.MaxBy(r => r.Value).Key, 1, 60);
        LongSide = pieces.Where(p => p.Source.Upright == Upright).Select(p => Math.Max(p.Source.Width, p.Source.Height)).Append(1920).Max();
    }

    /// <summary>
    /// The finished picture. Never smaller than the largest footage unless asked, and upright when most of the
    /// footage is. Everything else is fitted inside it, or cropped to fill it.
    /// </summary>
    public (int Width, int Height) Size(ExportSettings settings)
    {
        var side = settings.Height ?? ShortSide;
        var ratio = settings.Shape.Ratio() ?? (Upright ? 9 / 16.0 : 16 / 9.0);
        return ratio >= 1 ? (Even(side * ratio), side) : (side, Even(side / ratio));
    }

    public int RateFor(ExportSettings settings) => settings.Fps ?? Rate;

    /// <summary>
    /// The exact frame rate, as a fraction. Much footage called 30 or 60 fps really runs a thousandth slower, and
    /// rounding that up would repeat a frame twice a minute.
    /// </summary>
    public (int Count, int Seconds) Timing(ExportSettings settings)
    {
        if (settings.Fps is { } chosen) return (chosen, 1);
        double usual = 0;
        foreach (var p in Pieces) if ((int)Math.Round(p.Source.Frames.Rate) == Rate) usual += p.Source.Frames.Rate * p.Length;
        var length = Pieces.Where(p => (int)Math.Round(p.Source.Frames.Rate) == Rate).Sum(p => p.Length);
        return length > 0 && Math.Abs(usual / length - Rate / 1.001) < Rate * 0.0002 ? (Rate * 1000, 1001) : (Rate, 1);
    }

    /// <summary>For every frame of the finished video: the clip it comes from, and the time in that clip's file.</summary>
    public IEnumerable<(Piece Piece, double Time)> Pictures((int Count, int Seconds) timing)
    {
        var count = Math.Max(1, (long)Math.Round(Duration * timing.Count / timing.Seconds));
        var i = 0;
        for (long n = 0; n < count; n++)
        {
            var t = n * (double)timing.Seconds / timing.Count;
            while (i + 1 < Pieces.Count && Pieces[i + 1].At <= t + 1e-6) i++;
            var piece = Pieces[i];
            yield return (piece, Math.Min(piece.Start + Math.Max(0, t - piece.At) * piece.Shot.Pace, piece.End));
        }
    }

    /// <summary>Where a picture goes inside the frame. Parts outside the frame are cut off.</summary>
    public static (double X, double Y, double Width, double Height) Place(MediaInfo source, (int Width, int Height) frame, bool fill)
    {
        double x = frame.Width / (double)source.Width, y = frame.Height / (double)source.Height;
        var k = fill ? Math.Max(x, y) : Math.Min(x, y);
        double w = source.Width * k, h = source.Height * k;
        return ((frame.Width - w) / 2, (frame.Height - h) / 2, w, h);
    }

    private static int Even(double v) => (int)Math.Round(v / 2, MidpointRounding.AwayFromZero) * 2;
}
