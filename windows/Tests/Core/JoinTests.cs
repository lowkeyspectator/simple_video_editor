using System.Globalization;
using SimpleVideoEditor.Mp4;

namespace SimpleVideoEditor.Tests;

/// <summary>What happens on a PC that can't make pictures in the recording's format.</summary>
public class HideTests(ITestOutputHelper log) : Joining(log)
{
    [Theory, MemberData(nameof(Common)), InlineData("av1.mp4")]
    public void HidesPicturesIfItMust(string name) => Check(name, Usual(name));
}

/// <summary>Joins real videos the way the app does, with ffmpeg in the place of Windows' encoder.</summary>
public class JoinTests(ITestOutputHelper log) : Joining(log)
{
    [Theory, MemberData(nameof(Common))]
    public void JoinsOneRecording(string name) => Check(name, Usual(name), remake: Samples.Remake);

    [Theory, InlineData(true), InlineData(false)]
    public void JoinsRecordingsFromDifferentEncoders(bool made) => Check("mixed.mp4",
        [new(Samples.Get("x264.mp4"), 3.5, 5), new(Samples.Get("count30.mp4"), 10.2, 12.2), new(Samples.Get("x264.mp4"), 7.1, 8), new(Samples.Get("count30nob.mp4"), 1.1, 3)], remake: With(made));

    [Theory, InlineData(true), InlineData(false)]
    public void JoinsHevcFromDifferentEncoders(bool made) => Check("mixed-hevc.mp4",
        [new(Samples.Get("hevc.mp4"), 3.5, 5), new(Samples.Get("hevc-open.mp4"), 10.2, 12.2), new(Samples.Get("hevc.mp4"), 7.1, 8)], remake: With(made));

    [Theory, InlineData(true), InlineData(false)]
    public void FillsClipsWithoutSoundWithSilence(bool made) => Check("quiet.mp4",
        [new(Samples.Get("silent.mp4"), 3.5, 5), new(Samples.Get("x264.mp4"), 10.2, 12.2), new(Samples.Get("silent.mp4"), 7.1, 8), new(Samples.Get("x264.mp4"), 1.1, 3)], remake: With(made));

    [Theory, InlineData(true), InlineData(false)]
    public void JoinsWhatIsAlreadyJoined(bool made)
    {
        var once = Samples.Output(made ? "once-made.mp4" : "once.mp4");
        Splicer.Join(Usual("x264.mp4"), once, remake: With(made));
        // Across both cuts of the first joining, and from inside each clip.
        Check("twice.mp4", [new(once, 0.3, 4.1), new(once, 2.6, 3.4), new(once, 0, 1.5)], remake: With(made), hidden: 4);
    }

    [Theory, InlineData(true), InlineData(false)]
    public void JoinsAVideoMadeByTheMacApp(bool made) => Check("from-mac.mp4", [new(Samples.Get("macreel.mp4"), 0, 4.5)],
        [.. Expected(Samples.Get("count30.mp4"), 3.5, 5, 0), .. Expected(Samples.Get("count30.mp4"), 10.2, 12.2, 1.5), .. Expected(Samples.Get("count30.mp4"), 7, 8, 3.5)], [0.5, 2.3, 3.3, 3.5], With(made), hidden: 4);

    [Fact]
    public void StartsAndEndsOnTheRightPicture()
    {
        // Both stay on screen while a video is stopped, so there not even one may be hidden.
        var file = Samples.Output("ends.mp4");
        Splicer.Join([new(Samples.Get("x264.mp4"), 4.1, 7.1)], file, remake: Samples.Remake);
        Assert.Equal(Enumerable.Range(123, 90), Samples.Pictures(file).Select(p => p.Number));
    }

    [Fact]
    public void SomethingElseThanAskedForIsNotUsed()
    {
        string wanted = Samples.Output("hidden.mp4"), file = Samples.Output("refused.mp4");
        Splicer.Join(Usual("x264.mp4"), wanted);
        foreach (var wrong in (Remake[])[(_, _, _, _) => null, (_, _, _, _) => [], (_, p, _, _) => [.. p.Select(_ => Samples.Get("x264.mp4"))], (_, p, _, _) => [.. p.Select(_ => Samples.Get("vp9.webm"))]])
        {
            Splicer.Join(Usual("x264.mp4"), file, remake: wrong);
            Assert.Equal(new FileInfo(wanted).Length, new FileInfo(file).Length);
        }
    }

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
}

/// <summary>Checks every picture and beep of a joined video with ffmpeg.</summary>
public abstract class Joining(ITestOutputHelper log)
{
    /// <summary>Three ranges out of order, cut between key pictures, and never inside a beep.</summary>
    protected static (double Start, double End)[] Ranges(string name) => name switch
    {
        "av1.mp4" => [(1.2, 2.5), (4.1, 5.9), (0, 1.5)],
        "fast60.mp4" or "big.mp4" => [(3.5, 5), (7.2, 9.2), (1.1, 2)],
        _ => [(3.5, 5), (10.2, 12.2), (7.1, 8)],
    };

    protected static Remake? With(bool made) => made ? new Remake(Samples.Remake) : null;

    protected static Cut[] Usual(string name) => [.. Ranges(name).Select(r => new Cut(Samples.Get(name), r.Start, r.End))];

    /// <summary>Those whose pictures can be made again, as the app does with Windows' help.</summary>
    public static TheoryData<string> Common => new()
    {
        "count30.mp4", "x264.mp4", "x264.mov", "fragmented.mp4", "trimmed.mp4", "late.mp4", "silent.mp4", "long.mp4", "hevc.mp4", "hevc-open.mp4", "hdr.mp4",
        "rotated.mp4", "tall.mp4", "uneven.mp4", "ntsc.mp4", "mono44.mp4", "surround.mp4", "fast60.mp4", "big.mp4",
    };

    /// <summary>What a range of a recording should look like at a place in the new video.</summary>
    protected static IEnumerable<(double Time, int Number)> Expected(string file, double from, double to, double at)
    {
        const double near = 0.004;
        var seen = Samples.Seen(file);
        for (var i = 0; i < seen.Count && seen[i].Time < to - near; i++)
            if (seen[i].Time > from + near || i + 1 == seen.Count || seen[i + 1].Time > from + near) yield return (at + Math.Max(0, seen[i].Time - from), seen[i].Number);
    }

    protected void Check(string name, IReadOnlyList<Cut> cuts, IReadOnlyList<(double Time, int Number)>? pictures = null, double[]? beeps = null, Remake? remake = null, int hidden = 0)
    {
        double at = 0;
        var expected = new List<(double Time, int Number)>();
        var beats = new List<double>();
        var joints = new List<double> { 0 };
        // Clips always begin and end where a picture does, because the editor sees to that.
        var clocks = cuts.Select(c => c.File).Distinct().ToDictionary(f => f, f => MediaInfo.From(Movie.Read(f))!.Frames);
        cuts = [.. cuts.Select(c => new Cut(c.File, clocks[c.File].Snap(c.Start), clocks[c.File].Snap(c.End)))];
        foreach (var (file, start, end) in cuts)
        {
            if (pictures is null) expected.AddRange(Expected(file, start, end, at));
            // The recording's own timeline: ffmpeg gives its sound without the part the file says to skip.
            if (beeps is null && Movie.Read(file).Sound is not null)
                beats.AddRange(Samples.Beeps(file).Select(b => b + SoundStart(file)).Where(b => b >= start + 0.01 && b < end - 0.04).Select(b => at + b - start));
            joints.Add(at += end - start);
        }
        var output = Samples.Output((remake is null ? "joined-" : "made-") + name);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        Splicer.Join(cuts, output, remake: remake);
        var took = clock.Elapsed.TotalMilliseconds;

        var all = Samples.Pictures(output);
        var seen = Samples.Seen(output);
        var heard = Movie.Read(output).Sound is null ? [] : Samples.Beeps(output);
        log.WriteLine($"{name}: {seen.Count} pictures and {all.Count - seen.Count} hidden ones in {took:0} ms; {Samples.Rate(output)}; beeps {string.Join(' ', heard.Select(b => b.ToString("0.000", CultureInfo.InvariantCulture)))}");

        pictures ??= expected;
        Assert.Equal(pictures.Select(p => p.Number), seen.Select(p => p.Number));
        for (var i = 0; i < seen.Count; i++) Assert.InRange(seen[i].Time - pictures[i].Time, -0.0006, 0.002);
        // At most two at each cut, and none at either end.
        if (remake is not null) Assert.InRange(all.Count - seen.Count, 0, 2 * (joints.Count - 2) + hidden);
        // What we read back must agree with what was asked for, too.
        var movie = Movie.Read(output);
        Assert.Equal(at, movie.Duration, 0.002);
        Assert.Equal(seen.Count, movie.Video!.ShownTimes().All.Length);

        if (beeps is { Length: 0 }) return;
        beats = beeps is null ? beats : [.. beeps];
        // Sound is cut in packets, so up to 11 ms of a beep on the other side of a cut can be left.
        heard.RemoveAll(h => joints.Exists(j => Math.Abs(h - j) < 0.017) && !beats.Exists(b => Math.Abs(h - b) < 0.0165));
        Assert.Equal(beats.Count, heard.Count);
        for (var i = 0; i < beats.Count; i++) Assert.InRange(heard[i] - beats[i], -0.0165, 0.0165);
    }

    /// <summary>When the sound ffmpeg gives us begins on the video's own timeline.</summary>
    private static double SoundStart(string file) => double.Parse(
        Samples.Text(Samples.Run("ffprobe", "-v", "error", "-select_streams", "a:0", "-show_entries", "stream=start_time", "-of", "csv=p=0", file)).Trim().TrimEnd(','), CultureInfo.InvariantCulture)
        is var start && start > 0.05 ? start : 0;
}
