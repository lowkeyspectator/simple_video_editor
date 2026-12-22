using System.Globalization;
using SimpleVideoEditor.Mp4;

namespace SimpleVideoEditor.Tests;

/// <summary>Joins real videos without re-encoding, then checks every picture and beep of the result with ffmpeg.</summary>
public class JoinTests(ITestOutputHelper log)
{
    // Three ranges out of order, cut between key pictures, and never inside a beep.
    private static readonly (double, double)[] Usual = [(3.5, 5), (10.2, 12.2), (7.1, 8)];

    [Theory]
    [InlineData("count30.mp4")]
    [InlineData("x264.mp4")]
    [InlineData("x264.mov")]
    [InlineData("fragmented.mp4")]
    [InlineData("trimmed.mp4")]
    [InlineData("late.mp4")]
    [InlineData("silent.mp4")]
    [InlineData("long.mp4")]
    [InlineData("hevc.mp4")]
    [InlineData("hevc-open.mp4")]
    [InlineData("hdr.mp4")]
    [InlineData("rotated.mp4")]
    [InlineData("tall.mp4")]
    [InlineData("uneven.mp4")]
    [InlineData("ntsc.mp4")]
    [InlineData("mono44.mp4")]
    [InlineData("surround.mp4")]
    [InlineData("av1.mp4", 1.2, 2.5, 4.1, 5.9, 0.0, 1.5)]
    [InlineData("fast60.mp4", 3.5, 5.0, 7.2, 9.2, 1.1, 2.0)]
    public void JoinsOneRecording(string name, params double[] ranges)
    {
        var cuts = ranges.Length == 0 ? Usual : [.. ranges.Chunk(2).Select(r => (r[0], r[1]))];
        Check(name, [.. cuts.Select(c => new Cut(Samples.Get(name), c.Item1, c.Item2))]);
    }

    [Fact]
    public void JoinsRecordingsFromDifferentEncoders() => Check("mixed.mp4",
        [new(Samples.Get("x264.mp4"), 3.5, 5), new(Samples.Get("count30.mp4"), 10.2, 12.2), new(Samples.Get("x264.mp4"), 7.1, 8), new(Samples.Get("count30nob.mp4"), 1.1, 3)]);

    [Fact]
    public void FillsClipsWithoutSoundWithSilence() => Check("quiet.mp4",
        [new(Samples.Get("silent.mp4"), 3.5, 5), new(Samples.Get("x264.mp4"), 10.2, 12.2), new(Samples.Get("silent.mp4"), 7.1, 8), new(Samples.Get("x264.mp4"), 1.1, 3)]);

    [Fact]
    public void JoinsWhatIsAlreadyJoined()
    {
        var once = Samples.Output("once.mp4");
        Splicer.Join([.. Usual.Select(c => new Cut(Samples.Get("x264.mp4"), c.Item1, c.Item2))], once);
        // Across both cuts of the first joining, and from inside each clip.
        Check("twice.mp4", [new(once, 0.3, 4.1), new(once, 2.6, 3.4), new(once, 0, 1.5)]);
    }

    [Fact]
    public void JoinsAVideoMadeByTheMacApp() => Check("from-mac.mp4", [new(Samples.Get("macreel.mp4"), 0, 4.5)],
        [.. Expected(Samples.Get("count30.mp4"), 3.5, 5, 0), .. Expected(Samples.Get("count30.mp4"), 10.2, 12.2, 1.5), .. Expected(Samples.Get("count30.mp4"), 7, 8, 3.5)], [0.5, 2.3, 3.3, 3.5]);

    [Fact]
    public void ManyShortClipsStayInStep()
    {
        var random = new Random(7);
        var cuts = new List<Cut>();
        for (var i = 0; i < 60; i++)
        {
            var frame = random.Next(0, 570);
            cuts.Add(new(Samples.Get(i % 3 == 0 ? "count30.mp4" : "x264.mp4"), frame / 30.0, (frame + random.Next(1, 30)) / 30.0));
        }
        Check("many.mp4", cuts, beeps: []);
        // The end is where a sound that drifts would be furthest off.
        cuts.Add(new(Samples.Get("x264.mp4"), 4.5, 5.5));
        var file = Samples.Output("many-then-beep.mp4");
        Splicer.Join(cuts, file);
        var beep = cuts.Take(60).Sum(c => c.End - c.Start) + 0.5;
        Assert.InRange(Samples.Beeps(file)[^1], beep - 0.013, beep + 0.013);
    }

    [Fact]
    public void ClipsThatFollowOnNeedNoCut()
    {
        var file = Samples.Get("x264.mp4");
        string whole = Samples.Output("whole.mp4"), split = Samples.Output("split.mp4");
        Splicer.Join([new(file, 3.5, 7)], whole);
        Splicer.Join([new(file, 3.5, 5), new(file, 5, 7)], split);
        Assert.Equal(new FileInfo(whole).Length, new FileInfo(split).Length);
    }

    [Fact]
    public void RefusesWhatWouldGoWrong()
    {
        string? Why(string first, string other) => Splicer.Obstacle(Movie.Read(Samples.Get(first)), Movie.Read(Samples.Get(other)), Movie.Read(Samples.Get(first)));
        Assert.Null(Why("x264.mp4", "count30.mp4"));
        Assert.Null(Why("x264.mp4", "silent.mp4"));
        Assert.Equal("a different size", Why("x264.mp4", "cheers.mp4"));
        Assert.Equal("a different video format", Why("x264.mp4", "hevc.mp4"));
        Assert.Equal("different colours", Why("hevc.mp4", "hdr.mp4"));
        Assert.Equal("a different sound format", Why("x264.mp4", "mono44.mp4"));
        Assert.Equal("a different rotation", Why("x264.mp4", "rotated.mp4"));
        Assert.Equal("no sound", Why("surround.mp4", "silent.mp4"));
        // Its key pictures lean on earlier footage, and there may be none to start from for minutes.
        Assert.Equal("a video format that can't be copied as it is", Why("x264.mp4", "opengop.mp4"));
    }

    [Fact]
    public void CleanStartsNeedNothingHidden()
    {
        var movie = Movie.Read(Samples.Get("x264.mp4"));
        var from = Splicer.CleanStart(movie, 5.3);
        Assert.Equal(4, from, 6);
        var file = Samples.Output("clean.mp4");
        Splicer.Join([new(movie.Path, from, 9)], file);
        Assert.Equal(Samples.Seen(file).Count, Samples.Pictures(file).TakeWhile(p => p.Number < 270).Count());
    }

    /// <summary>What a range of a recording should look like at a place in the new video.</summary>
    private static IEnumerable<(double Time, int Number)> Expected(string file, double from, double to, double at)
    {
        var seen = Samples.Seen(file);
        for (var i = 0; i < seen.Count; i++)
        {
            var (time, number) = seen[i];
            if (time >= to - 0.001) yield break;
            if (time > from + 0.001 || (time <= from + 0.001 && (i + 1 == seen.Count || seen[i + 1].Time > from + 0.001))) yield return (at + Math.Max(0, time - from), number);
        }
    }

    private void Check(string name, IReadOnlyList<Cut> cuts, IReadOnlyList<(double Time, int Number)>? pictures = null, double[]? beeps = null)
    {
        double at = 0;
        var expected = new List<(double Time, int Number)>();
        var beats = new List<double>();
        var known = new Dictionary<string, List<double>>();
        foreach (var (file, start, end) in cuts)
        {
            if (pictures is null) expected.AddRange(Expected(file, start, end, at));
            // The recording's own timeline: ffmpeg gives its sound without the part the file says to skip.
            if (beeps is null && Movie.Read(file).Sound is { } sound)
            {
                if (!known.TryGetValue(file, out var list)) known[file] = list = [.. Samples.Beeps(file).Select(b => b + SoundStart(file))];
                beats.AddRange(list.Where(b => b >= start + 0.01 && b < end - 0.04).Select(b => at + b - start));
            }
            at += end - start;
        }
        var output = Samples.Output("joined-" + name);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        Splicer.Join(cuts, output);
        var took = clock.Elapsed.TotalMilliseconds;

        var all = Samples.Pictures(output);
        var seen = Samples.Seen(output);
        var heard = Movie.Read(output).Sound is null ? [] : Samples.Beeps(output);
        log.WriteLine($"{name}: {seen.Count} pictures and {all.Count - seen.Count} hidden ones in {took:0} ms; beeps {string.Join(' ', heard.Select(b => b.ToString("0.000", CultureInfo.InvariantCulture)))}");

        pictures ??= expected;
        Assert.Equal(pictures.Select(p => p.Number), seen.Select(p => p.Number));
        for (var i = 0; i < seen.Count; i++) Assert.InRange(seen[i].Time - pictures[i].Time, -0.0006, 0.002);
        // What we read back must agree with what was asked for, too.
        var movie = Movie.Read(output);
        Assert.Equal(at, movie.Duration, 0.002);
        Assert.Equal(seen.Count, movie.Video!.ShownTimes().All.Length);

        if (beeps is { Length: 0 }) return;
        beats = beeps is null ? beats : [.. beeps];
        Assert.Equal(beats.Count, heard.Count);
        for (var i = 0; i < beats.Count; i++) Assert.InRange(heard[i] - beats[i], -0.0165, 0.0165);
    }

    /// <summary>When the sound ffmpeg gives us begins on the video's own timeline.</summary>
    private static double SoundStart(string file) => double.Parse(
        Samples.Text(Samples.Run("ffprobe", "-v", "error", "-select_streams", "a:0", "-show_entries", "stream=start_time", "-of", "csv=p=0", file)).Trim().TrimEnd(','), CultureInfo.InvariantCulture)
        is var start && start > 0.05 ? start : 0;
}
