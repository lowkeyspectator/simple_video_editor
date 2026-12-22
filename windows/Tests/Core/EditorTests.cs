using System.Text.Json;
using System.Text.Json.Nodes;
using SimpleVideoEditor.Mp4;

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

    /// <summary>
    /// A Mac can give the highlights music and fades. Whatever is done to them here, both must still be there afterwards,
    /// and so must the music's own file. The same goes for anything else that another version saved.
    /// </summary>
    [Fact]
    public void KeepsWhatOtherVersionsSavedWhateverHappens() => Ui.Run(async () =>
    {
        using var bench = new Bench();
        var editor = bench.Editor;
        string file = bench.Media.Make(bench.Footage, "Game.mkv", 600), other = bench.Media.Make(bench.Footage, "Another one.mkv", 600);
        var shots = Directory.CreateDirectory(Path.Combine(bench.Home, "Shots")).FullName;
        string song = Path.Combine(shots, "music-6F9619FF-8B86-D011-B42D-00CF4FC964FF.m4a"), unused = Path.Combine(shots, "0123456789abcdef.mkv");
        File.WriteAllText(song, "la la la");
        string Clip(string title, string path) => $$"""
            { "id": "{{Guid.NewGuid()}}", "path": {{JsonSerializer.Serialize(path)}}, "title": "{{title}}", "start": 10, "end": 20,
              "sourceDuration": 600, "sourceSize": {{new FileInfo(path).Length}}, "effects": [ { "name": "{{title}}", "by": 0.25 } ] }
            """;
        var saved = $$"""
            { "fade": "crossfade", "shots": [ {{Clip("one", file)}}, {{Clip("two", other)}} ], "later": [ 1, null, { "a": {} } ],
              "music": { "file": "{{Path.GetFileName(song)}}", "title": "Song", "volume": 0.5, "beat": 120 } }
            """;
        File.WriteAllText(bench.List, saved);
        var before = JsonNode.Parse(saved)!;

        async Task Check(int clips, string after)
        {
            Assert.True(await editor.FinishAsync(TimeSpan.FromSeconds(10)), $"never finished after {after}");
            var list = JsonNode.Parse(File.ReadAllText(bench.List))!;
            foreach (var name in (string[])["fade", "music", "later"]) Assert.True(JsonNode.DeepEquals(before[name], list[name]), $"“{name}” is gone after {after}");
            var all = list["shots"]!.AsArray();
            Assert.True(clips == all.Count, $"{all.Count} clips instead of {clips} after {after}");
            foreach (var clip in all)
                if ((string?)clip!["title"] is ("one" or "two") and var title) Assert.True((string?)clip["effects"]?[0]?["name"] == title, $"a clip's effects are gone after {after}");
            Assert.True(File.Exists(song), $"the music's file is gone after {after}");
        }

        editor.Start();
        await Check(2, "opening it");
        var one = editor.Shots[0].Id;
        await editor.ShowAsync(Showing.Trim(one));
        editor.Select(12, 18);
        await Check(2, "trimming");
        editor.Seek(15);
        editor.Split();
        await Check(3, "splitting");
        editor.Duplicate(one);
        editor.Move(one, 2);
        editor.SetPace(one, 0.5);
        editor.SetLevel(one, 0.25);
        await Check(4, "duplicating, moving and adjusting");
        editor.Undo();
        editor.Undo();
        editor.Redo();
        await Check(4, "undo and redo");
        await editor.ShowAsync(Showing.Video(file));
        editor.Select(100, 110);
        editor.AddSelection();
        await editor.AddWholeAsync([other]);
        await Check(6, "adding clips");

        editor.GoHome();
        var folder = Directory.CreateDirectory(Path.Combine(bench.Folder, "moved")).FullName;
        File.Move(file, Path.Combine(folder, "Game.mkv"));
        editor.Folder = folder;
        await Ui.Until(() => editor.Shots.Count(s => s.Path.StartsWith(folder, StringComparison.Ordinal)) == 4);
        await Check(6, "finding a video that was moved");
        File.Delete(other);
        foreach (var copy in Directory.GetFiles(shots, "*.mkv")) File.Delete(copy);
        editor.Refresh();
        var two = editor.Shots.First(s => s.Path == other).Id;
        await Ui.Until(() => !editor.Located.ContainsKey(two));
        await editor.RelinkAsync(two, bench.Media.Make(Path.Combine(bench.Folder, "elsewhere"), "Another version.mkv", 600));
        await Check(6, "choosing another version of a video");

        foreach (var s in editor.Shots) editor.Remove(s.Id);
        await Check(0, "removing every clip");
        for (var i = 0; i < 6; i++) editor.Undo();
        await Check(6, "bringing them back");
        for (var i = 0; i < 2; i++)
        {
            File.WriteAllText(unused, "a copy that no clip needs");
            editor = await bench.Restart();
            await Ui.Until(() => !File.Exists(unused));
            await Check(6, "opening the app again");
        }
        Assert.True(await editor.FinishAsync(TimeSpan.FromSeconds(10)));
        File.WriteAllText(bench.List, "damaged");
        editor = await bench.Restart();
        Assert.Contains("damaged", editor.Problem?.Text);
        editor.Remove(editor.Shots[0].Id);
        await Check(5, "coming back from the backup");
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
        Assert.Equal("Can't find the footage for: Game. Choose “Find…” next to a missing clip to show where its video is now, or remove the clip.", editor.Problem?.Text);
        Assert.Equal(Screen.Library, editor.Showing.Screen);
        editor.Dismiss();
        await Ui.Until(() => editor.Located.Count == 0 && !editor.Looking);

        await editor.RelinkAsync(editor.Shots[0].Id, Path.Combine(bench.Folder, "nope.mkv"));
        Assert.Equal(("This video can't be used", "“nope” has no video that this PC can play."), (editor.Problem?.Title, editor.Problem?.Text));
        Assert.Null(editor.Checking);
        editor.Dismiss();

        var hold = new TaskCompletionSource();
        bench.Media.Slow = (short_, hold);
        var running = editor.RelinkAsync(editor.Shots[0].Id, short_);
        await Ui.Until(() => editor.Checking == editor.Shots[0].Id);
        await editor.RelinkAsync(editor.Shots[0].Id, elsewhere);
        Assert.Null(editor.Problem);
        Assert.Equal(editor.Shots[0].Id, editor.Checking);
        hold.SetResult();
        bench.Media.Slow = null;
        await running;
        Assert.Null(editor.Checking);
        Assert.Equal(("This is a different video", "“Other.mkv” is 0:20 long, but the missing video was 10:00. It isn't the same video, so the clips would show the wrong moments."), (editor.Problem?.Title, editor.Problem?.Text));
        editor.Dismiss();
        await editor.RelinkAsync(editor.Shots[0].Id, elsewhere);
        Assert.Null(editor.Problem);
        Assert.Equal(elsewhere, editor.Shots[0].Path);
        await editor.ShowAsync(Showing.Reel);
        Assert.Null(editor.Problem);
    });

    [Fact]
    public void DuplicatesSlowsAndMutesAMissingClip() => Run(async (bench, editor) =>
    {
        var file = await Open(bench);
        editor.Select(10, 20);
        editor.AddSelection();
        Assert.True(await editor.FinishAsync(TimeSpan.FromSeconds(10)));
        editor.GoHome();
        File.Delete(file);
        Directory.Delete(Path.Combine(bench.Home, "Shots"), true);
        editor.Refresh();
        await Ui.Until(() => editor.Located.Count == 0 && !editor.Looking);

        var id = editor.Shots[0].Id;
        editor.Duplicate(id);
        editor.SetPace(id, 0.5);
        editor.SetLevel(id, 0);
        Assert.Equal((id, 0.5, 0.0, editor.Shots[0].Title, 1.0, 1.0), (editor.Shots[0].Id, editor.Shots[0].Pace, editor.Shots[0].Loudness, editor.Shots[1].Title, editor.Shots[1].Pace, editor.Shots[1].Loudness));
        Assert.NotEqual(id, editor.Shots[1].Id);
        Assert.Equal(editor.Shots[0].Path, editor.Shots[1].Path);
        await Ui.Until(() => !editor.Looking);
        Assert.True(await editor.FinishAsync(TimeSpan.FromSeconds(10)));
        Assert.Empty(editor.Located);
        Assert.Null(editor.Problem);

        editor.Undo();
        Assert.Equal((2, 0.5, 1.0), (editor.Shots.Count, editor.Shots[0].Pace, editor.Shots[0].Loudness));
        editor.Undo();
        Assert.Equal((2, 1.0, 1.0), (editor.Shots.Count, editor.Shots[0].Pace, editor.Shots[0].Loudness));
        editor.Undo();
        Assert.Equal((id, 1.0, 1.0), (Assert.Single(editor.Shots).Id, editor.Shots[0].Pace, editor.Shots[0].Loudness));
        Assert.True(await editor.FinishAsync(TimeSpan.FromSeconds(10)));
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
    public void TheHighlightsGoOnFromTheSameMomentWhenAClipChanges() => Run(async (bench, editor) =>
    {
        var file = await Open(bench);
        foreach (var at in (double[])[10, 30, 50]) { editor.Select(at, at + 5); editor.AddSelection(); }
        Guid a = editor.Shots[0].Id, b = editor.Shots[1].Id, c = editor.Shots[2].Id;
        async Task Goes(double to, int clip, Action change)
        {
            var playing = editor.Head.Playing;
            var marks = 0;
            void Count(object? sender, System.ComponentModel.PropertyChangedEventArgs e) { if (e.PropertyName == nameof(Editor.PlayingShot)) marks++; }
            var before = editor.PlayingShot;
            editor.PropertyChanged += Count;
            change();
            Assert.False(editor.Ready);
            Assert.Equal(clip, editor.PlayingShot);
            await Ui.Until(() => editor.Ready);
            editor.PropertyChanged -= Count;
            Assert.Equal((Showing.Reel, clip, playing), (editor.Showing, editor.PlayingShot, bench.Player.Playing));
            Assert.Equal((to, to), (Math.Round(bench.Player.Time, 6), Math.Round(editor.Head.Time, 6)));
            Assert.Equal(editor.Shots.Select(s => (s.Pace, s.Loudness)), bench.Player.Parts.Select(p => (p.Pace, p.Volume)));
            // The list of clips scrolls to the one that is marked, so nothing else may be marked in between.
            Assert.Equal(before == clip ? 0 : 1, marks);
        }

        await editor.ShowAsync(Showing.Reel, 6, play: true);
        bench.Player.Time = 7;      // 2 s into the second one. The screen lags behind that.
        await Goes(7, 1, () => editor.SetLevel(b, 0.5));
        await Goes(9, 1, () => editor.SetPace(b, 0.5));     // in slow motion, that moment comes later
        await Goes(4, 0, () => editor.Move(b, 0));
        await Goes(4, 0, () => editor.SetLevel(c, 0));
        await Goes(4, 0, () => editor.Duplicate(b));
        await Goes(4, 0, editor.Undo);
        await Goes(9, 1, () => editor.Move(c, 0));
        // On with the next one, if there is one.
        await Goes(5, 1, () => editor.Remove(b));
        await Goes(0, 0, () => editor.Remove(a));
        await Goes(0, 0, editor.Undo);
        await Goes(0, 0, editor.Undo);
        bench.Player.Time = 8;
        editor.Tick();
        foreach (var (to, clip) in ((double, int)[])[(3, 0), (3, 0), (8, 1), (6.5, 1), (6.5, 1)]) await Goes(to, clip, editor.Undo);
        foreach (var (to, clip) in ((double, int)[])[(6.5, 1), (8, 1)]) await Goes(to, clip, editor.Redo);

        // A clip was made shorter. What it lost can't be shown.
        await editor.ShowAsync(Showing.Trim(a));
        editor.Select(12, 15);
        await editor.ShowAsync(Showing.Reel, 1);
        await Goes(3, 0, editor.Undo);
        editor.Seek(1);
        await Goes(0, 0, editor.Redo);
        await Goes(2, 0, editor.Undo);
        editor.Seek(4.95);
        await Goes(2.9, 0, editor.Redo);

        // Two changes in a hurry, the second before anything can be seen of the first.
        var until = new TaskCompletionSource();
        await Goes(20.8, 2, () =>
        {
            bench.Media.Slow = (file, until);
            editor.SetPace(a, 0.5);
            editor.Move(a, 2);
            until.SetResult();
        });

        foreach (var s in editor.Shots) editor.Remove(s.Id);
        Assert.Equal((Showing.Library, null), (editor.Showing, editor.PlayingShot));
        editor.Undo();
        Assert.Equal(Showing.Library, editor.Showing);
    });

    [Fact]
    public void ClosingAClipLeadsBackToWhereItWasOpened() => Run(async (bench, editor) =>
    {
        var file = await Open(bench);
        foreach (var at in (double[])[10, 30, 50]) { editor.Select(at, at + 5); editor.AddSelection(); }
        editor.Seek(200);
        var clip = Showing.Trim(editor.Shots[0].Id);
        async Task Back(Showing to, Action leave)
        {
            leave();
            await Ui.Until(() => editor.Showing == to && editor.Ready == (to != Showing.Library));
            if (to != Showing.Library) Assert.Equal(200, bench.Player.Time, 3);
        }

        // The highlights and the clips were opened while a video was on screen.
        await editor.ShowAsync(Showing.Reel);
        await editor.ShowAsync(clip);
        await Back(Showing.Video(file), editor.Close);
        // Undo takes away the very clip that is being trimmed.
        await editor.ShowAsync(Showing.Trim(editor.Shots[^1].Id));
        await Back(Showing.Video(file), editor.Undo);

        // Nothing that is opened from the library leads back to the video that was open before.
        await editor.ShowAsync(Showing.Reel);
        await Back(Showing.Library, () => editor.Show(Showing.Library));
        await editor.ShowAsync(clip);
        await Back(Showing.Library, editor.Close);
        await editor.ShowAsync(Showing.Video(file), 200);
        await editor.ShowAsync(Showing.Reel);
        await Back(Showing.Library, () => { foreach (var s in editor.Shots) editor.Remove(s.Id); });
        editor.Undo();
        await editor.ShowAsync(Showing.Trim(editor.Shots[0].Id));
        await Back(Showing.Library, editor.Close);
    });

    [Fact]
    public void PreviewStopsWhereTheClipEnds() => Run(async (bench, editor) =>
    {
        await Open(bench);
        editor.Select(100, 110);
        editor.PlaySelection();
        await Ui.Until(() => bench.Player.Time == 100);
        Assert.True(editor.Head.Playing);
        Assert.Equal((2, 10), (editor.Until(102), editor.Until(double.PositiveInfinity)));
        editor.SetRate(2);
        Assert.Equal((1, 5, 0), (editor.Until(102), editor.Until(500), editor.Until(90)));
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
    public void AnExportThatHadToTakeAnotherNameIsFinishedAllTheSame() => Run(async (bench, editor) =>
    {
        await Open(bench);
        editor.Select(100, 110);
        editor.AddSelection();
        await editor.StartExportAsync();
        var choice = Assert.IsType<ExportStage.Options>(editor.Export).Choice;
        // Another app has the old video open, so the new one is next to it.
        string wanted = Path.Combine(bench.Folder, "Game.mp4"), made = Path.Combine(bench.Folder, "Game 2.mp4");
        bench.Media.Instead = made;
        await editor.ExportAsync(choice, wanted);
        Assert.Equal(new ExportStage.Done(made, 7, "“Game.mp4” is open in another app, so the new video has another name."), editor.Export);
        Assert.Null(editor.Problem);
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
        // A new recording appears by itself, and goes when it gets a name that isn't a video's.
        var fresh = bench.Media.Make(bench.Footage, "New.mkv");
        await Ui.Until(() => editor.Videos.Count == 4);
        File.Move(fresh, Path.ChangeExtension(fresh, ".part"));
        await Ui.Until(() => editor.Videos.Count == 3);
    });

    [Fact]
    public void AFolderNeverLooksEmptyWhileItIsRead() => Ui.Run(async () =>
    {
        using var bench = new Bench();
        var editor = bench.Editor;
        bench.Media.Make(bench.Footage, "Game.mkv");
        var empty = false;
        editor.PropertyChanged += (_, _) => empty |= !editor.Scanning && editor.Videos.Count == 0;
        editor.Start();
        await Ui.Until(() => !editor.Scanning);
        Assert.Single(editor.Videos);
        Assert.False(empty);
    });

    [Fact]
    public void NoticesFootageThatGoesAndComesBack() => Run(async (bench, editor) =>
    {
        var file = await Open(bench);
        editor.Select(10, 20);
        editor.AddSelection();
        Assert.True(await editor.FinishAsync(TimeSpan.FromSeconds(10)));
        Directory.Delete(Path.Combine(bench.Home, "Shots"), true);
        File.Move(file, file + ".away");
        editor.Refresh();
        await Ui.Until(() => editor.Located.Count == 0);
        File.Move(file + ".away", file);
        editor.Refresh();
        await Ui.Until(() => editor.Located.Count == 1);
    });

    [Fact]
    public void AVideoThatWasMovedIsFoundByItsNameAndSize() => Run(async (bench, editor) =>
    {
        var file = await Open(bench);
        editor.Select(10, 20);
        editor.AddSelection();
        editor.Select(30, 40);
        editor.AddSelection();
        Assert.True(await editor.FinishAsync(TimeSpan.FromSeconds(10)));
        editor.GoHome();
        var before = editor.Shots;
        // Its folder was moved, the safe copies are gone, and another video there has the same name but not the same size.
        Directory.Delete(Path.Combine(bench.Home, "Shots"), true);
        var folder = Directory.CreateDirectory(Path.Combine(bench.Folder, "moved")).FullName;
        var now = Path.Combine(folder, Path.GetFileName(file));
        File.Move(file, now);
        File.AppendAllText(now, "?");
        editor.Folder = folder;
        await Ui.Until(() => editor.Videos.Count == 1 && editor.Located.Count == 0 && !editor.Looking);
        Assert.Equal(before, editor.Shots);

        using (var stream = File.OpenWrite(now)) stream.SetLength(stream.Length - 1);
        editor.Refresh();
        await Ui.Until(() => editor.Located.Count == 2);
        Assert.Equal([now, now], editor.Shots.Select(s => s.Path));
        Assert.Equal(before.Select(s => s.Id), editor.Shots.Select(s => s.Id));
        Assert.True(await editor.FinishAsync(TimeSpan.FromSeconds(10)));
        Assert.Equal(now, new Store(bench.Home).Load().Shots[0].Path);
        // There is nothing to undo about it. What came before is found again, too.
        editor.Undo();
        Assert.Single(editor.Shots);
        await Ui.Until(() => editor.Shots[0].Path == now);
    });

    [Fact]
    public void AsksAboutAVideoThatMayBeAnotherOne() => Run(async (bench, editor) =>
    {
        var file = await Open(bench);
        editor.Select(10, 20);
        editor.AddSelection();
        editor.Select(599, 599.9);
        editor.AddSelection();
        Assert.True(await editor.FinishAsync(TimeSpan.FromSeconds(10)));
        editor.GoHome();
        File.Delete(file);
        Directory.Delete(Path.Combine(bench.Home, "Shots"), true);
        editor.Refresh();
        await Ui.Until(() => editor.Located.Count == 0);
        var ids = editor.Shots.Select(s => s.Id).ToList();
        string Make(string name, double duration) => bench.Media.Make(Path.Combine(bench.Folder, "elsewhere"), name, duration);
        var asked = new List<string>();
        var answer = false;
        Task<bool> Ask(string text) { asked.Add(text); return Task.FromResult(answer); }

        await editor.RelinkAsync(ids[0], Make("Too short.mkv", 599.05), Ask);
        Assert.Equal(("This is a different video", "“Too short.mkv” ends before one of the clips begins, so it can't be used."), (editor.Problem?.Title, editor.Problem?.Text));
        editor.Dismiss();
        Assert.Empty(asked);
        await editor.RelinkAsync(ids[0], Make("Shorter.mkv", 599.5), Ask);
        Assert.Contains("almost as long", Assert.Single(asked));
        Assert.Equal(ids, editor.Shots.Select(s => s.Id));
        await editor.RelinkAsync(ids[0], Make("Another version.mkv", 600), Ask);
        Assert.Contains("it isn't the same file", asked[^1]);
        Assert.Equal(file, editor.Shots[0].Path);

        // Yes. Both get new identities, so that copies made of it are never taken for copies of the lost one.
        answer = true;
        var other = Make("Shorter.mkv", 599.5);
        await editor.RelinkAsync(ids[0], other, Ask);
        Assert.Equal([other, other], editor.Shots.Select(s => s.Path));
        Assert.Equal(599.5, editor.Shots[1].End);
        Assert.Empty(editor.Shots.Select(s => s.Id).Intersect(ids));
        Assert.Equal("Footage found for 2 clips", editor.Toast?.Text);
        Assert.True(await editor.FinishAsync(TimeSpan.FromSeconds(10)));
        Assert.All(editor.Shots, s => Assert.NotNull(s.Copy));
        editor.Undo();
        Assert.Equal(ids, editor.Shots.Select(s => s.Id));
        Assert.True(await editor.FinishAsync(TimeSpan.FromSeconds(10)));
        Assert.Empty(editor.Located);
    });

    [Fact]
    public void ChoosingAVideoThatIsBackInItsPlaceFindsItsClips() => Run(async (bench, editor) =>
    {
        var file = await Open(bench);
        editor.Select(10, 20);
        editor.AddSelection();
        Assert.True(await editor.FinishAsync(TimeSpan.FromSeconds(10)));
        editor.GoHome();
        File.Move(file, file + ".away");
        Directory.Delete(Path.Combine(bench.Home, "Shots"), true);
        editor.Refresh();
        await Ui.Until(() => editor.Located.Count == 0);
        File.Move(file + ".away", file);
        await editor.RelinkAsync(editor.Shots[0].Id, file);
        await Ui.Until(() => editor.Located.Count == 1);
        Assert.Equal("Footage found", editor.Toast?.Text);
        Assert.Equal(file, editor.Located[editor.Shots[0].Id].File);
    });

    [Fact]
    public void KeepsTryingToSave() => Run(async (bench, editor) =>
    {
        await Open(bench);
        // No folder can be made where a file has its name.
        File.WriteAllText(bench.Home, "in the way");
        // Which of the two is told first depends on how busy the computer is.
        var told = new List<string>();
        editor.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(Editor.Problem) && editor.Problem is { } p) told.Add(p.Text); };
        editor.Select(10, 20);
        editor.AddSelection();
        Assert.True(editor.Unsaved);
        await Ui.Until(() => told.Count == 2 && !editor.Securing);
        Assert.Single(told, t => t.StartsWith("Your highlights list can't be saved right now.", StringComparison.Ordinal));
        Assert.Single(told, t => t.StartsWith("Couldn't keep a safe copy of “Game”. Don't delete the original video. (", StringComparison.Ordinal));
        editor.Dismiss();
        Assert.True(editor.IsLibraryVideo);     // nothing is wrong with what is on screen
        Assert.True(editor.Unsaved);

        File.Delete(bench.Home);
        await Ui.Until(() => !editor.Unsaved);
        Assert.Equal("Your highlights list is saved again", editor.Toast?.Text);
        Assert.Equal(editor.Shots, new Store(bench.Home).Load().Shots);
    });

    [Fact]
    public void TellsOnceAboutAllTheCopiesThatFailed() => Run(async (bench, editor) =>
    {
        Directory.CreateDirectory(bench.Home);
        File.WriteAllText(Path.Combine(bench.Home, "Shots"), "in the way");
        var told = new List<string>();
        editor.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(Editor.Problem) && editor.Problem is { } p) told.Add(p.Text); };
        await editor.AddWholeAsync(((string[])["A.mkv", "B.mkv", "C.mkv", "D.mkv"]).Select(n => bench.Media.Make(bench.Footage, n)));
        var titles = editor.Shots.Select(s => s.Title).ToList();
        Assert.Equal(4, titles.Count);
        Assert.True(await editor.FinishAsync(TimeSpan.FromSeconds(10)));
        Assert.StartsWith($"Couldn't keep safe copies of “{titles[0]}”, “{titles[1]}” and 2 more. Don't delete the original videos. (", Assert.Single(told));
    });

    [Fact]
    public void AProblemOnlyClosesWhatCannotBeShown() => Run(async (bench, editor) =>
    {
        // Something else goes wrong while a video is still opening.
        string file = bench.Media.Make(bench.Footage, "Slow.mkv"), broken = Path.Combine(bench.Footage, "Broken.mkv");
        File.WriteAllText(broken, "no video");
        var until = new TaskCompletionSource();
        bench.Media.Slow = (file, until);
        var opening = editor.ShowAsync(Showing.Video(file));
        await editor.AddWholeAsync([broken]);
        Assert.NotNull(editor.Problem);
        editor.Dismiss();
        until.SetResult();
        await opening;
        Assert.Equal(Showing.Video(file), editor.Showing);
        Assert.True(editor.Ready);

        bench.Player.Trouble = new EditorException("It can't be played.");
        await editor.ShowAsync(Showing.Video(file));
        Assert.Equal("It can't be played.", editor.Problem?.Text);
        Assert.Equal(Showing.Video(file), editor.Showing);
        editor.Dismiss();
        Assert.Equal(Showing.Library, editor.Showing);

        // It stops working later. Another part of it may still play.
        bench.Player.Trouble = null;
        await editor.ShowAsync(Showing.Video(file));
        bench.Player.Fail(new EditorException("The graphics chip is gone."));
        Assert.Equal("The graphics chip is gone.", editor.Problem?.Text);
        editor.Dismiss();
        Assert.Equal((Showing.Video(file), true), (editor.Showing, editor.Ready));
    });

    [Fact]
    public void SaysWhatCanNotBePlayedInTheWordsOfTheScreen() => Run(async (bench, editor) =>
    {
        var file = await Open(bench);
        editor.Select(10, 20);
        editor.AddSelection();
        editor.GoHome();
        foreach (var (what, words) in ((Showing, string)[])
        [
            (Showing.Video(file), "This video can't be played here."),
            (Showing.Trim(editor.Shots[0].Id), "This clip can't be played here."),
            (Showing.Reel, "Your highlights can't be played here. You can still try to export them."),
        ])
        {
            // Whatever is wrong with it, there is nothing to see, so its screen closes.
            foreach (var trouble in (Exception[])[EditorException.NoVideo("Game"), new InvalidOperationException("0x887A0005"), new EditorException("It can't be read.", new IOException())])
            {
                bench.Player.Trouble = trouble;
                await editor.ShowAsync(what);
                Assert.Equal((words, null), (editor.Problem?.Text, editor.Problem?.Store));
                editor.Dismiss();
                Assert.Equal(Showing.Library, editor.Showing);
            }
            // It only stopped part-way, so it stays.
            bench.Player.Trouble = null;
            await editor.ShowAsync(what);
            bench.Player.Fail(EditorException.NoVideo("Game"));
            Assert.Equal(words, editor.Problem?.Text);
            editor.Dismiss();
            Assert.Equal((what, true), (editor.Showing, editor.Ready));
            // Where to get what is missing says more than that it can't be played.
            bench.Player.Fail(new MissingCodecException("Game", "HEVC", "ms-windows-store://pdp/?ProductId=1"));
            Assert.Equal(("This PC can't play “Game” yet. It uses HEVC, which needs an add-on from the Microsoft Store.", "ms-windows-store://pdp/?ProductId=1"), (editor.Problem?.Text, editor.Problem?.Store));
            editor.GoHome();
        }
    });

    [Fact]
    public void AClipThatIsGoneIsNotOpened() => Run(async (bench, editor) =>
    {
        await editor.ShowAsync(Showing.Trim(Guid.NewGuid()));
        Assert.Equal(Showing.Library, editor.Showing);
        Assert.Null(editor.Problem);
    });

    [Fact]
    public void UndoWhileAClipIsStillOpening() => Run(async (bench, editor) =>
    {
        var file = await Open(bench);
        editor.Select(100, 110);
        editor.AddSelection();
        var clip = Showing.Trim(editor.Shots[0].Id);
        await editor.ShowAsync(clip);
        editor.Select(100, 130);
        var until = new TaskCompletionSource();
        bench.Media.Slow = (file, until);
        var opening = editor.ShowAsync(clip);
        editor.Undo();
        until.SetResult();
        await opening;
        await Ui.Until(() => editor.Ready);
        Assert.Equal(clip, editor.Showing);
        Assert.Equal(new(100, 110), Rounded(editor.Selection));
    });

    [Fact]
    public void RedoOpensTheCopyThatReachesFarEnough() => Run(async (bench, editor) =>
    {
        var file = Path.Combine(bench.Footage, "Game.mp4");
        File.Copy(Samples.Get("x264.mp4"), file);
        bench.Media.Files[file] = MediaInfo.From(Movie.Read(file))!;
        async Task<string> Copy()
        {
            Assert.True(await editor.FinishAsync(TimeSpan.FromSeconds(10)));
            var copy = Path.Combine(bench.Home, "Shots", editor.Shots[0].Copy!.File);
            bench.Media.Files[copy] = MediaInfo.From(Movie.Read(copy))!;
            return copy;
        }
        await editor.ShowAsync(Showing.Video(file));
        editor.Select(8, 9);
        editor.AddSelection();
        var clip = Showing.Trim(editor.Shots[0].Id);
        var near = await Copy();
        await editor.ShowAsync(clip);
        editor.Select(8, 14.5);
        var far = await Copy();
        Assert.NotEqual(near, far);

        editor.Undo();
        File.Delete(file);
        await editor.ShowAsync(clip);
        Assert.Equal(near, Assert.Single(bench.Player.Parts).File);
        editor.Redo();
        await Ui.Until(() => editor.Ready && bench.Player.Parts is [var part] && part.File == far);
        Assert.Equal(6.5, editor.Selection!.Value.Length, 3);
    });

    [Fact]
    public void AnEdgeThatStaysIsNotAChange() => Run(async (bench, editor) =>
    {
        await Open(bench);
        editor.Select(100, 110);
        editor.AddSelection();
        Assert.True(await editor.FinishAsync(TimeSpan.FromSeconds(10)));
        await editor.ShowAsync(Showing.Trim(editor.Shots[0].Id));
        var before = editor.Shots;
        editor.Preview(95, 110);
        editor.Select(100, 110);        // put back
        Assert.Same(before, editor.Shots);
        Assert.Equal(editor.Selection, editor.Draft);

        // Clips made elsewhere can begin between two pictures. Only the edge that moves is changed.
        new Store(bench.Home).Save([editor.Shots[0] with { Start = 100.01, End = 110.02 }]);
        editor = await bench.Restart();
        await editor.ShowAsync(Showing.Trim(editor.Shots[0].Id));
        editor.Select(editor.Selection!.Value.Start, 105);
        Assert.Equal((100.01, 105.0), (editor.Shots[0].Start, Math.Round(editor.Shots[0].End, 6)));
    });

    [Fact]
    public void TheLastPictureIsPartOfAClipThatEndsThere() => Run(async (bench, editor) =>
    {
        await Open(bench);
        editor.Seek(600);
        Assert.InRange(editor.Head.Time, 599.9, 599.99);
        editor.MarkEnd();
        Assert.Equal(new(592, 600), Rounded(editor.Selection));
        editor.Selection = null;
        editor.Grab();
        Assert.Equal((592.0, 600.0), (Math.Round(editor.Shots[0].Start, 6), editor.Shots[0].End));
        // There is nothing left to play there.
        editor.TogglePlay();
        Assert.Equal(0, editor.Head.Time);
    });

    [Theory, InlineData(0.04), InlineData(0.09), InlineData(0.3)]
    public void VideosOfABlinkCanBeUsed(double duration) => Run(async (bench, editor) =>
    {
        await Open(bench, "Blink.mkv", duration);
        editor.MarkStart();
        editor.MarkEnd();
        editor.Preview(duration / 2, duration / 3);
        editor.Select(0, duration);
        Assert.Equal(new(0, duration), editor.Selection);
        editor.AddSelection();
        await editor.ShowAsync(Showing.Trim(editor.Shots[0].Id));
        editor.Split();
        editor.Select(duration, 0);
        Assert.InRange(editor.Shots[0].Length, 0.001, duration);
        await editor.ShowAsync(Showing.Reel);
        Assert.Null(editor.Problem);
    });

    [Fact]
    public void LoudMomentsGoOnFromTheLastOne() => Run(async (bench, editor) =>
    {
        await Open(bench, duration: 50);        // so short that all of it is selected at first
        bench.Media.Loud = [10, 20, 30, 40];
        async Task Next(double moment)
        {
            editor.Moment(1);
            await Ui.Until(() => !editor.FindingMoments);
            Assert.Equal(moment - 5.2, editor.Selection!.Value.Start, 1);
        }
        await Next(10);
        editor.Select(3, 19);           // trimmed until the next one is nearly in it
        await Next(20);
        editor.AddSelection();
        await Next(30);
        editor.Seek(1);                 // the person went elsewhere
        await Next(10);
    });

    [Fact]
    public void SaysOnceWhyAVideoIsSilent() => Run(async (bench, editor) =>
    {
        var file = bench.Media.Make(bench.Footage, "Camcorder.mts");
        bench.Media.Files[file] = bench.Media.Files[file] with { HasSound = false, Unheard = "Dolby Digital" };
        await editor.ShowAsync(Showing.Video(file));
        var toast = editor.Toast;
        Assert.Equal("No sound: this PC can't play Dolby Digital", toast?.Text);
        await editor.ShowAsync(Showing.Library);
        await editor.ShowAsync(Showing.Video(file));
        Assert.Same(toast, editor.Toast);
    });

    [Fact]
    public void SaysWhatMayKeepAnExportFromBeingWritten() => Run(async (bench, editor) =>
    {
        var file = await Open(bench);
        editor.Select(100, 110);
        editor.AddSelection();
        await editor.StartExportAsync();
        var choice = ((ExportStage.Options)editor.Export!).Choice;
        var output = Path.Combine(bench.Folder, "out.mp4");
        bench.Media.Trouble = new EditorException("Files can't be saved in “Videos”. Choose another folder.", new UnauthorizedAccessException());
        await editor.ExportAsync(choice, output);
        Assert.Equal("The export didn't finish. Files can't be saved in “Videos”. Choose another folder. If Windows Security guards your folders, allow simple_video_editor under “Controlled folder access”.", editor.Problem?.Text);

        bench.Media.Trouble = new FileNotFoundException("What?");
        File.Delete(file);
        await editor.ExportAsync(choice, output);
        Assert.StartsWith("The export didn't finish. Can't find the footage for: Game. ", editor.Problem?.Text);
    });

    private static Selection? Rounded(Selection? s) => s is { } v ? new(Math.Round(v.Start, 6), Math.Round(v.End, 6)) : null;
}
