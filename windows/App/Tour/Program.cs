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

const ushort Ctrl = 0x11, Shift = 0x10, Alt = 0x12, Enter = 0x0D, Esc = 0x1B, Space = 0x20, Left = 0x25, Up = 0x26, Right = 0x27, Down = 0x28, Delete = 0x2E, Tab = 0x09, F1 = 0x70, F11 = 0x7A;

string Home(string name, string folder)
{
    var home = Path.Combine(root, name);
    Directory.CreateDirectory(home);
    if (!File.Exists(Path.Combine(home, "settings.json"))) File.WriteAllText(Path.Combine(home, "settings.json"), $$"""{ "folder": {{System.Text.Json.JsonSerializer.Serialize(folder)}} }""");
    return home;
}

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

Console.WriteLine($"\n{(Failures == 0 ? "Everything works." : $"{Failures} checks failed.")}");
Desktop.Dark(false);
return Failures == 0 ? 0 : 1;
