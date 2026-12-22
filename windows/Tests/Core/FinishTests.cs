using System.Text.Json.Nodes;

namespace SimpleVideoEditor.Tests;

/// <summary>Music and fades. The numbers are the Mac app's, because the same highlights have to look and sound the same there.</summary>
public class FinishTests
{
    private static Arrangement Lay(Fade fade, params double[] lengths) => new([.. lengths.Select((l, i) => new Part($"{i}", 10, 10 + l))], fade, new("song", "Song", 0.8));

    [Fact]
    public void ClipsOverlapOnlyInACrossfade()
    {
        // Half a second, but never more than a third of a clip.
        var plain = Lay(Fade.None, 6, 3, 0.9);
        Assert.Equal([0, 6, 9], Enumerable.Range(0, 3).Select(plain.Start));
        Assert.Equal(9.9, plain.Duration, 9);
        var black = Lay(Fade.Black, 6, 3, 0.9);
        Assert.Equal([0, 6, 9], Enumerable.Range(0, 3).Select(black.Start));
        Assert.Equal(9.9, black.Duration, 9);
        var crossed = Lay(Fade.Crossfade, 6, 3, 0.9);
        Assert.Equal([0, 5.5, 8.2], Enumerable.Range(0, 3).Select(i => Math.Round(crossed.Start(i), 9)));
        Assert.Equal(9.1, crossed.Duration, 9);
        Assert.Equal([0, 0, 1, 1, 2, 2], new[] { 0, 5.49, 5.5, 8.19, 8.2, 9.1 }.Select(crossed.PartAt));

        Assert.True(new Arrangement(black.Parts).Plain);
        Assert.False(new Arrangement(black.Parts, song: black.Song).Plain);
        Assert.False(new Arrangement(black.Parts, Fade.Black).Plain);
        Assert.True(new Arrangement([black.Parts[0]], Fade.Black).Plain);       // nothing to fade between
    }

    [Fact]
    public void PartsComeAndGoEvenly()
    {
        void Is(double expected, Arrangement a, int part, double time) => Assert.Equal(expected, a.Level(part, time), 6);
        var plain = Lay(Fade.None, 6, 3);
        foreach (var time in new[] { 0, 5.99, 6 }) Is(1, plain, 0, time);

        var crossed = Lay(Fade.Crossfade, 6, 3);
        foreach (var (time, gone) in new[] { (5.5, 0), (5.625, 0.25), (5.75, 0.5), (6, 1) }) { Is(1 - gone, crossed, 0, time); Is(gone, crossed, 1, time); }
        // Nothing fades at the very beginning and at the very end.
        Is(1, crossed, 0, 0);
        Is(1, crossed, 1, crossed.Duration);

        // Half of the time for each side of the cut, and quite dark for a moment.
        var black = Lay(Fade.Black, 6, 3);
        foreach (var (time, level) in new[] { (5.75, 1), (5.75 + 2.5 / 24, 0.5), (5.75 + 5 / 24.0, 0), (6, 0) }) Is(level, black, 0, time);
        foreach (var (time, level) in new[] { (6, 0), (6 + 1 / 24.0, 0), (6.25 - 2.5 / 24, 0.5), (6.25, 1) }) Is(level, black, 1, time);
        Is(1, black, 1, black.Duration);
        // Wherever the cut falls between two frames.
        var odd = Lay(Fade.Black, 6.013, 3);
        for (double rate = 24; rate <= 60; rate++)
            Assert.Contains(Enumerable.Range(0, (int)(9 * rate)), n => odd.Level(odd.PartAt(n / rate), n / rate) == 0);
    }

    [Fact]
    public void MusicIsGoneByTheEnd()
    {
        var a = Lay(Fade.Crossfade, 6, 3, 0.9);
        foreach (var (time, volume) in new[] { (0, 0.8), (7.1, 0.8), (8.1, 0.4), (9.1, 0), (9.2, 0) }) Assert.Equal(volume, a.MusicAt(time), 9);
        // Not two seconds in very short highlights, but a third of them.
        foreach (var (time, volume) in new[] { (0, 0.8), (2, 0.8), (2.5, 0.4), (3, 0) }) Assert.Equal(volume, Lay(Fade.None, 3).MusicAt(time), 9);
        Assert.Equal(0, new Arrangement(a.Parts).MusicAt(1));
    }

    [Fact]
    public void TheLargerPictureChangesOverTheSmallerOne()
    {
        (double, double, double, double) wide = (0, 0, 1920, 1080), tall = (656, 0, 607, 1080), low = (0, 420, 1080, 240), slim = (420, 0, 240, 1080);
        IReadOnlyList<Layer> At(double time, Fade fade, (double, double, double, double) first, (double, double, double, double) second, int width = 1920) =>
            new Arrangement([new("a", 10, 16, 2), new("b", 100, 103)], fade).Layers(time, (width, 1080), i => i == 0 ? first : second);

        // The first lasts 3 s at double speed, so they meet from 2.5 s to 3 s. At 2.6 s, a fifth of the change is over.
        Assert.Equal([new(0, 15.2, 1), new(1, 100.1, 0.2)], Rounded(At(2.6, Fade.Crossfade, wide, wide)));
        Assert.Equal([new(0, 15.2, 1), new(1, 100.1, 0.2)], Rounded(At(2.6, Fade.Crossfade, tall, wide)));
        Assert.Equal([new(1, 100.1, 1), new(0, 15.2, 0.8)], Rounded(At(2.6, Fade.Crossfade, wide, tall)));
        // Neither covers the other, so both have to change.
        Assert.Equal([new(1, 100.1, 0.2), new(0, 15.2, 0.8)], Rounded(At(2.6, Fade.Crossfade, low, slim, 1080)));
        // Filling the frame, both cover all of it, whatever is cut off.
        Assert.Equal([new(0, 15.2, 1), new(1, 100.1, 0.2)], Rounded(At(2.6, Fade.Crossfade, (0, -600, 1080, 1920), (-420, 0, 1920, 1080), 1080)));

        foreach (var fade in Enum.GetValues<Fade>())
        {
            Assert.Equal([new(0, 14, 1)], Rounded(At(2, fade, wide, tall)));
            Assert.Equal([new(1, fade == Fade.Crossfade ? 101 : 100.5, 1)], Rounded(At(3.5, fade, wide, tall)));
        }
        Assert.Equal([new(1, 100, 0)], Rounded(At(3, Fade.Black, wide, tall)));

        static IEnumerable<Layer> Rounded(IReadOnlyList<Layer> layers) => layers.Select(l => l with { Time = Math.Round(l.Time, 6), Shown = Math.Round(l.Shown, 6) });
    }

    // MARK: What is exported

    private static Reel Make(Finish? finish, string? music, params (double Start, double End, double Pace)[] clips)
    {
        var video = new MediaInfo { File = "a", Frames = new(30, 100), Duration = 100, Width = 1920, Height = 1080, Bytes = 1 };
        var shots = clips.Select(c => new Shot { Path = "a", Title = "a", Start = c.Start, End = c.End, SourceDuration = 100, Speed = c.Pace }).ToList();
        return new(shots, shots.ToDictionary(s => s.Id, s => new Footage("a", 0)), new Dictionary<string, MediaInfo> { ["a"] = video }, finish, music);
    }

    [Fact]
    public void EveryFrameGetsItsPictures()
    {
        var settings = new ExportSettings { Height = 720 };
        var plain = Make(null, null, (0, 3, 1), (10, 12, 2), (20, 20.9, 0.5));
        Assert.Equal(plain.Pictures(plain.Timing(settings)).Select(p => (p.Piece.Start, p.Time)), plain.Frames(settings).Select(f => Assert.Single(f)).Select(l => (plain.Pieces[l.Part].Start, l.Time)));
        Assert.False(plain.HasSound);
        Assert.True(plain.Arrangement.Plain);

        var reel = Make(new(Fade.Crossfade, new() { File = "music-1.m4a", Title = "Song", Volume = 0.25 }), "/music-1.m4a", (0, 3, 1), (10, 12, 2), (20, 20.9, 0.5));
        // 3 s, 1 s and 1.8 s, and a third of the second one's length less at both of its ends.
        Assert.Equal(5.8 - 2 / 3.0, reel.Duration, 9);
        Assert.Equal([0, 2.666666667, 3.333333333], reel.Starts.Select(s => Math.Round(s, 9)));
        Assert.Equal(new Song("/music-1.m4a", "Song", 0.25), reel.Arrangement.Song);
        Assert.True(reel.HasSound);     // the footage has none
        var frames = reel.Frames(settings).ToList();
        Assert.Equal((int)Math.Round(reel.Duration * 30), frames.Count);
        Assert.Equal(20, frames.Count(f => f.Count == 2));
        Assert.All(frames, f => Assert.Equal(1, f[0].Shown, 9));
    }

    [Fact]
    public void AnUntouchedCopyCanNotHoldThem()
    {
        var song = new Music { File = "music-1.m4a", Title = "Song" };
        string Note(Finish finish, int clips = 2)
        {
            var movie = Mp4.Movie.Read(Samples.Get("x264.mp4"));
            var video = MediaInfo.From(movie)!;
            var shots = Enumerable.Range(0, clips).Select(i => new Shot { Path = video.File, Title = "a", Start = i, End = i + 1, SourceDuration = 20 }).ToList();
            var choice = new ExportChoice(new(shots, shots.ToDictionary(s => s.Id, s => new Footage(s.Path, 0)), new Dictionary<string, MediaInfo> { [video.File] = video }, finish, "/music-1.m4a"), canBeSmaller: true);
            Assert.Equal(choice.AllowsOriginal ? 0 : 1080, choice.Height);
            return choice.AllowsOriginal ? "" : choice.Note;
        }
        Assert.Equal("", Note(Finish.None));
        Assert.Equal("", Note(new(Fade.Black), clips: 1));
        Assert.Equal("Original isn't available because an untouched copy can't hold fades.", Note(new(Fade.Black)));
        Assert.Equal("Original isn't available because an untouched copy can't hold music.", Note(new(Music: song)));
        Assert.Equal("Original isn't available because an untouched copy can't hold music and fades.", Note(new(Fade.Crossfade, song)));
        Assert.Equal("Original isn't available because “a” has a file type that can't be copied as it is. An untouched copy can't hold music either.",
            new ExportChoice(Make(new(Music: song), "/music-1.m4a", (0, 3, 1)), canBeSmaller: true).Note);
    }

    // MARK: Changing them

    private static string SongFile(Bench bench) => Path.Combine(bench.Home, "Shots", "music-6F9619FF-8B86-D011-B42D-00CF4FC964FF.m4a");

    /// <summary>Two clips of ten seconds from a Mac, with a crossfade and a song.</summary>
    private static void FromAMac(Bench bench, string extra = """ "fade": "crossfade", "music": { "file": "music-6F9619FF-8B86-D011-B42D-00CF4FC964FF.m4a", "title": "Song", "volume": 0.5 } """)
    {
        var file = bench.Media.Make(bench.Footage, "Game.mkv", 600);
        Directory.CreateDirectory(Path.GetDirectoryName(SongFile(bench))!);
        File.WriteAllText(SongFile(bench), "la la la");
        string Clip(int start) => $$"""{ "id": "{{Guid.NewGuid()}}", "path": {{System.Text.Json.JsonSerializer.Serialize(file)}}, "title": "Game", "start": {{start}}, "end": {{start + 10}}, "sourceDuration": 600, "sourceSize": {{new FileInfo(file).Length}} }""";
        File.WriteAllText(bench.List, $$"""{ "shots": [ {{Clip(10)}}, {{Clip(50)}} ], {{extra}} }""");
    }

    private static JsonNode Saved(Bench bench) => JsonNode.Parse(File.ReadAllText(bench.List))!;

    [Fact]
    public void AnEngineThatCanNotDoThemNeverHearsOfThem() => Ui.Run(async () =>
    {
        using var bench = new Bench();
        var editor = bench.Editor;
        FromAMac(bench);
        editor.Start();
        Assert.False(editor.Finishes);
        Assert.Equal(Finish.None, editor.Finish);
        Assert.Equal((20, 10), (editor.Total, editor.StartOf(1)));
        editor.SetFade(Fade.Black);
        editor.SetMusicLevel(1);
        editor.RemoveMusic();
        await editor.AddMusicAsync(SongFile(bench));
        Assert.False(editor.CanUndo);
        Assert.Null(editor.Toast);
        File.Delete(SongFile(bench));       // so it can't be missed either
        await editor.ShowAsync(Showing.Reel);
        Assert.Null(editor.Problem);
        Assert.Null(bench.Player.Arrangement);
        Assert.Equal([0, 10], editor.ReelStarts);
        await editor.StartExportAsync();
        Assert.IsType<ExportStage.Options>(editor.Export);
        Assert.Null(editor.Problem);
        Assert.True(await editor.FinishAsync(TimeSpan.FromSeconds(10)));
        Assert.Equal("crossfade", (string?)Saved(bench)["fade"]);
        Assert.Equal("Song", (string?)Saved(bench)["music"]?["title"]);
    });

    [Fact]
    public void TheyChangeWhileTheHighlightsPlay() => Ui.Run(async () =>
    {
        using var bench = new Bench();
        bench.Media.Finishes = true;
        var (editor, player) = (bench.Editor, bench.Player);
        FromAMac(bench);
        editor.Start();
        Assert.Equal((Fade.Crossfade, "Song", 0.5), (editor.Finish.Fade, editor.Finish.Music?.Title, editor.Finish.Music?.Loudness));
        Assert.Equal((19.5, 0, 9.5), (editor.Total, editor.StartOf(0), editor.StartOf(1)));
        await editor.ShowAsync(Showing.Reel, 3, play: true);
        Assert.Equal([0, 9.5], editor.ReelStarts);
        Assert.Equal((new Song(SongFile(bench), "Song", 0.5), Fade.Crossfade), (player.Arrangement!.Song, player.Arrangement.Fade));

        // They go on from the same moment of the same clip, even after several changes in a hurry.
        player.Time = 12;
        editor.Tick();
        editor.SetMusicLevel(1);
        editor.SetFade(Fade.Black);
        await Ui.Until(() => editor.Ready && player.Arrangement is { Fade: Fade.Black, Song.Volume: 1 });
        Assert.Equal((Screen.Reel, 12.5, true, 20), (editor.Showing.Screen, player.Time, player.Playing, editor.Duration));
        Assert.True(await editor.FinishAsync(TimeSpan.FromSeconds(10)));
        Assert.Equal("black", (string?)Saved(bench)["fade"]);
        Assert.Equal("""{"file":"music-6F9619FF-8B86-D011-B42D-00CF4FC964FF.m4a","title":"Song"}""", Saved(bench)["music"]!.ToJsonString());

        editor.Undo();
        editor.Undo();
        await Ui.Until(() => editor.Ready && player.Arrangement is { Fade: Fade.Crossfade, Song.Volume: 0.5 });
        Assert.Equal((Screen.Reel, 12, true), (editor.Showing.Screen, player.Time, player.Playing));
        Assert.False(editor.CanUndo);
        editor.Redo();
        await Ui.Until(() => editor.Ready && player.Arrangement is { Fade: Fade.Crossfade, Song.Volume: 1 });

        editor.SetFade(Fade.None);
        editor.RemoveMusic();
        Assert.Equal(("Music removed", true), (editor.Toast?.Text, editor.Toast?.Undoes));
        await Ui.Until(() => editor.Ready && player.Arrangement is null);
        Assert.True(await editor.FinishAsync(TimeSpan.FromSeconds(10)));
        Assert.Null(Saved(bench)["fade"]);
        Assert.Null(Saved(bench)["music"]);

        // Music and fades stay with the clips, whatever happens to those.
        editor.Undo();
        editor.Remove(editor.Shots[0].Id);
        editor.SetFade(Fade.Crossfade);
        editor.Undo();
        editor.Undo();
        Assert.Equal((2, "Song", Fade.None), (editor.Shots.Count, editor.Finish.Music?.Title, editor.Finish.Fade));
        await Ui.Until(() => editor.Ready);
        Assert.Equal(Screen.Reel, editor.Showing.Screen);
    });

    [Fact]
    public void TheMomentStaysTheSameWithFades() => Ui.Run(async () =>
    {
        using var bench = new Bench();
        bench.Media.Finishes = true;
        var (editor, player) = (bench.Editor, bench.Player);
        FromAMac(bench);
        editor.Start();
        var second = editor.Shots[1].Id;
        async Task Is(double time, Action change)
        {
            change();
            await Ui.Until(() => editor.Ready);
            Assert.Equal((Screen.Reel, time), (editor.Showing.Screen, Math.Round(player.Time, 6)));
        }
        // They begin at 0 s and 9.5 s.
        await editor.ShowAsync(Showing.Reel, 12);
        await Is(2.5, () => editor.Move(second, 0));
        await Is(12, editor.Undo);
        // While both are on, it is the one that is coming.
        editor.Seek(9.7);
        await Is(0.2, editor.Redo);
        await Is(9.7, editor.Undo);
        // Without the crossfade, it begins at 10 s.
        await Is(10.2, () => editor.SetFade(Fade.None));
        await Is(10.2, () => editor.SetFade(Fade.Black));
        await Is(9.7, () => editor.SetFade(Fade.Crossfade));
        await Is(10.2, editor.Undo);
        await Is(9.7, editor.Redo);
        await Is(9.7, () => editor.SetMusicLevel(0.2));
        await Is(10.2, () => { editor.Undo(); editor.Undo(); });
        // The end of the first one, which is on together with the second one after this.
        editor.Seek(9.8);
        await Is(9.8, () => editor.SetFade(Fade.Crossfade));

        // The end stays the end, and playing begins again from the start.
        player.Time = editor.Duration;
        editor.Tick();
        await Is(20, () => editor.SetFade(Fade.Black));
        await Is(20, () => editor.SetMusicLevel(0.4));
        await Is(15, () => editor.SetPace(second, 2));
        await Is(14.5, () => editor.SetFade(Fade.Crossfade));
        editor.TogglePlay();
        Assert.Equal((0, true), (editor.Head.Time, player.Playing));
    });

    [Fact]
    public void KeepsItsOwnCopyOfASong() => Ui.Run(async () =>
    {
        using var bench = new Bench();
        bench.Media.Finishes = true;
        var editor = bench.Editor;
        FromAMac(bench, """ "later": 1 """);
        File.Delete(SongFile(bench));
        editor.Start();

        string Make(string name, double? length)
        {
            var file = Path.Combine(bench.Footage, name);
            File.WriteAllText(file, name);
            if (length is { } l) bench.Media.Songs[file] = l;
            return file;
        }
        async Task Refused(string file, string why)
        {
            await editor.AddMusicAsync(file);
            Assert.StartsWith(why, editor.Problem?.Text);
            Assert.False(editor.AddingMusic || editor.CanUndo);
            editor.Dismiss();
        }
        await Refused(Make("Locked.m4a", null), "“Locked” can't be used. It may be protected, or not a sound file this PC can play.");
        await Refused(Make("Click.wav", 0.9), "“Click” is too short to use as music.");
        var gone = Make("Gone.mp3", 60);
        File.Delete(gone);
        await Refused(gone, "Couldn't add “Gone”. ");

        var one = Make("One, two.mp3", 60);
        var adding = editor.AddMusicAsync(one);
        Assert.True(editor.AddingMusic);
        await adding;
        Assert.Null(editor.Problem);
        var music = editor.Finish.Music!;
        Assert.Equal(("One, two", 0.5), (music.Title, music.Volume));
        Assert.Matches("^music-[0-9A-F]{8}(-[0-9A-F]{4}){3}-[0-9A-F]{12}\\.mp3$", music.File);
        Assert.Equal("One, two.mp3", File.ReadAllText(Path.Combine(bench.Home, "Shots", music.File)));
        File.Delete(one);
        await editor.ShowAsync(Showing.Reel);
        Assert.Equal(Path.Combine(bench.Home, "Shots", music.File), bench.Player.Arrangement?.Song?.File);
        editor.GoHome();

        // Another one is as loud as the last one was made.
        editor.SetMusicLevel(0.3);
        await editor.AddMusicAsync(Make("Other.flac", 60));
        Assert.Equal(("Other", 0.3), (editor.Finish.Music?.Title, editor.Finish.Music?.Volume));
        Assert.True(await editor.FinishAsync(TimeSpan.FromSeconds(10)));
        Assert.Equal(1, (int?)Saved(bench)["later"]);

        // The first one goes when nobody can want it back any more: not in the list, nor in the one from the start before.
        string[] Songs() => [.. Directory.GetFiles(Path.Combine(bench.Home, "Shots"), "music-*").Select(f => File.ReadAllText(f)).Order()];
        Assert.Equal(["One, two.mp3", "Other.flac"], Songs());
        for (var i = 0; i < 2; i++) editor = await bench.Restart();
        await Ui.Until(() => Songs() is ["Other.flac"]);
        Assert.Equal("Other", editor.Finish.Music?.Title);
        editor.RemoveMusic();
        editor = await bench.Restart();
        Assert.True(await editor.FinishAsync(TimeSpan.FromSeconds(10)));
        await Task.Delay(100);
        Assert.Equal(["Other.flac"], Songs());
        // A version that does nothing with music leaves all of it alone.
        bench.Media.Finishes = false;
        for (var i = 0; i < 2; i++) editor = await bench.Restart();
        Assert.True(await editor.FinishAsync(TimeSpan.FromSeconds(10)));
        await Task.Delay(100);
        Assert.Equal(["Other.flac"], Songs());
    });

    [Fact]
    public void MissingMusicIsSaidInWords() => Ui.Run(async () =>
    {
        using var bench = new Bench();
        bench.Media.Finishes = true;
        var editor = bench.Editor;
        FromAMac(bench);
        File.Delete(SongFile(bench));
        editor.Start();
        const string text = "The music “Song” can't be found or played. Choose it again, or remove it from your highlights.";
        await editor.ShowAsync(Showing.Reel);
        Assert.Equal((text, Screen.Library), (editor.Problem?.Text, editor.Showing.Screen));
        editor.Dismiss();
        await editor.StartExportAsync();
        Assert.Equal((text, null), (editor.Problem?.Text, editor.Export));
        editor.Dismiss();
        editor.RemoveMusic();
        await editor.ShowAsync(Showing.Reel);
        Assert.Null(editor.Problem);
    });

    [Theory]
    [InlineData(""" "music": 5, "fade": "wipe" """), InlineData(""" "music": { "file": 5 }, "fade": 1 """), InlineData(""" "music": { "file": "../../secret.m4a", "title": "Song" }, "fade": null """)]
    [InlineData(""" "music": { "file": "music-1.m4a", "volume": "loud" }, "fade": [ "black" ] """), InlineData(""" "music": null, "fade": "" """)]
    public void WhatMakesNoSenseStaysAsItIs(string extra) => Ui.Run(async () =>
    {
        using var bench = new Bench();
        bench.Media.Finishes = true;
        var editor = bench.Editor;
        FromAMac(bench, extra);
        var before = Saved(bench);
        editor.Start();
        Assert.Null(editor.Problem);
        Assert.Equal((2, Finish.None), (editor.Shots.Count, editor.Finish));
        editor.Remove(editor.Shots[0].Id);
        Assert.True(await editor.FinishAsync(TimeSpan.FromSeconds(10)));
        foreach (var name in new[] { "music", "fade" }) Assert.True(JsonNode.DeepEquals(before[name], Saved(bench)[name]), name);
        // Until someone chooses something else.
        editor.SetFade(Fade.Black);
        Assert.True(await editor.FinishAsync(TimeSpan.FromSeconds(10)));
        Assert.Equal("black", (string?)Saved(bench)["fade"]);
        Assert.True(JsonNode.DeepEquals(before["music"], Saved(bench)["music"]));
    });
}
