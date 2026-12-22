using System.Globalization;

namespace SimpleVideoEditor.Tests;

public class NameTests
{
    [Theory]
    [InlineData(@"C:\a\Some match, part 2 [dQw4w9WgXcQ] 1080p60 [clip 39m37s-1h7m0s].mp4", "Some match, part 2", "dQw4w9WgXcQ", 2377.0, "39:37 – 1:07:00")]
    [InlineData("Holiday 2024.mov", "Holiday 2024", null, null, null)]
    [InlineData("AC⧸DC live 720p.webm", "AC/DC live", null, null, null)]
    [InlineData("[dQw4w9WgXcQ].mp4", "", "dQw4w9WgXcQ", null, null)]
    public void ReadsNames(string path, string title, string? id, double? start, string? label)
    {
        // Folders are written differently elsewhere; the name is what counts.
        var name = new ClipName(path.Replace('\\', Path.DirectorySeparatorChar));
        Assert.Equal((title, id, start, label), (name.Title, name.VideoId, name.ClipStart, name.ClipLabel));
    }

    [Fact]
    public void PutsPiecesOfOneVideoTogether()
    {
        var days = new Dictionary<string, int> { ["B [clip 9m0s-9m5s] [bbbbbbbbbbb].mp4"] = 1, ["A.mp4"] = 2, ["B [clip 1m0s-1m5s] [bbbbbbbbbbb].mp4"] = 3 };
        Assert.Equal(["B [clip 1m0s-1m5s] [bbbbbbbbbbb].mp4", "B [clip 9m0s-9m5s] [bbbbbbbbbbb].mp4", "A.mp4"],
            ClipName.InOrder(["A.mp4", .. days.Keys.Where(k => k[0] == 'B')], p => new DateTime(2026, 1, days[p])));
    }

    [Theory]
    [InlineData(65, false, "1:05")]
    [InlineData(3723, false, "1:02:03")]
    [InlineData(65.49, true, "1:05.4")]
    [InlineData(0.3, true, "0:00.3")]
    [InlineData(-3, false, "0:00")]
    [InlineData(double.NaN, false, "–")]
    public void WritesTimes(double seconds, bool tenths, string text) => Assert.Equal(text, Clock.Text(seconds, tenths));

    [Theory]
    [InlineData(65.999, "1:06.00")]
    [InlineData(59.123, "0:59.12")]
    public void WritesExactTimes(double seconds, string text) => Assert.Equal(text, Clock.Exact(seconds));

    [Fact]
    public void WritesSizesLikeExplorer()
    {
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        Assert.Equal(["512 bytes", "1 KB", "1.5 MB", "23.4 MB", "2 GB"], new long[] { 512, 1024, 1_572_864, 24_536_678, 2L << 30 }.Select(FileSize.Text));
    }
}

public class MomentTests
{
    [Fact]
    public void FindsCheersInQuietSound()
    {
        var loud = new Loudness(8000, 2);
        var random = new Random(3);
        var block = new float[16000];       // a second
        for (var second = 0; second < 300; second++)
        {
            var level = second is 60 or 61 or 200 or 201 ? 0.5f : 0.02f;
            for (var i = 0; i < block.Length; i++) block[i] = level * (random.NextSingle() * 2 - 1);
            loud.Add(block);
        }
        Assert.Equal(1200, loud.Levels.Count);
        var moments = loud.Moments();
        Assert.Equal(2, moments.Count);
        Assert.InRange(moments[0], 59.5, 62);
        Assert.InRange(moments[1], 199.5, 202);
    }

    [Fact]
    public void EvenSoundHasNoMoments() => Assert.Empty(Loudness.Peaks([.. Enumerable.Repeat(-20f, 2000)], 0.25));

    [Fact]
    public void KeepsOnlyTheBestAndSpacesThemOut()
    {
        var levels = Enumerable.Repeat(-40f, 4 * 600).ToArray();
        for (var i = 20; i < levels.Length; i += 40) levels[i] = levels[i + 1] = -10;      // every ten seconds
        var moments = Loudness.Peaks(levels, 0.25);
        Assert.InRange(moments.Count, 3, 15);
        Assert.All(moments.Zip(moments.Skip(1)), p => Assert.True(p.Second - p.First >= 12));
    }
}

public class FrameClockTests
{
    [Fact]
    public void SnapsToTheNearestPicture()
    {
        var clock = new FrameClock([0, 0.04, 0.10, 0.12], 0.2);
        Assert.Equal([0, 0.04, 0.1, 0.12, 0.2], new[] { 0.01, 0.06, 0.08, 0.13, 0.19 }.Select(clock.Snap));
        Assert.Equal(1, clock.Index(0.099 - 0.002));
        Assert.Equal(2, clock.Index(0.0995));       // a hair early still counts
        Assert.Equal(0.12, clock.Step(0.05, 2));
        Assert.Equal(0, clock.Step(0.05, -9));
    }

    [Fact]
    public void WorksWithoutKnownTimes()
    {
        var clock = new FrameClock(25, 10);
        Assert.Equal(250, clock.Count);
        Assert.Equal(1.04, clock.Snap(1.05), 9);
        Assert.Equal(9.96, clock.Last, 9);
        Assert.Null(clock.Key(3, 1));
    }

    [Fact]
    public void FindsAPictureThatDecodesAtOnce()
    {
        var clock = new FrameClock([.. Enumerable.Range(0, 300).Select(i => i / 30.0)], 10, [0, 2, 4, 6, 8]);
        Assert.Equal(4, clock.Key(4.3, 0.5));
        Assert.Equal(6, clock.Key(5.8, 0.5));
        Assert.Null(clock.Key(5, 0.5));
        Assert.Equal(8, clock.Key(9.9, 3));
    }
}

public class ReelTests
{
    private static MediaInfo Video(string name, int width = 1920, int height = 1080, double rate = 30, double duration = 100, double mbps = 16) =>
        new() { File = name, Frames = new(rate, duration), Duration = duration, Width = width, Height = height, HasSound = true, Bytes = (long)(duration * mbps * 125_000) };

    private static Reel Make(params (MediaInfo Video, double Start, double End, double Pace)[] clips)
    {
        var shots = clips.Select(c => new Shot { Path = c.Video.File, Title = c.Video.File, Start = c.Start, End = c.End, SourceDuration = c.Video.Duration, Speed = c.Pace == 1 ? null : c.Pace }).ToList();
        return new(shots, shots.ToDictionary(s => s.Id, s => new Footage(s.Path, 0)), clips.Select(c => c.Video).DistinctBy(v => v.File).ToDictionary(v => v.File));
    }

    [Fact]
    public void MostOfTheFootageDecidesTheShape()
    {
        MediaInfo wide = Video("wide"), tall = Video("tall", 1080, 1920), large = Video("large", 3840, 2160);
        Assert.Equal((1920, 1080), Make((wide, 0, 10, 1), (tall, 0, 5, 1)).Size(new() { Height = 1080 }));
        Assert.Equal((1080, 1920), Make((wide, 0, 5, 1), (tall, 0, 10, 1)).Size(new() { Height = 1080 }));
        Assert.Equal(2160, Make((large, 0, 5, 1), (wide, 0, 10, 1)).ShortSide);
        Assert.Equal(1080, Make((Video("small", 640, 360), 0, 5, 1)).ShortSide);
        var reel = Make((wide, 0, 5, 1));
        Assert.Equal((1080, 1080), reel.Size(new() { Height = 1080, Shape = Shape.Square }));
        Assert.Equal((720, 1280), reel.Size(new() { Height = 720, Shape = Shape.Tall }));
        Assert.Equal((1080, 1350), reel.Size(new() { Height = 1080, Shape = Shape.Portrait }));
        Assert.Equal((854, 480), reel.Size(new() { Height = 480 }));
    }

    [Fact]
    public void KeepsTheFootagesOwnFrameRate()
    {
        Assert.Equal((30000, 1001), Make((Video("ntsc", rate: 30000 / 1001.0), 0, 10, 1)).Timing(new() { Height = 1080 }));
        Assert.Equal((60, 1), Make((Video("fast", rate: 60), 0, 10, 1), (Video("slow", rate: 24), 0, 5, 1)).Timing(new() { Height = 1080 }));
        Assert.Equal((60, 1), Make((Video("faster", rate: 120), 0, 10, 1)).Timing(new() { Height = 1080 }));
        Assert.Equal((25, 1), Make((Video("fast", rate: 60), 0, 10, 1)).Timing(new() { Height = 1080, Fps = 25 }));
    }

    [Fact]
    public void KnowsWhichPictureEveryMomentNeeds()
    {
        var reel = Make((Video("a"), 10, 11, 1), (Video("b"), 20, 21, 0.5), (Video("c"), 30, 32, 2));
        Assert.Equal(4, reel.Duration, 9);
        var pictures = reel.Pictures((30, 1)).ToList();
        Assert.Equal(120, pictures.Count);
        Assert.Equal(("a", 10), (pictures[0].Piece.Source.File, pictures[0].Time));
        Assert.Equal(("a", 10.966667), (pictures[29].Piece.Source.File, Math.Round(pictures[29].Time, 6)));
        Assert.Equal(("b", 20), (pictures[30].Piece.Source.File, pictures[30].Time));
        Assert.Equal(20.5, pictures[60].Time, 6);
        Assert.Equal(("c", 30), (pictures[90].Piece.Source.File, Math.Round(pictures[90].Time, 6)));
        Assert.Equal(31.933333, pictures[^1].Time, 5);
    }

    [Fact]
    public void FitsOrFillsTheFrame()
    {
        var tall = Video("tall", 1080, 1920);
        Assert.Equal((656.25, 0, 607.5, 1080), Reel.Place(tall, (1920, 1080), fill: false));
        var (x, y, w, h) = Reel.Place(tall, (1920, 1080), fill: true);
        Assert.Equal((0, 1920), (x, w));
        Assert.Equal(-(h - 1080) / 2, y, 6);
    }

    [Fact]
    public void OffersOnlyChoicesThatMakeSense()
    {
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        var choice = new ExportChoice(Make((Video("a"), 0, 60, 1)), canBeSmaller: false);
        Assert.False(choice.AllowsOriginal);
        Assert.Equal([1080, 720, 480], choice.Heights);
        Assert.Equal("Original isn't available because “a” has a file type that can't be copied as it is.", choice.Note);
        choice.Smaller = true;
        Assert.False(choice.Settings.Smaller);
        choice.Fill = true;
        Assert.False(choice.Settings.Fill);     // there is no shape to fill
        choice.Fps = 60;
        Assert.Contains("Your footage is 30 fps", choice.Note);
        var fast = choice.Bytes;
        choice.Height = 480;
        Assert.True(choice.Bytes < fast / 3);
        Assert.StartsWith("1:00  ·  About ", choice.Summary);
    }
}

public class StoreTests
{
    [Fact]
    public void KeepsWhatItDoesNotKnow()
    {
        using var bench = new Bench();
        Directory.CreateDirectory(bench.Home);
        File.WriteAllText(bench.List, """
            { "future": { "a": 1 }, "shots": [
              { "id": "6F9619FF-8B86-D011-B42D-00CF4FC964FF", "path": "/x/a.mp4", "title": "A", "start": 1.5, "end": 4, "sourceDuration": 10, "sourceSize": 7, "colour": "red" },
              { "id": "7F9619FF-8B86-D011-B42D-00CF4FC964FF", "path": "", "title": "broken", "start": 1, "end": 4 } ] }
            """);
        var store = new Store(bench.Home);
        var (shots, problem) = store.Load();
        Assert.Null(problem);
        var shot = Assert.Single(shots);
        Assert.Equal((1.5, 4, 1, 1), (shot.Start, shot.End, shot.Pace, shot.Loudness));
        store.Save([shot with { Speed = 2 }]);
        var text = File.ReadAllText(bench.List);
        Assert.Contains("\"future\"", text);
        Assert.Contains("\"colour\": \"red\"", text);
        Assert.Contains("\"speed\": 2", text);
        Assert.DoesNotContain("volume", text);
    }

    [Fact]
    public void SetsADamagedListAside()
    {
        using var bench = new Bench();
        Directory.CreateDirectory(bench.Home);
        File.WriteAllText(bench.List, "{ \"shots\": [ { \"id\": ");
        var store = new Store(bench.Home);
        var (shots, problem) = store.Load();
        Assert.Empty(shots);
        Assert.Contains("It was kept as highlights-unreadable-", problem);
        Assert.Single(Directory.GetFiles(bench.Home, "highlights-unreadable-*.json"));
        store.Save([]);
        Assert.Single(Directory.GetFiles(bench.Home, "highlights-unreadable-*.json"));
    }

    [Fact]
    public void CutsASafeCopyOutOfALongVideo()
    {
        using var bench = new Bench();
        var file = Footage.Get("x264.mp4");
        var shot = new Shot { Path = file, Title = "a", Start = 9, End = 11, SourceDuration = 20, SourceSize = new FileInfo(file).Length };
        var store = new Store(bench.Home);
        var copy = store.Protect(shot)!;
        Assert.Equal(4, copy.Offset, 3);        // a key picture, a few seconds early
        Assert.Equal(16, copy.Offset + copy.Duration, 1);
        Assert.True(copy.Covers(shot));
        Assert.Equal(copy, store.Protect(shot with { Copy = copy }));

        var safe = Path.Combine(store.Copies, copy.File);
        Assert.Equal(Enumerable.Range(120, 360), Footage.Seen(safe).Select(p => p.Number));
        Assert.True(new FileInfo(safe).Length < shot.SourceSize * 0.8);

        // The original is preferred while it is there and unchanged.
        shot = shot with { Copy = copy };
        Assert.Equal(new(file, 0), store.Locate([shot]).Found[shot.Id]);
        Assert.Equal(new(safe, copy.Offset), store.Locate([shot with { SourceSize = 1 }]).Found[shot.Id]);

        store.Tidy([shot]);
        Assert.True(File.Exists(safe));
        store.Tidy([]);
        Assert.False(File.Exists(safe));
    }
}
