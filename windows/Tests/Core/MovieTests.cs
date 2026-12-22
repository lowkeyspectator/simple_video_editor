using System.Buffers.Binary;
using System.Diagnostics;
using System.Text;
using SimpleVideoEditor.Mp4;

namespace SimpleVideoEditor.Tests;

public class MovieTests
{
    [Theory, InlineData("x264.mp4"), InlineData("fast60.mp4"), InlineData("trimmed.mp4"), InlineData("opengop.mp4"), InlineData("fragmented.mp4"), InlineData("rotated.mp4"), InlineData("uneven.mp4"), InlineData("hevc.mp4")]
    public void WhatIsKeptOfAnIndexSaysTheSame(string name)
    {
        var movie = Movie.Read(Samples.Get(name));
        var info = MediaInfo.From(movie)!;
        Movie light = info.Movie!;
        Track all = movie.Video!, some = light.Video!;
        Assert.False(light.Whole);
        Assert.True(some.Count <= Math.Max(400, all.Count / 2));

        var (times, keys) = all.ShownTimes();
        Assert.Equal(keys, some.KeyTimes());
        Assert.Throws<InvalidOperationException>(() => some.ShownTimes());
        Assert.Equal((all.Duration, all.Rate, all.Rotation, all.Shown, all.Codec, all.Cuts), (some.Duration, some.Rate, some.Rotation, some.Shown, some.Codec, some.Cuts));
        Assert.Equal(all.Note, some.Note);
        Assert.Equal(Splicer.Obstacle(movie, movie, movie), Splicer.Obstacle(movie, light, light));
        Assert.Equal(Splicer.Obstacle(movie, movie, movie), Splicer.Obstacle(light, movie, movie));

        // What a trimmed video hides before its beginning is needed to get there.
        var start = all.Timeline[0].Media;
        long[] Before(Track t) => [.. Enumerable.Range(0, t.Count).Select(t.ShownAt).Where(at => at < start)];
        Assert.Equal(Before(all), Before(some));
        Assert.Contains(Enumerable.Range(0, some.Count), i => some.IsKey(i) && some.ShownAt(i) >= start);

        Assert.Equal(times.Length, info.Frames.Count);
        for (var i = 0; i < times.Length; i++) Assert.Equal(times[i], info.Frames.At(i), 1.1e-5);
    }

    [Fact]
    public void ReadsTheColourNote()
    {
        var phone = Movie.Read(Samples.Other("android-hevc-open-gop.mp4"));
        Assert.Equal<(int, int, int, bool)?>((1, 1, 1, false), phone.Video!.Note);
        Assert.Equal(phone.Video.Note, MediaInfo.From(phone)!.Movie!.Video!.Note);

        var entry = Movie.Read(Samples.Get("x264.mp4")).Video!.Entries[0];
        Assert.Null(Picture.Note(entry));
        Assert.Equal<(int, int, int, bool)?>((9, 18, 9, false), Picture.Note(With("nclx", 9, 18, 9, 0)));
        Assert.Equal<(int, int, int, bool)?>((5, 6, 6, true), Picture.Note(With("nclx", 5, 6, 6, 0x80)));
        // The older kind has no last byte, so its range isn't full. The newer one without it was cut short, and counts as none.
        Assert.Equal<(int, int, int, bool)?>((6, 1, 5, false), Picture.Note(With("nclc", 6, 1, 5)));
        Assert.Null(Picture.Note(With("nclx", 6, 1, 5)));

        byte[] With(string kind, int primaries, int curve, int matrix, byte? range = null)
        {
            var w = new BoxWriter();
            w.Open(Encoding.Latin1.GetString(entry, 4, 4));
            w.Bytes(entry.AsSpan(8, 78));
            w.Open("colr"); w.Text(kind); w.U16(primaries); w.U16(curve); w.U16(matrix);
            if (range is { } last) w.U8(last);
            w.Close();
            w.Close();
            return w.Done();
        }
    }

    [Theory, InlineData("x264.mp4", 20), InlineData("early.mp4", 13.9), InlineData("fragmented.mp4", 20), InlineData("camera.mov", 20), InlineData("silent.mp4", 0)]
    public void KnowsWhereTheSoundEnds(string name, double end) =>
        Assert.InRange(MediaInfo.From(Movie.Read(Samples.Get(name)))!.SoundEnd, end - 0.05, end + 0.15);

    /// <summary>Windows plays such a video in an odd way, so nobody knows when it is at the end, unless there is a plain copy.</summary>
    [Fact]
    public void DoesNotGuessWhereSoundFromSeveralPartsEnds()
    {
        var info = MediaInfo.From(Movie.Read(Samples.Other("apple-original.mp4")))!;
        Assert.True(info.Movie!.Sound!.Timeline.Length > 1);
        Assert.Equal(0, info.SoundEnd);
        Assert.Equal(info.Duration, (info with { Playable = "copy.mp4" }).SoundEnd, 0.1);
    }

    [Fact]
    public void JoiningNeverTrustsAnIndexWithGaps()
    {
        var file = Samples.Get("fast60.mp4");
        var light = MediaInfo.From(Movie.Read(file))!.Movie!;
        string one = Samples.Output("read-light.mp4"), two = Samples.Output("read-whole.mp4");
        Splicer.Join([new(file, 7.3, 9.1)], one, read: _ => light);
        Splicer.Join([new(file, 7.3, 9.1)], two);
        Assert.Equal(new FileInfo(two).Length, new FileInfo(one).Length);
        Assert.Equal(Samples.Seen(two), Samples.Seen(one));
    }

    [Theory]
    [InlineData("x264.mp4", "stts", 8), InlineData("x264.mp4", "ctts", 8), InlineData("x264.mp4", "stsc", 8), InlineData("x264.mp4", "stsz", 12), InlineData("x264.mp4", "stco", 8), InlineData("x264.mp4", "stss", 8)]
    [InlineData("trimmed.mp4", "elst", 8), InlineData("fragmented.mp4", "trun", 8)]
    public void ATableThatClaimsBillionsIsRefusedAtOnce(string name, string table, int count)
    {
        var data = File.ReadAllBytes(Samples.Get(name));
        var at = data.AsSpan().IndexOf(Encoding.Latin1.GetBytes(table));
        Assert.True(at > 0);
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(at + count), 0x7FFFFFF0);
        Damaged(data, movie => Assert.Null(movie));
    }

    [Fact]
    public void SamplesThatWouldNotFitIntoTheFileAreIgnored()
    {
        var data = File.ReadAllBytes(Samples.Get("x264.mp4"));
        var at = data.AsSpan().IndexOf("stsz"u8);
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(at + 8), 1000);       // all of the same size
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(at + 12), uint.MaxValue);
        Damaged(data, movie => Assert.True(movie is null || movie.Video!.Count <= data.Length / 1000));
    }

    private static void Damaged(byte[] data, Action<Movie?> check)
    {
        var file = Path.GetTempFileName();
        try
        {
            File.WriteAllBytes(file, data);
            var clock = Stopwatch.StartNew();
            var movie = Movie.TryRead(file);
            Assert.True(clock.ElapsedMilliseconds < 3000, $"{clock.ElapsedMilliseconds} ms");
            check(movie);
        }
        finally { File.Delete(file); }
    }
}
