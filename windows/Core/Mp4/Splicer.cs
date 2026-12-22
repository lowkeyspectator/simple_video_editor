using Microsoft.Win32.SafeHandles;

namespace SimpleVideoEditor.Mp4;

/// <summary>A range of a video file, in seconds of that file.</summary>
public readonly record struct Cut(string File, double Start, double End);

/// <summary>
/// Joins ranges of MP4 and MOV files without decoding them, so nothing is lost. Compressed video can only be
/// started at certain pictures, so each range is copied from the one before it, and the file's own timeline
/// (its edit list) tells the player to begin showing the picture at the exact frame that was chosen.
/// </summary>
public static class Splicer
{
    /// <summary>Why a clip can't be joined untouched to the first one, in words that follow "it has"; null when it can.</summary>
    public static string? Obstacle(Movie first, Movie other)
    {
        if (first.Video is not { } a || other.Video is not { } b) return "no picture";
        if (!Picture.FitsMp4(b.Codec)) return "a video format that can't be copied as it is";
        if (other.Sound is { } sound && Audio.Standard(sound.Entries[0]) is null) return "a sound format that can't be copied as it is";
        if (a.Rotation != b.Rotation) return "a different rotation";
        if (Math.Abs(Ratio(a) - Ratio(b)) > 0.01) return "a different shape";
        if (a.Stored != b.Stored) return "a different size";
        if (a.Codec != b.Codec) return "a different video format";
        if (first.Sound is { } x && other.Sound is { } y && (x.Codec != y.Codec || x.Sound != y.Sound)) return "a different sound format";
        return null;

        static double Ratio(Track t) => t.Shown.Height == 0 ? 0 : (double)t.Shown.Width / t.Shown.Height;
    }

    /// <summary>The nearest earlier moment a copy can start without hidden pictures.</summary>
    public static double CleanStart(Movie movie, double time)
    {
        var t = movie.Video!;
        foreach (var e in t.Timeline)
        {
            if (time >= e.At + e.Length) continue;
            var want = e.Media + (long)Math.Round(Math.Max(0, time - e.At) * t.Timescale);
            long best = e.Media;
            for (var i = 0; i < t.Count; i++)
                if (t.IsKey(i) && t.ShownAt(i) is var shown && shown >= e.Media && shown <= want) best = Math.Max(best, shown);
            return e.At + (best - e.Media) / (double)t.Timescale;
        }
        return 0;
    }

    /// <summary>Writes the ranges one after another into a new MP4 file. Throws if they can't be joined untouched.</summary>
    public static void Join(IReadOnlyList<Cut> cuts, string output, IProgress<double>? progress = null, CancellationToken cancel = default)
    {
        if (cuts.Count == 0) throw EditorException.Empty();
        var movies = cuts.Select(c => c.File).Distinct().ToDictionary(f => f, Movie.Read);
        foreach (var m in movies.Values)
            if (Obstacle(movies[cuts[0].File], m) is { } why) throw new EditorException($"“{new ClipName(m.Path).Title}” has {why}, so it can't be joined untouched.");

        var plan = new Plan(cuts, movies);
        plan.Write(output, progress, cancel);
    }

    /// <summary>One packet in the new file: where its bytes come from, and when it plays.</summary>
    private struct Packet
    {
        public string? File;        // null for data made here
        public long From;
        public int Size;
        public byte[]? Lead;        // written before the copied bytes
        public long Shown;
        public long Decoded;
        public int Length;
        public bool Key;
        public int Entry;
    }

    private sealed class Lane
    {
        public required Track Like;
        public readonly List<Packet> Packets = [];
        public readonly List<byte[]> Entries = [];
        /// <summary>Length in the movie's units, and where in this lane it starts; -1 for silence.</summary>
        public readonly List<(long Length, long Media)> Edits = [];
        public uint Timescale;
        public long End;

        public int EntryFor(byte[] entry)
        {
            var i = Entries.FindIndex(e => e.AsSpan().SequenceEqual(entry));
            if (i >= 0) return i;
            Entries.Add(entry);
            return Entries.Count - 1;
        }
        public long Scale(long units, Track from) => Timescale == from.Timescale ? units : (long)Math.Round(units * (double)Timescale / from.Timescale);
    }

    private sealed class Plan
    {
        private readonly Lane video;
        private readonly Lane? sound;
        private readonly Dictionary<Track, (long[] Shown, int[] Index)> order = [];
        // Runs of packets from one lane, in the order they are written. Players like picture and sound side by side.
        private readonly List<(Lane Lane, int First, int Count)> chunks = [];

        public Plan(IReadOnlyList<Cut> cuts, Dictionary<string, Movie> movies)
        {
            var tracks = cuts.Select(c => movies[c.File].Video!).ToList();
            video = new() { Like = tracks[0], Timescale = Common(tracks) };
            var heard = cuts.Select(c => movies[c.File].Sound).OfType<Track>().ToList();
            if (heard.Count > 0) sound = new() { Like = heard[0], Timescale = heard[0].Timescale };
            foreach (var cut in cuts) Add(movies[cut.File], cut.Start, cut.End);
            Order(video.Packets);
        }

        /// <summary>A unit of time that every source's frames fit exactly, and fine enough to order them.</summary>
        private static uint Common(List<Track> tracks)
        {
            long unit = 1;
            foreach (var scale in tracks.Select(t => (long)t.Timescale).Distinct())
            {
                var next = unit / Gcd(unit, scale) * scale;
                unit = next <= 2_000_000 ? next : Math.Max(unit, scale);
            }
            return (uint)(unit >= 60_000 ? unit : unit * ((60_000 + unit - 1) / unit));

            static long Gcd(long a, long b) { while (b != 0) (a, b) = (b, a % b); return a; }
        }

        private void Add(Movie movie, double start, double end)
        {
            var t = movie.Video!;
            // A video made by joining already has several parts; a range can run across them.
            foreach (var e in t.Timeline)
            {
                double from = Math.Max(start, e.At), to = Math.Min(end, e.At + e.Length);
                if (to - from < 0.0005) continue;
                var firstPicture = video.Packets.Count;
                var firstSound = sound?.Packets.Count ?? 0;
                var (a, b) = AddPicture(movie, t, e, from, to);
                if (sound is not null) AddSound(movie, a, b);
                Interleave(firstPicture, firstSound);
            }
        }

        /// <summary>Copies the pictures needed to show a range, and returns the exact range, snapped to whole frames.</summary>
        private (double From, double To) AddPicture(Movie movie, Track t, Edit e, double from, double to)
        {
            if (!order.TryGetValue(t, out var sorted))
            {
                var shown = new long[t.Count];
                var index = new int[t.Count];
                for (var i = 0; i < t.Count; i++) { shown[i] = t.ShownAt(i); index[i] = i; }
                Array.Sort(shown, index);
                order[t] = sorted = (shown, index);
            }
            double scale = t.Timescale, frame = (t.Times[^1] - t.Times[0]) / (double)t.Count;
            var near = (long)Math.Min(frame / 4, scale * 0.004);
            long want = e.Media + (long)Math.Round((from - e.At) * scale), until = e.Media + (long)Math.Round((to - e.At) * scale);

            // The picture on screen at the start, even if it appeared a little earlier, up to the last one before the end.
            var p = Math.Max(0, After(sorted.Shown, want + near) - 1);
            var q = Math.Max(p + 1, After(sorted.Shown, until - near - 1));
            var begin = Math.Abs(sorted.Shown[p] - want) <= near ? sorted.Shown[p] : Math.Max(want, sorted.Shown[p]);
            var finish = q < t.Count && Math.Abs(sorted.Shown[q] - until) <= near ? sorted.Shown[q] : until;

            int low = int.MaxValue, high = 0;
            for (var i = p; i < q; i++) { low = Math.Min(low, sorted.Index[i]); high = Math.Max(high, sorted.Index[i]); }
            // Decoding has to start at a picture that stands on its own.
            while (low > 0 && !(t.IsKey(low) && t.ShownAt(low) <= sorted.Shown[p])) low--;

            long origin = t.ShownAt(low), first = video.End, last = first;
            for (var i = low; i <= high; i++)
            {
                // Pictures shown before the starting one lean on footage that isn't copied.
                if (i > low && t.ShownAt(i) < origin) continue;
                var entry = video.EntryFor(Picture.Standard(t.Entries[Math.Min(t.EntryOf?[i] ?? 0, t.Entries.Count - 1)]));
                var packet = new Packet
                {
                    File = movie.Path, From = t.Offsets[i], Size = t.Sizes[i], Key = t.IsKey(i), Entry = entry,
                    Shown = first + video.Scale(t.ShownAt(i) - origin, t),
                    Decoded = first + video.Scale(t.Times[i] - origin, t),
                    Length = (int)video.Scale(t.Times[i + 1] - t.Times[i], t),
                };
                if (packet.From + packet.Size > movie.Bytes) throw new EditorException($"“{new ClipName(movie.Path).Title}” is incomplete, so this part of it can't be copied.");
                if (i == low && video.Packets.Count > 0 && video.Packets[^1].Entry != entry) packet.Lead = Picture.StartUp(video.Entries[entry]);
                video.Packets.Add(packet);
                last = Math.Max(last, packet.Shown + packet.Length);
            }
            var length = video.Scale(finish - begin, t);
            video.Edits.Add((length, first + video.Scale(begin - origin, t)));
            video.End = Math.Max(last, first + video.Scale(begin - origin, t) + length);
            return (e.At + (begin - e.Media) / scale, e.At + (finish - e.Media) / scale);
        }

        private void AddSound(Movie movie, double from, double to)
        {
            var lane = sound!;
            // Counted in the movie's units, so sound and picture always add up to the same length.
            long total = video.Edits[^1].Length, done = 0;
            long Units(double seconds) => Math.Clamp((long)Math.Round((seconds - from) * video.Timescale), 0, total);
            if (movie.Sound is { } t)
            {
                var entry = lane.EntryFor(Audio.Standard(t.Entries[0])!);
                foreach (var e in t.Timeline)
                {
                    double a = Math.Max(from, e.At), b = Math.Min(to, e.At + e.Length);
                    if (b - a < 0.0005) continue;
                    if (Units(a) is var gap && gap > done) { Silence(gap - done); done = gap; }
                    long want = e.Media + (long)Math.Round((a - e.At) * t.Timescale), until = e.Media + (long)Math.Round((b - e.At) * t.Timescale);
                    // One packet more at the start: each one is blended with the one before it.
                    var first = Math.Max(0, After(t.Times, want) - 2);
                    var origin = t.Times[first];
                    var start = lane.End;
                    for (var i = first; i < t.Count && t.Times[i] < until; i++)
                    {
                        if (t.Offsets[i] + t.Sizes[i] > movie.Bytes) break;
                        var length = (int)lane.Scale(t.Times[i + 1] - t.Times[i], t);
                        lane.Packets.Add(new() { File = movie.Path, From = t.Offsets[i], Size = t.Sizes[i], Key = true, Entry = entry, Shown = lane.End, Decoded = lane.End, Length = length });
                        lane.End += length;
                    }
                    if (lane.End == start) continue;
                    var units = b >= to - 0.0005 ? total - done : Units(b) - done;
                    // The recording can stop a little before the picture does.
                    var have = (long)Math.Floor((lane.End - start - lane.Scale(want - origin, t)) * (double)video.Timescale / lane.Timescale);
                    units = Math.Min(units, Math.Max(0, have));
                    if (units == 0) continue;
                    lane.Edits.Add((units, start + lane.Scale(want - origin, t)));
                    done += units;
                }
            }
            if (total - done > video.Timescale / 1000) Silence(total - done);
            else if (total > done && lane.Edits.Count > 0) lane.Edits[^1] = (lane.Edits[^1].Length + total - done, lane.Edits[^1].Media);
        }

        /// <summary>Keeps the sound of later clips in place where this one has none.</summary>
        private void Silence(long units)
        {
            var lane = sound!;
            var entry = lane.EntryFor(Audio.Standard(lane.Like.Entries[0])!);
            if (Audio.Silence(lane.Entries[entry]) is not { } quiet) { lane.Edits.Add((units, -1)); return; }
            var start = lane.End;
            var need = (long)Math.Ceiling(units * (double)lane.Timescale / video.Timescale);
            var length = (int)Math.Round(1024.0 * lane.Timescale / Math.Max(1, lane.Like.Sound.SampleRate));
            while (lane.End < start + need)
            {
                lane.Packets.Add(new() { Lead = quiet, Key = true, Entry = entry, Shown = lane.End, Decoded = lane.End, Length = length });
                lane.End += length;
            }
            lane.Edits.Add((units, start));
        }

        /// <summary>Writes about a second of picture, then the sound that goes with it, following the source's own order.</summary>
        private void Interleave(int firstPicture, int firstSound)
        {
            int v = firstPicture, s = firstSound;
            var pictures = video.Packets;
            var sounds = sound?.Packets ?? [];
            // The hidden run-up has no sound beside it, so line both up by their ends.
            double endV = video.End / (double)video.Timescale, endS = sound is null ? 0 : sound.End / (double)sound.Timescale;
            while (v < pictures.Count || s < sounds.Count)
            {
                var limit = v < pictures.Count ? endV - pictures[v].Shown / (double)video.Timescale - 1 : double.NegativeInfinity;
                var from = v;
                while (v < pictures.Count && (v == from || endV - pictures[v].Shown / (double)video.Timescale > limit)) v++;
                if (v > from) Split(video, from, v);
                from = s;
                while (s < sounds.Count && (v == pictures.Count || endS - sounds[s].Shown / (double)sound!.Timescale > limit)) s++;
                if (s > from) Split(sound!, from, s);
            }

            // Packets in one run share a sample entry.
            void Split(Lane lane, int a, int b)
            {
                for (var i = a; i < b;)
                {
                    var j = i + 1;
                    while (j < b && lane.Packets[j].Entry == lane.Packets[i].Entry) j++;
                    chunks.Add((lane, i, j - i));
                    i = j;
                }
            }
        }

        /// <summary>
        /// Decode times must always rise and never pass the moment a picture is shown. Joining breaks that at every
        /// cut, so times are moved as little as possible to make it true again.
        /// </summary>
        private static void Order(List<Packet> packets)
        {
            var list = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(packets);
            var latest = new long[list.Length];
            for (var i = list.Length - 1; i >= 0; i--) latest[i] = i + 1 < list.Length ? Math.Min(list[i].Shown, latest[i + 1] - 1) : list[i].Shown;
            // Only a file whose frames sit closer together than its clock can tell apart ends up here.
            var lift = list.Length > 0 ? Math.Max(0, -latest[0]) : 0;
            if (lift > 0) for (var i = 0; i < list.Length; i++) list[i].Shown += lift;
            long before = -1;
            for (var i = 0; i < list.Length; i++) before = list[i].Decoded = Math.Clamp(list[i].Decoded, before + 1, latest[i] + lift);
        }

        /// <summary>The first place in a sorted list whose value is greater than the one given.</summary>
        private static int After(long[] sorted, long value)
        {
            int low = 0, high = sorted.Length;
            while (low < high) { var mid = (low + high) >>> 1; if (sorted[mid] <= value) low = mid + 1; else high = mid; }
            return low;
        }

        // MARK: Writing

        public void Write(string output, IProgress<double>? progress, CancellationToken cancel)
        {
            long data = chunks.Sum(c => Bytes(c.Lane, c.First, c.Count));
            var ftyp = FileType();
            var wide = data > uint.MaxValue - 64_000_000L;
            // The index goes first, so the video can start before all of it has been downloaded. Its size doesn't
            // depend on the positions in it, so it is built once to measure and once to keep.
            var size = Index(0, wide).Length;
            var index = Index(ftyp.Length + size + 16, wide);

            using var target = File.OpenHandle(output, FileMode.Create, FileAccess.Write, FileShare.None, FileOptions.None, ftyp.Length + size + 16 + data);
            using var copier = new Copier(target, data, progress, cancel);
            copier.Put(ftyp);
            copier.Put(index);
            var w = new BoxWriter();
            w.U32(1); w.Text("mdat"); w.I64(data + 16);
            copier.Put(w.Done());
            foreach (var (lane, first, count) in chunks)
                for (var i = first; i < first + count; i++)
                {
                    var p = lane.Packets[i];
                    if (p.Lead is not null) copier.Put(p.Lead);
                    if (p.File is not null) copier.Copy(p.File, p.From, p.Size);
                }
            copier.Finish();
        }

        private static int Size(in Packet p) => p.Size + (p.Lead?.Length ?? 0);
        private static long Bytes(Lane lane, int first, int count)
        {
            long n = 0;
            for (var i = first; i < first + count; i++) n += Size(lane.Packets[i]);
            return n;
        }

        private byte[] FileType()
        {
            var w = new BoxWriter();
            w.Open("ftyp");
            w.Text("isom"); w.U32(512); w.Text("isomiso2mp41");
            if (video.Entries.Exists(e => System.Text.Encoding.Latin1.GetString(e, 4, 4).StartsWith("avc", StringComparison.Ordinal))) w.Text("avc1");
            w.Close();
            return w.Done();
        }

        private byte[] Index(long data, bool wide)
        {
            var w = new BoxWriter();
            var total = video.Edits.Sum(e => e.Length);
            var now = (long)(DateTime.UtcNow - new DateTime(1904, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds;
            var big = total > int.MaxValue || Math.Max(video.End, sound?.End ?? 0) > int.MaxValue;
            w.Open("moov");
            w.Open("mvhd", big ? 1 : 0);
            Dates();
            w.U32(video.Timescale);
            Long(total);
            w.U32(0x10000); w.U16(0x100); w.Zero(10);
            foreach (var v in (uint[])[0x10000, 0, 0, 0, 0x10000, 0, 0, 0, 0x40000000]) w.U32(v);
            w.Zero(24);
            w.U32(sound is null ? 2 : 3);
            w.Close();
            Trak(video, 1);
            if (sound is not null) Trak(sound, 2);
            w.Close();
            return w.Done();

            void Long(long v) { if (big) w.I64(v); else w.U32(v); }
            void Dates() { Long(now); Long(now); }

            void Trak(Lane lane, uint id)
            {
                var picture = lane == video;
                w.Open("trak");
                w.Open("tkhd", big ? 1 : 0, 3);
                Dates();
                w.U32(id); w.U32(0);
                Long(total);
                w.Zero(8); w.U16(0); w.U16(picture ? 0 : 1);      // layer, and which tracks are alternatives
                w.U16(picture ? 0 : 0x100); w.U16(0);
                if (picture) w.Bytes(lane.Like.Matrix);
                else foreach (var v in (uint[])[0x10000, 0, 0, 0, 0x10000, 0, 0, 0, 0x40000000]) w.U32(v);
                var (width, height) = picture ? lane.Like.Stored : (0, 0);
                w.U32((uint)Math.Round(width * lane.Like.PixelAspect) << 16); w.U32((uint)height << 16);
                w.Close();

                w.Open("edts");
                w.Open("elst", big ? 1 : 0);
                w.U32(lane.Edits.Count);
                foreach (var (length, media) in lane.Edits)
                {
                    Long(length);
                    if (big) w.I64(media); else w.I32((int)media);
                    w.U32(0x10000);
                }
                w.Close();
                w.Close();

                w.Open("mdia");
                w.Open("mdhd", big ? 1 : 0);
                Dates();
                w.U32(lane.Timescale);
                Long(lane.End);
                w.U16(0x55C4); w.U16(0);        // no particular language
                w.Close();
                w.Open("hdlr", 0);
                w.U32(0); w.Text(picture ? "vide" : "soun"); w.Zero(12); w.Text(picture ? "Video\0" : "Sound\0");
                w.Close();
                w.Open("minf");
                if (picture) { w.Open("vmhd", 0, 1); w.Zero(8); w.Close(); } else { w.Open("smhd", 0); w.Zero(4); w.Close(); }
                w.Open("dinf"); w.Open("dref", 0); w.U32(1); w.Open("url ", 0, 1); w.Close(); w.Close(); w.Close();
                Table(lane, picture);
                w.Close();
                w.Close();
                w.Close();
            }

            void Table(Lane lane, bool picture)
            {
                var packets = lane.Packets;
                w.Open("stbl");
                w.Open("stsd", 0);
                w.U32(lane.Entries.Count);
                foreach (var e in lane.Entries) w.Bytes(e);
                w.Close();

                // The time to the next picture, not the picture's own length: that is what the format stores.
                w.Open("stts", 0);
                Runs(i => (int)((i + 1 < packets.Count ? packets[i + 1].Decoded : Math.Max(lane.End, packets[i].Decoded + 1)) - packets[i].Decoded));
                w.Close();
                if (picture && packets.Exists(p => p.Shown != p.Decoded)) { w.Open("ctts", 0); Runs(i => (int)(packets[i].Shown - packets[i].Decoded)); w.Close(); }
                if (picture && packets.Exists(p => !p.Key))
                {
                    w.Open("stss", 0);
                    w.U32(packets.Count(p => p.Key));
                    for (var i = 0; i < packets.Count; i++) if (packets[i].Key) w.U32(i + 1);
                    w.Close();
                }

                var mine = chunks.Where(c => c.Lane == lane).ToList();
                w.Open("stsc", 0);
                var runs = new List<(int First, int Count, int Entry)>();
                for (var i = 0; i < mine.Count; i++)
                {
                    var run = (First: i + 1, mine[i].Count, packets[mine[i].First].Entry);
                    if (runs.Count == 0 || runs[^1].Count != run.Count || runs[^1].Entry != run.Entry) runs.Add(run);
                }
                w.U32(runs.Count);
                foreach (var (first, count, entry) in runs) { w.U32(first); w.U32(count); w.U32(entry + 1); }
                w.Close();

                w.Open("stsz", 0);
                w.U32(0); w.U32(packets.Count);
                foreach (var p in packets) w.U32(Size(p));
                w.Close();

                w.Open(wide ? "co64" : "stco", 0);
                w.U32(mine.Count);
                var at = data;
                foreach (var c in chunks)
                {
                    if (c.Lane == lane) { if (wide) w.I64(at); else w.U32(at); }
                    at += Bytes(c.Lane, c.First, c.Count);
                }
                w.Close();

                if (!picture && lane.Like.Codec == "mp4a")
                {
                    // Tells players to decode one packet early after a cut, so it starts cleanly.
                    w.Open("sgpd", 1); w.Text("roll"); w.U32(2); w.U32(1); w.U16(-1); w.Close();
                    w.Open("sbgp", 0); w.Text("roll"); w.U32(1); w.U32(packets.Count); w.U32(1); w.Close();
                }
                w.Close();

                void Runs(Func<int, int> value)
                {
                    var list = new List<(int Count, int Value)>();
                    for (var i = 0; i < packets.Count; i++)
                    {
                        var v = value(i);
                        if (list.Count > 0 && list[^1].Value == v) list[^1] = (list[^1].Count + 1, v); else list.Add((1, v));
                    }
                    w.U32(list.Count);
                    foreach (var (count, v) in list) { w.U32(count); w.I32(v); }
                }
            }
        }
    }

    /// <summary>Copies ranges between files in large pieces, reading straight on wherever the source allows it.</summary>
    private sealed class Copier(SafeFileHandle target, long total, IProgress<double>? progress, CancellationToken cancel) : IDisposable
    {
        private readonly byte[] buffer = GC.AllocateUninitializedArray<byte>(4 << 20);
        private readonly Dictionary<string, SafeFileHandle> sources = [];
        private int filled;
        private long written, copied;
        // The range waiting to be read, grown for as long as the next one follows on.
        private string? file;
        private long from, length;

        public void Put(ReadOnlySpan<byte> bytes)
        {
            Pull();
            while (bytes.Length > 0)
            {
                if (filled == buffer.Length) Flush();
                var n = Math.Min(bytes.Length, buffer.Length - filled);
                bytes[..n].CopyTo(buffer.AsSpan(filled));
                filled += n;
                bytes = bytes[n..];
            }
        }

        public void Copy(string source, long at, int size)
        {
            if (source == file && at == from + length) { length += size; return; }
            Pull();
            (file, from, length) = (source, at, size);
        }

        private void Pull()
        {
            if (file is null || length == 0) return;
            if (!sources.TryGetValue(file, out var source))
                sources[file] = source = File.OpenHandle(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            while (length > 0)
            {
                if (filled == buffer.Length) Flush();
                var n = RandomAccess.Read(source, buffer.AsSpan(filled, (int)Math.Min(length, buffer.Length - filled)), from);
                if (n == 0) throw new EditorException($"“{Path.GetFileName(file)}” ended sooner than expected.");
                filled += n; from += n; length -= n; copied += n;
            }
        }

        private void Flush()
        {
            cancel.ThrowIfCancellationRequested();
            RandomAccess.Write(target, buffer.AsSpan(0, filled), written);
            written += filled;
            filled = 0;
            progress?.Report(total == 0 ? 1 : Math.Min(1, copied / (double)total));
        }

        public void Finish() { Pull(); Flush(); }
        public void Dispose() { foreach (var s in sources.Values) s.Dispose(); }
    }
}
