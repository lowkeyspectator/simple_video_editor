using System.Text;
using Microsoft.Win32.SafeHandles;

namespace SimpleVideoEditor.Mp4;

/// <summary>Writes a plan to an MP4 file: first the index, then the pictures and sounds themselves.</summary>
internal sealed class Output(Plan plan)
{
    public void Write(string path, IProgress<double>? progress, CancellationToken cancel)
    {
        var data = plan.Chunks.Sum(Bytes);
        var type = FileType();
        var wide = data > uint.MaxValue - 64_000_000L;
        // The index goes first, so the video can start before all of it has been downloaded. Its size doesn't
        // depend on the positions in it, so it is built once to measure and once to keep.
        var start = type.Length + Index(0, wide).Length + 16;
        var index = Index(start, wide);

        using var target = File.OpenHandle(path, FileMode.Create, FileAccess.Write, FileShare.None, FileOptions.None, start + data);
        using var copier = new Copier(target, data, progress, cancel);
        copier.Put(type);
        copier.Put(index);
        var w = new BoxWriter();
        w.U32(1); w.Text("mdat"); w.I64(data + 16);
        copier.Put(w.Done());
        foreach (var (lane, first, count) in plan.Chunks)
            for (var i = first; i < first + count; i++)
            {
                var p = lane.Packets[i];
                if (p.Lead is not null) copier.Put(p.Lead);
                if (p.File is null) continue;
                var done = 0;
                foreach (var (at, length, made) in p.Changes ?? [])
                {
                    copier.Copy(p.File, p.From + done, at - done);
                    copier.Put(made);
                    done = at + length;
                }
                copier.Copy(p.File, p.From + done, p.Length - done);
            }
        copier.Finish();
    }

    private static long Bytes((Lane Lane, int First, int Count) chunk)
    {
        long n = 0;
        for (var i = chunk.First; i < chunk.First + chunk.Count; i++) n += chunk.Lane.Packets[i].Size;
        return n;
    }

    private byte[] FileType()
    {
        var w = new BoxWriter();
        w.Open("ftyp");
        w.Text("isom"); w.U32(512); w.Text("isomiso2mp41");
        if (plan.Video.Entries.Exists(e => Encoding.Latin1.GetString(e, 4, 4).StartsWith("avc", StringComparison.Ordinal))) w.Text("avc1");
        w.Close();
        return w.Done();
    }

    // MARK: The index

    private readonly BoxWriter w = new();
    private bool big;       // times that need more than 32 bits
    private long now;

    private byte[] Index(long data, bool wide)
    {
        w.Clear();
        var (video, sound) = (plan.Video, plan.Sound);
        var total = Math.Max(video.End, sound is null ? 0 : Length(sound));
        big = Math.Max(total, sound?.End ?? 0) > int.MaxValue;
        if (now == 0) now = (long)(DateTime.UtcNow - new DateTime(1904, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds;

        w.Open("moov");
        w.Open("mvhd", big ? 1 : 0);
        Dates();
        w.U32(video.Timescale);
        Long(total);
        w.U32(0x10000); w.U16(0x100); w.Zero(10);
        Upright();
        w.Zero(24);
        w.U32(sound is null ? 2 : 3);
        w.Close();
        Track(video, 1, data, wide);
        if (sound is not null) Track(sound, 2, data, wide);
        w.Close();
        return w.Done();
    }

    /// <summary>In the movie's units, which are the picture's.</summary>
    private long Length(Lane lane) => lane == plan.Video ? lane.End : (long)Math.Round(lane.End * (double)plan.Video.Timescale / lane.Timescale);
    private void Long(long v) { if (big) w.I64(v); else w.U32(v); }
    private void Dates() { Long(now); Long(now); }
    private void Upright() { foreach (var v in (uint[])[0x10000, 0, 0, 0, 0x10000, 0, 0, 0, 0x40000000]) w.U32(v); }

    private void Track(Lane lane, uint id, long data, bool wide)
    {
        var picture = lane == plan.Video;
        w.Open("trak");
        w.Open("tkhd", big ? 1 : 0, 3);
        Dates();
        w.U32(id); w.U32(0);
        Long(Length(lane));
        w.Zero(8); w.U16(0); w.U16(picture ? 0 : 1);      // layer, and which tracks are alternatives
        w.U16(picture ? 0 : 0x100); w.U16(0);
        if (picture) w.Bytes(lane.Like.Matrix); else Upright();
        var (width, height) = picture ? lane.Like.Stored : (0, 0);
        w.U32((uint)Math.Round(width * lane.Like.PixelAspect) << 16); w.U32((uint)height << 16);
        w.Close();

        if (!picture)
        {
            // Plays all of it from the start. Without this, Apple's players guess how much of the sound to skip.
            w.Open("edts"); w.Open("elst", big ? 1 : 0); w.U32(1);
            Long(Length(lane)); Long(0); w.U32(0x10000);
            w.Close(); w.Close();
        }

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
        Table(lane, picture, data, wide);
        w.Close();
        w.Close();
        w.Close();
    }

    private void Table(Lane lane, bool picture, long data, bool wide)
    {
        var packets = lane.Packets;
        w.Open("stbl");
        w.Open("stsd", 0);
        w.U32(lane.Entries.Count);
        foreach (var e in lane.Entries) w.Bytes(e);
        w.Close();

        w.Open("stts", 0);
        Runs(packets.Count, i => (int)((i + 1 < packets.Count ? packets[i + 1].Decoded : Math.Max(lane.End, packets[i].Decoded + 1)) - packets[i].Decoded));
        w.Close();
        if (packets.Exists(p => p.Shown != p.Decoded)) { w.Open("ctts", 0); Runs(packets.Count, i => (int)(packets[i].Shown - packets[i].Decoded)); w.Close(); }
        if (packets.Exists(p => !p.Key))
        {
            w.Open("stss", 0);
            w.U32(packets.Count(p => p.Key));
            for (var i = 0; i < packets.Count; i++) if (packets[i].Key) w.U32(i + 1);
            w.Close();
        }

        var mine = plan.Chunks.Where(c => c.Lane == lane).ToList();
        w.Open("stsc", 0);
        var runs = new List<(int First, int Count, int Entry)>();
        for (var i = 0; i < mine.Count; i++)
        {
            var run = (First: i + 1, mine[i].Count, Entry: lane.EntryOf(packets[mine[i].First]));
            if (runs.Count == 0 || runs[^1].Count != run.Count || runs[^1].Entry != run.Entry) runs.Add(run);
        }
        w.U32(runs.Count);
        foreach (var (first, count, entry) in runs) { w.U32(first); w.U32(count); w.U32(entry + 1); }
        w.Close();

        w.Open("stsz", 0);
        w.U32(0); w.U32(packets.Count);
        foreach (var p in packets) w.U32(p.Size);
        w.Close();

        w.Open(wide ? "co64" : "stco", 0);
        w.U32(mine.Count);
        foreach (var chunk in plan.Chunks)
        {
            if (chunk.Lane == lane) { if (wide) w.I64(data); else w.U32(data); }
            data += Bytes(chunk);
        }
        w.Close();

        if (packets.Exists(p => p.Start == Picture.OpenStart))
        {
            // Some pictures are stored after such a key picture, but shown before it, and lean on the one before. Apple's
            // players can't jump to those unless the index says what sort of key picture each one is.
            var starts = packets.Select(p => p.Start).Where(s => s > 0).Distinct().Order().ToList();
            w.Open("sgpd", 1); w.Text("sync"); w.U32(1); w.U32(starts.Count); foreach (var s in starts) w.U8(s); w.Close();
            w.Open("sbgp", 0); w.Text("sync"); Runs(packets.Count, i => starts.IndexOf(packets[i].Start) + 1); w.Close();
        }
        if (lane.Like.Codec == "mp4a")
        {
            // Tells players to decode one packet early after a jump, so the sound starts cleanly.
            w.Open("sgpd", 1); w.Text("roll"); w.U32(2); w.U32(1); w.U16(-1); w.Close();
            w.Open("sbgp", 0); w.Text("roll"); w.U32(1); w.U32(packets.Count); w.U32(1); w.Close();
        }
        w.Close();
    }

    /// <summary>Tables repeat the same number a lot, so they store how often it comes in a row.</summary>
    private void Runs(int count, Func<int, int> value)
    {
        var list = new List<(int Count, int Value)>();
        for (var i = 0; i < count; i++)
        {
            var v = value(i);
            if (list.Count > 0 && list[^1].Value == v) list[^1] = (list[^1].Count + 1, v); else list.Add((1, v));
        }
        w.U32(list.Count);
        foreach (var (n, v) in list) { w.U32(n); w.I32(v); }
    }
}

/// <summary>Copies ranges between files in large pieces, reading straight on wherever the source allows it.</summary>
internal sealed class Copier(SafeFileHandle target, long total, IProgress<double>? progress, CancellationToken cancel) : IDisposable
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
