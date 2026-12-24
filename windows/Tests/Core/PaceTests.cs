namespace SimpleVideoEditor.Tests;

public class PaceTests
{
    /// <summary>Notes once a second, from one second to another, as work goes on at a steady speed.</summary>
    private static double Work(Pace pace, int from, int to, double done, double speed)
    {
        for (var second = from; second <= to; second++) pace.Note(second, done + (second - from) * speed);
        return done + (to - from) * speed;
    }

    [Fact]
    public void SteadyWorkGivesTheRightTime()
    {
        var pace = new Pace();
        var done = Work(pace, 0, 60, 0, 0.004);
        Assert.InRange(pace.Left!.Value, (1 - done) / 0.004 * 0.9, (1 - done) / 0.004 * 1.1);
    }

    [Fact]
    public void SaysNothingAtTheStart()
    {
        var pace = new Pace();
        Work(pace, 0, 2, 0, 0.02);
        Assert.Null(pace.Left);          // not 3 seconds yet
        pace.Note(3, 0.06);
        Assert.NotNull(pace.Left);

        var slow = new Pace();
        Work(slow, 0, 9, 0, 0.001);
        Assert.Null(slow.Left);          // not 1 % yet
        slow.Note(11, 0.011);
        Assert.NotNull(slow.Left);
    }

    [Fact]
    public void SaysNothingWhenItStandsStill()
    {
        var pace = new Pace();
        var done = Work(pace, 0, 30, 0, 0.01);
        Work(pace, 31, 60, done, 0);
        Assert.Null(pace.Left);
        Work(pace, 61, 65, done + 0.01, 0.01);
        Assert.NotNull(pace.Left);
    }

    [Fact]
    public void AnExportCanStartOver()
    {
        var pace = new Pace();
        Work(pace, 0, 60, 0, 0.01);
        Work(pace, 61, 63, 0, 0.01);
        Assert.Null(pace.Left);
        var done = Work(pace, 64, 90, 0.03, 0.01);
        Assert.InRange(pace.Left!.Value, (1 - done) / 0.01 * 0.9, (1 - done) / 0.01 * 1.1);
    }

    [Fact]
    public void ALongSleepChangesNothing()
    {
        Pace awake = new(), asleep = new();
        var done = Work(awake, 0, 30, 0, 0.005);
        Work(asleep, 0, 30, 0, 0.005);
        var before = asleep.Left!.Value;
        asleep.Note(30 + 7200, done);
        Assert.InRange(asleep.Left!.Value, before * 0.95, before * 1.05);
        Work(awake, 31, 50, done + 0.005, 0.005);
        Work(asleep, 7231, 7250, done + 0.005, 0.005);
        Assert.InRange(asleep.Left!.Value, awake.Left!.Value * 0.9, awake.Left.Value * 1.1);
    }

    [Theory]
    [InlineData(0.002)]     // half as fast
    [InlineData(0.012)]     // three times as fast
    public void FollowsAChangeOfSpeed(double speed)
    {
        var pace = new Pace();
        var done = Work(pace, 0, 50, 0, 0.004);
        done = Work(pace, 51, 80, done + speed, speed);
        Assert.InRange(pace.Left!.Value, (1 - done) / speed * 0.9, (1 - done) / speed * 1.1);
    }

    [Theory]
    [InlineData(null, "Working out the time left…")]
    [InlineData(0.0, "A few seconds left")]
    [InlineData(9.9, "A few seconds left")]
    [InlineData(10.0, "About 10 seconds left")]
    [InlineData(44.0, "About 40 seconds left")]
    [InlineData(54.9, "About 50 seconds left")]
    [InlineData(55.0, "About 1 minute left")]
    [InlineData(89.9, "About 1 minute left")]
    [InlineData(90.0, "About 2 minutes left")]
    [InlineData(720.0, "About 12 minutes left")]
    [InlineData(3569.0, "About 59 minutes left")]
    [InlineData(3570.0, "About 1 hour left")]
    [InlineData(3900.0, "About 1 hour 5 minutes left")]
    [InlineData(4800.0, "About 1 hour 20 minutes left")]
    [InlineData(7080.0, "About 2 hours left")]
    [InlineData(8400.0, "About 2 hours 20 minutes left")]
    public void SaysTheTimeInWords(double? left, string text) => Assert.Equal(text, Pace.Text(left));

    [Fact]
    public void ARunningExportNamesEachFileItReadsOnce() => Ui.Run(async () =>
    {
        using var bench = new Bench();
        var editor = bench.Editor;
        bench.Media.Finishes = true;
        editor.Start();
        var video = bench.Media.Make(bench.Footage, "Game.mkv", 600);
        var song = Path.Combine(bench.Footage, "Song.flac");
        File.WriteAllText(song, "la la la");
        bench.Media.Songs[song] = 60;
        await editor.ShowAsync(Showing.Video(video));
        editor.Select(100, 110);
        editor.AddSelection();
        editor.Select(200, 210);
        editor.AddSelection();
        await editor.AddMusicAsync(song);
        await editor.StartExportAsync();
        var choice = Assert.IsType<ExportStage.Options>(editor.Export).Choice;
        bench.Media.Hold = new();
        var exporting = editor.ExportAsync(choice, Path.Combine(bench.Folder, "out.mp4"));
        var footage = Assert.IsType<ExportStage.Running>(editor.Export).Footage;
        bench.Media.Hold.SetResult();
        await exporting;
        Assert.Equal([video, bench.Media.Exported!.Value.Reel.Arrangement.Song!.Value.File], footage);
    });
}
