using System.Text.Json;
using System.Text.Json.Serialization;

namespace SimpleVideoEditor;

/// <summary>Music under all of the clips. The file is the app's own copy, next to the copies of footage.</summary>
public sealed record Music
{
    public string File { get; set; } = "";
    public string Title { get; set; } = "";
    /// <summary>Missing means as recorded.</summary>
    public double? Volume { get; set; }
    [JsonExtensionData] public Dictionary<string, JsonElement>? Other { get; set; }
    [JsonIgnore] public double Loudness => Math.Clamp(Volume ?? 1, 0, 1);
}

/// <summary>
/// How one clip gives way to the next. A crossfade shows two at once, so they overlap, and the highlights get shorter by
/// that. Keeping the length would need footage from outside the clips, which someone chose to cut off. Through black,
/// nothing overlaps and the length stays.
/// </summary>
public enum Fade { None, Black, Crossfade }

/// <summary>What is added to the clips as a whole. Every system saves it in the same form, and does the same with it.</summary>
public sealed record Finish(Fade Fade = Fade.None, Music? Music = null)
{
    public static readonly Finish None = new();

    /// <summary>What an untouched copy of this many clips can't hold, in words. Null when there is nothing.</summary>
    public string? Extras(int clips) => (Music is not null, Fade != Fade.None && clips > 1) switch
    {
        (true, true) => "music and fades",
        (true, false) => "music",
        (false, true) => "fades",
        _ => null,
    };

    // Next to the clips in the list: "music" and "fade", each left out when there is none.
    private static readonly Dictionary<Fade, string> names = new() { [Fade.Black] = "black", [Fade.Crossfade] = "crossfade" };

    /// <summary>What a list says besides its clips. What makes no sense here counts as nothing, so it can't cost anyone the clips.</summary>
    internal static Finish From(Dictionary<string, JsonElement>? saved)
    {
        if (saved is null) return None;
        Music? music = null;
        try { music = saved.TryGetValue("music", out var m) ? m.Deserialize(Json.Saved.Music) : null; }
        catch (JsonException) { }
        if (music is not null && !(music.File is { Length: > 0 } file && file.AsSpan().IndexOfAny('/', '\\', ':') < 0 && double.IsFinite(music.Volume ?? 1))) music = null;
        var name = saved.TryGetValue("fade", out var f) && f.ValueKind == JsonValueKind.String ? f.GetString() : null;
        return new(names.FirstOrDefault(n => n.Value == name).Key, music);
    }

    /// <summary>What to save besides the clips: all that was there, with this in it. What nobody changed stays exactly as it was, even if it makes no sense here.</summary>
    internal Dictionary<string, JsonElement>? In(Dictionary<string, JsonElement>? saved)
    {
        var was = From(saved);
        if (this == was) return saved;
        var now = new Dictionary<string, JsonElement>(saved ?? new());
        if (Fade != was.Fade) Put("fade", Fade == Fade.None ? null : JsonSerializer.SerializeToElement(names[Fade], Json.Saved.String));
        if (Music != was.Music) Put("music", Music is null ? null : JsonSerializer.SerializeToElement(Music, Json.Saved.Music));
        return now;

        void Put(string name, JsonElement? value) { if (value is { } v) now[name] = v; else now.Remove(name); }
    }
}

/// <summary>The music as the engine needs it.</summary>
/// <param name="File">Where it really is.</param>
/// <param name="Volume">1 is as recorded.</param>
public readonly record struct Song(string File, string Title, double Volume);

/// <summary>One of the pictures that a frame is made of.</summary>
/// <param name="Part">Which part it comes from, counted from 0.</param>
/// <param name="Time">The second of that part's file it is from.</param>
/// <param name="Shown">How much of it there is, over what is below it: 1 hides that, 0 leaves it as it is. Black is below all.</param>
public readonly record struct Layer(int Part, double Time, double Shown);

/// <summary>
/// Parts of videos laid out in time: where each one is, how it gives way to the next, and the music under all of them.
/// Whoever plays or writes them asks this, so that what is exported looks and sounds like what was played, and like the
/// same highlights on a Mac.
/// </summary>
public sealed class Arrangement
{
    private readonly double[] starts, joins;

    public IReadOnlyList<Part> Parts { get; }
    public Fade Fade { get; }
    public Song? Song { get; }
    public double Duration { get; }
    /// <summary>Just one part after the other.</summary>
    public bool Plain => Song is null && joins.Length == 0;

    public Arrangement(IReadOnlyList<Part> parts, Fade fade = Fade.None, Song? song = null)
    {
        (Parts, Fade, Song) = (parts, fade, song);
        (starts, joins, Duration) = Lay([.. parts.Select(p => p.Duration)], fade);
    }

    /// <summary>Where clips that last this long begin, how long it takes from each to the next, and where the last one ends.</summary>
    internal static (double[] Starts, double[] Joins, double End) Lay(IReadOnlyList<double> lengths, Fade fade)
    {
        var starts = new double[lengths.Count];
        var joins = new double[fade == Fade.None ? 0 : Math.Max(0, lengths.Count - 1)];
        // Never more than a third of a clip, so that even a very short one is seen on its own between two fades.
        for (var i = 0; i < joins.Length; i++) joins[i] = Math.Min(0.5, Math.Min(lengths[i], lengths[i + 1]) / 3);
        double end = 0;
        for (var i = 0; i < starts.Length; i++)
        {
            if (i > 0 && fade == Fade.Crossfade) end -= joins[i - 1];
            starts[i] = end;
            end += lengths[i];
        }
        return (starts, joins, end);
    }

    public double Start(int part) => starts[part];
    public double End(int part) => starts[part] + Parts[part].Duration;

    /// <summary>The part that is on at a moment. Where two overlap, the one that is coming.</summary>
    public int PartAt(double time)
    {
        var i = Array.BinarySearch(starts, time + 1e-6);
        return Math.Max(0, i >= 0 ? i : ~i - 1);
    }

    /// <summary>The same moment in a part's own file.</summary>
    public double TimeIn(int part, double time)
    {
        var p = Parts[part];
        return Math.Min(p.Start + Math.Max(0, time - starts[part]) * p.Pace, p.End);
    }

    /// <summary>
    /// How far a part has come or gone at a moment while it is on, evenly from 0 to 1 and back. Its sound is as loud as
    /// this times the part's own volume. Always 1 without fades, at the very beginning and at the very end.
    /// </summary>
    public double Level(int part, double time)
    {
        double level = 1;
        if (part > 0 && part <= joins.Length) level = Math.Min(level, Ramp(time - starts[part], joins[part - 1]));
        if (part < joins.Length) level = Math.Min(level, Ramp(End(part) - time, joins[part]));
        return level;

        // Through black, each of the two gets half of the time, but for a moment, so that at least one frame is quite dark.
        double Ramp(double since, double join) => Math.Clamp(Fade == Fade.Black ? (since - join / 12) / (join * 5 / 12) : since / join, 0, 1);
    }

    /// <summary>How loud the music is at a moment. It fades out at the very end, and begins again whenever it is over before that.</summary>
    public double MusicAt(double time) => (Song?.Volume ?? 0) * Math.Clamp((Duration - time) / Math.Min(2, Duration / 3), 0, 1);

    /// <summary>The pictures that the frame at a moment is made of, the lowest first: one, or two where clips overlap.</summary>
    /// <param name="place">Where a part's picture goes inside the frame, as <see cref="Reel.Place"/> gives it.</param>
    public IReadOnlyList<Layer> Layers(double time, (int Width, int Height) frame, Func<int, (double X, double Y, double Width, double Height)> place)
    {
        var part = PartAt(time);
        var level = Level(part, time);
        if (Fade != Fade.Crossfade || part == 0 || time >= End(part - 1) - 1e-6) return [Of(part, level)];
        // The larger picture goes on top and changes, over a steady smaller one. That is an even mix where they meet, and
        // a fade from or to black around the smaller one. If neither covers the other, both have to change.
        if (Covers(part, part - 1)) return [Of(part - 1, 1), Of(part, level)];
        return [Of(part, Covers(part - 1, part) ? 1 : level), Of(part - 1, 1 - level)];

        Layer Of(int i, double shown) => new(i, TimeIn(i, time), shown);

        bool Covers(int upper, int lower)
        {
            var (a, b) = (Inside(place(upper)), Inside(place(lower)));
            return a.Left <= b.Left + 1 && a.Top <= b.Top + 1 && a.Right >= b.Right - 1 && a.Bottom >= b.Bottom - 1;
        }

        (double Left, double Top, double Right, double Bottom) Inside((double X, double Y, double Width, double Height) box) =>
            (Math.Max(0, box.X), Math.Max(0, box.Y), Math.Min(frame.Width, box.X + box.Width), Math.Min(frame.Height, box.Y + box.Height));
    }
}
