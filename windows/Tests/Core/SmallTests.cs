using System.Globalization;
using SimpleVideoEditor.Mp4;

namespace SimpleVideoEditor.Tests;

public class NameTests
{
    [Theory]
    [InlineData(@"C:\a\Some match, part 2 [dQw4w9WgXcQ] 1080p60 [clip 39m37s-1h7m0s].mp4", "Some match, part 2", "dQw4w9WgXcQ", 2377.0, "39:37 – 1:07:00")]
    [InlineData("Holiday 2024.mov", "Holiday 2024", null, null, null)]
    [InlineData("AC⧸DC live 720p.webm", "AC/DC live", null, null, null)]
    [InlineData("[dQw4w9WgXcQ].mp4", "[dQw4w9WgXcQ]", "dQw4w9WgXcQ", null, null)]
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

    [Theory, InlineData("th-TH"), InlineData("ar-SA"), InlineData("fa-IR"), InlineData("tr-TR"), InlineData("de-DE")]
    public void SuggestsTheSameNameInEveryCountry(string country)
    {
        // Some of them count other years.
        var before = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new(country);
            Assert.Matches(@"^Highlights 20[2-9]\d-[01]\d-[0-3]\d\.mp4$", Editor.SuggestedName);
            Assert.Equal("1:02:03.4", Clock.Text(3723.45, true));
        }
        finally { CultureInfo.CurrentCulture = before; }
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

    [Fact]
    public void SeesThroughDroppedPictures()
    {
        // As games are recorded: sixty a second with some left out, and every time rounded to a thousandth of a second.
        var clock = new FrameClock([.. Enumerable.Range(0, 6000).Where(i => i % 19 != 3).Select(i => Math.Round(i / 60.0, 3))], 100);
        Assert.InRange(clock.Rate, 56, 58);
        Assert.Equal(60, clock.Usual);
        Assert.Equal(30000 / 1001.0, new FrameClock([.. Enumerable.Range(0, 900).Where(i => i % 7 != 3).Select(i => i * 1001 / 30000.0)], 30).Usual);
        // Neither of two rates is the usual one.
        var both = new FrameClock([.. Enumerable.Range(0, 300).Select(i => i / 30.0), .. Enumerable.Range(0, 300).Select(i => 10 + i / 15.0)], 30);
        Assert.Equal(both.Rate, both.Usual);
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
        Assert.Equal((25, 1), Make((Video("fast", rate: 60), 0, 10, 1)).Timing(new() { Height = 1080, Fps = 25 }));
        // Half of 59.94 is not quite 30.
        var ntsc = Make((Video("ntsc", rate: 60000 / 1001.0), 0, 10, 1));
        Assert.Equal((30000, 1001), ntsc.Timing(new() { Height = 1080, Fps = 30 }));
        Assert.Equal((25, 1), ntsc.Timing(new() { Height = 1080, Fps = 25 }));
        Assert.Equal("Same as footage (60)", new ExportChoice(ntsc, canBeSmaller: true).UsualName);
    }

    [Theory]
    [InlineData(120, 60, 1), InlineData(120000 / 1001.0, 60000, 1001), InlineData(240, 60, 1), InlineData(100, 50, 1), InlineData(144, 48, 1), InlineData(165, 55, 1), InlineData(75, 60, 1)]
    public void LeavesOutPicturesOfFastFootageEvenly(double rate, int count, int seconds)
    {
        var reel = Make((Video("fast", rate: rate), 0, 10, 1));
        Assert.Equal((count, seconds), reel.Timing(new() { Height = 1080 }));
        Assert.Equal($"Best for this footage ({reel.Rate})", new ExportChoice(reel, canBeSmaller: true).UsualName);
        // Sixty a second repeats nothing here.
        Assert.DoesNotContain("Your footage is", new ExportChoice(reel, canBeSmaller: true) { Fps = 60 }.Note);
    }

    [Theory, InlineData("x264.mp4", null), InlineData("hevc.mp4", "HEVC"), InlineData("av1.mp4", "AV1")]
    public void SaysWhenFewDevicesPlayTheOriginal(string name, string? kind)
    {
        var video = MediaInfo.From(Movie.Read(Samples.Get(name)))!;
        var choice = new ExportChoice(Make((video, 1, 3, 1)), canBeSmaller: true);
        Assert.True(choice.AllowsOriginal);
        Assert.Equal(0, choice.Height);
        Assert.Equal("Fastest. Copies your picture and sound as they are, and only makes a few pictures next to each cut again."
            + (kind is null ? "" : $" It stays {kind} like your footage, which older devices and some apps can't play."), choice.Note);
        choice.Height = 1080;
        Assert.Equal("", choice.Note);
        choice.Smaller = true;
        Assert.Equal("Uses HEVC, which older devices and some apps can't play.", choice.Note);
    }

    [Fact]
    public void TheKindThatFewestDevicesPlayDecides()
    {
        MediaInfo Real(string name) => MediaInfo.From(Movie.Read(Samples.Get(name)))!;
        Assert.Equal("AV1", Make((Real("av1.mp4"), 0, 2, 1), (Real("hevc.mp4"), 0, 5, 1), (Real("x264.mp4"), 0, 5, 1)).Rare);
        Assert.Equal("HEVC", Make((Real("x264.mp4"), 0, 5, 1), (Real("hdr.mp4"), 0, 1, 1)).Rare);
    }

    [Fact]
    public void SaysWhichClipsWillBeSilent()
    {
        var mute = MediaInfo.From(Movie.Read(Samples.Get("surround.mp4")))! with { HasSound = false, Unheard = "Dolby Digital" };
        var choice = new ExportChoice(Make((mute, 1, 3, 1)), canBeSmaller: false);
        Assert.True(choice.AllowsOriginal);
        Assert.DoesNotContain("sound,", choice.Note);       // it is copied as it is
        choice.Height = 1080;
        Assert.Equal($"“{mute.File}” will have no sound, because this PC can't play Dolby Digital. Original keeps it.", choice.Note);

        choice = new(Make((mute, 1, 3, 1), (mute, 4, 5, 1), (Video("a"), 0, 5, 1), (mute, 7, 8, 1)), canBeSmaller: false);
        Assert.False(choice.AllowsOriginal);
        Assert.EndsWith("3 clips will have no sound, because this PC can't play Dolby Digital.", choice.Note);
    }

    [Fact]
    public void SaysWhatBecomesOfHdr()
    {
        const string said = "HDR footage gets normal colours, so it looks right on every screen.";
        var bright = MediaInfo.From(Movie.Read(Samples.Get("hdr.mp4")))! with { Hdr = true };
        var choice = new ExportChoice(Make((bright, 1, 3, 1)), canBeSmaller: true);
        Assert.True(choice.AllowsOriginal);
        Assert.DoesNotContain("HDR", choice.Note);      // it is copied as it is
        foreach (var height in choice.Heights)
        {
            choice.Height = height;
            Assert.Equal(said, choice.Note);
        }
        // One clip among others is enough. Without any, there is nothing to say.
        Assert.EndsWith(said, new ExportChoice(Make((Video("a"), 0, 5, 1), (bright, 1, 3, 1)), canBeSmaller: true).Note);
        Assert.DoesNotContain("HDR", new ExportChoice(Make((Video("a"), 0, 5, 1)), canBeSmaller: true).Note);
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
              { "id": "6F9619FF-8B86-D011-B42D-00CF4FC964FF", "path": "/x/a.mp4", "title": "A", "start": 1.5, "end": 4, "sourceDuration": 10, "sourceSize": 7, "colour": "red",
                "copy": { "file": "a.mp4", "offset": 0, "duration": 10, "sum": "c0ffee" } },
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
        Assert.Contains("\"sum\": \"c0ffee\"", text);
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
        var file = Samples.Get("x264.mp4");
        var shot = new Shot { Path = file, Title = "a", Start = 9, End = 11, SourceDuration = 20, SourceSize = new FileInfo(file).Length };
        var store = new Store(bench.Home);
        var copy = store.Protect(shot)!;
        Assert.Equal(4, copy.Offset, 3);        // a key picture, a few seconds early
        Assert.Equal(16, copy.Offset + copy.Duration, 1);
        Assert.True(copy.Covers(shot));
        Assert.Equal(copy, store.Protect(shot with { Copy = copy }));

        var safe = Path.Combine(store.Copies, copy.File);
        Assert.Equal(Enumerable.Range(120, 360), Samples.Seen(safe).Select(p => p.Number));
        Assert.True(new FileInfo(safe).Length < shot.SourceSize * 0.8);

        // The original is preferred while it is there and unchanged.
        shot = shot with { Copy = copy };
        Assert.Equal(new(file, 0), store.Locate([shot]).Found[shot.Id]);
        Assert.Equal(new(safe, copy.Offset), store.Locate([shot with { SourceSize = 1 }]).Found[shot.Id]);
    }

    [Fact]
    public void KeepsAllOfAVideoThatCannotBeCut()
    {
        using var bench = new Bench();
        var file = Path.Combine(bench.Folder, "short.mp4");
        Splicer.Join([new(Samples.Get("x264.mp4"), 0, 20)], file);
        // Its index says twenty seconds, but the end is missing.
        using (var stream = File.OpenWrite(file)) stream.SetLength(stream.Length * 7 / 10);
        var copy = new Store(bench.Home).Protect(new() { Path = file, Title = "a", Start = 15, End = 17, SourceDuration = 20, SourceSize = new FileInfo(file).Length })!;
        Assert.Equal((0.0, 20.0), (copy.Offset, copy.Duration));
        Assert.Equal(File.ReadAllBytes(file), File.ReadAllBytes(Path.Combine(bench.Home, "Shots", copy.File)));
    }

    // A clip whose footage has been copied already.
    private static (Shot Shot, string Copy) Kept(Bench bench, string title, string name)
    {
        var file = Path.Combine(Directory.CreateDirectory(Path.Combine(bench.Home, "Shots")).FullName, name);
        File.WriteAllText(file, "footage");
        return (new() { Path = $"/x/{title}.mp4", Title = title, Start = 1, End = 2, SourceDuration = 9, SourceSize = 1, Copy = new(name, 0, 9) }, file);
    }

    [Fact]
    public void RemovesACopyOnceNoListNeedsItAnyMore()
    {
        using var bench = new Bench();
        var (a, copyOfA) = Kept(bench, "a", "0123456789abcdef.mp4");
        var (b, copyOfB) = Kept(bench, "b", $"{Guid.NewGuid():D}-100-900.mp4");
        string unfinished = Kept(bench, "c", ".tmp-1.mp4").Copy, mine = Kept(bench, "d", "holiday.mp4").Copy;
        new Store(bench.Home).Save([a, b]);

        // The app is opened, and then the person leaves the list like this.
        void Use(params Shot[] then) { var store = new Store(bench.Home); store.Tidy(store.Load().Shots); store.Save(then); }
        Use(b);
        Assert.False(File.Exists(unfinished));
        Assert.True(File.Exists(copyOfA));
        Use(b);
        Assert.True(File.Exists(copyOfA));      // the list from the last time still has it
        Use(b);
        Assert.False(File.Exists(copyOfA));
        Assert.True(File.Exists(copyOfB) && File.Exists(mine));
    }

    [Fact]
    public void FreesTheCopiesOnceTheListHasBeenEmptyTwice()
    {
        using var bench = new Bench();
        var (shot, copy) = Kept(bench, "a", "0123456789abcdef.mp4");
        new Store(bench.Home).Save([shot]);
        string backup = Path.Combine(bench.Home, "highlights-backup.json"), mark = Path.Combine(bench.Home, "highlights-emptied");
        void Use(params Shot[] then) { var store = new Store(bench.Home); store.Tidy(store.Load().Shots); store.Save(then); }

        Use();
        // The first start after everything was removed still keeps the copy.
        Use();
        Assert.True(File.Exists(copy) && File.Exists(backup) && File.Exists(mark));
        Use();
        Assert.False(File.Exists(copy));
        Assert.False(File.Exists(backup));
        Assert.False(File.Exists(mark));
    }

    [Fact]
    public void AClipAddedBeforeTheNextStartBecomesTheBackup()
    {
        using var bench = new Bench();
        var (a, copyOfA) = Kept(bench, "a", "0123456789abcdef.mp4");
        new Store(bench.Home).Save([a]);
        string backup = Path.Combine(bench.Home, "highlights-backup.json"), mark = Path.Combine(bench.Home, "highlights-emptied");
        void Use(params Shot[] then) { var store = new Store(bench.Home); store.Tidy(store.Load().Shots); store.Save(then); }

        Use();
        Use();
        Assert.True(File.Exists(mark));
        // Made only now, because a copy that no list mentions goes at the next start.
        var (b, copyOfB) = Kept(bench, "b", $"{Guid.NewGuid():D}-100-900.mp4");
        new Store(bench.Home).Save([b]);
        var list = File.ReadAllBytes(bench.List);
        var store = new Store(bench.Home);
        store.Tidy(store.Load().Shots);
        Assert.Equal(list, File.ReadAllBytes(backup));
        Assert.False(File.Exists(mark));
        Assert.True(File.Exists(copyOfA) && File.Exists(copyOfB));
    }

    // {}, a null shots entry, a clip with no path, a damaged file, and no list at all.
    [Theory]
    [InlineData("{}")]
    [InlineData("""{"shots":null}""")]
    [InlineData("""{"shots":[{"path":""}]}""")]
    [InlineData("""{"shots":[""")]
    [InlineData(null)]
    public void NeverFreesCopiesWhenTheListIsNotEmpty(string? text)
    {
        using var bench = new Bench();
        var (shot, copy) = Kept(bench, "a", "0123456789abcdef.mp4");
        new Store(bench.Home).Save([shot]);
        var backup = Path.Combine(bench.Home, "highlights-backup.json");
        void Use() { var store = new Store(bench.Home); store.Tidy(store.Load().Shots); }
        Use();
        var kept = File.ReadAllBytes(backup);

        for (var start = 0; start < 3; start++)
        {
            // A damaged list is set aside by Load, so it has to be written again. Its name only changes once a millisecond.
            if (start > 0 && !File.Exists(bench.List)) Thread.Sleep(15);
            if (text is null) { if (File.Exists(bench.List)) File.Delete(bench.List); }
            else File.WriteAllText(bench.List, text);
            Use();
            Assert.True(File.Exists(copy));
            Assert.Equal(kept, File.ReadAllBytes(backup));
        }
    }

    [Fact]
    public void KeepsMusicAnEmptyListStillNames()
    {
        using var bench = new Bench();
        var (shot, copy) = Kept(bench, "a", "0123456789abcdef.mp4");
        const string file = "music-6F9619FF-8B86-D011-B42D-00CF4FC964FF.m4a";
        var song = Path.Combine(bench.Home, "Shots", file);
        File.WriteAllText(song, "la la la");
        new Store(bench.Home).Save([shot], new(Music: new() { File = file, Title = "Song" }));
        // Tunes are on, so this song stays only because the empty list still names it.
        void Use(params Shot[] then) { var store = new Store(bench.Home); store.Tidy(store.Load().Shots, tunes: true); store.Save(then); }

        Use();
        Use();
        Assert.True(File.Exists(song) && File.Exists(copy));
        Use();
        Assert.True(File.Exists(song));
        Assert.False(File.Exists(copy));
    }

    [Fact]
    public void KeepsTheBackupWhileAListIsSetAside()
    {
        using var bench = new Bench();
        var (shot, copy) = Kept(bench, "a", "0123456789abcdef.mp4");
        new Store(bench.Home).Save([shot]);
        string backup = Path.Combine(bench.Home, "highlights-backup.json"), mark = Path.Combine(bench.Home, "highlights-emptied");
        void Use(params Shot[] then) { var store = new Store(bench.Home); store.Tidy(store.Load().Shots); store.Save(then); }

        var store = new Store(bench.Home);
        store.Tidy(store.Load().Shots);
        File.AppendAllText(bench.List, "}");
        store = new Store(bench.Home);
        store.Load();
        store.Save([]);
        for (var i = 0; i < 5; i++) Use();
        Assert.True(File.Exists(copy) && File.Exists(backup));
        Assert.False(File.Exists(mark));
    }

    [Fact]
    public void ADamagedListComesBackFromTheBackup()
    {
        using var bench = new Bench();
        var (shot, copy) = Kept(bench, "a", "0123456789abcdef.mp4");
        new Store(bench.Home).Save([shot]);
        var store = new Store(bench.Home);
        store.Tidy(store.Load().Shots);
        // What a power cut can leave behind.
        File.WriteAllBytes(bench.List, new byte[500]);

        store = new Store(bench.Home);
        var (shots, problem) = store.Load();
        Assert.Equal(shot, Assert.Single(shots));
        Assert.Contains("These are the clips you had when you opened the app the last time.", problem);
        Assert.Single(Directory.GetFiles(bench.Home, "highlights-unreadable-*.json"));
        store.Tidy([]);
        Assert.True(File.Exists(copy));
        store.Save(shots);
        Assert.Equal(shots, new Store(bench.Home).Load().Shots);
    }

    [Fact]
    public void KeepsWhatADamagedListStillMentions()
    {
        using var bench = new Bench();
        var (shot, copy) = Kept(bench, "a", "0123456789abcdef.mp4");
        new Store(bench.Home).Save([shot]);
        File.AppendAllText(bench.List, "}");
        for (var i = 0; i < 4; i++) { var store = new Store(bench.Home); store.Tidy(store.Load().Shots); store.Save([]); }
        Assert.True(File.Exists(copy));
    }

    [Fact]
    public void AListThatCannotBeOpenedIsNeverReplaced()
    {
        if (OperatingSystem.IsWindows()) return;
        using var bench = new Bench();
        var (shot, copy) = Kept(bench, "a", "0123456789abcdef.mp4");
        new Store(bench.Home).Save([shot]);
        var before = File.ReadAllText(bench.List);
        File.SetUnixFileMode(bench.List, UnixFileMode.None);

        var store = new Store(bench.Home);
        var (shots, problem) = store.Load();
        Assert.Empty(shots);
        Assert.Contains("can't be opened right now", problem);
        store.Tidy(shots);
        Assert.True(File.Exists(copy));         // nobody can tell whether it is still needed
        Assert.True(File.Exists(bench.List));
        store.Save([shot with { Title = "b" }]);
        Assert.Equal("b", Assert.Single(new Store(bench.Home).Load().Shots).Title);
        var aside = Assert.Single(Directory.GetFiles(bench.Home, "highlights-unreadable-*.json"));
        File.SetUnixFileMode(aside, UnixFileMode.UserRead);
        Assert.Equal(before, File.ReadAllText(aside));
    }

    [Fact]
    public void ForgivesWhatPeopleDoToTheList()
    {
        using var bench = new Bench();
        Directory.CreateDirectory(bench.Home);
        File.WriteAllText(bench.List, """
            // Mine
            { "shots": [
              { "id": "6F9619FF-8B86-D011-B42D-00CF4FC964FF", "path": "/x/A b [dQw4w9WgXcQ].mp4", "title": null, "start": -3, "end": 4, "sourceDuration": 2,
                "speed": 0, "volume": 7, "copy": { "file": "../../other.mp4", "offset": 0, "duration": 9 } },
              { "id": "6F9619FF-8B86-D011-B42D-00CF4FC964FF", "path": "/x/b.mp4", "title": "B", "start": 1, "end": 2, "sourceDuration": 5, }, /* again */
              null,
              { "path": null, "start": 1, "end": 2 },
              { "path": "/x/c.mp4", "title": "C", "start": 5, "end": 5 },
            ] }
            """, new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
        var (shots, problem) = new Store(bench.Home).Load();
        Assert.Null(problem);
        Assert.Equal(["A b 0 4 4", "B 1 2 5"], shots.Select(s => $"{s.Title} {s.Start} {s.End} {s.SourceDuration}"));
        Assert.Equal((1.0, 1.0), (shots[0].Pace, shots[0].Loudness));
        Assert.Null(shots[0].Copy);
        Assert.NotEqual(shots[0].Id, shots[1].Id);
    }
}
