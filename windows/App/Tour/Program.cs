// Uses the finished app the way a person does, from outside: it clicks, types and drags on the real screen, and finds
// the buttons through the same names Narrator reads. Leaves pictures of every screen and a list of checks.
//
//   tour <simple_video_editor.exe> <folder with the sample videos> <folder for the pictures> [part ...]

using System.Diagnostics;
using SimpleVideoEditor.Tour;
using static SimpleVideoEditor.Tour.Session;

var (exe, samples) = (Path.GetFullPath(args[0]), Path.GetFullPath(args[1]));
Out = Path.GetFullPath(args[2]);
var parts = args[3..];
Directory.CreateDirectory(Out);
Console.OutputEncoding = System.Text.Encoding.UTF8;
Console.WriteLine($"Screen: {Desktop.Enlarge()}");
Desktop.Uncover();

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

const ushort Ctrl = 0x11, Shift = 0x10, Alt = 0x12, Enter = 0x0D, Esc = 0x1B, Space = 0x20, Left = 0x25, Up = 0x26, Right = 0x27, F1 = 0x70, F11 = 0x7A;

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
    Rest(1.5);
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
    Rest(1.2);
    app.Shot($"{name}-trim");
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

object Saved(string file, double from, double to, double length, long? size = null) => new
{
    id = Guid.NewGuid(), path = file, title = Path.GetFileNameWithoutExtension(file), start = from, end = to, sourceDuration = length, sourceSize = size ?? new FileInfo(file).Length,
};

void Part(string name, Action run)
{
    if (parts.Length > 0 && !parts.Contains(name)) return;
    var clock = Stopwatch.StartNew();
    Console.WriteLine($"\n{name}");
    try { run(); }
    catch (Exception e)
    {
        Check(false, $"{name}: {e.Message}\n{e.StackTrace}");
        using var picture = Desktop.Capture(Desktop.Whole);
        picture.Save(Path.Combine(Out, $"failed-{name}.png"));
    }
    foreach (var notes in Directory.GetFiles(root, "problems.txt", SearchOption.AllDirectories))
    {
        Check(false, $"the app noted a problem:\n{File.ReadAllText(notes)}");
        File.Delete(notes);
    }
    Console.WriteLine($"        {clock.Elapsed.TotalSeconds:0} s");
}

Part("start", () =>
{
    Desktop.Dark(false);
    var home = Home("main", videos);
    for (var round = 1; round <= 2; round++)
    {
        using var app = Launch(exe, home);
        Film($"start-{round}", 3);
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
});

Part("library", () =>
{
    Desktop.Dark(false);
    using var app = new Session(exe, Home("main", videos));
    app.Size(1280, 860);
    Check(app.Has("Watch video, Sunset on the lake*"), "the longest video is featured");
    Check(app.Has("Trim video, Riding over the pass*"), "short videos are offered for trimming");
    Rest(1.5);
    app.Shot("library-light");
    app.Hover("Trim video, Riding over the pass*");
    app.Shot("library-hover");
    app.RightClick("Trim video, Riding over the pass*");
    Check(app.Has("Show in File Explorer"), "a video has a menu");
    app.Shot("library-menu");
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
    app.Shot("more-menu");
    app.Keys(Esc);
    app.Keys(F1);
    Check(app.Has("Keyboard shortcuts"), "F1 lists the shortcuts");
    app.Shot("shortcuts");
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
    var line = app.Get("Position in video", ControlType.Slider);
    Rest(1.5);
    var before = app.Value(line);
    Rest(1);
    Check(app.Value(line) - before is > 0.6 and < 1.6, $"it plays at its own speed ({app.Value(line) - before:0.00} s in one)");
    app.Shot("playing");
    Desktop.Point(640, 300);
    Rest(3.6);
    app.Shot("playing-undisturbed");
    var work = app.Work;
    Rest(4);
    Console.WriteLine($"        playing takes {(app.Work - work).TotalSeconds / 4 * 100:0} % of one processor core, and {app.Memory / 1048576} MB of memory");
    Desktop.Point(660, 320);
    app.Keys(Space);
    Check(app.Has("Play"), "Space pauses");
    app.Shot("paused");
    var now = app.Value(app.Get("Position in video"));
    app.Keys(Shift, Right);
    Rest(0.3);
    var step = app.Value(app.Get("Position in video")) - now;
    Check(step is > 0.03 and < 0.06, $"Shift and an arrow go one frame ({step:0.000} s)");
    var box = app.Get("Position in video").Current.BoundingRectangle;
    Desktop.Click(box.X + box.Width / 2, box.Y + box.Height / 2);
    Rest(0.6);
    var half = app.Value(app.Get("Position in video"));
    Check(Math.Abs(half - 47.5) < 1, $"a click on the line goes there ({half:0.0} s)");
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
    app.Keys(F11);
    Rest(1);
    app.Shot("full-screen");
    app.Keys(Esc);
    app.Size(600, 760);
    app.Shot("watch-narrow");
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
    app.Click("Zoom in");
    Rest(0.8);
    app.Shot("zoomed");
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
    app.Get("Clip 3 of 5*", ControlType.ListItem).SetFocus();
    app.Keys(Alt, Up);
    Check(app.Has("Clip 2 of 5, Sunset*"), "Alt and an arrow move a clip as well");
    app.Shot("clip-focus");
    app.Click("Play all");
    Check(app.Has("Go back, Highlights  ·  1 of 5"), "the highlights play");
    Rest(1);
    app.Shot("reel");
    app.Click("Show all 5 clips");
    Rest(1);
    app.Shot("clips-dark");
    app.Keys(Esc);
    app.Close();
});

Part("export", () =>
{
    Desktop.Dark(true);
    using var app = new Session(exe, Home("main", videos));
    app.Size(1280, 860);
    app.Keys(Ctrl, 'E');
    Check(app.Has("Export highlights"), "Ctrl+E opens the export window");
    Rest(0.6);
    app.Shot("export");
    app.Click("1080p, Best for sharing");
    app.Click("Shape 9:16");
    Rest(0.4);
    app.Shot("export-shape");
    app.Click("480p, Smallest file");
    app.Click("Export…", ControlType.Button);
    Rest(2);
    app.Shot("export-place");
    var file = Path.Combine(root, "Finished highlights.mp4");
    Desktop.Keys(Ctrl, 'A');
    Desktop.Type(file);
    app.Keys(Enter);
    Check(app.Has("Exporting highlights"), "the export runs");
    app.Shot("exporting");
    app.AskToClose();
    if (app.Has("An export is still running", 4))
    {
        app.Shot("closing");
        app.Click("Keep exporting");
        Check(app.Running, "closing the window asks first, and the export goes on");
    }
    Check(app.Has("Your highlights are ready", 120), "the export finishes");
    Rest(0.8);
    app.Shot("exported");
    Check(File.Exists(file) && new FileInfo(file).Length > 100_000, "the video is where it was asked for");
    app.Click("Done");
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
        Check(app.Has("All videos, First snow"), "a video passed to the app opens");
        app.Size(900, 700, 200, 90);
        var clock = Stopwatch.StartNew();
        using (var other = Launch(exe, home, second)) Check(other.WaitForExit(10000), "a second copy of the app hands over and ends");
        Check(app.Has("All videos, Sunset on the lake"), $"and the first one shows its video ({clock.Elapsed.TotalSeconds:0.0} s)");
        place = Desktop.Bounds(app.Window);
        app.Close();
    }
    using var again = new Session(exe, home);
    var now = Desktop.Bounds(again.Window);
    Check(now == place, $"the window comes back where it was ({now} after {place})");
    again.Close();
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
    Check(app.Has("Clip 2 of 2, Summer party, Missing"), "a clip whose video has gone says so");
    Rest(0.8);
    app.Shot("missing");
    app.Click("Find…");
    Rest(2);
    app.Shot("missing-find");
    Desktop.Type(beach);
    app.Keys(Enter);
    Rest(1.5);
    app.Shot("missing-found");
    app.Close();
});

Part("contrast", () =>
{
    Desktop.Dark(true);
    Desktop.HighContrast(true);
    try { Round("contrast"); } finally { Desktop.HighContrast(false); }
});

Part("text", () =>
{
    Desktop.Dark(false);
    Desktop.TextSize(200);
    try { Round("text"); } finally { Desktop.TextSize(100); }
});

Console.WriteLine($"\n{(Failures == 0 ? "Everything works." : $"{Failures} checks failed.")}");
Desktop.Dark(false);
return Failures == 0 ? 0 : 1;
