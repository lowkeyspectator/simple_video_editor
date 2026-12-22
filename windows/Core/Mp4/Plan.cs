using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace SimpleVideoEditor.Mp4;

/// <summary>One picture or packet of sound in the new file: where its bytes come from, and when it plays.</summary>
internal struct Packet
{
    public string? File;        // null for data made here
    public long From;
    public int Length;
    public byte[]? Lead;        // written before the copied bytes
    public (int At, byte Value)[]? Changes;     // to the copied bytes
    public long Shown;
    public long Decoded;
    public bool Key;
    public int Entry;

    public readonly int Size => Length + (Lead?.Length ?? 0);
}

/// <summary>The picture or the sound of the new file.</summary>
internal sealed class Lane
{
    /// <summary>The first recording's track, which the new one takes after.</summary>
    public required Track Like;
    public required uint Timescale;
    /// <summary>In the order they are stored and decoded.</summary>
    public readonly List<Packet> Packets = [];
    public readonly List<byte[]> Entries = [];
    public long End;

    public int EntryFor(byte[] entry)
    {
        var i = Entries.FindIndex(e => e.AsSpan().SequenceEqual(entry));
        if (i >= 0) return i;
        Entries.Add(entry);
        return Entries.Count - 1;
    }
}

/// <summary>Decides which pictures and sounds go into the new file, and when each of them plays.</summary>
internal sealed class Plan
{
    public Lane Video { get; }
    public Lane? Sound { get; }
    /// <summary>Runs of packets from one lane, in the order they are written.</summary>
    public List<(Lane Lane, int First, int Count)> Chunks { get; } = [];

    // Positions in Video.Packets, in the order the pictures are shown.
    private readonly List<int> display = [];
    private readonly Dictionary<Track, (long[] Shown, int[] Index)> order = [];
    private readonly byte[]? quiet;
    private readonly long usual;        // length of a packet of sound

    public Plan(IReadOnlyList<Cut> cuts, Dictionary<string, Movie> movies, Track? heard)
    {
        var tracks = cuts.Select(c => movies[c.File].Video!).Distinct().ToList();
        Video = new() { Like = tracks[0], Timescale = Unit(tracks, cuts.Sum(c => c.End - c.Start)) };
        if (heard is not null)
        {
            Sound = new() { Like = heard, Timescale = (uint)Math.Max(8000, heard.Sound.SampleRate) };
            Sound.Entries.Add(Audio.Standard(heard.Entries[0])!);
            quiet = Audio.Silence(heard.Entries[0]);
            usual = Math.Max(1, (long)Math.Round(Audio.PacketLength(heard) * Sound.Timescale));
        }
        foreach (var cut in cuts) Add(movies[cut.File], cut.Start, cut.End);
        if (Video.Packets.Count == 0) throw new EditorException("The clips are too short to make a video.");
        SetTimes();
        RepeatStartUp();
        Interleave();
    }

    /// <summary>
    /// A unit of time that fits every recording's pictures exactly where that is possible, and is short enough that a
    /// hidden picture is gone in a millionth of a second. A little longer in very long videos, to keep the numbers small.
    /// </summary>
    private static uint Unit(List<Track> tracks, double seconds)
    {
        const long finest = 1_000_000;
        long unit = 1;
        foreach (var scale in tracks.Select(t => (long)t.Timescale).Distinct())
            if (unit <= finest) unit = unit / Common(unit, scale) * scale;
        if (unit > 2 * finest) return (uint)finest;
        var fine = Math.Min(finest, (long)(int.MaxValue / Math.Max(1, seconds * 1.01)));
        return (uint)(unit * Math.Max(1, fine / unit));

        static long Common(long a, long b) { while (b != 0) (a, b) = (b, a % b); return a; }
    }

    private void Add(Movie movie, double start, double end)
    {
        var t = movie.Video!;
        var at = Video.End;                 // where this clip begins in the new video
        double from = start, to = start;    // the exact range, moved to where pictures begin
        var began = false;
        using var file = File.OpenHandle(movie.Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        // A video made by joining can have several parts of its own, and a clip can run across them.
        foreach (var part in t.Timeline)
        {
            double a = Math.Max(start, part.At), b = Math.Min(end, part.At + part.Length);
            if (b - a < 0.0005) continue;
            var range = Find(t, part, a, b);
            // Where the recording has no picture yet, its first one is shown from the start.
            if (!began) from = a - start < 0.0005 ? range.From : start;
            to = range.To;
            AddPictures(movie, file, part, range, s => at + (long)Math.Round((s - from) * Video.Timescale), began ? null : at);
            began = true;
        }
        if (!began) return;
        Video.End = at + (long)Math.Round((to - from) * Video.Timescale);
        if (Sound is not null) AddSound(movie, from, at);
    }

    /// <summary>The pictures from First up to Last in the order they are shown, and the exact seconds they cover.</summary>
    private readonly record struct Shots(int First, int Last, double From, double To);

    private (long[] Shown, int[] Index) Ordered(Track t)
    {
        if (order.TryGetValue(t, out var known)) return known;
        var shown = new long[t.Count];
        var index = new int[t.Count];
        for (var i = 0; i < t.Count; i++) { shown[i] = t.ShownAt(i); index[i] = i; }
        Array.Sort(shown, index);
        return order[t] = (shown, index);
    }

    private Shots Find(Track t, Edit part, double from, double to)
    {
        var shown = Ordered(t).Shown;
        double scale = t.Timescale, frame = (t.Times[^1] - t.Times[0]) / (double)t.Count;
        // Seconds are a hair off after a few sums. A picture this close to the cut is the one that was meant.
        var near = Math.Min(frame / 4, scale * 0.004);
        double want = part.Media + (from - part.At) * scale, until = part.Media + (to - part.At) * scale;

        // From the picture on screen at the start, even if it appeared a little earlier, to the last one before the end.
        var p = Math.Max(0, After(shown, (long)Math.Floor(want + near)) - 1);
        var q = Math.Max(p + 1, After(shown, (long)Math.Ceiling(until - near) - 1));
        var begin = Math.Abs(shown[p] - want) <= near ? shown[p] : want;
        var finish = q < shown.Length && Math.Abs(shown[q] - until) <= near ? shown[q] : until;
        return new(p, q - 1, part.At + (begin - part.Media) / scale, part.At + (finish - part.Media) / scale);
    }

    /// <summary>Copies the pictures needed to show a range.</summary>
    /// <param name="place">Turns a second of the recording into a moment in the new video.</param>
    /// <param name="at">When the first picture appears, if not at its own time.</param>
    private void AddPictures(Movie movie, SafeFileHandle file, Edit part, Shots range, Func<double, long> place, long? at)
    {
        var t = movie.Video!;
        var (shown, index) = Ordered(t);
        long earliest = shown[range.First], latest = shown[range.Last];
        int low = int.MaxValue, high = 0;
        for (var i = range.First; i <= range.Last; i++) { low = Math.Min(low, index[i]); high = Math.Max(high, index[i]); }
        // Decoding has to start at a picture that stands on its own.
        while (low > 0 && !(t.IsKey(low) && t.ShownAt(low) <= earliest)) low--;
        byte[] Entry(int i) => t.Entries[Math.Min(t.EntryOf?[i] ?? 0, t.Entries.Count - 1)];
        Picture.Role Role(int i) => Picture.RoleOf(Entry(i), file, t.Offsets[i], t.Sizes[i]);

        double Second(long media) => part.At + (media - part.Media) / (double)t.Timescale;
        long opening = at ?? place(Second(earliest)), closing = place(range.To);
        var added = new List<(long Shown, int Packet)>();
        for (var i = low; i <= high; i++)
        {
            var own = t.ShownAt(i);
            // Pictures shown before the starting one lean on footage that isn't copied.
            if (i > low && own < t.ShownAt(low)) continue;
            bool before = own < earliest, after = own > latest, hidden = before || after;
            // A long run-up makes players stutter at the cut, so whatever no other picture needs is left out of it.
            if (hidden && i > low && Role(i) == Picture.Role.Spare) continue;
            if (t.Offsets[i] + t.Sizes[i] > movie.Bytes) throw new EditorException($"“{new ClipName(movie.Path).Title}” is incomplete, so this part of it can't be copied.");
            added.Add((own, Video.Packets.Count));
            var join = i == low && Video.Packets.Count > 0;
            Video.Packets.Add(new()
            {
                File = movie.Path, From = t.Offsets[i], Length = t.Sizes[i], Key = t.IsKey(i), Entry = Video.EntryFor(Picture.Standard(Entry(i))),
                Changes = join && Role(i) == Picture.Role.Open ? Picture.Freshen(Entry(i), file, t.Offsets[i], t.Sizes[i]) : null,
                Shown = before || own == earliest ? opening : after ? closing : place(Second(own)),
                Decoded = hidden ? Late : place(Second(t.Times[i])),
            });
        }
        added.Sort();
        display.AddRange(added.Select(x => x.Packet));
    }

    private const long Late = long.MaxValue / 2;

    /// <summary>
    /// Settles when each picture is shown and decoded. Hidden ones were given the moment of the cut they belong to;
    /// here they line up right before it, one tick apart. Decode times must always rise and never pass the moment a
    /// picture is shown, and joining breaks that at every cut.
    /// </summary>
    private void SetTimes()
    {
        var list = CollectionsMarshal.AsSpan(Video.Packets);
        for (var i = display.Count - 2; i >= 0; i--)
            list[display[i]].Shown = Math.Min(list[display[i]].Shown, list[display[i + 1]].Shown - 1);

        var latest = new long[list.Length + 1];
        latest[^1] = long.MaxValue;
        for (var i = list.Length - 1; i >= 0; i--) latest[i] = Math.Min(list[i].Shown, latest[i + 1] - 1);
        // Pictures hidden before the very first one push everything back by as many ticks.
        var lift = Math.Max(0, -latest[0]);
        Video.End += lift;

        for (var i = list.Length - 1; i >= 0; i--)
        {
            list[i].Shown += lift;
            list[i].Decoded = Math.Min(list[i].Decoded, latest[i]) + lift;
            if (i + 1 < list.Length) list[i].Decoded = Math.Min(list[i].Decoded, list[i + 1].Decoded - 1);
        }
        long last = -1;
        foreach (ref var p in list) last = p.Decoded = Math.Max(p.Decoded, last + 1);
    }

    /// <summary>
    /// Recordings from different cameras each need their own start-up data. Some players read it only at the start of
    /// the file, so then it is repeated wherever decoding can begin.
    /// </summary>
    private void RepeatStartUp()
    {
        if (Video.Entries.Count < 2) return;
        var data = Video.Entries.ConvertAll(Picture.StartUp);
        foreach (ref var p in CollectionsMarshal.AsSpan(Video.Packets)) if (p.Key) p.Lead = data[p.Entry];
    }

    // MARK: Sound

    private double Heard => Sound!.End / (double)Sound.Timescale;
    private double Half => usual / 2.0 / Sound!.Timescale;

    /// <summary>
    /// Sound comes in packets of about 20 ms that can't be split and follow each other without a gap. So a clip starts
    /// with the packet that belongs nearest to where the clip before it stopped. That puts sound at most half a packet
    /// away from its picture, too little to notice, and it never adds up.
    /// </summary>
    private void AddSound(Movie movie, double from, long at)
    {
        var lane = Sound!;
        double shift = at / (double)Video.Timescale - from, end = Video.End / (double)Video.Timescale;
        if (movie.Sound is { } t)
            foreach (var part in t.Timeline)
            {
                // The second of the new video that packet i belongs to.
                double Place(int i) => shift + part.At + (t.Times[i] - part.Media) / (double)t.Timescale;
                double start = Math.Max(Heard, shift + part.At), stop = Math.Min(end, shift + part.At + part.Length);
                var first = After(t.Times, (long)Math.Ceiling(part.Media + (start - Half - shift - part.At) * t.Timescale) - 1);
                for (var i = first; i < t.Count && stop - Heard > Half; i++)
                {
                    // Recorders' clocks wobble, so only a whole missing packet counts as a gap once the sound runs.
                    Pause(Place(i), i == first ? Half : 2 * Half);
                    if (stop - Heard <= Half) break;
                    if (Heard - Place(i) > 2 * Half) continue;
                    if (t.Offsets[i] + t.Sizes[i] > movie.Bytes) break;
                    long Units(long time) => (long)Math.Round(time * (double)lane.Timescale / t.Timescale);
                    lane.Packets.Add(new() { File = movie.Path, From = t.Offsets[i], Length = t.Sizes[i], Key = true, Shown = lane.End, Decoded = lane.End });
                    lane.End += Math.Clamp(Units(t.Times[i + 1]) - Units(t.Times[i]), 1, usual * 3 / 2);
                }
            }
        Pause(end, Half);
    }

    /// <summary>Adds silence up to a moment in the new video, so that later sound stays with its picture.</summary>
    private void Pause(double until, double slack)
    {
        var lane = Sound!;
        while (until - Heard > slack)
        {
            // Without silence in this format, the packet before simply lasts longer.
            if (quiet is null) { if (lane.Packets.Count > 0) lane.End = (long)Math.Round(until * lane.Timescale); return; }
            lane.Packets.Add(new() { Lead = quiet, Key = true, Shown = lane.End, Decoded = lane.End });
            lane.End += usual;
        }
    }

    /// <summary>Half a second of picture, then the sound that goes with it, and so on. Players then never look far ahead.</summary>
    private void Interleave()
    {
        int v = 0, s = 0;
        for (var until = 0.5; v < Video.Packets.Count || s < (Sound?.Packets.Count ?? 0); until += 0.5)
        {
            v = Take(Video, v, until);
            if (Sound is not null) s = Take(Sound, s, until);
        }

        int Take(Lane lane, int from, double until)
        {
            var limit = until * lane.Timescale;
            while (from < lane.Packets.Count && lane.Packets[from].Decoded < limit)
            {
                // The packets of one run share a sample entry.
                var next = from + 1;
                while (next < lane.Packets.Count && lane.Packets[next].Decoded < limit && lane.Packets[next].Entry == lane.Packets[from].Entry) next++;
                Chunks.Add((lane, from, next - from));
                from = next;
            }
            return from;
        }
    }

    /// <summary>The first place in a sorted list whose value is greater than the one given.</summary>
    private static int After(long[] sorted, long value)
    {
        int low = 0, high = sorted.Length;
        while (low < high) { var mid = (low + high) >>> 1; if (sorted[mid] <= value) low = mid + 1; else high = mid; }
        return low;
    }
}
