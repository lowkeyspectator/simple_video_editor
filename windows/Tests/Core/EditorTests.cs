namespace SimpleVideoEditor.Tests;

public class EditorTests
{
    private static void Run(Func<Bench, Editor, Task> test) => Ui.Run(async () =>
    {
        using var bench = new Bench();
        bench.Editor.Start();
        await test(bench, bench.Editor);
    });

    private static async Task<string> Open(Bench bench, string name = "Game [clip 0m0s-1m0s].mkv", double duration = 600)
    {
        var file = bench.Media.Make(bench.Footage, name, duration);
        await bench.Editor.ShowAsync(Showing.Video(file));
        Assert.Null(bench.Editor.Problem);
        Assert.Equal(duration, bench.Editor.Duration);
        return file;
    }

    [Fact]
    public void KeepsTheLastFewSecondsInOneClick() => Run(async (bench, editor) =>
    {
        var file = await Open(bench);
        Assert.False(editor.CanGrab);       // nothing has been seen yet
        editor.TogglePlay();
        bench.Player.Time = 100.012;
        editor.Tick();
        Assert.True(editor.CanGrab);
        editor.Grab();

        var shot = Assert.Single(editor.Shots);
        Assert.Equal((file, "Game", 92, 100), (shot.Path, shot.Title, Math.Round(shot.Start, 6), Math.Round(shot.End, 6)));
        Assert.True(editor.Head.Playing);
        Assert.Equal("Clip 1 added", editor.Toast?.Text);
        Assert.Equal(shot.Id, editor.Toast?.Added);
        Assert.Equal(1, editor.Used(file));
    });

    [Fact]
    public void ChoosesARangeOnWholeFrames() => Run(async (bench, editor) =>
    {
        await Open(bench);
        editor.Seek(50.01);
        await Ui.Until(() => bench.Player.Time == 50.01);
        editor.MarkStart();
        Assert.Equal(new(50, 58), Rounded(editor.Selection));
        editor.Seek(53.345);
        editor.MarkEnd();
        Assert.Equal(new(50, 53.333333), Rounded(editor.Selection));

        editor.Preview(49.5, 53.3);
        Assert.Equal(new(49.5, 53.3), Rounded(editor.Draft));
        Assert.Equal(new(50, 53.333333), Rounded(editor.Selection));
        editor.CancelPreview();
        Assert.Equal(editor.Selection, editor.Draft);

        editor.AddSelection();
        Assert.Null(editor.Selection);
        Assert.Equal(3.333333, Assert.Single(editor.Shots).Length, 5);
    });

    [Fact]
    public void ShortVideosStartOutWhollySelected() => Run(async (bench, editor) =>
    {
        await Open(bench, duration: 12);
        Assert.Equal(new(0, 12), Rounded(editor.Selection));
    });

    [Fact]
    public void RemembersEverythingAfterARestart() => Run(async (bench, editor) =>
    {
        var file = await Open(bench);
        editor.Select(10, 20);
        editor.AddSelection();
        editor.Select(30, 35);
        editor.AddSelection();
        editor.SetPace(editor.Shots[0].Id, 0.5);
        editor.SetLevel(editor.Shots[1].Id, 0.25);
        editor.Jump = 2;
        editor.Quick = 15;
        Assert.Equal(25, editor.Total, 6);

        var again = await bench.Restart();
        Assert.Equal([(10, 20, 0.5, 1), (30, 35, 1, 0.25)], again.Shots.Select(s => (Math.Round(s.Start, 6), Math.Round(s.End, 6), s.Pace, s.Loudness)));
        Assert.Equal((2, 15, bench.Footage), (again.Jump, again.Quick, again.Folder));
        await Ui.Until(() => again.Videos.Count == 1);
        Assert.Equal(file, again.Videos[0].File);
    });

    [Fact]
    public void SurvivesTheOriginalBeingDeleted() => Run(async (bench, editor) =>
    {
        var file = await Open(bench);
        editor.Select(10, 20);
        editor.AddSelection();
        Assert.True(editor.Securing);
        Assert.True(await editor.FinishAsync(TimeSpan.FromSeconds(10)));
        Assert.False(editor.Securing);
        Assert.NotNull(editor.Shots[0].Copy);

        File.Delete(file);
        editor.Refresh();
        await editor.ShowAsync(Showing.Reel);
        Assert.Null(editor.Problem);
        Assert.StartsWith(bench.Home, Assert.Single(bench.Player.Parts).File);
    });

    [Fact]
    public void SaysWhichFootageIsMissingAndFindsItAgain() => Run(async (bench, editor) =>
    {
        var file = await Open(bench);
        editor.Select(10, 20);
        editor.AddSelection();
        Assert.True(await editor.FinishAsync(TimeSpan.FromSeconds(10)));
        editor.GoHome();
        var elsewhere = bench.Media.Make(Path.Combine(bench.Folder, "elsewhere"), "Renamed.mkv", 600);
        var short_ = bench.Media.Make(Path.Combine(bench.Folder, "elsewhere"), "Other.mkv", 20);
        File.Delete(file);
        Directory.Delete(Path.Combine(bench.Home, "Shots"), true);

        await editor.ShowAsync(Showing.Reel);
        Assert.Equal("Can't find the footage for: Game", editor.Problem?.Text);
        Assert.Equal(Screen.Library, editor.Showing.Screen);
        editor.Dismiss();
        await Ui.Until(() => editor.Located.Count == 1 || true);

        await editor.RelinkAsync(editor.Shots[0].Id, short_);
        Assert.Contains("can't be the same one", editor.Problem?.Text);
        editor.Dismiss();
        await editor.RelinkAsync(editor.Shots[0].Id, elsewhere);
        Assert.Null(editor.Problem);
        Assert.Equal(elsewhere, editor.Shots[0].Path);
        await editor.ShowAsync(Showing.Reel);
        Assert.Null(editor.Problem);
    });

    [Fact]
    public void UndoesAndRedoesEveryKindOfChange() => Run(async (bench, editor) =>
    {
        await Open(bench);
        foreach (var at in (double[])[10, 30, 50]) { editor.Select(at, at + 5); editor.AddSelection(); }
        string State() => string.Join(" ", editor.Shots.Select(s => $"{s.Start:0}-{s.End:0}x{s.Pace}v{s.Loudness}"));
        var states = new List<string> { State() };
        var ids = editor.Shots.Select(s => s.Id).ToList();
        Action[] changes =
        [
            () => editor.Move(ids[2], 0),
            () => editor.Duplicate(ids[0]),
            () => editor.SetPace(ids[0], 2),
            () => editor.SetLevel(ids[1], 0),
            () => editor.Remove(ids[1]),
        ];
        foreach (var change in changes) { change(); states.Add(State()); }
        Assert.Equal(states.Count, states.Distinct().Count());
        Assert.Equal("50-55x1v1 10-15x2v1 10-15x1v1", states[^1]);

        for (var i = states.Count - 2; i >= 0; i--) { editor.Undo(); Assert.Equal(states[i], State()); }
        Assert.True(editor.CanRedo);
        for (var i = 1; i < states.Count; i++) { editor.Redo(); Assert.Equal(states[i], State()); }
        Assert.False(editor.CanRedo);
        editor.Undo();
        editor.Duplicate(ids[0]);
        Assert.False(editor.CanRedo);       // a new change starts a new future
    });

    [Fact]
    public void TrimsAClipInTheHighlights() => Run(async (bench, editor) =>
    {
        await Open(bench);
        editor.Seek(200);
        editor.Select(100, 110);
        editor.AddSelection();
        var id = editor.Shots[0].Id;
        await editor.ShowAsync(Showing.Trim(id));
        Assert.Equal(id, editor.Editing?.Id);
        Assert.Equal(100, bench.Player.Time, 3);
        editor.Select(98, 111);
        Assert.Equal((98, 111), (Math.Round(editor.Shots[0].Start, 6), Math.Round(editor.Shots[0].End, 6)));

        editor.SetPace(id, 0.5);
        editor.TogglePlay();
        Assert.Equal(0.5, bench.Player.Rate);
        editor.SetRate(2);
        Assert.Equal(1, bench.Player.Rate);
        editor.SetLevel(id, 0.5);
        Assert.Equal(0.5, bench.Player.Volume);

        editor.Undo();
        editor.Undo();
        Assert.Equal((1, 1), (editor.Editing!.Pace, editor.Editing.Loudness));
        Assert.Equal(2, bench.Player.Rate);
        Assert.Equal(1, bench.Player.Volume);
        editor.Undo();
        Assert.Equal(new(100, 110), Rounded(editor.Selection));

        // Back to where the video was.
        editor.Close();
        await Ui.Until(() => editor.Showing.Screen == Screen.Video && editor.Duration > 0);
        Assert.Equal(200, bench.Player.Time, 3);
    });

    [Fact]
    public void SplitsAClipAtThePlayhead() => Run(async (bench, editor) =>
    {
        await Open(bench);
        editor.Select(100, 110);
        editor.AddSelection();
        await editor.ShowAsync(Showing.Trim(editor.Shots[0].Id));
        editor.Split();
        Assert.Single(editor.Shots);
        Assert.Equal("Move the playhead inside the clip first", editor.Toast?.Text);
        editor.Seek(104);
        await Ui.Until(() => bench.Player.Time == 104);
        editor.Split();
        Assert.Equal([(100, 104), (104, 110)], editor.Shots.Select(s => (Math.Round(s.Start, 6), Math.Round(s.End, 6))));
        Assert.Equal(2, editor.Shots.Select(s => s.Id).Distinct().Count());
        Assert.Equal(new(100, 104), Rounded(editor.Selection));
    });

    [Fact]
    public void PlaysTheHighlightsAndShowsWhichClipIsOn() => Run(async (bench, editor) =>
    {
        await Open(bench);
        foreach (var at in (double[])[10, 30, 50]) { editor.Select(at, at + 5); editor.AddSelection(); }
        editor.SetPace(editor.Shots[1].Id, 0.5);
        await editor.ShowAsync(Showing.Reel, play: true);
        Assert.Equal([0, 5, 15], editor.ReelStarts.Select(s => Math.Round(s, 6)));
        Assert.Equal(20, editor.Duration, 6);
        Assert.Equal([1, 0.5, 1], bench.Player.Parts.Select(p => p.Pace));
        foreach (var (time, clip) in ((double, int)[])[(0, 0), (4.9, 0), (5, 1), (14.9, 1), (15, 2), (19.9, 2)])
        {
            bench.Player.Time = time;
            editor.Tick();
            Assert.Equal(clip, editor.PlayingShot);
        }
        editor.Close();
        await Ui.Until(() => editor.IsLibraryVideo);
        editor.PlayEnding();
        await Ui.Until(() => editor.Duration == 20 || bench.Player.Parts.Count == 3);
        Assert.Equal(12, bench.Player.Time, 6);
    });

    [Fact]
    public void PreviewStopsWhereTheClipEnds() => Run(async (bench, editor) =>
    {
        await Open(bench);
        editor.Select(100, 110);
        editor.PlaySelection();
        await Ui.Until(() => bench.Player.Time == 100);
        Assert.True(editor.Head.Playing);
        bench.Player.Time = 109.99;
        editor.Tick();
        Assert.True(editor.Head.Playing);
        bench.Player.Time = 110.02;
        editor.Tick();
        Assert.False(editor.Head.Playing);
        await Ui.Until(() => bench.Player.Time == 110);
        Assert.Equal(110, editor.Head.Time);
    });

    [Fact]
    public void DraggingOnlyChasesTheLatestPosition() => Run(async (bench, editor) =>
    {
        await Open(bench);
        bench.Player.Seeks.Clear();
        var slow = bench.Player.Hold = new();
        for (var t = 100; t < 200; t++) editor.Scrub(t, 0.5);
        Assert.Equal(199, editor.Head.Time);
        Assert.Equal([100], bench.Player.Seeks);
        bench.Player.Hold = null;
        slow.SetResult();
        await Ui.Until(() => bench.Player.Time == 199);
        Assert.Equal([100, 199], bench.Player.Seeks);
    });

    [Fact]
    public void GoesFromOneLoudMomentToTheNext() => Run(async (bench, editor) =>
    {
        await Open(bench);
        bench.Media.Loud = [60, 200, 400];
        async Task Go(int direction, double? moment)
        {
            editor.Moment(direction);
            await Ui.Until(() => !editor.FindingMoments);
            if (moment is { } m) Assert.InRange(m, editor.Selection!.Value.Start + 5, editor.Selection.Value.Start + 5.4);
        }
        await Go(1, 60);
        Assert.Equal([60, 200, 400], editor.Moments);
        await Go(1, 200);
        await Go(1, 400);
        await Go(1, 400);
        Assert.Equal("No more loud moments after this", editor.Toast?.Text);
        await Go(-1, 200);
        await Go(-1, 60);
    });

    [Fact]
    public void ExportsAndNeverReplacesItsOwnFootage() => Run(async (bench, editor) =>
    {
        var file = await Open(bench);
        await editor.StartExportAsync();
        Assert.Null(editor.Export);     // nothing to export yet
        editor.Select(100, 110);
        editor.AddSelection();
        await editor.StartExportAsync();
        var choice = Assert.IsType<ExportStage.Options>(editor.Export).Choice;
        Assert.False(choice.AllowsOriginal);        // an MKV can't be copied piece by piece
        Assert.Equal(1080, choice.Height);

        await editor.ExportAsync(choice, file.ToUpperInvariant());
        Assert.Contains("is part of your highlights", editor.Problem?.Text);
        editor.Dismiss();

        var output = Path.Combine(bench.Folder, "out.mp4");
        await editor.ExportAsync(choice, output);
        Assert.Equal(new ExportStage.Done(output, 7), editor.Export);
        Assert.Equal(1080, bench.Media.Exported?.Settings.Height);
        editor.CloseExport();
        Assert.Null(editor.Export);
    });

    [Fact]
    public void ExportsCanBeCancelledAndCanFail() => Run(async (bench, editor) =>
    {
        await Open(bench);
        editor.Select(100, 110);
        editor.AddSelection();
        await editor.StartExportAsync();
        var choice = ((ExportStage.Options)editor.Export!).Choice;
        bench.Media.Hold = new();
        var running = editor.ExportAsync(choice, Path.Combine(bench.Folder, "out.mp4"));
        await Ui.Until(() => editor.Progress == 0.5);
        Assert.True(editor.Exporting);
        editor.CloseExport();
        Assert.True(editor.Exporting);          // putting the window away doesn't stop it
        editor.CancelExport();
        await running;
        Assert.Null(editor.Export);
        Assert.Null(editor.Problem);

        bench.Media.Hold = null;
        bench.Media.Trouble = new EditorException("The disk is full.");
        await editor.StartExportAsync();
        await editor.ExportAsync(choice, Path.Combine(bench.Folder, "out.mp4"));
        Assert.Equal("The export didn't finish. The disk is full.", editor.Problem?.Text);
    });

    [Fact]
    public void AddsWholeVideosInTheOrderTheyWerePlayed() => Run(async (bench, editor) =>
    {
        string Make(string name) => bench.Media.Make(bench.Footage, name, 20);
        string b = Make("Match [abcdefghijk] [clip 5m0s-6m0s].mkv"), a = Make("Match [abcdefghijk] [clip 1m0s-2m0s].mkv"), broken = Path.Combine(bench.Footage, "Broken.mkv");
        File.WriteAllText(broken, "no video");
        await editor.AddWholeAsync([b, broken, Path.Combine(bench.Footage, "notes.txt"), a]);
        Assert.Equal([a, b], editor.Shots.Select(s => s.Path));
        Assert.Equal("“Broken” has no video that this PC can play.", editor.Problem?.Text);
        Assert.Equal("Added 2 clips", editor.Toast?.Text);

        var c = Make("Later.mkv");
        await editor.AddWholeAsync([c], at: 1);
        Assert.Equal([a, c, b], editor.Shots.Select(s => s.Path));
        Assert.Equal("Added “Later”", editor.Toast?.Text);
    });

    [Fact]
    public void ListsTheLibrary() => Run(async (bench, editor) =>
    {
        var day = DateTime.UtcNow.AddDays(-10);
        foreach (var name in (string[])["Part 10.mkv", "Part 2.mkv", "Café.mkv", "notes.txt"])
        {
            File.SetLastWriteTimeUtc(bench.Media.Make(bench.Footage, name), day);
            day = day.AddDays(1);
        }
        editor.Refresh();
        await Ui.Until(() => editor.Videos.Count == 3);
        string Titles(string search, Order order) => string.Join(", ", editor.Listed(search, order).Select(v => v.Name.Title));
        Assert.Equal("Café, Part 2, Part 10", Titles("", Order.Newest));
        Assert.Equal("Part 10, Part 2, Café", Titles("", Order.Oldest));
        Assert.Equal("Café, Part 2, Part 10", Titles("", Order.Name));
        Assert.Equal("Café", Titles(" cafe ", Order.Newest));
        // A new recording appears by itself.
        bench.Media.Make(bench.Footage, "New.mkv");
        await Ui.Until(() => editor.Videos.Count == 4);
    });

    private static Selection? Rounded(Selection? s) => s is { } v ? new(Math.Round(v.Start, 6), Math.Round(v.End, 6)) : null;
}
