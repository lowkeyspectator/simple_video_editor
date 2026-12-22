using System.Buffers.Binary;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace SimpleVideoEditor.Mp4;

/// <summary>
/// The index of an MP4 or MOV file: which pictures and sounds it holds, when they play and where their
/// bytes are. Reads only the index, so even a three-hour video opens in milliseconds.
/// </summary>
public sealed class Movie
{
    public string Path { get; private init; } = "";
    public long Bytes { get; private init; }
    public Track? Video { get; private set; }
    public Track? Sound { get; private set; }
    internal uint Timescale { get; private set; } = 1000;
    /// <summary>False when most of the samples were left out.</summary>
    internal bool Whole { get; private init; } = true;

    /// <summary>The same without most of the samples. They take megabytes for a long video, and only joining needs them.</summary>
    /// <param name="keys">When its key pictures are shown.</param>
    internal Movie Light(double[] keys) => new() { Path = Path, Bytes = Bytes, Timescale = Timescale, Whole = false, Video = Video?.Light(keys), Sound = Sound?.Light([]) };

    /// <summary>How long the picture lasts, in seconds.</summary>
    public double Duration => Video?.Duration ?? 0;

    private static readonly HashSet<string> Kinds = new(StringComparer.OrdinalIgnoreCase) { ".mp4", ".mov", ".m4v", ".3gp", ".3g2" };
    public static bool Knows(string path) => Kinds.Contains(System.IO.Path.GetExtension(path));

    /// <summary>Null when the file isn't an MP4 or MOV this can read; the caller then falls back to Windows.</summary>
    public static Movie? TryRead(string path)
    {
        try { return Read(path); }
        catch (Exception e) when (e is InvalidDataException or IndexOutOfRangeException or ArgumentException or OverflowException or OutOfMemoryException or EndOfStreamException) { return null; }
    }

    public static Movie Read(string path)
    {
        using var file = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var size = RandomAccess.GetLength(file);
        var movie = new Movie { Path = path, Bytes = size };
        byte[]? index = null;
        var fragments = new List<(long At, byte[] Data)>();
        var head = new byte[16];
        for (long at = 0; at + 8 <= size;)
        {
            var got = RandomAccess.Read(file, head, at);
            if (got < 8) break;
            long length = BinaryPrimitives.ReadUInt32BigEndian(head);
            var type = Encoding.Latin1.GetString(head, 4, 4);
            var header = 8;
            if (length == 1 && got >= 16) { length = BinaryPrimitives.ReadInt64BigEndian(head.AsSpan(8)); header = 16; }
            else if (length == 0) length = size - at;
            if (length < header) break;
            if (at == 0 && type is not ("ftyp" or "moov" or "mdat" or "wide" or "free" or "skip" or "pnot")) throw new InvalidDataException("Not an MP4 file.");
            if (type == "moov") index = Load(at + header, length - header);
            else if (type == "moof") fragments.Add((at, Load(at + header, length - header)));
            at += length;
        }
        if (index is null) throw new InvalidDataException("The video has no index. It may not have finished downloading or recording.");
        movie.Parse(index, fragments);
        movie.Video?.LookAtKeys(file);
        return movie;

        byte[] Load(long at, long length)
        {
            if (at + length > size || length > int.MaxValue) throw new InvalidDataException("The video is incomplete.");
            var data = new byte[length];
            for (var read = 0; read < data.Length;)
            {
                var n = RandomAccess.Read(file, data.AsSpan(read), at + read);
                if (n == 0) throw new EndOfStreamException();
                read += n;
            }
            return data;
        }
    }

    private void Parse(byte[] d, List<(long At, byte[] Data)> fragments)
    {
        var tracks = new List<Track>();
        var defaults = new Dictionary<int, Fragment.Defaults>();
        foreach (var (type, start, end) in Box.In(d, 0, d.Length))
        {
            switch (type)
            {
                case "mvhd": Timescale = Math.Max(1, Box.U32(d, start + (d[start] == 1 ? 20 : 12))); break;
                case "trak": tracks.Add(Track.Parse(d, start, end, Bytes)); break;
                case "mvex":
                    foreach (var (t, s, _) in Box.In(d, start, end))
                        if (t == "trex") defaults[(int)Box.U32(d, s + 4)] = new(Box.U32(d, s + 8), Box.U32(d, s + 12), Box.U32(d, s + 16), Box.U32(d, s + 20));
                    break;
            }
        }
        if (fragments.Count > 0) Fragment.Append(tracks, defaults, fragments, Bytes);
        foreach (var t in tracks) t.Finish(Timescale);
        // The first one that is switched on, or simply the first.
        Video = Pick("vide");
        Sound = Pick("soun");

        Track? Pick(string kind)
        {
            var usable = tracks.Where(t => t.Kind == kind && t.Count > 0 && t.Entries.Count > 0).ToList();
            return usable.Find(t => t.Enabled) ?? usable.FirstOrDefault();
        }
    }
}

/// <summary>Part of the file's own timeline: from At, for Length seconds, it plays the track from Media on.</summary>
internal readonly record struct Edit(double At, double Length, long Media);

/// <summary>One stream of pictures or sound.</summary>
public sealed class Track
{
    internal string Kind = "";
    internal int Id;
    internal bool Enabled = true;
    internal byte[] Matrix = new byte[36];
    /// <summary>Sample entries exactly as stored: the codec and everything a decoder needs to start.</summary>
    internal List<byte[]> Entries { get; private init; } = [];
    private readonly List<(long Length, long Media)> edits = [];

    // Every picture or packet of sound, in the order it is stored.
    internal long[] Offsets = [];
    internal int[] Sizes = [];
    /// <summary>Decode times, plus one more for the end of the last sample.</summary>
    internal long[] Times = [0];
    /// <summary>How much later than its decode time each one is shown.</summary>
    internal int[] Shifts = [];
    internal bool[]? Keys;          // null when every one can be decoded on its own
    internal byte[]? EntryOf;       // null when they all use the first sample entry

    public uint Timescale { get; internal set; } = 1;
    public int Count => Sizes.Length;
    internal Edit[] Timeline { get; private set; } = [];

    /// <summary>
    /// Uncompressed sound, as many cameras record it. It has a sample for every moment, a hundred and seventy million
    /// in an hour, so here each piece that is stored together counts as one. It can't be joined untouched anyway.
    /// </summary>
    internal bool Loose { get; set; }

    /// <summary>The four letters that name the codec, such as avc1, hvc1 or mp4a.</summary>
    public string Codec => Entries.Count == 0 ? "" : Encoding.Latin1.GetString(Entries[0], 4, 4);

    /// <summary>What the first sample entry says its colours are, in the numbers of the standard. Null when there is no entry, or it doesn't say.</summary>
    internal (int Primaries, int Curve, int Matrix, bool Full)? Note => Entries.Count == 0 ? null : Picture.Note(Entries[0]);

    public double Duration => Timeline.Length == 0 ? 0 : Timeline[^1].At + Timeline[^1].Length;

    /// <summary>Pictures a second, on average.</summary>
    public double Rate { get; private set; }
    /// <summary>Bits for one of them, on average.</summary>
    public double Weight { get; private set; }

    /// <summary>Size as stored, before any rotation.</summary>
    public (int Width, int Height) Stored => Entries.Count == 0 || Entries[0].Length < 36 ? (0, 0) : (Box.U16(Entries[0], 32), Box.U16(Entries[0], 34));

    /// <summary>Clockwise turn needed to show the picture upright: 0, 90, 180 or 270.</summary>
    public int Rotation
    {
        get
        {
            int a = Box.I32(Matrix, 0), b = Box.I32(Matrix, 4), c = Box.I32(Matrix, 12), d = Box.I32(Matrix, 16);
            if (a == 0 && d == 0) return b > 0 && c < 0 ? 90 : b < 0 && c > 0 ? 270 : 0;
            return a < 0 && d < 0 ? 180 : 0;
        }
    }

    /// <summary>Width of one stored pixel compared with its height. Nearly always 1.</summary>
    public double PixelAspect
    {
        get
        {
            if (Kind != "vide" || Entries.Count == 0) return 1;
            var e = Entries[0];
            foreach (var (type, start, end) in Box.In(e, 86, e.Length))
                if (type == "pasp" && end - start >= 8 && Box.U32(e, start) is > 0 and var h && Box.U32(e, start + 4) is > 0 and var v) return (double)h / v;
            return 1;
        }
    }

    /// <summary>Size on screen, turned upright and with square pixels.</summary>
    public (int Width, int Height) Shown
    {
        get
        {
            var (w, h) = Stored;
            w = (int)Math.Round(w * PixelAspect);
            return Rotation % 180 == 0 ? (w, h) : (h, w);
        }
    }

    public (int Channels, int SampleRate) Sound => Entries.Count == 0 || Entries[0].Length < 36 ? (0, 0) : Audio.Format(Entries[0]);

    internal bool IsKey(int i) => Keys is null || Keys[i];
    /// <summary>False when its key pictures still lean on earlier footage, so that joining there would go wrong.</summary>
    internal bool Cuts { get; private set; } = true;

    /// <summary>Some H.264 encoders mark pictures as key that don't make a decoder start afresh. A few of them tell.</summary>
    internal void LookAtKeys(SafeFileHandle file)
    {
        if (Keys is null || !Codec.StartsWith("avc", StringComparison.Ordinal)) return;
        for (int i = 1, looked = 0; i < Count && looked < 4 && Cuts; i++)
            if (Keys[i]) { looked++; Cuts = Picture.RoleOf(Entries[Math.Min(EntryOf?[i] ?? 0, Entries.Count - 1)], file, Offsets[i], Sizes[i]) is Picture.Role.Fresh or Picture.Role.Unknown; }
    }

    // When its key pictures are shown. Only set where most samples were left out.
    private double[]? keyTimes;

    /// <summary>
    /// Everything about the track, but only its first samples: enough to compare their times with what Windows says,
    /// and to get past what a trimmed video hides before its beginning.
    /// </summary>
    internal Track Light(double[] keys)
    {
        var n = Math.Min(Count, 400);
        if (Count > 0 && Timeline is [var start, ..] && ShownAt(0) < start.Media)
        {
            var past = 0;
            while (past < Count && !(IsKey(past) && ShownAt(past) > start.Media)) past++;
            n = Math.Min(Count, Math.Max(n, past + 64));
        }
        return new()
        {
            Kind = Kind, Id = Id, Enabled = Enabled, Matrix = Matrix, Entries = Entries, Timescale = Timescale, Timeline = Timeline, Loose = Loose, Rate = Rate, Weight = Weight, Cuts = Cuts, keyTimes = keys,
            Offsets = Offsets[..n], Sizes = Sizes[..n], Times = Times[..(n + 1)], Shifts = Shifts[..n], Keys = Keys?[..n], EntryOf = EntryOf?[..n],
        };
    }

    /// <summary>When sample i is shown, in the track's own units.</summary>
    internal long ShownAt(int i) => Times[i] + Shifts[i];

    /// <summary>
    /// The pictures people see, in order: when each appears, in seconds from the start of the video, and its place in
    /// the file. Leaves out those that are gone in a blink, which is how joining without loss hides some.
    /// </summary>
    private List<(double Time, int Sample)> Seen()
    {
        if (keyTimes is not null) throw new InvalidOperationException("Most of the pictures were left out.");
        var seen = new List<(double, int)>(Count);
        var shown = new long[Count];
        var index = new int[Count];
        for (var i = 0; i < Count; i++) { shown[i] = ShownAt(i); index[i] = i; }
        Array.Sort(shown, index);
        foreach (var e in Timeline)
        {
            var end = e.Media + (long)Math.Round(e.Length * Timescale);
            var i = Array.BinarySearch(shown, e.Media);
            if (i < 0) i = Math.Max(0, ~i - 1);      // a picture already showing when this part begins
            for (; i < shown.Length && shown[i] < end; i++)
            {
                var from = Math.Max(shown[i], e.Media);
                var to = i + 1 < shown.Length ? Math.Min(shown[i + 1], end) : end;
                if (to - from >= Timescale * 0.0005) seen.Add((e.At + (from - e.Media) / (double)Timescale, index[i]));
            }
        }
        return seen;
    }

    /// <summary>When every picture is shown, and when those are that decode on their own. In seconds from the start of the video, in order.</summary>
    public (double[] All, double[] Keys) ShownTimes()
    {
        var seen = Seen();
        return ([.. seen.Select(s => s.Time)], [.. seen.Where(s => IsKey(s.Sample)).Select(s => s.Time)]);
    }

    public double[] KeyTimes() => keyTimes ?? ShownTimes().Keys;

    /// <param name="bytes">The size of the file.</param>
    internal static Track Parse(byte[] d, int from, int to, long bytes)
    {
        var t = new Track();
        long[] chunks = [];
        (uint First, uint Count, uint Entry)[] map = [];
        foreach (var (type, start, end) in Box.In(d, from, to))
        {
            switch (type)
            {
                case "tkhd":
                    var wide = d[start] == 1;
                    t.Enabled = (d[start + 3] & 1) != 0;
                    t.Id = (int)Box.U32(d, start + (wide ? 20 : 12));
                    t.Matrix = d[(start + (wide ? 52 : 40))..(start + (wide ? 88 : 76))];
                    break;
                case "edts":
                    foreach (var (x, s, e) in Box.In(d, start, end))
                    {
                        if (x != "elst") continue;
                        var n = Box.Rows(d, s, e, 8, d[s] == 1 ? 20 : 12);
                        for (var i = 0; i < n; i++)
                            t.edits.Add(d[s] == 1 ? (Box.I64(d, s + 8 + 20 * i), Box.I64(d, s + 16 + 20 * i)) : (Box.U32(d, s + 8 + 12 * i), Box.I32(d, s + 12 + 12 * i)));
                    }
                    break;
                case "mdia":
                    foreach (var (x, s, e) in Box.In(d, start, end))
                    {
                        if (x == "mdhd") t.Timescale = Math.Max(1, Box.U32(d, s + (d[s] == 1 ? 20 : 12)));
                        else if (x == "hdlr") t.Kind = Encoding.Latin1.GetString(d, s + 8, 4);
                        else if (x == "minf")
                            foreach (var (y, s2, e2) in Box.In(d, s, e))
                                if (y == "stbl") Table(s2, e2);
                    }
                    break;
            }
        }
        t.Place(chunks, map, bytes);
        return t;

        void Table(int start, int end)
        {
            foreach (var (type, s, e) in Box.In(d, start, end))
            {
                int Rows(int each) => Box.Rows(d, s, e, 8, each);
                switch (type)
                {
                    case "stsd":
                        foreach (var (_, a, b) in Box.In(d, s + 8, e)) t.Entries.Add(d[(a - 8)..b]);
                        break;
                    case "stsz":
                        if (Box.U32(d, s + 4) is > 0 and var same) { t.Alike = (same, Box.U32(d, s + 8)); break; }
                        t.Sizes = new int[Box.Rows(d, s, e, 12, 4)];
                        for (var i = 0; i < t.Sizes.Length; i++) t.Sizes[i] = (int)Box.U32(d, s + 12 + 4 * i);
                        break;
                    case "stz2":
                        int bits = d[s + 7];
                        t.Sizes = new int[Math.Min(Box.U32(d, s + 8), 2 * (e - s))];
                        for (var i = 0; i < t.Sizes.Length; i++)
                            t.Sizes[i] = bits == 16 ? Box.U16(d, s + 12 + 2 * i) : bits == 8 ? d[s + 12 + i] : (d[s + 12 + i / 2] >> (i % 2 == 0 ? 4 : 0)) & 15;
                        break;
                    case "stco":
                        chunks = new long[Rows(4)];
                        for (var i = 0; i < chunks.Length; i++) chunks[i] = Box.U32(d, s + 8 + 4 * i);
                        break;
                    case "co64":
                        chunks = new long[Rows(8)];
                        for (var i = 0; i < chunks.Length; i++) chunks[i] = Box.I64(d, s + 8 + 8 * i);
                        break;
                    case "stsc":
                        map = new (uint, uint, uint)[Rows(12)];
                        for (var i = 0; i < map.Length; i++)
                        {
                            map[i] = (Box.U32(d, s + 8 + 12 * i), Box.U32(d, s + 12 + 12 * i), Box.U32(d, s + 16 + 12 * i));
                            if (i > 0 && map[i].First < map[i - 1].First) throw Box.Damaged();
                        }
                        break;
                    case "stts": t.Durations = Runs(s, Rows(8)); break;
                    case "ctts": t.Delays = Runs(s, Rows(8)); break;
                    case "stss":
                        t.KeyList = new int[Rows(4)];
                        for (var i = 0; i < t.KeyList.Length; i++) t.KeyList[i] = (int)Box.U32(d, s + 8 + 4 * i) - 1;
                        break;
                }
            }
        }

        (int Count, int Value)[] Runs(int s, int n)
        {
            var runs = new (int, int)[n];
            for (var i = 0; i < n; i++) runs[i] = ((int)Box.U32(d, s + 8 + 8 * i), Box.I32(d, s + 12 + 8 * i));
            return runs;
        }
    }

    // Only needed while reading.
    private (int Count, int Value)[] Durations = [], Delays = [];
    private int[]? KeyList;
    // The size and number of the samples, where all have the same size.
    private (uint Size, uint Count) Alike;

    /// <summary>Turns the file's compact tables into one entry for each sample.</summary>
    private void Place(long[] chunks, (uint First, uint Count, uint Entry)[] map, long bytes)
    {
        if (Kind == "soun" && Alike.Size > 0 && Durations.Length > 0 && Array.TrueForAll(Durations, d => d.Value == 1)) { PlaceLoose(chunks, map); return; }
        if (Alike.Size > 0)
        {
            Sizes = new int[Math.Min(Alike.Count, bytes / Alike.Size)];     // more wouldn't fit into the file
            Array.Fill(Sizes, (int)Alike.Size);
        }
        var n = Sizes.Length;
        Offsets = new long[n];
        var sample = 0;
        foreach (var (chunk, count, entry) in Filled(chunks.Length, map))
        {
            if (sample == n) break;
            var at = chunks[chunk];
            for (var i = 0; i < count && sample < n; i++, sample++)
            {
                Offsets[sample] = at;
                at += Sizes[sample];
                if (entry > 1) (EntryOf ??= new byte[n])[sample] = (byte)(entry - 1);
            }
        }
        // A damaged index can promise more samples than it places.
        if (sample < n) { Array.Resize(ref Offsets, sample); Array.Resize(ref Sizes, sample); if (EntryOf is not null) Array.Resize(ref EntryOf, sample); n = sample; }

        Times = new long[n + 1];
        sample = 0;
        long time = 0;
        var step = 0;
        foreach (var (count, value) in Durations)
            for (var i = 0; i < count && sample < n; i++) { Times[sample++] = time; time += step = value; }
        for (; sample < n; sample++) { Times[sample] = time; time += step; }
        Times[n] = time;

        Shifts = new int[n];
        sample = 0;
        foreach (var (count, value) in Delays)
            for (var i = 0; i < count && sample < n; i++) Shifts[sample++] = value;

        if (KeyList is not null)
        {
            Keys = new bool[n];
            foreach (var k in KeyList) if (k >= 0 && k < n) Keys[k] = true;
        }
        Durations = Delays = [];
        KeyList = null;
    }

    private void PlaceLoose(long[] chunks, (uint First, uint Count, uint Entry)[] map)
    {
        Loose = true;
        (Offsets, Sizes, Times, Shifts) = (chunks, new int[chunks.Length], new long[chunks.Length + 1], new int[chunks.Length]);
        long left = Alike.Count, time = 0;
        foreach (var (chunk, most, _) in Filled(chunks.Length, map))
        {
            var count = Math.Min(left, most);
            Sizes[chunk] = (int)Math.Min(int.MaxValue, count * Alike.Size);
            Times[chunk] = time;
            time += count;
            left -= count;
        }
        Times[^1] = time;
        Durations = Delays = [];
    }

    /// <summary>Every chunk in turn, with how many samples it holds and which entry they use.</summary>
    private static IEnumerable<(int Chunk, uint Count, uint Entry)> Filled(int chunks, (uint First, uint Count, uint Entry)[] map)
    {
        for (var m = 0; m < map.Length; m++)
        {
            var last = m + 1 < map.Length ? Math.Min(map[m + 1].First - 1, chunks) : chunks;
            for (long c = map[m].First - 1; c < last; c++) yield return ((int)c, map[m].Count, map[m].Entry);
        }
    }

    /// <summary>Adds the samples of a fragmented file, such as a recording that was cut short.</summary>
    internal void Append(List<long> offsets, List<int> sizes, List<long> times, List<int> shifts, List<bool> keys, long end)
    {
        if (offsets.Count == 0) return;
        var all = Enumerable.Range(0, Count).Select(IsKey).Concat(keys).ToArray();
        Offsets = [.. Offsets, .. offsets];
        Sizes = [.. Sizes, .. sizes];
        Times = [.. Times[..^1], .. times, end];
        Shifts = [.. Shifts, .. shifts];
        Keys = Array.TrueForAll(all, k => k) ? null : all;
        EntryOf = null;
    }

    /// <summary>Works out the track's timeline once all of its samples are known.</summary>
    internal void Finish(uint movieScale)
    {
        if (Count == 0) return;
        Rate = Times[^1] > Times[0] ? Count * (double)Timescale / (Times[^1] - Times[0]) : 0;
        long first = long.MaxValue, final = long.MinValue, last = 0, bytes = 0;
        for (var i = 0; i < Count; i++)
        {
            bytes += Sizes[i];
            var shown = ShownAt(i);
            first = Math.Min(first, shown);
            if (shown > final) (final, last) = (shown, shown + Times[i + 1] - Times[i]);
        }
        Weight = bytes * 8.0 / Count;
        // The picture shown last isn't always the one decoded last, and then the time after it belongs to another.
        if (final < Times[^1]) last = Times[^1];
        var parts = new List<Edit>();
        double at = 0;
        foreach (var (length, media) in edits)
        {
            var seconds = length / (double)movieScale;
            // Recorders that write as they go leave the length at zero: play to the end.
            if (length == 0 && media >= 0) seconds = Math.Max(0, last - media) / (double)Timescale;
            if (media >= 0 && seconds > 0)
            {
                seconds = Math.Min(seconds, Math.Max(0, last - media) / (double)Timescale);
                if (seconds > 0) parts.Add(new(at, seconds, media));
            }
            at += seconds;
        }
        if (parts.Count == 0) parts.Add(new(first / (double)Timescale, (last - first) / (double)Timescale, first));
        Timeline = [.. parts];
    }
}

/// <summary>Reads the pieces of files that were written a few seconds at a time.</summary>
internal static class Fragment
{
    internal readonly record struct Defaults(uint Entry, uint Duration, uint Size, uint Flags);

    internal static void Append(List<Track> tracks, Dictionary<int, Defaults> defaults, List<(long At, byte[] Data)> fragments, long bytes)
    {
        var added = tracks.ToDictionary(t => t.Id, t => (Offsets: new List<long>(), Sizes: new List<int>(), Times: new List<long>(), Shifts: new List<int>(), Keys: new List<bool>(), End: t.Times[^1]));
        foreach (var (at, d) in fragments)
        {
            // Without a stated base, each track's data follows the one before it.
            long follow = at;
            foreach (var (type, start, end) in Box.In(d, 0, d.Length))
            {
                if (type != "traf") continue;
                var id = 0;
                long origin = follow, time = -1;
                var standard = default(Defaults);
                foreach (var (x, s, e) in Box.In(d, start, end))
                {
                    if (x == "tfhd")
                    {
                        var flags = Box.U32(d, s) & 0xFFFFFF;
                        id = (int)Box.U32(d, s + 4);
                        defaults.TryGetValue(id, out standard);
                        var p = s + 8;
                        if ((flags & 0x1) != 0) { origin = Box.I64(d, p); p += 8; } else if ((flags & 0x20000) != 0) origin = at;
                        if ((flags & 0x2) != 0) { standard = standard with { Entry = Box.U32(d, p) }; p += 4; }
                        if ((flags & 0x8) != 0) { standard = standard with { Duration = Box.U32(d, p) }; p += 4; }
                        if ((flags & 0x10) != 0) { standard = standard with { Size = Box.U32(d, p) }; p += 4; }
                        if ((flags & 0x20) != 0) standard = standard with { Flags = Box.U32(d, p) };
                    }
                    else if (x == "tfdt") time = d[s] == 1 ? Box.I64(d, s + 4) : Box.U32(d, s + 4);
                    else if (x == "trun" && added.TryGetValue(id, out var to))
                    {
                        var flags = Box.U32(d, s) & 0xFFFFFF;
                        var n = (int)Box.U32(d, s + 4);
                        var p = s + 8;
                        var data = follow;
                        if ((flags & 0x1) != 0) { data = origin + Box.I32(d, p); p += 4; } else if (to.Offsets.Count == 0) data = origin;
                        uint? firstFlags = null;
                        if ((flags & 0x4) != 0) { firstFlags = Box.U32(d, p); p += 4; }
                        if (time < 0) time = to.End;
                        // A row for each sample, with as many numbers as the flags say. Without any, all samples are alike.
                        var each = 4 * System.Numerics.BitOperations.PopCount(flags & 0xF00);
                        var alike = standard;
                        if (n < 0 || (each > 0 ? p + (long)n * each > e : n * (long)Math.Max(1, alike.Size) > bytes)) throw Box.Damaged();
                        if (each == 0 && n > 0 && alike.Duration == 1 && tracks.Find(t => t.Id == id) is { Kind: "soun" } sound)
                        {
                            sound.Loose = true;
                            alike = alike with { Duration = (uint)n, Size = (uint)Math.Min(int.MaxValue, n * (long)alike.Size) };
                            n = 1;
                        }
                        for (var i = 0; i < n; i++)
                        {
                            uint duration = alike.Duration, size = alike.Size, f = i == 0 && firstFlags is { } first ? first : alike.Flags;
                            var shift = 0;
                            if ((flags & 0x100) != 0) { duration = Box.U32(d, p); p += 4; }
                            if ((flags & 0x200) != 0) { size = Box.U32(d, p); p += 4; }
                            if ((flags & 0x400) != 0) { f = Box.U32(d, p); p += 4; }
                            if ((flags & 0x800) != 0) { shift = Box.I32(d, p); p += 4; }
                            to.Offsets.Add(data);
                            to.Sizes.Add((int)size);
                            to.Times.Add(time);
                            to.Shifts.Add(shift);
                            to.Keys.Add((f & 0x10000) == 0);
                            data += size;
                            time += duration;
                        }
                        to.End = time;
                        added[id] = to;
                        follow = data;
                    }
                }
            }
        }
        foreach (var t in tracks)
        {
            var a = added[t.Id];
            t.Append(a.Offsets, a.Sizes, a.Times, a.Shifts, a.Keys, a.End);
        }
    }
}

/// <summary>MP4 files are boxes inside boxes: a length, four letters, then the content.</summary>
internal static class Box
{
    internal static ushort U16(byte[] d, int at) => BinaryPrimitives.ReadUInt16BigEndian(d.AsSpan(at));
    internal static uint U32(byte[] d, int at) => BinaryPrimitives.ReadUInt32BigEndian(d.AsSpan(at));
    internal static int I32(byte[] d, int at) => BinaryPrimitives.ReadInt32BigEndian(d.AsSpan(at));
    internal static long I64(byte[] d, int at) => BinaryPrimitives.ReadInt64BigEndian(d.AsSpan(at));

    internal static InvalidDataException Damaged() => new("The video's index is damaged.");

    /// <summary>How many rows a table says it has, checked, because a damaged one can claim billions.</summary>
    /// <param name="head">Where the rows begin. The number of them comes right before.</param>
    internal static int Rows(byte[] d, int start, int end, int head, int each)
    {
        var n = U32(d, start + head - 4);
        return start + head + (long)n * each <= end ? (int)n : throw Damaged();
    }

    /// <summary>The boxes between two places, each with where its content starts and ends.</summary>
    internal static IEnumerable<(string Type, int Start, int End)> In(byte[] d, int from, int to)
    {
        while (from + 8 <= to)
        {
            long length = U32(d, from);
            var header = 8;
            if (length == 1 && from + 16 <= to) { length = I64(d, from + 8); header = 16; }
            else if (length == 0) length = to - from;
            if (length < header || from + length > to) yield break;
            yield return (Encoding.Latin1.GetString(d, from + 4, 4), from + header, (int)(from + length));
            from += (int)length;
        }
    }
}
