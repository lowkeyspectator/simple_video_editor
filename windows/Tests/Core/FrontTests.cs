using System.Buffers.Binary;
using System.Diagnostics;
using SimpleVideoEditor.Mp4;

namespace SimpleVideoEditor.Tests;

/// <summary>With the other index in front of it, a file has to have the same pictures at the same times.</summary>
public class FrontTests
{
    [Theory, InlineData("x264.mp4"), InlineData("x264.mov"), InlineData("camera.mov"), InlineData("trimmed.mp4"), InlineData("late.mp4"), InlineData("opengop.mp4"), InlineData("hevc.mp4"), InlineData("hdr.mp4"), InlineData("rotated.mp4"),
        InlineData("uneven.mp4"), InlineData("fast60.mp4"), InlineData("ntsc.mp4"), InlineData("av1.mp4"), InlineData("macreel.mp4"), InlineData("silent.mp4")]
    public void HasTheSamePictures(string name) => Compare(Samples.Get(name), Path.GetFileNameWithoutExtension(name));

    [Theory, InlineData("apple-original.mp4"), InlineData("apple-hevc.mp4"), InlineData("android-hevc-open-gop.mp4")]
    public void HasTheSamePicturesOfOtherSystems(string name) => Compare(Samples.Other(name), Path.GetFileNameWithoutExtension(name));

    /// <summary>A video whose second part has settings of its own in the index. Our own joins never need that, but others' do.</summary>
    [Fact]
    public void KeepsTheSettingsOfEachPart()
    {
        var data = File.ReadAllBytes(Samples.Get("x264.mp4"));
        var (_, from, to) = Box.In(data, 0, data.Length).First(b => b.Type == "moov");
        var w = new BoxWriter();
        w.Open("moov");
        Copy(from, to, false);
        w.Close();
        // The old index becomes empty space, so that nothing moves.
        "free"u8.CopyTo(data.AsSpan(from - 4));
        var file = Samples.Output("two-settings.mp4");
        File.WriteAllBytes(file, [.. data, .. w.Done()]);
        var entries = Movie.Read(file).Video!.EntryOf!;
        Assert.Equal([0, 1], entries.Distinct().Select(e => (int)e));
        Compare(file, "two-settings");
        File.Delete(file);

        void Copy(int start, int end, bool pictures)
        {
            foreach (var (type, s, e) in Box.In(data, start, end))
            {
                w.Open(type);
                if (type == "trak") Copy(s, e, data.AsSpan(s, e - s).IndexOf("vmhd"u8) > 0);
                else if (type is "mdia" or "minf" or "stbl") Copy(s, e, pictures);
                else if (pictures && type == "stsd") { w.U32(0); w.U32(2); w.Bytes(data.AsSpan(s + 8, e - s - 8)); w.Bytes(data.AsSpan(s + 8, e - s - 8)); }
                else if (pictures && type == "stsc")
                {
                    var rows = Enumerable.Range(0, (e - s - 8) / 12).Select(i => (First: Box.U32(data, s + 8 + 12 * i), Count: Box.U32(data, s + 12 + 12 * i))).ToList();
                    const uint second = 50;
                    var before = rows.FindAll(r => r.First < second);
                    var after = rows.FindAll(r => r.First > second);
                    w.U32(0); w.U32(rows.Count(r => r.First != second) + 1);
                    foreach (var (first, count) in before) { w.U32(first); w.U32(count); w.U32(1); }
                    w.U32(second); w.U32(rows.Last(r => r.First <= second).Count); w.U32(2);
                    foreach (var (first, count) in after) { w.U32(first); w.U32(count); w.U32(2); }
                }
                else w.Bytes(data.AsSpan(s, e - s));
                w.Close();
            }
        }
    }

    private static void Compare(string file, string name)
    {
        var front = Front.Of(file, 0, 0)!;
        var made = Samples.Output($"front-{name}.mp4");
        File.WriteAllBytes(made, [.. front, .. File.ReadAllBytes(file)]);
        Assert.Equal(Packets(file), Packets(made));
        Movie before = Movie.Read(file), after = Movie.Read(made);
        Assert.Null(after.Sound);
        var (left, right) = (before.Video!, after.Video!);
        Assert.Equal(left.Times, right.Times);
        Assert.Equal(left.Shifts, right.Shifts);
        Assert.Equal(left.Sizes, right.Sizes);
        Assert.Equal(Enumerable.Range(0, left.Count).Select(left.IsKey).ToArray(), Enumerable.Range(0, right.Count).Select(right.IsKey).ToArray());
        Assert.Equal(left.Offsets.Select(o => o + front.Length), right.Offsets);
        Assert.Equal(left.EntryOf, right.EntryOf);
        Assert.Equal((left.Rotation, left.Shown, left.Codec), (right.Rotation, right.Shown, right.Codec));
        // No edit list, so the one part starts at the first picture.
        Assert.Equal(Enumerable.Range(0, right.Count).Min(right.ShownAt), Assert.Single(right.Timeline).Media);
        Assert.DoesNotContain("edts", Kinds(front));
        Assert.DoesNotContain("tref", Kinds(front));
        File.Delete(made);
    }

    private static string Packets(string file) =>
        Samples.Text(Samples.Run("ffprobe", "-v", "error", "-ignore_editlist", "1", "-select_streams", "v", "-show_data_hash", "md5", "-show_entries", "packet=pts_time,dts_time,duration_time,size,flags,data_hash", "-of", "csv=p=0", file));

    /// <summary>macreel, trimmed and x264 already have an edit list. A reference to another track is put in by hand.</summary>
    [Fact]
    public void LeavesOutEditListsAndTrackReferences()
    {
        foreach (var name in new[] { "macreel.mp4", "trimmed.mp4", "x264.mp4" })
            Assert.Contains("edts", Kinds(File.ReadAllBytes(Samples.Get(name))));
        var data = File.ReadAllBytes(Samples.Get("x264.mp4"));
        var (_, from, to) = Box.In(data, 0, data.Length).First(b => b.Type == "moov");
        var w = new BoxWriter();
        w.Open("moov");
        Copy(from, to);
        w.Close();
        "free"u8.CopyTo(data.AsSpan(from - 4));
        var file = Samples.Output("with-tref.mp4");
        File.WriteAllBytes(file, [.. data, .. w.Done()]);
        try
        {
            Assert.Contains("tref", Kinds(File.ReadAllBytes(file)));
            var front = Front.Of(file, 0, 0)!;
            Assert.DoesNotContain("tref", Kinds(front));
            Assert.DoesNotContain("edts", Kinds(front));
        }
        finally { File.Delete(file); }

        void Copy(int start, int end)
        {
            foreach (var (type, s, e) in Box.In(data, start, end))
            {
                w.Open(type);
                if (type == "trak") { w.Open("tref"); w.Open("cdsc"); w.U32(2); w.Close(); w.Close(); Copy(s, e); }
                else w.Bytes(data.AsSpan(s, e - s));
                w.Close();
            }
        }
    }

    [Theory, InlineData("x264.mp4", 1000, 10_000, false), InlineData("x264.mp4", 1000, 300, true), InlineData("fast60.mp4", 1000, 10_000, false), InlineData("fast60.mp4", 100, 10_000, true),
        InlineData("trimmed.mp4", 1000, 10_000, true), InlineData("late.mp4", 1000, 10_000, false), InlineData("fragmented.mp4", 0, 0, false), InlineData("x264.mkv", 0, 0, false)]
    public void HelpsForALongListOrHiddenPictures(string name, int pictures, int others, bool helps) => Assert.Equal(helps, Front.Of(Samples.Get(name), pictures, others) is not null);

    [Fact]
    public void LengthsCoverEveryPicture()
    {
        var movie = Movie.Read(Samples.Get("trimmed.mp4"));
        var track = movie.Video!;
        long end = 0;
        for (var i = 0; i < track.Count; i++) end = Math.Max(end, track.ShownAt(i) + track.Times[i + 1] - track.Times[i]);
        var units = (long)Math.Ceiling(end * (double)movie.Timescale / track.Timescale);
        var front = Front.Of(movie.Path, 0, 0)!;
        long mvhd = BoxLength(front, "mvhd"), tkhd = BoxLength(front, "tkhd");
        Assert.True(mvhd >= units && tkhd >= units, $"mvhd {mvhd}, tkhd {tkhd}, pictures end at {units}");
    }

    /// <summary>An odd index must not make a video unreadable, and one try must not take long. The number in a failure is the try.</summary>
    [Fact]
    public void KeepsAVideoWithAnOddIndex()
    {
        var source = File.ReadAllBytes(Samples.Get("x264.mp4"));
        var moov = Box.In(source, 0, source.Length).First(b => b.Type == "moov");
        int from = moov.Start - (moov.Start >= 16 && Box.U32(source, moov.Start - 16) == 1 ? 16 : 8), to = moov.End;
        var random = new Random(1);
        string file = Samples.Output("odd-index.mp4"), joined = Samples.Output("odd-index-front.mp4");
        try
        {
            for (var n = 0; n < 400; n++)
            {
                var clock = Stopwatch.StartNew();
                var copy = (byte[])source.Clone();
                for (var c = 0; c < random.Next(1, 5); c++)
                    if (random.Next(6) == 0) copy[random.Next(from, to)] = (byte)random.Next(256);
                    else BinaryPrimitives.WriteUInt32BigEndian(copy.AsSpan(random.Next(from, to - 3)), random.Next(5) switch { 0 => 0u, 1 => 1u, 2 => 0x7FFFFFFFu, 3 => 0x80000000u, _ => 0xFFFFFFFFu });
                File.WriteAllBytes(file, copy);
                string? problem = null;
                try { problem = Check(copy); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or IndexOutOfRangeException or ArgumentException or OverflowException or OutOfMemoryException) { }
                catch (Exception e) { problem = $"{e.GetType().Name}: {e.Message}"; }
                Assert.True(problem is null && clock.Elapsed.TotalSeconds < 2, $"#{n} {problem ?? $"{clock.Elapsed.TotalSeconds:0.00} s"}");
            }
        }
        finally { File.Delete(file); File.Delete(joined); }

        string? Check(byte[] copy)
        {
            if (Front.Of(file, 0, 0) is not { } index) return null;
            File.WriteAllBytes(joined, [.. index, .. copy]);
            if (Movie.TryRead(joined)?.Video is not { } after || Movie.TryRead(file)?.Video is not { } before) return null;
            return before.Offsets.Length == after.Offsets.Length && Enumerable.Range(0, before.Offsets.Length).All(i => after.Offsets[i] == before.Offsets[i] + index.Length) ? null : "the places differ";
        }
    }

    private static List<string> Kinds(byte[] data)
    {
        var found = new List<string>();
        void Walk(int from, int to)
        {
            foreach (var (type, start, end) in Box.In(data, from, to))
            {
                found.Add(type);
                if (type is "moov" or "trak" or "edts" or "tref" or "mdia" or "minf" or "stbl" or "udta" or "mvex") Walk(start, end);
            }
        }
        Walk(0, data.Length);
        return found;
    }

    private static long BoxLength(byte[] data, string name)
    {
        long found = -1;
        void Walk(int from, int to)
        {
            foreach (var (type, start, end) in Box.In(data, from, to))
                if (type == name)
                {
                    var wide = data[start] == 1;
                    var at = (name == "mvhd" ? 16 : 20) + (wide ? 8 : 0);
                    found = wide ? Box.I64(data, start + at) : Box.U32(data, start + at);
                }
                else if (type is "moov" or "trak") Walk(start, end);
        }
        Walk(0, data.Length);
        return found;
    }
}
