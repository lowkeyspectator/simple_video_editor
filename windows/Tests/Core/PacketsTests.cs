using System.Globalization;
using SimpleVideoEditor.Mp4;

namespace SimpleVideoEditor.Tests;

/// <summary>Finds every packet of sound where ffmpeg finds it, and when.</summary>
public class PacketsTests
{
    [Theory, InlineData("1210", 44100, 2), InlineData("1190", 48000, 2), InlineData("1188", 48000, 1), InlineData("11B0", 48000, 6), InlineData("1590", 8000, 2),
        // With the add-ons that guess the high notes, or both sides from one.
        InlineData("138856E5A54880", 22050, 1), InlineData("2B920800", 22050, 2), InlineData("EB8A0800", 22050, 1),
        // Eight channels, packets of 960 samples, speakers listed one by one, a rate that is spelled out, other kinds of AAC, and nothing at all.
        InlineData("11B8", 0, 0), InlineData("1214", 0, 0), InlineData("1200", 0, 0), InlineData("1780", 0, 0), InlineData("0A10", 0, 0), InlineData("F94A6000", 0, 0), InlineData("", 0, 0)]
    public void ReadsTheSettings(string settings, int rate, int channels)
    {
        (int, int)? wanted = rate == 0 ? null : (rate, channels);
        Assert.Equal(wanted, Packets.Look(Convert.FromHexString(settings)));
    }

    [Theory, InlineData("x264.mp4"), InlineData("x264.mov"), InlineData("trimmed.mp4"), InlineData("late.mp4"), InlineData("early.mp4"), InlineData("fragmented.mp4"), InlineData("mono44.mp4"), InlineData("fast60.mp4"), InlineData("cheers.mp4"), InlineData("songs/surround.m4a"), InlineData("songs/apple.m4a"), InlineData("songs/apple-he.m4a")]
    public void FindsEveryPacket(string name)
    {
        var file = Samples.Get(name);
        var packets = Packets.Of(Movie.Read(file))!;
        // Those that ffmpeg leaves out are before the beginning or after the end.
        var known = Samples.Text(Samples.Run("ffprobe", "-v", "error", "-select_streams", "a:0", "-show_entries", "packet=pts_time,size,pos", "-of", "csv=p=0", file))
            .Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.Split(',')).ToDictionary(l => long.Parse(l[2], CultureInfo.InvariantCulture), l => (At: double.Parse(l[0], CultureInfo.InvariantCulture), Size: int.Parse(l[1], CultureInfo.InvariantCulture)));
        var whole = File.ReadAllBytes(file);
        byte[] data = [];
        using var open = File.OpenHandle(file);
        Assert.Equal(packets.Count, packets.Load(open, 0, packets.Count, ref data));

        int place = 0, found = 0;
        foreach (var (at, (time, size)) in known.OrderBy(k => k.Key))
        {
            // One after another, as they are in the file.
            while (found < packets.Count && packets.At(found) < time - 0.0005) place += packets.Size(found++);
            if (found == packets.Count) { Assert.True(time > packets.At(found) - 0.0005, $"nothing at {time}"); continue; }
            Assert.Equal(time, packets.At(found), 0.0005);
            Assert.Equal(size, packets.Size(found));
            Assert.True(whole.AsSpan((int)at, size).SequenceEqual(data.AsSpan(place, size)), $"another packet at {time}");
            place += packets.Size(found++);
        }
        // It may leave out what comes before the beginning.
        var heard = known.Values.Count(k => k.At >= 0);
        Assert.InRange(Enumerable.Range(0, packets.Count).Count(i => packets.At(i) >= 0), heard - 3, heard + 3);
    }

    [Theory, InlineData("x264.mp4", 1), InlineData("x264.mp4", 7), InlineData("mono44.mp4", 200), InlineData("fragmented.mp4", 16)]
    public void ReadsTheSameInPieces(string name, int several)
    {
        var packets = Packets.Of(Movie.Read(Samples.Get(name)))!;
        using var open = File.OpenHandle(Samples.Get(name));
        byte[] all = [], some = [];
        packets.Load(open, 0, packets.Count, ref all);
        var place = 0;
        for (var i = 0; i < packets.Count; i += several)
        {
            var to = Math.Min(packets.Count, i + several);
            Assert.Equal(to, packets.Load(open, i, to, ref some));
            var length = Enumerable.Range(i, to - i).Sum(packets.Size);
            Assert.True(all.AsSpan(place, length).SequenceEqual(some.AsSpan(0, length)));
            place += length;
        }
    }

    [Theory, InlineData("x264.mp4"), InlineData("late.mp4"), InlineData("trimmed.mp4")]
    public void FindsThePacketOfAMoment(string name)
    {
        var packets = Packets.Of(Movie.Read(Samples.Get(name)))!;
        Assert.Equal(0, packets.Find(-100));
        Assert.Equal(0, packets.Find(packets.At(0) - 0.001));
        Assert.Equal(packets.Count - 1, packets.Find(100));
        for (var time = packets.At(0) + 0.0001; time < packets.At(packets.Count); time += 0.0137)
        {
            var i = packets.Find(time);
            Assert.True(packets.At(i) <= time && time < packets.At(i + 1), $"{i} at {time}");
        }
    }

    [Fact]
    public void StopsWhereAFileWasCutShort()
    {
        var file = Samples.Output("cut-short.mp4");
        Splicer.Join([new(Samples.Get("x264.mp4"), 0, 20)], file);
        var before = Movie.Read(file);
        var packets = Packets.Of(before)!;
        using (var open = File.Open(file, FileMode.Open)) open.SetLength(open.Length * 6 / 10);
        // Shortened after somebody had read its index, and before.
        byte[] data = [];
        using (var open = File.OpenHandle(file))
        {
            var last = packets.Load(open, 0, packets.Count, ref data);
            Assert.InRange(packets.At(last), 8, 16);
            Assert.Equal(last, packets.Load(open, last, packets.Count, ref data));
            Assert.Equal(last, Packets.Of(Movie.Read(file))!.Count);
        }
        File.Delete(file);
    }

    [Theory, InlineData("silent.mp4"), InlineData("surround.mp4"), InlineData("camera.mov"), InlineData("songs/lossless.m4a")]
    public void LeavesOtherSoundToWindows(string name) => Assert.Null(Packets.Of(Movie.Read(Samples.Get(name))));

    [Fact]
    public void LeavesSoundFromSeveralPartsToWindows() => Assert.Null(Packets.Of(Movie.Read(Samples.Other("apple-original.mp4"))));
}
