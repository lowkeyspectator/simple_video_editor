namespace SimpleVideoEditor.Tests;

/// <summary>Videos that are only in the cloud. The library shows them as they are, and whoever needs one is told about the download.</summary>
public class CloudTests
{
    private static void Run(Func<Bench, Editor, Task> test) => Ui.Run(async () =>
    {
        using var bench = new Bench();
        bench.Editor.Start();
        await test(bench, bench.Editor);
    });

    private static void Send(Bench bench, string file) { lock (bench.Media.Distant) bench.Media.Distant.Add(file); }

    /// <summary>A video that only looks as if it was in the folder.</summary>
    private static string Far(Bench bench, string name, double duration = 600)
    {
        var file = bench.Media.Make(bench.Footage, name, duration);
        Send(bench, file);
        return file;
    }

    /// <summary>A clip whose video went to the cloud before anything of it was kept here.</summary>
    private static async Task<(string File, Guid Clip)> FarClip(Bench bench)
    {
        var editor = bench.Editor;
        var file = bench.Media.Make(bench.Footage, "Far.mkv", 40);
        await editor.AddWholeAsync([file]);
        Send(bench, file);
        Assert.True(await editor.FinishAsync(TimeSpan.FromSeconds(10)));
        var clip = Assert.Single(editor.Shots);
        Assert.Null(clip.Copy);
        Assert.Empty(bench.Media.Fetched);
        // It isn't missing, or people would be asked to look for it.
        Assert.Equal(file, editor.Located[clip.Id].File);
        return (file, clip.Id);
    }

    [Fact]
    public void DownloadsWhatSomebodyOpensAndNothingElse() => Run(async (bench, editor) =>
    {
        var file = Far(bench, "Game.mkv");
        Far(bench, "Other game.mkv");
        editor.Refresh();
        await Ui.Until(() => editor.Videos.Count(v => v.Away) == 2);
        Assert.Empty(bench.Media.Fetched);

        bench.Media.Line = new();
        var opening = editor.ShowAsync(Showing.Video(file));
        await Ui.Until(() => editor.Fetching?.Progress == 0.5);
        Assert.Equal(new Fetching("Game", 1, 1, new FileInfo(file).Length, 0.5), editor.Fetching);
        Assert.Equal((Showing.Video(file), 0), (editor.Showing, editor.Duration));
        bench.Media.Line.SetResult();
        await opening;
        Assert.Null(editor.Fetching);
        Assert.Null(editor.Problem);
        Assert.Equal(600, editor.Duration);
        Assert.Equal([file], bench.Media.Fetched);
        await Ui.Until(() => editor.Videos.Count(v => v.Away) == 1);
        Assert.Equal("Other game", editor.Videos.Single(v => v.Away).Name.Title);
    });

    [Fact]
    public void GoesBackWhenTheDownloadIsStopped() => Run(async (bench, editor) =>
    {
        var (far, _) = await FarClip(bench);
        bench.Media.Line = new();
        var opening = editor.ShowAsync(Showing.Video(far));
        await Ui.Until(() => editor.Fetching is not null);
        editor.StopFetching();
        await opening;
        Assert.Equal((Showing.Library, null, null), (editor.Showing, editor.Fetching, editor.Problem));

        var near = bench.Media.Make(bench.Footage, "Near.mkv", 600);
        await editor.ShowAsync(Showing.Video(near));
        editor.Seek(100);
        opening = editor.ShowAsync(Showing.Reel);
        await Ui.Until(() => editor.Fetching is not null);
        editor.StopFetching();
        await opening;
        await Ui.Until(() => editor.Ready);
        Assert.Equal((Showing.Video(near), 100, null), (editor.Showing, Math.Round(editor.Head.Time, 6), editor.Problem));
        Assert.Empty(bench.Media.Fetched);

        bench.Media.Line = null;
        await editor.ShowAsync(Showing.Reel);
        Assert.Equal((Showing.Reel, 40, null), (editor.Showing, Math.Round(editor.Duration, 6), editor.Problem));
        Assert.Equal([far], bench.Media.Fetched);
        // Now that it is here, there is something to copy.
        await Ui.Until(() => editor.Shots[0].Copy is not null);
    });

    [Fact]
    public void LeavesTheDownloadWhenSomethingElseIsOpened() => Run(async (bench, editor) =>
    {
        string far = Far(bench, "Far.mkv"), near = bench.Media.Make(bench.Footage, "Near.mkv", 600);
        bench.Media.Line = new();
        var opening = editor.ShowAsync(Showing.Video(far));
        await Ui.Until(() => editor.Fetching is not null);
        await editor.ShowAsync(Showing.Video(near));
        await opening;
        Assert.Equal((Showing.Video(near), 600, null, null), (editor.Showing, editor.Duration, editor.Fetching, editor.Problem));
    });

    [Fact]
    public void PrefersItsOwnCopyToADownload() => Run(async (bench, editor) =>
    {
        var file = bench.Media.Make(bench.Footage, "Game.mkv", 40);
        await editor.AddWholeAsync([file]);
        await Ui.Until(() => editor.Shots[0].Copy is not null);
        var clip = editor.Shots[0];
        Assert.Equal(file, editor.Located[clip.Id].File);
        Send(bench, file);
        editor.Refresh();
        await Ui.Until(() => editor.Located[clip.Id].File != file);

        await editor.ShowAsync(Showing.Trim(clip.Id));
        Assert.Equal(40, editor.Duration);
        await editor.ShowAsync(Showing.Reel);
        Assert.Equal(40, editor.Duration, 6);
        await editor.StartExportAsync();
        Assert.IsType<ExportStage.Options>(editor.Export);
        Assert.Null(editor.Problem);
        Assert.Empty(bench.Media.Fetched);
    });

    [Fact]
    public void AddsWhatIsHereWhenTheRestIsntWaitedFor() => Run(async (bench, editor) =>
    {
        string[] files = [bench.Media.Make(bench.Footage, "A.mkv"), Far(bench, "B.mkv"), bench.Media.Make(bench.Footage, "C.mkv"), Far(bench, "D.mkv")];
        bench.Media.Line = new();
        var adding = editor.AddWholeAsync(files);
        await Ui.Until(() => editor.Fetching is not null);
        Assert.Equal((1, 2), (editor.Fetching!.Number, editor.Fetching.Count));
        editor.StopFetching();
        await adding;
        Assert.Equal(["A", "C"], editor.Shots.Select(s => s.Title));
        Assert.Null(editor.Problem);

        bench.Media.Line = null;
        var seen = new List<string>();
        editor.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(Editor.Fetching)) seen.Add(editor.Fetching is { } f ? $"{f.Title} {f.Number}/{f.Count}" : "over"); };
        await editor.AddWholeAsync(files);
        Assert.Equal(["B 1/2", "D 2/2", "over"], seen.Distinct());
        Assert.Equal(["A", "C", "A", "B", "C", "D"], editor.Shots.Select(s => s.Title));
    });

    [Fact]
    public void ExportsOnceEverythingIsHere() => Run(async (bench, editor) =>
    {
        var (far, _) = await FarClip(bench);
        bench.Media.Line = new();
        var starting = editor.StartExportAsync();
        await Ui.Until(() => editor.Fetching is not null);
        editor.StopFetching();
        await starting;
        Assert.Equal((null, null), (editor.Export, editor.Problem));
        bench.Media.Line = null;
        await editor.StartExportAsync();
        Assert.IsType<ExportStage.Options>(editor.Export);
        Assert.Equal([far], bench.Media.Fetched);
    });

    [Fact]
    public void SaysWhyADownloadFailed() => Run(async (bench, editor) =>
    {
        string far = Far(bench, "Far.mkv"), near = bench.Media.Make(bench.Footage, "Near.mkv");
        bench.Media.Offline = new EditorException("It can't be downloaded right now.");
        var both = false;
        editor.PropertyChanged += (_, _) => both |= editor.Problem is not null && editor.Fetching is not null;
        await editor.ShowAsync(Showing.Video(far));
        Assert.Equal("It can't be downloaded right now.", editor.Problem?.Text);
        editor.Dismiss();
        Assert.Equal((Showing.Library, null), (editor.Showing, editor.Problem));

        await editor.AddWholeAsync([near, far]);
        Assert.Equal("It can't be downloaded right now.", editor.Problem?.Text);
        Assert.Equal("Near", Assert.Single(editor.Shots).Title);
        Assert.False(both, "a problem was shown while the download still was");
    });

    [Fact]
    public void FindsAMovedVideoInTheCloud() => Run(async (bench, editor) =>
    {
        var (file, clip) = await FarClip(bench);
        lock (bench.Media.Distant) bench.Media.Distant.Clear();
        File.Delete(file);
        editor.Refresh();
        await Ui.Until(() => !editor.Located.ContainsKey(clip));
        // Under another name, so that nobody finds it without help.
        var moved = Path.Combine(bench.Footage, "Moved.mkv");
        File.WriteAllBytes(moved, new byte[bench.Media.Files[file].Bytes]);
        bench.Media.Files[moved] = bench.Media.Files[file] with { File = moved };
        Send(bench, moved);

        bench.Media.Line = new();
        var finding = editor.RelinkAsync(clip, moved);
        await Ui.Until(() => editor.Fetching is not null);
        editor.StopFetching();
        await finding;
        Assert.Equal((file, null), (editor.Shots[0].Path, editor.Problem));

        bench.Media.Line = null;
        await editor.RelinkAsync(clip, moved);
        Assert.Equal((moved, null), (editor.Shots[0].Path, editor.Problem));
        Assert.Equal([moved], bench.Media.Fetched);
    });

    [Fact]
    public void DownloadsASong() => Run(async (bench, editor) =>
    {
        bench.Media.Finishes = true;
        await editor.AddWholeAsync([bench.Media.Make(bench.Footage, "Game.mkv")]);
        var song = Path.Combine(bench.Folder, "Song.mp3");
        File.WriteAllText(song, "la la la");
        bench.Media.Songs[song] = 180;
        Send(bench, song);

        bench.Media.Line = new();
        var adding = editor.AddMusicAsync(song);
        await Ui.Until(() => editor.Fetching?.Title == "Song");
        editor.StopFetching();
        await adding;
        Assert.Equal((null, null, false), (editor.Finish.Music, editor.Problem, editor.AddingMusic));

        bench.Media.Line = null;
        await editor.AddMusicAsync(song);
        Assert.Equal(("Song", null), (editor.Finish.Music?.Title, editor.Problem));
    });

    /// <summary>What is on screen has to be what goes on, and stopping it must not stop anything else.</summary>
    [Fact]
    public void DownloadsOneAfterAnother() => Run(async (bench, editor) =>
    {
        string one = Far(bench, "One.mkv"), two = Far(bench, "Two.mkv");
        bench.Media.Line = new();
        var adding = editor.AddWholeAsync([one]);
        await Ui.Until(() => editor.Fetching?.Title == "One");
        var opening = editor.ShowAsync(Showing.Video(two));
        await Task.Delay(100);
        Assert.Equal("One", editor.Fetching?.Title);
        editor.StopFetching();
        await adding;
        await Ui.Until(() => editor.Fetching?.Title == "Two");
        bench.Media.Line.SetResult();
        await opening;
        Assert.Equal([two], bench.Media.Fetched);
        Assert.Equal((Showing.Video(two), 600, null), (editor.Showing, editor.Duration, editor.Problem));
        Assert.Empty(editor.Shots);
    });
}
