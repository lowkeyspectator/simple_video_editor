// Uses the finished app the way a person does, from outside: it clicks, types and drags on the real screen, and finds
// the buttons through the same names Narrator reads. Leaves pictures of every screen and a list of checks.
//
//   tour <simple_video_editor.exe> <folder with the sample videos> <folder for the pictures> [part ...]

using System.Diagnostics;
using SimpleVideoEditor.Tour;
using static SimpleVideoEditor.Tour.Session;
using CloudFolder = SimpleVideoEditor.Media.Tests.CloudFolder;
using MediaPanels = Windows.Media.Control.GlobalSystemMediaTransportControlsSessionManager;

if (args[0] == "offer") { Desktop.Offer(args[1], args[2] == "names", args[3..]); return 0; }        // see Desktop.DropFiles

var (exe, samples) = (Path.GetFullPath(args[0]), Path.GetFullPath(args[1]));
Out = Path.GetFullPath(args[2]);
var parts = args[3..];
Directory.CreateDirectory(Out);
Console.OutputEncoding = System.Text.Encoding.UTF8;
Desktop.Guard();
Console.WriteLine($"Screen: {Desktop.Enlarge()}");
Plainly = true;

var root = Directory.CreateTempSubdirectory("tour").FullName;
var videos = Path.Combine(root, "Trip videos");
var empty = Path.Combine(root, "New folder");
Directory.CreateDirectory(videos);
Directory.CreateDirectory(empty);
// Newest first, as the library lists them.
string[] order = ["Sunset", "Riding", "Final", "City", "Beach", "Dancing", "First", "Cooking"];
foreach (var file in Directory.GetFiles(samples, "*.mp4"))
{
    var copy = Path.Combine(videos, Path.GetFileName(file));
    File.Copy(file, copy);
    File.SetLastWriteTime(copy, new DateTime(2026, 7, 26, 15, 30, 0).AddDays(-6 * Array.FindIndex(order, Path.GetFileName(file).StartsWith)));
}

const ushort Ctrl = 0x11, Shift = 0x10, Alt = 0x12, Tab = 0x09, Enter = 0x0D, Esc = 0x1B, Space = 0x20, Left = 0x25, Up = 0x26, Right = 0x27, F1 = 0x70, F11 = 0x7A;

string Home(string name, string folder)
{
    var home = Path.Combine(root, name);
    Directory.CreateDirectory(home);
    if (!File.Exists(Path.Combine(home, "settings.json"))) File.WriteAllText(Path.Combine(home, "settings.json"), $$"""{ "folder": {{System.Text.Json.JsonSerializer.Serialize(folder)}} }""");
    return home;
}

/// <summary>One look at every screen, for settings that change how everything is drawn.</summary>
void Round(string name)
{
    using var app = new Session(exe, Home($"round-{name}", videos));
    app.Size(1280, 860);
    app.Get("Trim video, City at night*");
    app.Settle();
    app.Shot($"{name}-library");
    app.RightClick("Trim video, City at night*");
    app.Shot($"{name}-menu");
    app.Click("Add whole video to highlights");
    app.RightClick("Trim video, Beach day*");
    app.Click("Add whole video to highlights");
    app.Click("Watch video, Sunset on the lake*");
    app.Get("Pause");
    app.Keys(Space);
    Rest(0.6);
    app.Shot($"{name}-video");
    app.Letter('i');
    app.Settle();
    app.Shot($"{name}-trim");
    app.Size(600, 760);
    app.Settle();
    app.Shot($"{name}-trim-narrow");
    app.Keys(Esc);
    app.Shot($"{name}-video-narrow");
    app.Letter('i');
    app.Size(1280, 860);
    app.Keys(Enter);
    Rest(0.5);
    app.Shot($"{name}-added");
    app.Click("Show all*");
    Rest(1);
    app.Shot($"{name}-clips");
    app.Keys(Esc);
    app.Keys(Ctrl, 'E');
    app.Get("Export highlights");
    Rest(0.6);
    app.Shot($"{name}-export");
    app.Keys(Esc);
    app.Keys(F1);
    Rest(0.6);
    app.Shot($"{name}-shortcuts");
    app.Keys(Esc);
    app.Close();
}

/// <summary>The same for music and fades.</summary>
void Tune(string name)
{
    var home = Home($"tune-{name}", videos);
    Highlights(home, "Sunny afternoon");
    using var app = new Session(exe, home);
    app.Size(1280, 860);
    app.Click("Show all 5 clips");
    app.Settle();
    app.Shot($"{name}-music");
    app.Click("Music, Sunny afternoon*");
    Rest(0.6);
    app.Shot($"{name}-music-volume");
    app.Keys(Esc);
    app.Hover("Fades between clips*");
    app.Shot($"{name}-music-hover");
    app.Click("Fades between clips*");
    app.Shot($"{name}-music-fades");
    app.Keys(Esc);
    app.Size(560, 440);
    app.Click("Music, Sunny afternoon*");
    Rest(0.6);
    app.Shot($"{name}-music-smallest");
    app.Keys(Esc);
    app.Close();
}

/// <summary>A list of five clips, 37 seconds together. With a song, it also has that under them, and crossfades between them.</summary>
void Highlights(string home, string? song = null)
{
    var clips = new[] { ("City", 2, 9, 16), ("Riding", 4, 12, 24), ("Final", 3, 11, 22), ("Beach", 3, 9, 18), ("Riding", 14, 22, 24) };
    var list = new Dictionary<string, object> { ["shots"] = clips.Select(c => Saved(Directory.GetFiles(videos, $"{c.Item1}*")[0], c.Item2, c.Item3, c.Item4)) };
    if (song is not null)
    {
        var file = $"music-{Guid.NewGuid()}.wav";
        Compose(Path.Combine(home, "Shots", file), 12);
        list["music"] = new { file, title = song, volume = 0.5 };
        list["fade"] = "crossfade";
    }
    File.WriteAllText(Path.Combine(home, "highlights.json"), System.Text.Json.JsonSerializer.Serialize(list));
}

/// <summary>A song of our own: a few quiet chords.</summary>
string Compose(string file, int seconds)
{
    Directory.CreateDirectory(Path.GetDirectoryName(file)!);
    const int rate = 44100;
    using var to = new BinaryWriter(File.Create(file));
    var bytes = seconds * rate * 2;
    to.Write("RIFF"u8); to.Write(36 + bytes); to.Write("WAVEfmt "u8); to.Write(16); to.Write((short)1); to.Write((short)1);
    to.Write(rate); to.Write(rate * 2); to.Write((short)2); to.Write((short)16); to.Write("data"u8); to.Write(bytes);
    double[] roots = [220, 174.6, 261.6, 196];
    for (var i = 0; i < seconds * rate; i++)
    {
        var (time, root) = (Math.Tau * i / rate, roots[i / rate % roots.Length]);
        to.Write((short)(2500 * (Math.Sin(time * root) + Math.Sin(time * root * 1.25) + Math.Sin(time * root * 1.5))));
    }
    return file;
}

/// <summary>Fills the screen and goes back. The film has to reach every edge, and the window has to look as before.</summary>
void Fill(Session app, string name)
{
    app.Settle();
    var place = System.Drawing.Rectangle.Intersect(System.Drawing.Rectangle.Inflate(Desktop.Bounds(app.Window), 2, 2), Desktop.Whole);
    var frame = Desktop.Frame(app.Window);
    using var before = Desktop.Capture(place);
    app.Keys(F11);
    Rest(1);
    app.Shot(name);
    var seams = Desktop.Seams(Desktop.Whole);
    Check(seams == "", $"in full screen the picture reaches every edge ({seams}{Desktop.Frame(app.Window)})");
    app.Keys(Esc);
    app.Settle();
    using var after = Desktop.Capture(place);
    var (now, changed) = (Desktop.Frame(app.Window), Desktop.Changed(before, after));
    Check(changed < 60 && now == frame, $"afterwards the window is as it was ({changed} dots differ{(now == frame ? "" : $", and it is {now} after {frame}")})");
    if (changed >= 60) app.Shot($"{name}-after");
}

/// <summary>Reads from the dots on the screen whether the strip and the line below it show the clip that is chosen, no longer and no shorter.</summary>
void Measure(Session app, string when)
{
    var line = app.Get("Position in video", ControlType.Slider);
    var length = ((RangeValuePattern)line.GetCurrentPattern(RangeValuePattern.Pattern)).Current.Maximum;
    // The knob counts as a part of the line. At one of its ends it would make the line longer than it is, and on the yellow part it would cover that.
    ((RangeValuePattern)line.GetCurrentPattern(RangeValuePattern.Pattern)).SetValue(length * 0.75);
    app.Settle();
    var (start, end) = (app.Get("Start of the clip"), app.Get("End of the clip"));
    var (strip, all, a, b) = (app.Get("Trim strip").Current.BoundingRectangle, line.Current.BoundingRectangle, start.Current.BoundingRectangle, end.Current.BoundingRectangle);
    // The sky is as bright everywhere in this video. Outside the clip it is dimmed to a third.
    var sky = Desktop.Row(strip.Left, a.Top + a.Height * 0.3, strip.Width).Select(Desktop.Light).ToArray();
    int[] Cut(double from, double to) => sky[(int)Math.Clamp(from - strip.Left, 0, sky.Length)..(int)Math.Clamp(to - strip.Left, 0, sky.Length)];
    var inside = Cut(a.Right + 1, b.Left - 1);
    var usual = inside.Order().ElementAt(inside.Length / 2);
    var (dark, bright) = (inside.Count(d => d < usual * 0.6), Cut(strip.Left, a.Left - 1).Concat(Cut(b.Right + 1, strip.Right)).Count(d => d > usual * 0.6));
    Check(dark == 0 && bright < 6, $"{when} exactly what isn't chosen is dimmed (dark {dark} of {inside.Length} dots inside, bright {bright} outside)");
    // The yellow part is a little higher than the line, so nothing else is beside its uppermost dots.
    var gold = Desktop.Row(all.Left, all.Top + all.Height / 2 - 2.5 * a.Width / 16, all.Width);
    bool Yellow(System.Drawing.Color c) => c is { R: > 200, G: > 160, B: < 120 };
    double from = app.Value(start) / length * all.Width, to = app.Value(end) / length * all.Width;
    int first = Array.FindIndex(gold, Yellow), last = Array.FindLastIndex(gold, Yellow) + 1;
    Check(Math.Abs(first - from) <= 2 && Math.Abs(last - to) <= 2, $"{when} the yellow part of the line is as long as the clip (dots {first} to {last}, out of the times {from:0.0} to {to:0.0})");
}

/// <summary>What the app had to do in each of the last seconds. It only counts in a build for this tour.</summary>
void Worked(string what, string home, int seconds) =>
    Console.WriteLine($"        {what}, layouts/frames/slowest frame in ms of each second: {string.Join("  ", Notes(home, "work.txt").Split(' ', StringSplitOptions.RemoveEmptyEntries).TakeLast(seconds))}");

/// <summary>What the app wrote down for this tour. It may be writing right now.</summary>
string Notes(string home, string file)
{
    var path = Path.Combine(root, home, file);
    if (!File.Exists(path)) return "";
    using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
    return new StreamReader(stream).ReadToEnd();
}

/// <summary>Gives a file's whole path to one of Windows' own dialogs. The first one takes a while to open, and what is typed until then can get lost.</summary>
void Name(Session app, string file, string shot = "")
{
    app.Has("File name:", 30);
    Rest(1);
    if (shot != "") app.Shot(shot);
    for (var tries = 1; ; tries++)
    {
        Desktop.Keys(Ctrl, 'A');
        Desktop.Type(file);
        Rest(0.3);
        if (app.Text("File name:") == file || tries == 5) break;
        Rest(1);
    }
    app.Keys(Enter);
}

/// <summary>The same view ten times, so that every second of an export is as much work as any other.</summary>
void Lasts(string home, double seconds) => File.WriteAllText(Path.Combine(home, "highlights.json"),
    System.Text.Json.JsonSerializer.Serialize(new { shots = Enumerable.Range(0, 10).Select(_ => Saved(Directory.GetFiles(videos, "Sunset*")[0], 0, seconds / 10, 95)) }));

void Begin(Session app, string file)
{
    app.Size(1280, 860);
    app.Keys(Ctrl, 'E');
    app.Click("1080p, Best for sharing");
    app.Click("Export…", ControlType.Button);
    Name(app, file);
    app.Get("Exporting highlights");
}

/// <summary>An export while it runs, for settings that change how everything is drawn.</summary>
void Exporting(string name)
{
    var home = Home($"exporting-{name}", videos);
    Lasts(home, 600);
    using var app = new Session(exe, home);
    Begin(app, Path.Combine(root, "Never finished.mp4"));
    app.Get("Export progress");
    Rest(6);        // until the time left and all figures are there
    app.Shot($"{name}-exporting");
    app.Size(600, 520);
    app.Shot($"{name}-exporting-small");
    app.Click("Cancel");
    Check(app.Gone("Exporting highlights", 20), "an export can also be cancelled in a small window");
    app.Close();
}

object Saved(string file, double from, double to, double length, long? size = null) => new
{
    id = Guid.NewGuid(), path = file, title = Path.GetFileNameWithoutExtension(file), start = from, end = to, sourceDuration = length, sourceSize = size ?? new FileInfo(file).Length,
};

void Part(string name, Action run)
{
    if (parts.Length == 0 || parts.Contains(name)) Undisturbed(root, "Many videos", () => Try(name, run));
}

void Try(string name, Action run)
{
    var clock = Stopwatch.StartNew();
    var began = DateTime.Now;
    Console.WriteLine($"\n{name}");
    Desktop.Uncover();
    var failures = Failures;
    try { run(); }
    catch (Exception e)
    {
        Check(false, $"{name}: {e.Message}\n{e.StackTrace}");
        if (File.Exists(Path.Combine(Out, "failed.png"))) File.Move(Path.Combine(Out, "failed.png"), Path.Combine(Out, $"failed-{name}.png"), true);
    }
    if (Failures > failures) Console.WriteLine(Crashes(began));
    foreach (var notes in Directory.GetFiles(root, "problems.txt", SearchOption.AllDirectories))
    {
        Check(false, $"the app noted a problem:\n{File.ReadAllText(notes)}");
        File.Delete(notes);
    }
    Console.WriteLine($"        {clock.Elapsed.TotalSeconds:0} s");
}

Part("start", () =>
{
    var home = Home("main", videos);
    foreach (var name in (string[])["first", "again", "dark"])
    {
        Desktop.Dark(name == "dark");
        var clock = Stopwatch.StartNew();
        using var app = Launch(exe, home);
        var appears = Appears(app, clock);
        var changes = Film($"start-{name}", 4);
        Console.WriteLine($"        {name}: the window appears after {appears.Result:0} ms, and the last change comes {changes.LastOrDefault() - appears.Result:0} ms later");
        Console.WriteLine($"        {Notes("main", "start.txt").TrimEnd().Split('\n')[^1]}");
        app.CloseMainWindow();
        if (!app.WaitForExit(8000)) app.Kill();
    }
});

Part("welcome", () =>
{
    Desktop.Dark(false);
    using var app = new Session(exe, Home("welcome", empty));
    app.Size(1280, 800);
    Check(app.Has("Choose your videos"), "an empty folder gets a friendly start");
    app.Shot("welcome-light");
    Desktop.Dark(true);
    app.Shot("welcome-dark");
    app.Close();
    // On GitHub's machines the Videos folder is nobody's.
    if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true") return;
    var old = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyVideos), "Holiday highlights.mp4");
    File.Copy(Directory.GetFiles(videos, "Beach*")[0], old, true);
    try
    {
        using var second = new Session(exe, Home("welcome", empty));
        second.Size(1280, 800);
        Check(second.Has("Use “Holiday highlights.mp4”"), "highlights that were made earlier are offered");
        second.Shot("welcome-existing");
        second.Click("Use “Holiday highlights.mp4”");
        Check(second.Has("Show your clip"), "and one click takes them in");
        Rest(0.5);
        second.Shot("welcome-taken");
        second.Close();
    }
    finally { File.Delete(old); }
});

Part("library", () =>
{
    Desktop.Dark(false);
    using var app = new Session(exe, Home("main", videos));
    app.Size(1280, 860);
    Check(app.Has("Watch video, Sunset on the lake*"), "the longest video is featured");
    Check(app.Has("Trim video, Riding over the pass*"), "short videos are offered for trimming");
    app.Settle();
    app.Shot("library-light");
    app.CheckNames("the library");
    app.Hover("Trim video, Riding over the pass*");
    app.Shot("library-hover");
    for (var i = 0; i < 3; i++) app.Keys(Tab);
    app.Shot("library-focus");
    Console.WriteLine($"        after three times Tab, {Focused} has the keyboard");
    app.RightClick("Trim video, Riding over the pass*");
    Check(app.Has("Show in File Explorer"), "a video has a menu");
    app.Shot("library-menu");
    app.Audit("a video's menu");
    app.Keys(Esc);
    Desktop.Dark(true);
    Rest(0.5);
    app.Shot("library-dark");
    app.Keys(Ctrl, 'F');
    Desktop.Type("snow");
    Check(app.Has("Trim video, First snow*") && app.Gone("Trim video, City at night*"), "searching narrows the list");
    app.Shot("search");
    Desktop.Type("x");
    Check(app.Has("No video has “snowx” in its name"), "nothing found is said in words");
    app.Shot("search-nothing");
    for (var i = 0; i < 5; i++) app.Keys(0x08);
    app.Size(600, 760);
    app.Shot("library-narrow");
    app.Size(1280, 860);
    app.Click("More options");
    Check(app.Has("Privacy policy"), "the privacy policy is in the menu");
    app.Shot("more-menu");
    app.Keys(Esc);
    app.Keys(F1);
    Check(app.Has("Keyboard shortcuts"), "F1 lists the shortcuts");
    app.Shot("shortcuts");
    app.CheckNames("the shortcuts");
    app.Keys(Esc);
    app.Close();
});

Part("watch", () =>
{
    Desktop.Dark(true);
    using var app = new Session(exe, Home("main", videos));
    app.Size(1280, 860);
    app.Click("Watch video, Sunset on the lake*");
    Check(app.Has("Pause"), "a long video plays at once");
    Check(Focused.Contains("Sunset on the lake"), $"Narrator says which video is open ({Focused})");
    // As long as the pointer is on one of the controls, all of them stay. Here none of them has anything to say about itself.
    void Stay()
    {
        var button = app.Get("Pause").Current.BoundingRectangle;
        Desktop.Point(button.Right + 4, button.Top + button.Height / 2);
        Desktop.Point(button.Right + 6, button.Top + button.Height / 2);
    }
    Stay();
    var line = app.Get("Position in video", ControlType.Slider);
    Rest(1.5);
    var before = app.Value(line);
    Rest(1);
    Check(app.Value(line) - before is > 0.6 and < 1.6, $"it plays at its own speed ({app.Value(line) - before:0.00} s in one)");
    app.Shot("playing");
    Desktop.Point(640, 300);
    Rest(3.6);
    app.Shot("playing-undisturbed");
    Check(!app.Has("Position in video", 0), "the controls really go, so they aren't drawn any more");
    Console.WriteLine($"        playing takes {app.Cost(4)}");
    Console.WriteLine($"        {app.Memory / 1048576} MB of memory");
    Worked("playing", "main", 4);
    Desktop.Point(660, 320);
    Stay();
    Rest(0.6);
    Console.WriteLine($"        with the controls it takes {app.Cost(4)}");
    Worked("with the controls", "main", 4);
    Desktop.Point(660, 320);
    app.Keys(Space);
    Check(app.Has("Play"), "Space pauses");
    app.Shot("paused");
    app.CheckNames("a video");
    Rest(1);
    Console.WriteLine($"        paused, it takes {app.Cost(3)}");
    // The first step only goes to the beginning of the next picture, from wherever it was stopped.
    app.Keys(Shift, Right);
    Rest(0.4);
    var now = app.Value(app.Get("Position in video"));
    app.Keys(Shift, Right);
    Rest(0.4);
    var step = app.Value(app.Get("Position in video")) - now;
    Check(step is > 0.03 and < 0.06, $"Shift and an arrow go one frame ({step:0.000} s)");
    double Moves(Action what)
    {
        var from = app.Value(app.Get("Position in video"));
        what();
        Rest(0.5);
        return app.Value(app.Get("Position in video")) - from;
    }
    step = Moves(() => Desktop.Wheel(660, 320, -1));
    var ten = Moves(() => Desktop.Holding(Shift, () => Desktop.Wheel(660, 320, -1)));
    Check(step is > 0.03 and < 0.06 && ten is > 0.3 and < 0.5, $"the wheel goes one frame ({step:0.000} s), and ten with Shift ({ten:0.000} s)");
    step = Moves(() => Desktop.Side(660, 320, forward: false));
    Check(step is < -0.15 and > -0.35, $"the button on the side of the mouse goes back a little ({step:0.00} s)");
    var box = app.Get("Position in video").Current.BoundingRectangle;
    Desktop.Click(box.X + box.Width / 2, box.Y + box.Height / 2);
    Rest(0.6);
    var half = app.Value(app.Get("Position in video"));
    Check(Math.Abs(half - 47.5) < 1, $"a click on the line goes there ({half:0.0} s)");
    Desktop.Drag(box.X + box.Width * 0.2, box.Y + box.Height / 2, box.X + box.Width * 0.8, box.Y + box.Height / 2, 180);
    Rest(1);
    Worked("dragging along the line", "main", 4);
    Desktop.Point(box.X + box.Width / 4, box.Y + box.Height / 2);
    Rest(0.8);
    app.Shot("line-hover");
    app.Click("Playback speed, 1 times");
    app.Shot("speed-menu");
    app.Click("1.5×");
    Check(app.Has("Playback speed, 1.5 times"), "the speed can be chosen");
    app.Letter('g');
    Check(app.Has("Clip 1 added"), "G keeps the last seconds");
    app.Shot("added");
    app.Click("Undo");
    Check(app.Gone("Show your clip"), "Undo takes the clip out again");
    Fill(app, "full-screen");
    app.Size(600, 760);
    app.Shot("watch-narrow");
    app.Close();
});

Part("keys", () =>
{
    static T Now<T>(Windows.Foundation.IAsyncOperation<T> what) => what.AsTask().GetAwaiter().GetResult();
    // Windows Server 2022 lacks the service that keeps track of what is playing, so not even Windows' own player is shown there.
    using (var service = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\NPSMSvc"))
        if (service is null) { Console.WriteLine("        This Windows doesn't show what is playing, so nothing of this could be tested."); return; }
    var panels = Now(MediaPanels.RequestAsync());
    using var app = new Session(exe, Home("keys", videos));
    app.Size(1280, 860);

    Windows.Media.Control.GlobalSystemMediaTransportControlsSession? Panel() =>
        panels.GetSessions().FirstOrDefault(s => s.SourceAppUserModelId.Contains("simple_video_editor", StringComparison.OrdinalIgnoreCase));
    string Shown()
    {
        try
        {
            if (Panel() is not { } panel) return "nothing";
            var words = Now(panel.TryGetMediaPropertiesAsync());
            return $"{panel.GetPlaybackInfo().PlaybackStatus}: {words.Title}{(words.Subtitle is { Length: > 0 } more ? $", {more}" : "")}";
        }
        catch (Exception e) when (e is System.Runtime.InteropServices.COMException or NullReferenceException) { return e.Message; }      // it is just changing
    }
    void Expect(string wanted, string what)
    {
        var shown = Shown();
        for (var clock = Stopwatch.StartNew(); shown != wanted && clock.Elapsed.TotalSeconds < 8; shown = Shown()) Rest(0.1);
        Check(shown == wanted, $"{what} ({shown})");
    }

    app.Click("Watch video, Sunset on the lake*");
    app.Get("Pause");
    Expect("Playing: Sunset on the lake", "Windows shows which video is playing");
    Rest(1);
    Console.WriteLine($"        {(Now(Panel()!.TryGetMediaPropertiesAsync()).Thumbnail is null ? "without a picture" : "with a picture of it")}, and at {Panel()!.GetTimelineProperties().Position.TotalSeconds:0.0} of {Panel()!.GetTimelineProperties().EndTime.TotalSeconds:0.0} s");
    Now(Panel()!.TryPauseAsync());
    Check(app.Has("Play"), "its button for pausing pauses it");
    Expect("Paused: Sunset on the lake", "and Windows knows");
    Now(Panel()!.TryChangePlaybackPositionAsync(TimeSpan.FromSeconds(50).Ticks));
    double At() => app.Value(app.Get("Position in video", ControlType.Slider));
    for (var i = 0; i < 40 && Math.Abs(At() - 50) > 0.1; i++) Rest(0.1);
    Check(Math.Abs(At() - 50) < 0.1, $"its bar leads to another place ({At():0.0} s)");
    app.Keys(0xB3);
    Check(app.Has("Pause"), "the key for playing plays it");
    Desktop.Minimize(app.Window);
    Rest(0.8);
    Desktop.MediaKey(0xB3);
    Expect("Paused: Sunset on the lake", "and pauses it while the window is minimised");
    Desktop.MediaKey(0xB3);
    Expect("Playing: Sunset on the lake", "and plays it again");
    Desktop.Restore(app.Window);
    Desktop.Activate(app.Window);

    for (var i = 0; i < 2; i++)
    {
        app.Letter('g');
        Rest(0.8);
    }
    app.Click("Play highlights*");
    Expect("Playing: Highlights, Clip 1 of 2", "the highlights are there, too");
    Desktop.MediaKey(0xB0);
    Expect("Playing: Highlights, Clip 2 of 2", "the key for the next track leads to the next clip");
    Desktop.MediaKey(0xB1);
    Expect("Playing: Highlights, Clip 1 of 2", "and the one for the track before to the clip before");
    app.Click("Go back, Highlights*");
    app.Click("All videos*");
    var left = Shown();
    for (var i = 0; i < 40 && left != "nothing" && !left.StartsWith("Closed"); i++) { Rest(0.1); left = Shown(); }
    Check(left == "nothing" || left.StartsWith("Closed"), $"back at all videos, nothing is playing any more ({left})");
    app.Close();
});

Part("cost", () =>
{
    Desktop.Dark(true);
    using var app = new Session(exe, Home("cost", videos));
    void Watch(string name)
    {
        app.Click(name);
        app.Get("Pause");
        Desktop.Point(660, 320);
        Rest(3.6);
    }
    app.Size(1280, 860);
    Watch("Watch video, Sunset on the lake*");
    Console.WriteLine($"        playing takes {app.Cost(4)}\n{app.Busy(4)}");
    var usual = Desktop.SeeThrough(false);
    Console.WriteLine($"        without see-through windows, which were {(usual ? "on" : "off")}, {app.Cost(4)}");
    Desktop.SeeThrough(usual);
    Desktop.Covered(() => { Rest(1); Console.WriteLine($"        behind another window {app.Cost(4)}\n{app.Busy(3)}"); });
    app.Size(640, 480);
    Rest(3);
    Console.WriteLine($"        in a small window {app.Cost(4)}");
    app.Size(1280, 860);
    app.Keys(Space);
    app.Get("Play");
    var line = app.Get("Position in video").Current.BoundingRectangle;
    Desktop.Click(line.X + line.Width * 0.98, line.Y + line.Height / 2);
    app.Keys(Space);
    Rest(3);
    Check(app.Has("Play") && app.Value(app.Get("Position in video")) > 94, "a video stops at its end");
    Rest(1);
    var (work, clock) = (app.Work, Stopwatch.StartNew());
    Rest(3);
    var idle = (app.Work - work) / clock.Elapsed * 100;
    Check(idle < 3, $"and then the app has nothing to do ({idle:0.0} % of one processor core)");
    app.Close();
});

Part("trim", () =>
{
    Desktop.Dark(true);
    using var app = new Session(exe, Home("main", videos));
    app.Size(1280, 860);
    app.Click("Watch video, Sunset on the lake*");
    app.Get("Pause");
    app.Keys(Space);
    app.Letter('n');
    Check(app.Has("Start of the clip", 30), "the first loud moment is found and chosen");
    var start = app.Value(app.Get("Start of the clip"));
    Check(Math.Abs(start - (18 - 8 * 0.65)) < 1.5, $"it begins before the cheer ({start:0.0} s)");
    Rest(1);
    app.Keys(Space);
    app.Shot("moment");
    var (x, y) = Middle(app.Get("Start of the clip"));
    Desktop.Drag(x, y, x + 60, y);
    Rest(0.6);
    var moved = app.Value(app.Get("Start of the clip"));
    Check(moved > start + 0.3, $"dragging the yellow handle moves the start ({start:0.00} to {moved:0.00} s)");
    app.Shot("trimmed");
    app.CheckNames("trimming");
    app.Click("Zoom in");
    Rest(0.8);
    app.Shot("zoomed");
    double Wide() => Middle(app.Get("End of the clip")).X - Middle(app.Get("Start of the clip")).X;
    var wide = Wide();
    Desktop.Holding(Ctrl, () => Desktop.Wheel(660, 320, -2));
    Rest(0.6);
    Check(Wide() < wide * 0.8, $"Ctrl and the wheel zoom the strip (the clip was {wide:0} wide and is {Wide():0})");
    app.Keys(Enter);
    Check(app.Has("Clip 1 added"), "Enter adds the clip");
    app.Click("Trim");
    Check(app.Has("Go back, Trim clip 1"), "the message leads to trimming the new clip");
    Rest(1);
    app.Click("More options");
    app.Shot("trim-menu");
    app.Keys(Esc);
    app.Size(600, 760);
    Rest(0.6);
    app.Shot("trim-narrow");
    app.Size(1280, 860);
    app.Click("Done");
    Check(app.Has("All videos, Sunset on the lake"), "Done goes back to the video");
    app.Close();
});

Part("clips", () =>
{
    Desktop.Dark(false);
    using var app = new Session(exe, Home("main", videos));
    app.Size(1280, 860);
    foreach (var name in (string[])["City", "Beach", "Riding", "Dancing"])
    {
        app.RightClick($"Trim video, {name}*");
        app.Click("Add whole video to highlights");
        Rest(0.5);
    }
    Check(app.Has("Show all 5 clips"), "whole videos can be added");
    app.Click("Show all 5 clips");
    Rest(1.2);
    app.Shot("clips-light");
    app.CheckNames("the clips");
    app.Click("Clip 2 of 5, City at night*");
    Check(app.Has("Go back, Trim clip 2"), "a click on a clip opens it");
    app.Keys(Alt, Left);
    app.Click("Show all 5 clips");
    var row = Middle(app.Get("Clip 1 of 5*"));
    var goal = Middle(app.Get("Clip 3 of 5*"));
    Desktop.Drag(row.X, row.Y, goal.X, goal.Y + 24, 30);
    Rest(0.8);
    Check(app.Has("Clip 3 of 5, Sunset*"), "clips can be dragged to another place");
    app.RightClick("Clip 3 of 5*");
    app.Shot("clip-menu");
    app.Keys(Esc);
    var area = app.Get("Clip 3 of 5*", ControlType.ListItem).Current.BoundingRectangle;
    Desktop.Click(area.Right - 60, area.Top + 6, right: true);
    Check(app.Has("Trim clip"), "the whole row opens a clip's menu, not only its picture and its words");
    app.Keys(Esc);
    app.Get("Clip 3 of 5*", ControlType.ListItem).SetFocus();
    app.Keys(0x5D);
    Check(app.Has("Trim clip"), "the menu key opens it, too");
    app.Keys(Esc);
    app.Gone("Trim clip");
    // Something on GitHub's Arm machine keeps these keys for itself. Then no program there gets them.
    if (Desktop.Taken(4, 0x79)) Console.WriteLine("        Shift+F10 belongs to another program on this machine");
    else
    {
        app.Keys(Shift, 0x79);
        Check(app.Has("Trim clip"), "and so does Shift+F10");
        app.Keys(Esc);
    }
    app.Get("Clip 3 of 5*", ControlType.ListItem).SetFocus();
    app.Keys(Alt, Up);
    Check(app.Has("Clip 2 of 5, Sunset*"), "Alt and an arrow move a clip as well");
    app.Shot("clip-focus");
    app.Click("Play all");
    Check(app.Has("Go back, Highlights  ·  1 of 5"), "the highlights play");
    Rest(1);
    app.Shot("reel");
    var exports = app.Count("Export…", ControlType.Button);
    Check(exports == 1, $"one Export… button while the highlights play ({exports})");
    app.Click("Show all 5 clips");
    Rest(1);
    app.Shot("clips-dark");
    exports = app.Count("Export…", ControlType.Button);
    Check(exports == 1, $"and the list's own is the only one while it is open ({exports})");
    app.Get("Clip 5 of 5*", ControlType.ListItem).SetFocus();
    app.Keys(0x2E);
    Check(app.Has("Clip 4 of 4*") && app.Has("Go back, Highlights*", 0), "a clip can be removed while the highlights play, and its list stays open");
    app.Keys(Ctrl, 'Z');
    Check(app.Has("Clip 5 of 5*") && app.Has("Go back, Highlights*", 0), "and Ctrl+Z brings it back there");
    app.Keys(Esc);
    Rest(0.6);      // one that is fading away is still in the list of controls
    exports = app.Count("Export…", ControlType.Button);
    Check(exports == 1, $"and one again once the list has closed ({exports})");
    app.Close();
});

Part("editing", () =>
{
    Desktop.Dark(true);
    var home = Home("editing", videos);
    File.WriteAllText(Path.Combine(home, "highlights.json"), System.Text.Json.JsonSerializer.Serialize(new { shots = new[] { Saved(Directory.GetFiles(videos, "City*")[0], 2, 9, 16), Saved(Directory.GetFiles(videos, "Beach*")[0], 3, 9, 18) } }));
    using var app = new Session(exe, home);
    app.Size(1280, 860);
    app.Click("Show all 2 clips");
    app.RightClick("Clip 1 of 2*");
    app.Click("Clip speed");
    app.Click("0.5×");
    Check(app.Has("Clip 1 of 2, City at night, 14.0 s, 0.5×"), "a clip can play in slow motion");
    app.Click("Clip 1 of 2*");
    Check(app.Has("Preview, 14.0 s"), "and while it is trimmed, it says how long it takes to watch");
    app.Keys(Alt, Left);
    if (!app.Has("Clip 2 of 2*", 3)) app.Click("Show all 2 clips");
    app.RightClick("Clip 2 of 2*");
    app.Click("Clip volume");
    app.Shot("volume-menu");
    app.Click("Muted");
    Check(app.Has("Clip 2 of 2, Beach day, 6.0 s, Muted"), "and another one without its sound");
    app.Shot("clip-choices");
    app.Click("Clip 2 of 2*");
    app.Get("Go back, Trim clip 2");
    app.Get("Start of the clip");
    double End() => app.Value(app.Get("End of the clip"));
    var whole = End();
    app.Letter('l');
    Rest(0.5);
    app.Letter('s');
    Check(app.Has("Split in two") && End() < whole - 0.5, $"S splits the open clip (it ended at {whole:0.00} s and now at {End():0.00} s)");
    app.Shot("split");
    app.Keys(Ctrl, 'Z');
    Check(Math.Abs(End() - whole) < 0.05, $"Ctrl+Z undoes it ({End():0.00} s)");
    app.Keys(Ctrl, 'Y');
    app.Click("Done");
    Check(app.Has("Show all 3 clips"), "Ctrl+Y does it again");
    if (!app.Has("Clip 3 of 3*", 1)) app.Click("Show all 3 clips");
    app.Click("Clip 3 of 3*");
    app.Get("Go back, Trim clip 3");
    app.Keys(0x2E);
    Check(app.Has("Show all 2 clips"), "Delete removes the open clip");
    app.Close();
});

Part("export", () =>
{
    Desktop.Dark(true);
    using var app = new Session(exe, Home("main", videos));
    app.Size(1280, 860);
    app.Click("Show all 5 clips");
    app.Click("Export…", ControlType.Button);
    app.Get("Export highlights");
    app.Keys(Esc);
    Check(app.Has("Play all"), "whoever cancels an export that was asked for in the list of clips is back there");
    app.Click("Export…", ControlType.Button);
    app.Click("1080p, Best for sharing");
    app.Click("Export…", ControlType.Button);
    var never = Path.Combine(root, "Cancelled.mp4");
    Name(app, never);
    app.Get("Exporting highlights");
    Rest(1);
    app.Click("Cancel");
    Check(app.Has("Play all", 20) && !File.Exists(never), "also while it runs, and nothing of it is left");
    app.Keys(Esc);
    app.Keys(Ctrl, 'E');
    Check(app.Has("Export highlights"), "Ctrl+E opens the export window");
    Rest(0.6);
    app.Shot("export");
    app.CheckNames("exporting");
    app.Click("1080p, Best for sharing");
    app.Click("Shape 9:16");
    Rest(0.4);
    app.Shot("export-shape");
    app.Click("480p, Smallest file");
    app.Click("Export…", ControlType.Button);
    var file = Path.Combine(root, "Finished highlights.mp4");
    using var flashes = new Flashes();
    var deaf = false;
    void Blink(bool on, string what)
    {
        if (!flashes.Hears)
        {
            if (!deaf) Console.WriteLine("        this machine doesn't say when a taskbar button blinks");
            deaf = true;
            return;
        }
        Check(flashes.Saw(app.Window) == on, $"{what} ({flashes.Report})");
    }
    Name(app, file, "export-place");
    Check(app.Has("Exporting highlights"), "the export runs");
    app.Shot("exporting");
    using (var picture = Desktop.Capture(Desktop.Whole)) picture.Save(Path.Combine(Out, "exporting-screen.png"));
    app.AskToClose();
    if (app.Has("An export is still running", 4))
    {
        app.Shot("closing");
        app.Click("Keep exporting");
        Check(app.Running, "closing the window asks first, and the export goes on");
        app.Audit("exporting, while it runs");
    }
    Check(app.Has("Your highlights are ready", 120), "the export finishes");
    Blink(false, "nothing blinks when the export finishes while the window is in front");
    Rest(0.8);
    app.Shot("exported");
    app.Audit("exporting, finished");
    Check(File.Exists(file) && new FileInfo(file).Length > 100_000, "the video is where it was asked for");
    app.Click("Share…", ControlType.Button);
    Rest(3);
    using (var picture = Desktop.Capture(Desktop.Whole)) picture.Save(Path.Combine(Out, "share.png"));
    Desktop.CloseShare(660, 440);
    app.Click("Done");
    // The same name once more. Windows asks whether to replace that video, and then another program opens it.
    app.Keys(Ctrl, 'E');
    app.Get("Export highlights");
    app.Click("480p, Smallest file");
    app.Click("Export…", ControlType.Button);
    Name(app, file);
    app.Click("Yes", ControlType.Button);
    app.Get("Exporting highlights");
    flashes.Forget();
    var made = Path.Combine(root, "Finished highlights 2.mp4");
    // Finished while another window is in front, so the taskbar button has to blink. A covered window's words can count as off the screen, so the new file is what we wait for.
    using (File.Open(file, FileMode.Open, FileAccess.Read, FileShare.Read))
        Desktop.Covered(() =>
        {
            Desktop.Leave(app.Window);
            Check(!Desktop.Front(0.4), "another window is in front");
            var clock = Stopwatch.StartNew();
            while (clock.Elapsed.TotalSeconds < 120 && !File.Exists(made)) Thread.Sleep(80);
            for (var i = 0; flashes.Hears && !flashes.Saw(app.Window) && i < 60; i++) Thread.Sleep(50);
        });
    Blink(true, "the taskbar button blinks when the export finishes behind another window");
    Desktop.Activate(app.Window);
    app.Has("Your highlights are ready", 15);
    Rest(0.8);
    app.Shot("exported-other-name");
    Check(File.Exists(made) && app.Names().Any(n => n.Contains("“Finished highlights.mp4” is open in another app")), "a video that another program has open is kept, and the new one gets another name");
    app.Click("Done");
    app.Close();
});

// People do something else during a long export. It has to go on as fast without its window, and what the app says meanwhile has to be true.
Part("background", () =>
{
    var home = Home("background", videos);

    // First as on a battery. That one is too long to finish, and tells how fast this machine is.
    var speed = 0.0;
    Lasts(home, 600);
    Environment.SetEnvironmentVariable("SVE_POWER", "Battery");
    try
    {
        Desktop.Dark(true);
        using var app = new Session(exe, home);
        var never = Path.Combine(root, "Never finished.mp4");
        Begin(app, never);
        Check(app.Has("You can minimize the app, but plug in your PC"), "on its battery, a laptop should be plugged in");
        var ring = app.Get("Export progress");
        app.Has("Graphics chip, Not used");     // the last figure to come, with the first progress
        app.Shot("background-battery-dark");
        var (done, clock) = (app.Value(ring), Stopwatch.StartNew());
        Desktop.Dark(false);
        Rest(3);
        app.Shot("background-battery-light");
        speed = (app.Value(ring) - done) * 600 / clock.Elapsed.TotalSeconds;
        app.Click("Cancel");
        Check(app.Gone("Exporting highlights", 20) && app.Titled("simple_video_editor") && !File.Exists(never), "a cancelled export leaves nothing behind, and the window has its usual title");
        app.Close();
    }
    finally { Environment.SetEnvironmentVariable("SVE_POWER", null); }

    Console.WriteLine($"        this machine gets {speed:0.0} seconds of video done in a second");
    // 50 seconds of work. If something else was busy just then, the machine is quicker than it seemed.
    Lasts(home, Math.Clamp(speed * 50, 175, 940));
    var finished = Path.Combine(root, "Long highlights.mp4");
    using (var app = new Session(exe, home))
    {
        Check(Desktop.MayShutDown(app.Window) is true, "Windows may shut down while nothing is exported");
        Begin(app, finished);
        var clock = Stopwatch.StartNew();
        Check(Desktop.MayShutDown(app.Window) is false, "during an export it has to ask first");
        var lines = Ask("netstat", "-ano").Split('\n');
        var online = lines.Where(l => l.TrimEnd().EndsWith($" {Desktop.Owner}")).ToList();
        Check(lines.Length > 4 && online.Count == 0, $"the app has no connection{string.Concat(online)}");

        // In front for five seconds, and then without its window.
        var ring = app.Get("Export progress");
        app.Has("Graphics chip, Not used");
        static int Percent(string title) => int.TryParse(title.Split('%')[0], out var n) ? n : -1;
        // How much of the export is done in a second, how many processor cores the app has, and how many other programs have.
        (double Speed, double Cores, double Others) Watch()
        {
            var (done, at, work, busy) = (app.Value(ring), clock.Elapsed, app.Work, Desktop.Busy);
            Rest(5);
            var time = clock.Elapsed - at;
            var (speed, cores) = ((app.Value(ring) - done) * 100 / time.TotalSeconds, (app.Work - work) / time);
            return (speed, cores, Math.Max(0, (Desktop.Busy - busy) / time - cores));
        }
        // Windows shares the processor evenly between a minimized app and all others, such as its search. What those take isn't lost.
        static double Alone((double Speed, double Cores, double Others) x) => x.Speed / Math.Max(0.25, 1 - x.Others / Environment.ProcessorCount);
        static string Told((double Speed, double Cores, double Others) x) => $"{x.Speed:0.00} % in a second with {x.Cores:0.0} processor cores, while others had {x.Others:0.0}";
        var front = Watch();
        var title = Desktop.Title(app.Window);
        Check(Desktop.Minimize(app.Window), "the window can be minimized");
        var (hidden, requests, later) = (Watch(), Ask("powercfg", "/requests"), Desktop.Title(app.Window));
        Desktop.Activate(app.Window);
        Check(front.Speed > 0 && Alone(hidden) >= Alone(front) * 0.8, $"minimized, the export goes on as fast as before ({Told(front)}; now {Told(hidden)})");
        Check(Percent(title) >= 0 && Percent(later) > Percent(title), $"and the window's title says how far it is (“{title}”, now “{later}”)");
        if (!requests.Contains("SYSTEM:")) Console.WriteLine($"        powercfg doesn't tell what keeps this PC awake: {requests.Trim()}");
        else foreach (var kind in (string[])["SYSTEM", "EXECUTION"])
        {
            var listed = requests.ReplaceLineEndings("\n").Split("\n\n").Any(p => p.StartsWith($"{kind}:") && p.Contains("simple_video_editor.exe\nExporting a video"));
            Check(listed, $"powercfg lists the export under {kind}{(listed ? "" : $":\n{requests}")}");
        }

        // As if somebody closed the lid. That is longer than the export waits for an encoder that hangs.
        var asleep = app.Value(ring);
        app.Freeze(25);
        Rest(3);
        Check(app.Value(ring) > asleep, $"after the PC has slept, the export goes on where it was (from {asleep:P0} to {app.Value(ring):P0})");

        // Back on the screen, everything on it is still there and right.
        string Says(string words)
        {
            var said = app.See(e => System.Text.RegularExpressions.Regex.IsMatch(e.Current.Name, $"^({words})$"), 4)?.Current.Name;
            Check(said is not null, $"it says “{said ?? words}”");
            return said ?? "";
        }
        static double Number(string text) => double.TryParse(System.Text.RegularExpressions.Regex.Match(text, @"[\d.]+").Value, System.Globalization.CultureInfo.InvariantCulture, out var n) ? n : 0;
        Says("You can minimize the app, but don't close it");
        Says("Working out the time left…|A few seconds left|About .+ left");
        var (told, time) = (Says(@"\d:\d\d so far +· +Long highlights\.mp4"), clock.Elapsed);
        _ = TimeSpan.TryParse($"0:{told.Split(' ')[0]}", out var far);
        Check(Math.Abs((far - time).TotalSeconds) < 5, $"which is right ({time.TotalSeconds:0} s)");
        var (memory, processor) = (Says(@"Memory, [\d.]+ [MG]B"), Says(@"Processor, \d+%"));
        double size = Number(memory) * (memory.EndsWith("GB") ? 1024 : 1), one = app.Memory / 1048576.0, other = app.Private / 1048576.0, share = front.Cores / Environment.ProcessorCount * 100;
        Check(size > Math.Min(one, other) / 2 && size < Math.Max(one, other) * 2, $"the memory is about right (Windows says {one:0} MB in use, {other:0} MB asked for)");
        Check(Number(processor) > share / 2 && Number(processor) < share * 2, $"and so is the processor ({share:0}%)");
        Says("Graphics chip, Not used");        // GitHub's machines have none
        Says("Network, Not used");
        app.Shot("background");
        app.Size(600, 760);
        app.Shot("background-narrow");

        Check(app.Has("Your highlights are ready", 120) && File.Exists(finished), $"the export finishes ({clock.Elapsed.TotalSeconds:0} s)");
        Check(app.Titled("simple_video_editor") && Desktop.MayShutDown(app.Window) is true, "then the window has its usual title, and Windows may shut down");
        Check(!Ask("powercfg", "/requests").Contains("Exporting a video"), "and nothing keeps the PC awake any more");
        app.Click("Done");
        app.Close();
    }
    File.Delete(finished);
});

Part("touch", () =>
{
    Desktop.Dark(true);
    using var app = new Session(exe, Home("main", videos));
    app.Size(1280, 860);
    app.Settle();
    double Top() => app.Get("Trim video, City at night*").Current.BoundingRectangle.Top;
    var top = Top();
    Desktop.Touch(Desktop.Line(600, 700, 600, 500));
    Rest(1.2);
    Check(Top() < top - 100, $"a finger scrolls the library ({top:0} to {Top():0})");
    Desktop.Touch(Desktop.Line(600, 500, 600, 800));
    Rest(1.2);
    double Time() => app.Value(app.Get("Position in video"));
    var (x, y) = Middle(app.Get("Watch video, Sunset on the lake*"));
    Desktop.Tap(x, y);
    Check(app.Has("Pause"), "a tap opens a video");
    Console.WriteLine($"        now {Focused} has the keyboard");
    Rest(4);
    app.Shot("touch-hidden");
    Check(!app.Yellow("Add last*"), "the controls leave by themselves");
    Desktop.Tap(660, 400);
    Rest(0.6);
    Check(app.Yellow("Add last*") && app.Has("Pause", 0), "a tap on the picture brings them back, and the video plays on");
    app.Shot("touch-controls");
    var (now, clock) = (Time(), Stopwatch.StartNew());
    Desktop.Tap(660, 400);
    Rest(0.6);
    Check(!app.Yellow("Add last*"), "and another one puts them away");
    Desktop.Tap(1000, 400);
    Thread.Sleep(60);
    Desktop.Tap(1000, 400);
    Rest(1.2);
    var gone = Time() - now - clock.Elapsed.TotalSeconds;
    Check(gone is > 4 and < 5.8, $"a double tap on the right goes 5 seconds on ({gone:0.0} s)");
    Console.WriteLine($"        now {Focused} has the keyboard");
    app.Keys(Space);
    Check(app.Has("Play"), "the keyboard still works after that");
    app.Keys(Shift, Right);
    Rest(0.4);
    now = Time();
    Desktop.Touch(Desktop.Line(500, 400, 660, 400));
    Rest(0.6);
    Check(Time() - now is > 0.3 and < 1, $"a finger across the picture goes frame by frame ({Time() - now:0.00} s)");
    Console.WriteLine($"        now {Focused} has the keyboard");
    now = Time();
    app.Keys(Shift, Right);
    Rest(0.4);
    Console.WriteLine($"        an arrow key goes {Time() - now:0.000} s");
    now = Time();
    app.Letter('l');
    Rest(0.4);
    Console.WriteLine($"        the letter L goes {Time() - now:0.000} s");
    app.Shot("touch-swiped");
    Console.WriteLine($"        the focus went to {Notes("main", "focus.txt")[^200..]}");
    app.Letter('i');
    var start = app.Value(app.Get("Start of the clip"));
    Rest(1);
    (x, y) = Middle(app.Get("Start of the clip"));
    Desktop.Touch(Desktop.Line(x, y, x - 80, y));
    Rest(0.8);
    Check(app.Value(app.Get("Start of the clip")) < start - 0.3, "a finger drags the yellow handle");
    app.Shot("touch-trim");
    Desktop.Touch(Desktop.Line(600, 400, 450, 400), Desktop.Line(700, 400, 850, 400));
    app.Settle();
    app.Shot("touch-pinched");
    app.Close();
});

Part("dropped", () =>
{
    Desktop.Dark(true);
    using var app = new Session(exe, Home("dropped", videos));
    app.Size(1280, 860);
    app.Get("Trim video, City at night*");
    app.Settle();
    try
    {
        string[] some = [Directory.GetFiles(videos, "City*")[0], Directory.GetFiles(videos, "Beach*")[0]];
        var words = false;
        void Look(string shot, double patience) { words = app.Has("Add videos to highlights", patience); app.Shot(shot); }
        var end = Desktop.DropFiles(some, 660, 460, () => Look("drop-anywhere", 4));
        Check(app.Has("Show all 2 clips"), $"videos can be dropped anywhere in the window ({end})");
        Check(words, "and words say what will happen to them");
        app.FilmClick("film-clips", "Show all 2 clips");
        var (x, y) = Middle(app.Get("Clip 2 of 2*"));
        end = Desktop.DropFiles([Directory.GetFiles(videos, "Riding*")[0]], x, y - 24, () => Look("drop-between", 0.3));
        Check(app.Has("Clip 2 of 3, Riding over the pass*"), $"or between two clips ({end})");
        Check(!words, "where only a gap shows the place");
        (x, y) = Middle(app.Get("Clip 3 of 3*"));
        end = Desktop.DropFiles([Directory.GetFiles(videos, "First*")[0]], x, y + 20, () => app.Shot("drop-last"));
        Check(app.Has("Clip 4 of 4, First snow*"), $"or after the last one ({end})");
        app.Click("Clip 4 of 4*");
        app.Keys(0x2E);
        app.Keys(Alt, Left);
        app.Click("Show all 3 clips");
        (x, y) = Middle(app.Get("Clip 2 of 3*"));
        end = Desktop.DropFiles([Directory.GetFiles(videos, "Dancing*")[0]], x, y - 24, () => { }, plain: true);
        Check(app.Has("Clip 2 of 4, Dancing in the hall*", 4), $"also from programs that only give the names ({end})");
    }
    finally
    {
        var notes = Path.Combine(root, "dropped", "offered.txt");
        Console.WriteLine($"        the app was offered: {(File.Exists(notes) ? File.ReadAllText(notes) : "nothing")}");
    }
    app.Keys(Esc);
    app.RightClick("Watch video, Sunset on the lake*");
    app.Click("Show in File Explorer");
    Rest(4);
    using (var picture = Desktop.Capture(Desktop.Whole)) picture.Save(Path.Combine(Out, "explorer.png"));
    Desktop.Uncover();
    app.FilmClick("film-open", "Watch video, Sunset on the lake*");
    app.Get("Pause");
    app.Keys(Esc);
    app.Close();
});

Part("many", () =>
{
    Desktop.Dark(false);
    var folder = Path.Combine(root, "Many videos");
    Directory.CreateDirectory(folder);
    var all = Directory.GetFiles(videos, "*.mp4");
    for (var i = 0; i < 600; i++) Desktop.Link(Path.Combine(folder, $"Holiday {i + 1:000}.mp4"), all[i % all.Length]);
    var home = Home("many", folder);
    var clock = Stopwatch.StartNew();
    using (var first = Launch(exe, home))
    {
        var appears = Appears(first, clock);
        var changes = Film("start-many", 4);
        Console.WriteLine($"        with 600 videos the window appears after {appears.Result:0} ms, and the last change comes {changes.LastOrDefault() - appears.Result:0} ms later");
        first.CloseMainWindow();
        first.WaitForExit(8000);
    }
    using var app = new Session(exe, home);
    app.Size(1280, 860);
    app.Settle();
    for (var i = 0; i < 60; i++) { Desktop.Wheel(660, 600, -1); Thread.Sleep(50); }
    Rest(1);
    Worked("scrolling through 600 videos", "many", 5);
    app.Settle();
    app.Shot("many");
    Console.WriteLine($"        {app.Memory / 1048576} MB of memory");
    app.Close();
});

Part("opened", () =>
{
    Desktop.Dark(true);
    var home = Home("opened", videos);
    var (first, second) = (Directory.GetFiles(videos, "First*")[0], Directory.GetFiles(videos, "Sunset*")[0]);
    System.Drawing.Rectangle place;
    using (var app = new Session(exe, home, first))
    {
        Check(app.Titled("First snow – simple_video_editor") && app.Has("Cancel the selection, Cancel"), "a short video passed to the app opens, ready to trim");
        app.Settle();
        app.Shot("opened-short");
        app.Size(900, 700, 200, 90);
        var clock = Stopwatch.StartNew();
        using (var other = Launch(exe, home, second)) Check(other.WaitForExit(10000), "a second copy of the app hands over and ends");
        Check(app.Has("All videos, Sunset on the lake"), $"and the first one shows its video ({clock.Elapsed.TotalSeconds:0.0} s)");
        place = Desktop.Bounds(app.Window);
        app.Close();
    }
    using (var again = new Session(exe, home))
    {
        var now = Desktop.Bounds(again.Window);
        Check(now == place, $"the window comes back where it was ({now} after {place})");
        Desktop.Maximize(again.Window);
        again.Settle();
        again.Shot("maximised");
        var seams = Desktop.Seams(Desktop.Bounds(again.Window));
        again.Click("Watch video, Sunset on the lake*");
        Rest(1);
        again.Keys(Space);
        again.Shot("maximised-video");
        seams += Desktop.Seams(Desktop.Bounds(again.Window));
        Check(seams == "", $"a maximised window has no line at its edges ({seams}{Desktop.Frame(again.Window)})");
        Fill(again, "maximised-full");
        again.Close();
    }
    using (var again = new Session(exe, home))
    {
        Check(Desktop.IsZoomed(again.Window), "and is maximised again if it was");
        again.Keys(F11);
        Rest(1);
        again.Close();
    }
    using var last = new Session(exe, home);
    Check(Desktop.IsZoomed(last.Window), "also when it was closed in full screen");
    last.Close();
});

Part("trouble", () =>
{
    Desktop.Dark(false);
    var folder = Path.Combine(root, "Odd videos");
    Directory.CreateDirectory(folder);
    File.WriteAllText(Path.Combine(folder, "Broken.mp4"), new string('x', 5000));
    var home = Home("trouble", folder);
    var (city, beach) = (Directory.GetFiles(videos, "City*")[0], Directory.GetFiles(videos, "Beach*")[0]);
    File.WriteAllText(Path.Combine(home, "highlights.json"), System.Text.Json.JsonSerializer.Serialize(new { shots = new[] { Saved(city, 2, 6, 12), Saved(@"C:\Gone\Summer party.mp4", 1, 4, 10, 1234) } }));
    using var app = new Session(exe, home);
    app.Size(1280, 860);
    Rest(1);
    app.Shot("one-video");
    app.Click("Watch video, Broken*");
    Check(app.Has("Something went wrong"), "a video that can't be opened is explained");
    app.Shot("problem");
    app.Click("OK");
    app.Click("Show all 2 clips");
    Check(app.Has("Clip 2 of 2, Summer party, Missing") && app.Has("Summer party"), "a clip whose video has gone says so, and which one to look for");
    Rest(0.8);
    app.Shot("missing");
    app.RightClick("Clip 2 of 2, Summer party, Missing");
    Check(app.Has("Find the video…") && app.Has("Play all from here") && app.Has("Duplicate") && app.Has("Clip speed") && app.Has("Clip volume"), "a missing clip can be found, played from, duplicated, slowed down or muted");
    app.Shot("missing-menu");
    app.Click("Duplicate");
    Check(app.Has("Clip 3 of 3, Summer party, Missing") && app.Has("Clip 1 of 3*") && app.Has("Clip 2 of 3*"), "duplicating it makes three clips, and the new one is missing too");
    app.Keys(Ctrl, 'Z');
    Check(app.Has("Clip 2 of 2, Summer party, Missing") && !app.Has("Clip 3 of 3*", 0), "Ctrl+Z takes the copy away");
    app.Click("Find…");
    Check(app.Has("Find “Summer party.mp4”", 15), "Windows' own window says which video to look for");
    // City at night is 16 seconds, and the missing video is 10.
    Name(app, city);
    Check(app.Has("This is a different video", 20), "a video of another length says so");
    app.Shot("missing-different");
    app.Click("OK");
    app.Click("Find…");
    Check(app.Has("Find “Summer party.mp4”", 15), "Windows' own window says which video to look for");
    Name(app, beach, "missing-find");
    Rest(1.5);
    app.Shot("missing-found");
    app.Close();
});

// What happens outside of the app while it is open.
// One mistake on purpose. The app has to note it and go on.
Part("mistakes", () =>
{
    foreach (var where in (string[])["a method that waited", "the queue", "an event of XAML"])
    {
        Environment.SetEnvironmentVariable("SIMPLE_VIDEO_EDITOR_STUMBLE", where);
        try
        {
            using var app = new Session(exe, Home("mistakes", videos));
            app.Size(1100, 800);
            Rest(1.5);
            var noted = Notes("mistakes", "problems.txt").Contains($"On purpose, in {where}.");
            app.Click("Watch video, Sunset on the lake*");
            Check(app.Has("Pause") && noted, $"after a mistake in {where} the app goes on, and it was noted");
            File.Delete(Path.Combine(root, "mistakes", "problems.txt"));
        }
        finally { Environment.SetEnvironmentVariable("SIMPLE_VIDEO_EDITOR_STUMBLE", null); }
    }
});

// Our own cloud notices when the app downloads something that nobody asked for.
Part("cloud", () =>
{
    Desktop.Dark(false);
    using var cloud = new CloudFolder { Piece = 1 << 14 };
    foreach (var file in Directory.GetFiles(videos, "*.mp4"))
        if (Path.GetFileName(file).StartsWith("Sunset")) File.Copy(file, Path.Combine(cloud.Folder, Path.GetFileName(file))); else cloud.Add(Path.GetFileName(file), file);
    string There(string start) => Directory.GetFiles(cloud.Folder, $"{start}*")[0];
    var home = Home("cloud", cloud.Folder);
    File.WriteAllText(Path.Combine(home, "highlights.json"), System.Text.Json.JsonSerializer.Serialize(new { shots = new[] { Saved(There("Cooking"), 1, 5, 6) } }));
    using var app = new Session(exe, home);
    IEnumerable<string> Said() => app.Names().Select(n => n[(n.IndexOf('“') + 1)..^1]);
    // Whether a video says how long it is depends on what Windows knows about it.
    string Card(string title) => Said().FirstOrDefault(n => n.Contains($" video, {title}")) ?? $"… video, {title}";
    bool Away(string name) => name.EndsWith("only in the cloud");
    bool Touched() => cloud.Take().Where(r => r.Who.Contains("simple_video_editor")).Select(r => $"\n            {r}").ToList() is { Count: > 0 } list && Print(list);
    static bool Print(List<string> list) { Console.WriteLine($"        {string.Concat(list)}"); return true; }

    app.Size(1280, 860);
    app.Get("Watch video, Sunset on the lake*");
    app.Settle();
    app.Shot("cloud-library");
    Check(Away(Card("City at night")) && !Away(Card("Sunset on the lake")), $"a video that is only in the cloud says so ({Card("City at night")})");
    app.Click("Show your clip");
    app.Settle();
    app.Shot("cloud-clip");
    Check(Said().Any(n => n.StartsWith("Clip 1 of 1") && Away(n)), "and so does a clip of one");
    app.Keys(Esc);
    app.Hover(Card("Riding over the pass"));
    Rest(1);
    app.Shot("cloud-hover");
    Check(!Touched(), "looking around downloads nothing");

    cloud.Wait = 90;
    app.Click(Card("City at night"));
    Check(app.Has("Downloading “City at night”"), "a video is downloaded once somebody opens it");
    Rest(1);
    app.Shot("cloud-opening");
    app.CheckNames("a download");
    Check(app.Has("Start of the clip", 30), "and opens when it is here");
    app.Settle();
    app.Shot("cloud-opened");
    app.Keys(Alt, Left);
    app.Keys(Alt, Left);
    Check(app.Has("Trim video, City at night, 8 July 2026,  0:16"), $"then it is a video like any other ({Card("City at night")})");
    Check(Focused.Contains("City at night"), $"and has the keyboard ({Focused})");
    app.Click(Card("Beach day"));
    app.Get("Downloading “Beach day”");
    app.Click("Cancel the download");
    Check(app.Has("Sort videos", 3) && Away(Card("Beach day")), "a download can be stopped, which leads back to the library");
    app.RightClick(Card("Beach day"));
    app.Click("Add whole video to highlights");
    app.Get("Downloading “Beach day”");
    Rest(0.6);
    app.Shot("cloud-adding");
    Check(app.Has("Show all 2 clips", 30), "a whole video can be added from the cloud");
    app.Click("Show all 2 clips");
    app.Click("Play all");
    app.Get("Downloading “Cooking*");
    Rest(0.6);
    app.Shot("cloud-highlights");
    app.Keys(Esc);
    Check(app.Has("Sort videos", 3), "Esc leaves highlights that have to be downloaded first");
    app.Keys(Ctrl, 'O');
    Name(app, "\"Riding over the pass.mp4\" \"First snow.mp4\"");
    Check(app.Has("1 of 2*", 20) && app.Has("2 of 2*", 30), "of several videos, one after the other is downloaded");
    Check(app.Has("Show all 4 clips", 60), "and all of them are added");
    cloud.Offline = true;
    app.Click(Card("Dancing in the hall"));
    Check(app.Has("Something went wrong", 20), "without a connection, the app says what may help");
    app.Shot("cloud-offline");
    app.Click("OK");
    app.Has("Sort videos", 3);
    Desktop.Dark(true);
    app.Settle();
    app.Shot("cloud-dark");
    app.Close();
});

Part("music", () =>
{
    Desktop.Dark(false);
    var home = Home("music", videos);
    Highlights(home);
    var songs = Path.Combine(root, "Songs");
    var (sunny, river) = (Compose(Path.Combine(songs, "Sunny afternoon.wav"), 12), Compose(Path.Combine(songs, "Walking home along the river in the evening.wav"), 9));
    var broken = Path.Combine(songs, "Broken song.mp3");
    File.WriteAllText(broken, new string('x', 5000));
    static string Percent(double part) => part.ToString("P0", System.Globalization.CultureInfo.CurrentCulture);
    // What the list on the disk says about something. It is written a moment after a change.
    bool Says(string name, Func<System.Text.Json.JsonElement?, bool> fits)
    {
        for (var clock = Stopwatch.StartNew(); clock.Elapsed.TotalSeconds < 5; Rest(0.1))
        {
            try { if (fits(System.Text.Json.JsonDocument.Parse(Notes(home, "highlights.json")).RootElement.TryGetProperty(name, out var said) ? said : null)) return true; }
            catch (System.Text.Json.JsonException) { }
        }
        return false;
    }
    bool Loud(double level) => Says("music", m => m is { } music && music.TryGetProperty("volume", out var v) && Math.Abs(v.GetDouble() - level) < 0.001);

    {
        using var app = new Session(exe, home);
        AutomationElement Knob() => app.Get("Music volume", ControlType.Slider);
        app.Size(1280, 860);
        app.Click("Show all 5 clips");
        app.Settle();
        app.Shot("music-none");
        app.CheckNames("the clips, with music and fades");
        Check(app.Has("5 clips  ·  0:37", 2), "the clips take 37 seconds");
        app.Click("Fades between clips, None");
        app.Shot("music-fades");
        app.Click("Crossfade");
        Check(app.Has("Fades between clips, Crossfade") && app.Has("5 clips  ·  0:35", 2) && Says("fade", f => f?.GetString() == "crossfade"), "crossfades are saved, and each of the four makes the highlights half a second shorter");
        app.Keys(Ctrl, 'Z');
        Check(app.Has("Fades between clips, None") && app.Has("5 clips  ·  0:37", 2) && Says("fade", f => f is null), "Ctrl+Z takes them back");
        app.Keys(Ctrl, 'Y');
        Check(app.Has("Fades between clips, Crossfade"), "and Ctrl+Y brings them again");

        // All of it with the keyboard.
        app.Get("Add music").SetFocus();
        app.Keys(Enter);
        Name(app, sunny, "music-picker");
        Check(app.Has($"Music, Sunny afternoon, volume {Percent(0.5)}", 15) && Loud(0.5), "a song can be added, half as loud as it was recorded");
        app.Settle();
        app.Shot("music-added");
        Check(Focused.Contains("Music, Sunny afternoon"), $"and its button has the keyboard ({Focused})");
        app.Keys(Space);
        Knob();
        Rest(0.6);
        app.Shot("music-volume");
        app.CheckNames("the volume of the music");
        Check(Focused.Contains("Music volume"), $"the space bar opens its volume, which has the keyboard now ({Focused})");
        app.Keys(Right, Right);
        Check(Loud(0.6), $"the arrow keys change it (it is at {app.Value(Knob())})");
        app.Keys(Esc);
        Check(app.Gone("Music volume") && app.Has("Play all", 0) && Focused.Contains("Music, Sunny afternoon"), $"Esc closes only that, and the keyboard is where it was ({Focused})");
        app.Keys(Ctrl, 'Z');
        Check(app.Has($"Music, Sunny afternoon, volume {Percent(0.5)}"), "one Ctrl+Z takes back all of its way");

        app.Audit("the clips, with music");
        app.Click("Music, Sunny afternoon*");
        Rest(0.5);
        var bar = Knob().Current.BoundingRectangle;
        double At(double part) => bar.X + bar.Height / 3 + (bar.Width - bar.Height * 2 / 3) * part;
        var middle = bar.Y + bar.Height / 2;
        Desktop.Drag(At(0.5), middle, At(0.25), middle);
        Check(Loud(0.25), $"the mouse drags the knob (it is at {app.Value(Knob())})");
        Desktop.Touch(Desktop.Line(At(0.25), middle, At(0) - 6, middle));
        Check(Loud(0) && app.Has("Muted", 1), $"and a finger, down to nothing (it is at {app.Value(Knob())})");
        app.Shot("music-muted");
        app.Click("Replace music…");
        Name(app, river);
        Check(app.Has("Music, Walking home along the river in the evening, muted", 15), "another song takes its place, and is as loud as the last one");
        app.Click("Music, Walking*");
        ((RangeValuePattern)Knob().GetCurrentPattern(RangeValuePattern.Pattern)).SetValue(75);
        Check(Loud(0.75), "the volume can be set without a mouse or keys");
        Rest(0.3);
        app.Shot("music-long-name");
        app.Click("Replace music…");
        Name(app, broken);
        Check(app.Has("Something went wrong", 15), "a file that can't be played as music is explained");
        app.Shot("music-broken");
        app.Click("OK");
        app.Click("Music, Walking*");
        app.Click("Remove music");
        Check(app.Has("Music removed") && app.Has("Add music") && Says("music", m => m is null), "the music can be removed");
        app.Shot("music-removed");
        app.Click("Undo", ControlType.Button);
        Check(app.Has($"Music, Walking home along the river in the evening, volume {Percent(0.75)}"), "and one click brings it back");

        app.RightClick("Clip 3 of 5*");
        app.Click("Play all from here");
        Check(app.Has("Go back, Highlights  ·  3 of 5"), "a clip in the middle can be played from, though the crossfades before it move it");
        app.Get("Pause");
        app.Keys(Space);
        // The third clip lasts from 14 to 22, and the fourth begins half a second before its end.
        void To(double second)
        {
            ((RangeValuePattern)app.Get("Position in video").GetCurrentPattern(RangeValuePattern.Pattern)).SetValue(second);
            Rest(0.6);
        }
        To(21.75);
        app.Shot("music-crossfade");
        To(20.6);
        app.Keys(Space);
        Rest(2.6);
        app.Keys(Space);
        var after = app.Value(app.Get("Position in video"));
        Check(app.Has("Go back, Highlights  ·  4 of 5", 1) && after is > 22 and < 26, $"the highlights play on through a crossfade, with music (they are at {after:0.0})");
        To(17);
        app.Click("Show all 5 clips");
        app.Settle();
        app.Shot("music-dark");
        app.Click("Fades between clips, Crossfade");
        app.Shot("music-fades-dark");
        app.FilmClick("music-change", "Fade through black", 1.5);
        var moved = app.Value(app.Get("Position in video"));
        Check(app.Has("Go back, Highlights  ·  3 of 5", 2) && Math.Abs(moved - 18) < 0.2, $"another fade leaves the same moment of the same clip on screen (it is at {moved:0.0} now)");
        Check(app.Has("Fades between clips, Fade through black") && app.Has("5 clips  ·  0:37", 2) && app.Has("Play all", 0), "through black nothing gets shorter, and the list stays open while the highlights open again");
        To(22.9);
        app.Shot("music-black");
        To(17);
        app.Get("Music, Walking*").SetFocus();
        app.Keys(Tab);
        app.Keys(Shift, Tab);
        app.Keys(Space);
        Check(app.Has("Music volume", 2), $"over a video, the space bar still presses the button ({Focused})");
        Rest(0.5);
        app.Shot("music-volume-dark");
        app.Keys(Esc);
        app.Keys(Space);
        Check(app.Has("Music volume", 2), $"also right after that was closed ({Focused})");
        app.Keys(Esc);
        app.Size(600, 760);
        app.Click("Music, Walking*");
        Rest(0.5);
        app.Shot("music-narrow");
        app.Keys(Esc);
        app.Keys(Ctrl, 'E');
        app.Get("Export highlights");
        Check(app.Names().Any(n => n.Contains("it can't hold music and fades")), "the export window says why there is no original");
        Rest(0.6);
        app.Shot("music-export");
        app.Click("480p, Smallest file");
        app.Click("Export…", ControlType.Button);
        Name(app, Path.Combine(root, "With music.mp4"));
        Check(app.Has("Your highlights are ready", 180), "highlights with music and fades can be exported");
        app.Click("Done");
        app.Close();
    }
    // Once more, big enough to judge every line.
    Desktop.Scale(175);
    try
    {
        foreach (var dark in (bool[])[false, true])
        {
            Desktop.Dark(dark);
            Tune(dark ? "fine-dark" : "fine-light");
        }
    }
    finally { Desktop.Scale(100); }
});

// Something is always still on its way when the app is closed. It used to crash the app then.
Part("closing", () =>
{
    var files = new[] { "City*", "Beach*", "Final*" }.Select(f => Directory.GetFiles(videos, f)[0]).ToArray();
    (string Name, Action<Session> Do)[] ends =
    [
        ("a clip was removed", app =>
        {
            app.Click("Show all 3 clips");
            app.Click("Clip 3 of 3*");
            app.Get("Go back, Trim clip 3");
            app.Keys(0x2E);
            app.Has("Show all 2 clips");
        }),
        ("a video was closed", app =>
        {
            app.Click("Watch video, Sunset on the lake*");
            app.Get("Pause");
            app.Keys(Alt, Left);
            app.Has("Watch video, Sunset on the lake*");
        }),
        ("a video was opened", app => app.Click("Watch video, Sunset on the lake*")),
        ("the list was opened", app => app.Click("Show all 3 clips")),
        ("the start", _ => { }),
        ("a search", app => { app.Keys(Ctrl, 'F'); Desktop.Type("snow"); }),
    ];
    var (times, wrong) = (0, new List<string>());
    for (; times < 3 * ends.Length; times++)
    {
        var home = Home("closing", videos);
        File.WriteAllText(Path.Combine(home, "highlights.json"), System.Text.Json.JsonSerializer.Serialize(new { shots = files.Select(f => Saved(f, 2, 9, 16)) }));
        var (name, act) = ends[times % ends.Length];
        using var app = new Session(exe, home);
        act(app);
        if (app.End() is not 0 and var code) wrong.Add($"0x{code:X8} after {name}");
    }
    Check(wrong.Count == 0, $"closed right after something else, the app ends as it should ({times - wrong.Count} of {times} times{string.Concat(wrong.Select(w => $", {w}"))})");
});

Part("outside", () =>
{
    Desktop.Dark(false);
    var folder = Path.Combine(root, "Camera");
    Directory.CreateDirectory(folder);
    var home = Home("outside", folder);
    var (city, beach) = (Directory.GetFiles(videos, "City*")[0], Directory.GetFiles(videos, "Beach*")[0]);
    File.Copy(city, Path.Combine(folder, Path.GetFileName(city)));
    using var app = new Session(exe, home);
    app.Size(1280, 860);
    app.Get("Trim video, City at night*");
    var copy = Path.Combine(folder, Path.GetFileName(beach));
    File.Copy(beach, copy);
    Check(app.Has("Trim video, Beach day*"), "a new video in the folder appears by itself");
    app.Settle();
    app.Shot("two-videos");
    File.Delete(copy);
    Check(app.Gone("Trim video, Beach day*"), "and one that is deleted goes away");
    // Something else holds the place where the list is written.
    using (new FileStream(Path.Combine(home, "highlights.json.new"), FileMode.Create, FileAccess.Write, FileShare.None))
    {
        app.RightClick("Trim video, City at night*");
        app.Click("Add whole video to highlights");
        app.AskToClose();
        Check(app.Has("Close anyway", 15), "closing waits as long as the list can't be saved");
        Rest(0.5);
        app.Shot("closing-unsaved");
    }
    var clock = Stopwatch.StartNew();
    while (app.Running && clock.Elapsed.TotalSeconds < 15) Rest(0.1);
    Check(!app.Running, $"once it can, the app closes by itself ({clock.Elapsed.TotalSeconds:0.0} s)");
    var list = Path.Combine(home, "highlights.json");
    Check(File.Exists(list) && File.ReadAllText(list).Contains("City at night"), "and nothing is lost");
});

/// <summary>The pictures to show people, with something in every place. A window bigger than the screen gives finer ones.</summary>
void Album(string name, bool dark, System.Drawing.Rectangle place)
{
    Desktop.Dark(dark);
    var home = Home(name, videos);
    var some = new[] { ("City", 2, 9, 16), ("Riding", 4, 12, 24), ("Final", 3, 11, 22), ("Beach", 3, 9, 18) };
    File.WriteAllText(Path.Combine(home, "highlights.json"), System.Text.Json.JsonSerializer.Serialize(new { shots = some.Select(c => Saved(Directory.GetFiles(videos, $"{c.Item1}*")[0], c.Item2, c.Item3, c.Item4)) }));
    using var app = new Session(exe, home);
    Desktop.Stretch(app.Window, place.X, place.Y, place.Width, place.Height);
    Rest(0.7);
    app.Settle();
    void Take(string what)
    {
        Rest(1);
        if (place.Width <= Desktop.Whole.Width) { app.Shot($"{name}-{what}"); return; }
        using var picture = Desktop.Print(app.Window);
        picture.Save(Path.Combine(Out, $"{name}-{what}.png"), System.Drawing.Imaging.ImageFormat.Png);
    }
    Desktop.Point(2, 2);
    Take("1-library");
    app.Press("Watch video, Sunset on the lake*");
    app.Get("Pause");
    Rest(1.2);
    app.Letter('n');
    app.Get("Start of the clip", null, 30);
    Rest(1);
    app.Keys(Space);
    app.Settle();
    Take("3-trim");
    app.Keys(Enter);
    app.Gone("Clip 5 added", 12);
    app.Keys(Space);
    Desktop.Point(place.X + place.Width / 2, place.Y + place.Height / 2);
    Take("2-playing");
    app.Keys(Alt, Left);
    // With the mouse, or a frame would show what has the keyboard.
    app.Click("Show all 5 clips");
    Desktop.Point(2, 2);
    Take("4-clips");
    app.Keys(Esc);
    app.Keys(Ctrl, 'E');
    app.Click("1080p, Best for sharing");
    app.Click("Original*");
    Desktop.Point(2, 2);
    Take("5-export");
    var size = System.Text.RegularExpressions.Regex.Match(string.Join('\n', app.Names()), @"About ([\d.]+) MB");
    app.Press("Export…");
    var film = Path.Combine(root, $"Summer highlights {name}", "Summer highlights.mp4");
    Name(app, film);
    app.Get("Your highlights are ready", null, 120);
    Take("6-finished");
    double real = new FileInfo(film).Length / 1048576.0, told = size.Success ? double.Parse(size.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture) : 0;
    Check(told > real * 0.7 && told < real * 1.5, $"the size it says for Original is about right ({told:0.00} MB, and it is {real:0.00})");
    app.Press("Done");
    app.Close();
}

Part("best", () =>
{
    Desktop.Enlarge(3840, 2400);
    try
    {
        foreach (var step in (int[])[150, 175])
        {
            var scale = Desktop.Scale(step);
            var place = step == 150 ? new System.Drawing.Rectangle(40, 20, Math.Min(1280 * scale / 100, Desktop.Whole.Width - 80), Math.Min(820 * scale / 100, Desktop.Whole.Height - 100))
                : new System.Drawing.Rectangle(0, 0, 1280 * scale / 100, 860 * scale / 100);
            Console.WriteLine($"        {place.Width}×{place.Height} at {scale} %, on a screen of {Desktop.Whole.Width}×{Desktop.Whole.Height}");
            foreach (var dark in (bool[])[false, true])
            {
                var name = $"{(step == 150 ? "best" : "big")}-{(dark ? "dark" : "light")}";
                Directory.CreateDirectory(Path.Combine(root, $"Summer highlights {name}"));
                Album(name, dark, place);
            }
        }
    }
    finally
    {
        Desktop.Scale(100);
        Desktop.Enlarge();
    }
});

// Most laptops use 125 or 150 %. One unit isn't a whole number of dots there, so what is drawn from units can be off.
Part("scales", () =>
{
    foreach (var step in (int[])[100, 125, 150, 175])
    {
        Desktop.Dark(step >= 150);
        var scale = Desktop.Scale(step);
        try
        {
            using var app = new Session(exe, Home("scales", videos));
            double theirs = Middle(app.Get("Close", ControlType.Button)).Y, ours = Middle(app.Get("More options")).Y;
            Check(Math.Abs(theirs - ours) <= 2, $"at {scale} % our buttons are in line with the window's ({ours:0} and {theirs:0})");
            app.Shot($"scale-{scale}");
            app.Press("Watch video, Sunset on the lake*");
            app.Get("Pause");
            app.Keys(Space);
            var line = app.Get("Position in video", ControlType.Slider).Current.BoundingRectangle;
            Desktop.Click(line.X + line.Width * 0.4, line.Y + line.Height / 2);
            Rest(0.5);
            app.Letter('i');
            app.Get("Start of the clip");
            app.Settle();
            app.Shot($"scale-{scale}-trim");
            Measure(app, $"at {scale} %");
            app.Close();
        }
        finally { Desktop.Scale(100); }
    }
});

Part("contrast", () =>
{
    Desktop.Dark(true);
    Desktop.HighContrast(true);
    try { Round("contrast"); Tune("contrast"); Exporting("contrast"); } finally { Desktop.HighContrast(false); }
});

Part("text", () =>
{
    Desktop.Dark(false);
    Desktop.TextSize(200);
    try { Round("text"); Tune("text"); Exporting("text"); } finally { Desktop.TextSize(100); }
});

// Only when it is asked for by name: the same few things over and over, to find what goes wrong once in a hundred times.
if (parts.Contains("often")) Part("often", () =>
{
    Desktop.Dark(true);
    var dice = new Random(7);
    var (clock, done, last) = (Stopwatch.StartNew(), 0, new Queue<string>());
    while (clock.Elapsed.TotalMinutes < 6)
    {
        using var app = new Session(exe, Home("often", videos));
        app.Size(1280, 860);
        app.Click("Watch video, Sunset on the lake*");
        (string Name, Action Do)[] choices =
        [
            ("play or pause", () => app.Keys(Space)), ("play or pause", () => app.Keys(Space)), ("play or pause", () => app.Keys(Space)),
            ("point", () => { Desktop.Point(640, 300); Desktop.Point(660, 320); }), ("point", () => { Desktop.Point(640, 300); Desktop.Point(660, 320); }),
            ("wait", () => Rest(3)), ("look", () => app.Has("Position in video", 0)), ("look", () => app.Has("Position in video", 0)),
            ("a frame", () => app.Keys(Shift, Right)), ("on", () => app.Letter('l')), ("back", () => app.Keys(Left)),
            ("full screen", () => app.Keys(F11)), ("another video", () =>
            {
                // The first one may only let go of a selection.
                app.Keys(Alt, Left);
                app.Keys(Alt, Left);
                Rest(0.4);
                app.Click(((string[])["Watch video, Sunset on the lake*", "Trim video, Riding over the pass*", "Trim video, City at night*"])[dice.Next(3)]);
            }),
            ("choose", () => { app.Letter('i'); app.Has("Start of the clip", 2); app.Keys(Esc); }),
            ("the line", () => { if (app.Find("Position in video", null, 0) is { } line && line.Current.BoundingRectangle is { IsEmpty: false } r) Desktop.Click(r.X + r.Width * dice.NextDouble(), r.Y + r.Height / 2); }),
        ];
        for (var i = 0; i < 120 && app.Running && clock.Elapsed.TotalMinutes < 6; i++, done++)
        {
            var (name, act) = choices[dice.Next(choices.Length)];
            last.Enqueue($"{clock.Elapsed.TotalSeconds:0.0} {name}");
            if (last.Count > 12) last.Dequeue();
            try { act(); }
            catch (Exception e) when (!app.Running) { Console.WriteLine($"        {e.Message}"); }
        }
        Check(app.Running, $"after {done} times it still runs{(app.Running ? "" : $" ({string.Join(", ", last)}, gone at {clock.Elapsed.TotalSeconds:0.0})")}");
    }
});

Console.WriteLine($"\n{(Failures == 0 ? "Everything works." : $"{Failures} checks failed.")}");
Desktop.Dark(false);
return Failures == 0 ? 0 : 1;
