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
    /// <summary>The same in time, with music and fades.</summary>
    public Arrangement Arrangement { get; }
    public double Duration => Arrangement.Duration;
    /// <summary>Most of the footage is taller than it is wide.</summary>
    public bool Upright { get; }
    /// <summary>The longer side of the biggest picture that faces the way the finished video does.</summary>
    public int LongSide { get; }
    /// <summary>The frame rate that goes evenly into most of the footage, so it doesn't stutter.</summary>
    public int Rate { get; }
    /// <summary>Pictures a second in most of the footage. More than Rate when a camera or game recorded more than screens show.</summary>
    public int Recorded { get; }
    /// <summary>The footage's video format, when it is one that older devices and some apps can't play. With several, the one that fewest can.</summary>
    public string? Rare { get; }
    /// <summary>Some of the footage has the brighter and richer colours of HDR.</summary>
    public bool Hdr { get; }
    public bool HasSound { get; }
    /// <summary>Clips that can only keep their sound by being copied untouched, and the kind of it, which this PC can't play.</summary>
    public IReadOnlyList<(string Title, string Kind)> Silent { get; }
    /// <summary>Roughly how big an untouched copy is.</summary>
    public long Bytes { get; }
    /// <summary>Bytes a second of the richest footage. Nothing is gained by going far beyond it.</summary>
    public double Flow { get; }
    /// <summary>Empty when the clips can be joined without changing anything.</summary>
    public IReadOnlyList<Obstacle> Obstacles { get; }
    /// <summary>What is added to the clips and can't be in an untouched copy, in words. Null when there is nothing.</summary>
    public string? Extras { get; }

    public IEnumerable<double> Starts => Pieces.Select(p => p.At);
    /// <summary>The finished video's shorter side when its size is left alone.</summary>
    public int ShortSide => Even(LongSide * 9 / 16.0);

    /// <param name="places">Where each clip's footage is now.</param>
    /// <param name="music">Where the music of the finish is.</param>
    public Reel(IReadOnlyList<Shot> shots, IReadOnlyDictionary<Guid, Footage> places, IReadOnlyDictionary<string, MediaInfo> files, Finish? finish = null, string? music = null)
    {
        if (shots.Count == 0) throw EditorException.Empty();
        var missing = shots.Where(s => !places.ContainsKey(s.Id)).Select(s => s.Title).ToList();
        if (missing.Count > 0) throw EditorException.Missing(missing, clips: true);

        var pieces = new List<Piece>(shots.Count);
        var obstacles = new List<Obstacle>();
        double upright = 0;
        foreach (var shot in shots)
        {
            var place = places[shot.Id];
            var source = files[place.File];
            double start = Math.Max(0, shot.Start - place.Offset), end = Math.Min(source.Duration, shot.End - place.Offset);
            if (end - start < 0.001) throw EditorException.NoVideo(shot.Title);
            var piece = new Piece(shot, source, start, end, 0);
            pieces.Add(piece);
            upright += source.Upright ? piece.Length : -piece.Length;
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
        finish ??= Finish.None;
        Arrangement = new([.. pieces.Select(p => p.Part)], finish.Fade, finish.Music is { } m && music is not null ? new(music, m.Title, m.Loudness) : null);
        Pieces = [.. pieces.Select((p, i) => p with { At = Arrangement.Start(i) })];
        Extras = finish.Extras(shots.Count);
        Upright = upright > 0;
        var movies = pieces.Select(p => p.Source).DistinctBy(s => s.File).ToDictionary(s => s.File, s => s.Movie);
        Bytes = Splicer.Size([.. pieces.Select(p => new Cut(p.Source.File, p.Start, p.End))], f => movies[f]);
        Obstacles = obstacles;
        HasSound = pieces.Exists(p => p.Source.HasSound) || Arrangement.Song is not null;
        Silent = [.. pieces.Where(p => p.Source.Unheard is not null && p.Shot.Loudness > 0).Select(p => (p.Shot.Title, p.Source.Unheard!))];
        Flow = pieces.Max(p => p.Source.Flow);
        Rate = Math.Clamp(Most(Steady), 1, 60);
        Recorded = Most(p => p.Source.Frames.Usual);
        Rare = rare.LastOrDefault(r => pieces.Exists(p => p.Source.Movie?.Video is { } v && r.Codecs.Contains(v.Codec))).Kind;
        Hdr = pieces.Exists(p => p.Source.Hdr);
        LongSide = pieces.Where(p => p.Source.Upright == Upright).Select(p => Math.Max(p.Source.Width, p.Source.Height)).Append(1920).Max();

        int Most(Func<Piece, double> rate) => pieces.GroupBy(p => (int)Math.Round(rate(p))).MaxBy(g => g.Sum(p => p.Length))!.Key;
    }

    // From the one that most devices play to the one that fewest do.
    private static readonly (string Kind, string[] Codecs)[] rare = [("HEVC", ["hvc1", "hev1", "dvh1", "dvhe"]), ("VP9", ["vp09"]), ("AV1", ["av01"])];

    /// <summary>Few screens show more than 60 pictures a second. Leaving out the same number between any two keeps the rest even: 50 for 100, 48 for 144.</summary>
    private static double Steady(Piece piece)
    {
        var rate = piece.Source.Frames.Usual;
        if (rate <= 60.5) return rate;
        var part = rate / Math.Ceiling(rate / 60.5);
        return part >= 47.5 ? part : 60;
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
        double usual = 0, length = 0;
        foreach (var p in Pieces) if (Steady(p) is var rate && (int)Math.Round(rate) == Rate) { usual += rate * p.Length; length += p.Length; }
        var slower = length > 0 && Math.Abs(usual / length - Rate / 1.001) < Rate * 0.0002;
        // 24, 30 and 60 have such a slower twin, which goes evenly into the footage. 25 and 50 don't.
        var count = RateFor(settings);
        return slower && (count == Rate || count % 25 != 0) ? (count * 1000, 1001) : (count, 1);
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

    /// <summary>The same with fades: for every frame, the pictures it is made of, the lowest first. A layer's part is the place of its clip in Pieces.</summary>
    public IEnumerable<IReadOnlyList<Layer>> Frames(ExportSettings settings)
    {
        var (rate, seconds) = Timing(settings);
        var frame = Size(settings);
        var count = Math.Max(1, (long)Math.Round(Duration * rate / seconds));
        for (long n = 0; n < count; n++)
            yield return Arrangement.Layers(n * (double)seconds / rate, frame, i => Place(Pieces[i].Source, frame, settings.Fill));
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
