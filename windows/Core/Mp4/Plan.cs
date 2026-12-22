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
    public Change[]? Changes;   // to the copied bytes
    public long Shown;
    public long Decoded;
    public bool Key;
    public byte Start;          // what sort of key picture it is, in HEVC's numbers, or 0
    public int Kind;

    public readonly int Size
    {
        get
        {
            var size = Length + (Lead?.Length ?? 0);
            foreach (var c in Changes ?? []) size += c.New.Length - c.Length;
            return size;
        }
    }
}

/// <summary>The picture or the sound of the new file.</summary>
internal sealed class Lane
{
    /// <summary>The first recording's track, which the new one takes after.</summary>
    public required Track Like;
    public required uint Timescale;
    /// <summary>In the order they are stored and decoded.</summary>
    public readonly List<Packet> Packets = [];
    /// <summary>The sample entries in the new file.</summary>
    public readonly List<byte[]> Entries = [];
    /// <summary>The sample entries packets came with, and the one in the new file that stands for each.</summary>
    public readonly List<(byte[] Own, int Entry)> Kinds = [];
    public long End;

    public int EntryOf(in Packet p) => Kinds[p.Kind].Entry;

    /// <summary>
    /// Recordings from different cameras each need their own start-up data. They still share one sample entry, because
    /// Android's own player skips a video with several of them. The data goes in front of the pictures instead.
    /// </summary>
    public int KindOf(byte[] entry)
    {
        var i = Kinds.FindIndex(k => k.Own.AsSpan().SequenceEqual(entry));
        if (i >= 0) return i;
        var shared = Picture.Packing(entry) is { } packing ? Entries.FindIndex(e => Picture.Packing(e) == packing) : -1;
        if (shared < 0) { shared = Entries.Count; Entries.Add(entry); }
        Kinds.Add((entry, shared));
        return Kinds.Count - 1;
    }
}

/// <summary>Decides which pictures and sounds go into the new file, and when each of them plays.</summary>
internal sealed class Plan : IDisposable
{
    public Lane Video { get; }
    public Lane? Sound { get; }
    /// <summary>Runs of packets from one lane, in the order they are written.</summary>
    public List<(Lane Lane, int First, int Count)> Chunks { get; } = [];

    private readonly List<Take> takes = [];
    private readonly List<Gap> gaps = [];
    // Positions in Video.Packets, in the order the pictures are shown.
    private readonly List<int> display = [];
    private readonly Dictionary<Track, (long[] Shown, int[] Index)> order = [];
    private readonly Dictionary<string, SafeFileHandle> files = [];
    private readonly byte[]? quiet;
    private readonly long usual;        // length of a packet of sound

    /// <summary>Pictures of one recording that follow each other. Positions count them in the order they are shown.</summary>
    private sealed class Take
    {
        public required Movie Movie;
        public required int First, Last;
        /// <summary>When the picture at a position appears in the new video. The one after Last stands for the end.</summary>
        public required Func<int, long> At;
        /// <summary>The second of the recording at which it is on screen.</summary>
        public required Func<int, double> Second;
        /// <summary>The ones to copy. None when From is beyond To; the others are made again.</summary>
        public int From, To;
        /// <summary>What comes right before the copied ones.</summary>
        public Gap? Before;
    }

    /// <summary>Pictures that are made again: the end of one clip and the start of the next.</summary>
    private sealed class Gap
    {
        public readonly List<(Take Take, int Position)> Pictures = [];
        public Movie? Made;
    }

    public Plan(IReadOnlyList<Cut> cuts, Dictionary<string, Movie> movies, Track? heard)
    {
        var tracks = cuts.Select(c => movies[c.File].Video!).Distinct().ToList();
        Video = new() { Like = tracks[0], Timescale = Unit(tracks, cuts.Sum(c => c.End - c.Start)) };
        Video.KindOf(Picture.Standard(tracks[0].Entries[0]));
        if (heard is not null)
        {
            Sound = new() { Like = heard, Timescale = (uint)Math.Max(8000, heard.Sound.SampleRate) };
            Sound.KindOf(Audio.Standard(heard.Entries[0])!);
            quiet = Audio.Silence(heard.Entries[0]);
            usual = Math.Max(1, (long)Math.Round(Audio.PacketLength(heard) * Sound.Timescale));
        }
        foreach (var cut in cuts) Add(movies[cut.File], cut.Start, cut.End);
        if (takes.Count == 0) throw new EditorException("The clips are too short to make a video.");
    }

    public void Dispose() { foreach (var f in files.Values) f.Dispose(); }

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
        var shown = Ordered(t).Shown;
        var at = Video.End;                 // where this clip begins in the new video
        double from = start, to = start;    // the exact range, moved to where pictures begin
        var began = false;
        // A video made by joining can have several parts of its own, and a clip can run across them.
        foreach (var part in t.Timeline)
        {
            double a = Math.Max(start, part.At), b = Math.Min(end, part.At + part.Length);
            if (b - a < 0.0005) continue;
            var (first, last, begin, finish) = Find(t, part, a, b);
            // Where the recording has no picture yet, its first one is shown from the start.
            if (!began) from = a - start < 0.0005 ? begin : start;
            to = finish;
            var origin = from;
            long Place(double second) => at + (long)Math.Round((second - origin) * Video.Timescale);
            double Second(int p) => part.At + (shown[p] - part.Media) / (double)t.Timescale;
            long opening = began ? Place(begin) : at, closing = Place(finish);
            takes.Add(new()
            {
                Movie = movie, First = first, Last = last, From = first, To = last,
                At = p => p <= first ? opening : p > last ? closing : Place(Second(p)),
                Second = p => Math.Max(part.At, Second(p)),
            });
            began = true;
        }
        if (!began) return;
        Video.End = at + (long)Math.Round((to - from) * Video.Timescale);
        if (Sound is not null) AddSound(movie, from, at);
    }

    private (long[] Shown, int[] Index) Ordered(Track t)
    {
        if (order.TryGetValue(t, out var known)) return known;
        var shown = new long[t.Count];
        var index = new int[t.Count];
        for (var i = 0; i < t.Count; i++) { shown[i] = t.ShownAt(i); index[i] = i; }
        Array.Sort(shown, index);
        return order[t] = (shown, index);
    }

    /// <summary>The pictures from First to Last in the order they are shown, and the exact seconds they cover.</summary>
    private (int First, int Last, double From, double To) Find(Track t, Edit part, double from, double to)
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
        return (p, q - 1, part.At + (begin - part.Media) / scale, part.At + (finish - part.Media) / scale);
    }

    /// <summary>
    /// What has to be copied to show some of a recording's pictures, in the order it is stored. Side is below zero for
    /// pictures from before the range that others lean on, and above zero for those from after it.
    /// </summary>
    private IEnumerable<(int Sample, int Side)> Needed(Take take, int from, int to)
    {
        var t = take.Movie.Video!;
        var (shown, index) = Ordered(t);
        long earliest = shown[from], latest = shown[to];
        int low = int.MaxValue, high = 0;
        for (var i = from; i <= to; i++) { low = Math.Min(low, index[i]); high = Math.Max(high, index[i]); }
        // Decoding has to start at a picture that stands on its own.
        while (low > 0 && !(t.IsKey(low) && t.ShownAt(low) <= earliest)) low--;
        for (var i = low; i <= high; i++)
        {
            var own = t.ShownAt(i);
            // Pictures shown before the starting one lean on footage that isn't copied.
            if (i > low && own < t.ShownAt(low)) continue;
            var side = own < earliest ? -1 : own > latest ? 1 : 0;
            // Whatever no other picture needs is left out.
            if (side != 0 && i > low && Picture.RoleOf(Entry(t, i), Open(take.Movie), t.Offsets[i], t.Sizes[i]) == Picture.Role.Spare) continue;
            yield return (i, side);
        }
    }

    private static byte[] Entry(Track t, int sample) => t.Entries[Math.Min(t.EntryOf?[sample] ?? 0, t.Entries.Count - 1)];

    private SafeFileHandle Open(Movie movie) => Handle(movie.Path);
    private SafeFileHandle Handle(string path) => files.TryGetValue(path, out var file) ? file
        : files[path] = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

    // MARK: Pictures next to a cut

    /// <summary>
    /// Players show hidden pictures for a moment when there are many of them, which looks like a flicker at the cut.
    /// This gives the pictures to make again so that hardly any have to be hidden. Without them the plan still works.
    /// </summary>
    public IReadOnlyList<Patch> Patches()
    {
        // Two are gone too fast to notice. But the very first and last picture stay on screen while a video is stopped.
        const int few = 2;
        if (Picture.Packing(Video.Like.Entries[0]) is null || Video.Like.PixelAspect != 1) return [];
        var hidden = takes.ConvertAll(t => Hidden(t, t.First, t.Last));
        bool Cut(int i) => i == 0 ? hidden[0].Before > 0 : i == takes.Count ? hidden[^1].After > 0 : hidden[i - 1].After + hidden[i].Before > few;

        var gap = new Gap();
        for (var i = 0; i < takes.Count; i++)
        {
            var t = takes[i];
            bool start = Cut(i), end = Cut(i + 1);
            if (start) t.From = NextKey(t);
            if (end && t.From <= t.To) t.To = CleanEnd(t);
            // Going back and forth for a few pictures isn't worth it.
            if ((start || end) && t.To - t.From < 4) (t.From, t.To) = (t.Last + 1, t.Last);

            for (var p = t.First; p < Math.Min(t.From, t.Last + 1); p++) gap.Pictures.Add((t, p));
            if (t.From > t.To) continue;
            if (gap.Pictures.Count > 0) { gaps.Add(t.Before = gap); gap = new(); }
            for (var p = t.To + 1; p <= t.Last; p++) gap.Pictures.Add((t, p));
        }
        if (gap.Pictures.Count > 0) gaps.Add(gap);
        return gaps.ConvertAll(g => new Patch(g.Pictures.ConvertAll(p => (p.Take.Movie.Path, p.Take.Second(p.Position)))));
    }

    private (int Before, int After) Hidden(Take t, int from, int to)
    {
        int before = 0, after = 0;
        foreach (var (_, side) in Needed(t, from, to)) { if (side < 0) before++; else if (side > 0) after++; }
        return (before, after);
    }

    private int NextKey(Take t)
    {
        var (_, index) = Ordered(t.Movie.Video!);
        var p = t.First;
        while (p <= t.Last && !t.Movie.Video!.IsKey(index[p])) p++;
        return p;
    }

    /// <summary>The last picture up to which none is needed from after it.</summary>
    private int CleanEnd(Take t)
    {
        for (var to = t.Last; to >= t.From && t.Last - to < 64; to--)
            if (Hidden(t, t.From, to).After == 0) return to;
        return t.Last;
    }

    /// <summary>Takes the videos made for the patches. If any isn't right, pictures are hidden after all.</summary>
    public void Fill(IReadOnlyList<string>? videos)
    {
        if (gaps.Count == 0) return;
        for (var i = 0; i < gaps.Count && i < (videos?.Count ?? 0); i++)
            if (Movie.TryRead(videos![i]) is { Video: { } v } made && v.Count == gaps[i].Pictures.Count && v.IsKey(0) && v.Stored == Video.Like.Stored && Picture.Mixes(v.Entries[0], Video.Like.Entries[0]))
                gaps[i].Made = made;
        if (gaps.TrueForAll(g => g.Made is not null)) return;
        gaps.Clear();
        foreach (var t in takes) (t.From, t.To, t.Before) = (t.First, t.Last, null);
    }

    /// <summary>Settles everything. The plan is ready to be written after this.</summary>
    public void Finish(CancellationToken cancel)
    {
        foreach (var t in takes)
        {
            if (t.Before is not null) AddMade(t.Before);
            if (t.From <= t.To) AddCopied(t);
        }
        // The last one can come after everything that is copied.
        if (gaps.Count > 0 && !takes.Exists(t => t.Before == gaps[^1])) AddMade(gaps[^1]);
        SetTimes();
        RepeatStartUp(cancel);
        Interleave();
    }

    private void AddMade(Gap gap)
    {
        var t = gap.Made!.Video!;
        var index = Ordered(t).Index;
        var place = new int[t.Count];
        for (var p = 0; p < index.Length; p++) place[index[p]] = p;
        display.AddRange(index.Select(i => Video.Packets.Count + i).ToList());
        var moments = gap.Pictures.ConvertAll(p => p.Take.At(p.Position));
        for (var i = 0; i < t.Count; i++)
        {
            var (start, changes) = StartOf(gap.Made.Path, t, i, i == 0);
            Video.Packets.Add(new()
            {
                File = gap.Made.Path, From = t.Offsets[i], Length = t.Sizes[i], Key = t.IsKey(i), Start = start, Kind = Video.KindOf(Picture.Standard(Entry(t, i))),
                Changes = changes, Shown = moments[place[i]], Decoded = moments[i],
            });
        }
    }

    /// <summary>What sort of key picture one is. After a cut, it must make decoders forget what they had, which open starts don't do without a change.</summary>
    private (byte Start, Change[]? Changes) StartOf(string path, Track t, int i, bool first)
    {
        if (!t.IsKey(i)) return (0, null);
        var start = Picture.StartOf(Entry(t, i), Handle(path), t.Offsets[i], t.Sizes[i]);
        if (!first || Video.Packets.Count == 0 || start != Picture.OpenStart) return (start, null);
        return (Picture.FreshStart, Picture.Freshen(Entry(t, i), Handle(path), t.Offsets[i], t.Sizes[i]));
    }

    private void AddCopied(Take take)
    {
        var (movie, t) = (take.Movie, take.Movie.Video!);
        var shown = Ordered(t).Shown;
        var added = new List<(long Shown, int Packet)>();
        // Decode times keep their distance from the first picture's own time.
        var origin = (Shown: shown[take.From], Moment: take.At(take.From));
        long Moment(long media) => origin.Moment + (long)Math.Round((media - origin.Shown) * (double)Video.Timescale / t.Timescale);
        foreach (var (i, side) in Needed(take, take.From, take.To))
        {
            if (t.Offsets[i] + t.Sizes[i] > movie.Bytes) throw new EditorException($"“{new ClipName(movie.Path).Title}” is incomplete, so this part of it can't be copied.");
            var (start, changes) = StartOf(movie.Path, t, i, added.Count == 0);
            added.Add((t.ShownAt(i), Video.Packets.Count));
            Video.Packets.Add(new()
            {
                File = movie.Path, From = t.Offsets[i], Length = t.Sizes[i], Key = t.IsKey(i), Start = start, Kind = Video.KindOf(Picture.Standard(Entry(t, i))),
                Changes = changes,
                Shown = take.At(side < 0 ? take.From : side > 0 ? take.To + 1 : After(shown, t.ShownAt(i)) - 1),
                Decoded = side == 0 ? Moment(t.Times[i]) : Late,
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

    /// <summary>With more than one kind of start-up data, it goes wherever decoding can begin.</summary>
    private void RepeatStartUp(CancellationToken cancel)
    {
        if (Video.Kinds.Count < 2) return;
        var pictures = new int[Video.Kinds.Count];
        foreach (var p in Video.Packets) pictures[p.Kind]++;
        var agreed = new Agreement([.. Video.Kinds.Select((k, i) => (k.Own, pictures[i]))]);
        for (var i = 0; i < Video.Entries.Count; i++) Video.Entries[i] = agreed.Entry(Video.Entries[i]);
        foreach (ref var p in CollectionsMarshal.AsSpan(Video.Packets))
        {
            if (!p.Key && !agreed.Renumbers(p.Kind)) continue;
            cancel.ThrowIfCancellationRequested();
            p.Changes = agreed.Changes(p.Kind, Handle(p.File!), p.From, p.Length, start: p.Key, fresh: p.Changes is not null);
            if (p.Key) p.Lead = agreed.StartUp(p.Kind);
        }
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
                while (next < lane.Packets.Count && lane.Packets[next].Decoded < limit && lane.EntryOf(lane.Packets[next]) == lane.EntryOf(lane.Packets[from])) next++;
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
