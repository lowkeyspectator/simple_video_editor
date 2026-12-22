// Uses the app that people download the way they use it, with videos whose every picture carries its own number. So it can
// tell whether the right picture is on the screen at the right time, and in every finished video.
//
//   whole <simple_video_editor.exe> <folder with the test videos> <watch.exe> <folder for pictures> [part ...]
//
// The part "update" only runs when it is asked for, see Tests/Windows/update.ps1. It installs the app, and uses the same folders as people do.

using System.Diagnostics;
using System.Globalization;
using System.Text.Json.Nodes;
using SimpleVideoEditor.Tour;
using SimpleVideoEditor.Whole;
using static SimpleVideoEditor.Tour.Session;

var (exe, made, watch) = (Path.GetFullPath(args[0]), Path.GetFullPath(args[1]), Path.GetFullPath(args[2]));
Out = Path.GetFullPath(args[3]);
var parts = args[4..];
Directory.CreateDirectory(Out);
Console.OutputEncoding = System.Text.Encoding.UTF8;
CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
Console.WriteLine($"Screen: {Desktop.Enlarge()}, {Environment.ProcessorCount} processor cores");
Desktop.Dark(true);
Desktop.Guard();
// Other windows may still come up over the app.
new Thread(() => { while (true) { Thread.Sleep(400); Desktop.Uncover(); } }) { IsBackground = true }.Start();

const ushort Ctrl = 0x11, Shift = 0x10, Alt = 0x12, Enter = 0x0D, Esc = 0x1B, Space = 0x20, End = 0x23, HomeKey = 0x24, Left = 0x25, Right = 0x27, F11 = 0x7A;

var root = Directory.CreateTempSubdirectory("whole").FullName;
string videos = Path.Combine(root, "Match"), home = Path.Combine(root, "home"), finished = Path.Combine(root, "Finished"), local = home;
var updating = parts.Contains("update");
if (updating)
{
    // This removes the app and its highlights before it begins, which must never happen on anybody's own computer.
    if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true") throw new("The part “update” only runs on GitHub's machines.");
    home = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyVideos), "simple_video_editor");
    local = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "simple_video_editor");
}
foreach (var folder in (string[])[videos, home, finished, local]) Directory.CreateDirectory(folder);
void Settle() => File.WriteAllText(Path.Combine(local, "settings.json"), new JsonObject { ["folder"] = videos }.ToJsonString());
Settle();

var films = new List<Sample>();
foreach (var film in (Sample[])[new("x264", "First half", 1), new("long", "Second half", 1), new("big", "Extra time", 0.5), new("hevc-open", "Penalties", 1)])
{
    var from = Path.Combine(made, $"{film.Made}.mp4");
    var found = Read(from);
    if (found.Trouble is not null) { Console.WriteLine($"Windows can't play {film.Made}.mp4 here, so it is left out ({found.Trouble})."); continue; }
    Put(from, film.Name, films.Count);
    films.Add(film with { Pictures = [.. found.Pictures.Select(p => (p.Time - found.Pictures[0].Time, p.Number))] });
}
Put(Path.Combine(made, "cheers.mp4"), "Crowd", 9);

void Put(string from, string name, int days)
{
    var to = Path.Combine(videos, $"{name}.mp4");
    File.Copy(from, to);
    File.SetLastWriteTime(to, new DateTime(2026, 7, 26, 15, 30, 0).AddDays(-days));
}

/// <summary>What Windows itself finds in a video: a second opinion that shares no code with the app.</summary>
Found Read(string file)
{
    using var run = Process.Start(new ProcessStartInfo(watch, ["list", file]) { RedirectStandardOutput = true })!;
    var lines = run.StandardOutput.ReadToEnd().Split('\n', StringSplitOptions.TrimEntries);
    run.WaitForExit();
    static double Number(string s) => double.Parse(s, CultureInfo.InvariantCulture);
    var pictures = lines.Where(l => l.StartsWith("P ")).Select(l => l.Split(' ')).Select(p => (Number(p[1]), int.Parse(p[2]), Convert.FromHexString(p[3]))).ToList();
    var notes = lines.Where(l => l.StartsWith("M ")).Select(l => l.Split(' ')).Select(m => (Number(m[1]), m[2..].Select(n => Number(n) / 32768).ToArray())).ToList();
    var beeps = lines.FirstOrDefault(l => l.Contains("beeps at"))?.Split("beeps at")[1].Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(Number).ToList() ?? [];
    return new(pictures, beeps, notes, lines.FirstOrDefault(l => l.Contains("FAILED")) ?? (pictures.Count == 0 ? "no pictures" : null));
}

void Part(string name, Action run)
{
    if (parts.Length == 0 || parts.Contains(name)) Undisturbed(root, "Finished", () => Try(name, run));
}

void Try(string name, Action run)
{
    var clock = Stopwatch.StartNew();
    Console.WriteLine($"\n{name}");
    Desktop.Uncover();
    try { run(); }
    catch (Exception e)
    {
        Check(false, $"{name}: {e.Message}\n{e.StackTrace}");
        using var picture = Desktop.Capture(Desktop.Whole);
        picture.Save(Path.Combine(Out, $"failed-{name}.png"));
    }
    var notes = Path.Combine(local, "problems.txt");
    if (File.Exists(notes))
    {
        Check(false, $"the app noted a problem:\n{File.ReadAllText(notes)}");
        File.Delete(notes);
    }
    Console.WriteLine($"        {clock.Elapsed.TotalSeconds:0} s");
}

Session Open()
{
    var app = new Session(exe, updating ? null! : home);        // without a folder of its own it uses the usual ones
    // Windows passes a click on only a tenth of a second after the window came up, which is sooner than a person can click.
    Rest(0.5);
    return app;
}

/// <summary>The numbers can only be read where a video fills the screen. Going back to the library leaves the full screen.</summary>
void Fill(Session app)
{
    // The key may have gone to a window that came up just then.
    for (var i = 0; i < 3 && Desktop.Bounds(app.Window) is var now && (now.Width < Desktop.Whole.Width || now.Height < Desktop.Whole.Height); i++)
    {
        app.Keys(F11);
        Rest(1);
    }
}

var nothing = 0;

/// <summary>Watches what is on the screen, and once more if a window of another program came up meanwhile.</summary>
Watched Look(Session app, double seconds, Action begin)
{
    for (var again = 0; ; again++)
    {
        begin();
        var seen = Numbers.Watch(seconds);
        var alone = Desktop.Front(0);
        if (seen.Seen.All(s => s.Number < 0))
        {
            // To know what was there instead.
            using var picture = Desktop.Capture(Desktop.Whole);
            picture.Save(Path.Combine(Out, $"no-numbers-{++nothing}.png"));
        }
        if (again == 5 || alone) return seen;
        Console.WriteLine("        another window came up, so once more");
        Desktop.Uncover();
        Desktop.Activate(app.Window);
    }
}

/// <summary>Opens a video, without the selection that short ones get.</summary>
double? Show(Session app, Sample film)
{
    Fill(app);
    var (x, y) = Middle(app.Get($"Trim video, {film.Name}*"));
    Desktop.Click(x, y);
    var took = Numbers.Wait(n => n == 0, 10);
    app.Get("Start of the clip");
    app.Keys(Esc);
    app.Get("Position in video");
    return took;
}

// MARK: Starting

Part("start", () =>
{
    foreach (var time in (string[])["first", "second", "third"])
    {
        using var app = new Session(exe, home);
        Console.WriteLine($"        {time} time: the window is there after {app.Started * 1000:0} ms");
        if (time == "first") Check(app.Has("Watch video, Crowd*") && films.All(f => app.Has($"Trim video, {f.Name}*")), "the library lists every video");
        app.Settle();
        Console.WriteLine($"        {app.Memory / 1048576} MB of memory");
        if (time == "first") app.Shot("library");
        if (time == "third")
        {
            // Two copies in different folders would overwrite each other's list.
            var folder = Path.Combine(home, "..", "another folder");
            foreach (var file in Directory.EnumerateFiles(Path.GetDirectoryName(exe)!, "*", SearchOption.AllDirectories))
            {
                var copy = Path.Combine(folder, Path.GetRelativePath(Path.GetDirectoryName(exe)!, file));
                Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
                File.Copy(file, copy);
            }
            using var second = Session.Launch(Path.Combine(folder, Path.GetFileName(exe)), home);
            var gone = second.WaitForExit(15000);
            Check(gone, "a copy of the app in another folder makes way for the one that is open");
            if (!gone) second.Kill();
        }
        app.Close();
    }
});

// These machines have no graphics chip, so their processor draws every single dot. A smaller screen leaves it time to look.
Console.WriteLine($"\nScreen: {Desktop.Enlarge(1280, 720)}");

// MARK: Watching

Part("watch", () =>
{
    using var app = Open();
    foreach (var film in films)
    {
        var length = film.Length;
        var opened = Show(app, film);
        Check(opened is not null, $"{film.Name} opens{(opened is { } s ? $" in {s * 1000:0} ms" : "")}");

        var wrong = new List<string>();
        var looks = 0;
        void See(string after)
        {
            var time = app.Value(app.Get("Position in video"));
            var due = film.At(time);
            looks++;
            // Or another program's window covers it.
            for (var again = false; Numbers.Wait(n => n == due, 1.5) is null; again = true)
            {
                if (!again && !Desktop.Front(0)) { Desktop.Uncover(); Desktop.Activate(app.Window); continue; }
                wrong.Add($"#{Numbers.Now()} instead of #{due} at {time:0.0000} s after {after}");
                break;
            }
        }
        void Say(char sign) { Desktop.Type(sign.ToString()); Rest(0.3); }
        void Press(string what, int times, params ushort[] keys) { for (var i = 0; i < times; i++) app.Keys(keys); See(what); }

        Press("End", 1, End);
        Press("Home", 1, HomeKey);
        for (var i = 0; i < 3; i++) Press("a frame forward", 1, Shift, Right);
        Press("a quarter of a second forward, twice", 2, Right);
        Press("two frames back", 2, Shift, Left);
        app.Letter('l');
        See("5 seconds forward");
        Press("a frame back", 1, Shift, Left);
        app.Letter('j');
        See("5 seconds back");

        var jumps = new List<double>();
        var random = new Random(7);
        for (var i = 0; i < 10; i++)
        {
            var line = app.Get("Position in video").Current.BoundingRectangle;
            var before = Numbers.Now();
            Desktop.Click(line.X + line.Width * (0.02 + 0.96 * random.NextDouble()), line.Y + line.Height / 2);
            if (Numbers.Wait(n => n != before && n >= 0, 3) is { } took) jumps.Add(took * 1000);
            Rest(0.2);
            See("a click on the line");
        }
        jumps.Sort();
        Check(wrong.Count == 0, $"{film.Name}: the right picture after all of {looks} moves{(wrong.Count == 0 ? "" : $", except {string.Join("; ", wrong)}")}");
        wrong.Clear();
        if (jumps.Count > 0) Console.WriteLine($"        the picture follows a click on the line after {jumps[jumps.Count / 2]:0} ms, at most {jumps[^1]:0} ms");

        foreach (var speed in (int[])[1, 2])
        {
            // Typed as a sign, because these two aren't in the same place on every keyboard.
            for (var i = 0; speed == 2 && i < 5 && !app.Has("Playback speed, 2 times", 0); i++) Say(']');
            Check(app.Has($"Playback speed, {speed} times", 1), $"{film.Name}: the speed is set to {speed}");
            var (work, clock) = (app.Work, Stopwatch.StartNew());
            var seen = Look(app, Math.Min(6, length / speed - 1.5), () =>
            {
                if (app.Has("Pause", 0)) app.Keys(Space);
                Press("Home", 1, HomeKey);
                Rest(0.3);
                (work, clock) = (app.Work, Stopwatch.StartNew());
                Desktop.Keys(Space);
            });
            var load = (app.Work - work).TotalSeconds / clock.Elapsed.TotalSeconds;
            if (speed == 1) app.Shot($"playing-{film.Made}");
            app.Keys(Space);
            See("pausing");
            var trouble = seen.Compare(new([new(film, 0, length)]), speed, out var summary);
            Check(trouble is null, $"{film.Name} plays{(speed == 2 ? " at double speed" : "")}: {summary}{(trouble is null ? "" : $". {trouble}")}");
            Console.WriteLine($"        that takes {load * 100:0} % of one processor core, and {app.Memory / 1048576} MB of memory");
        }
        if (film == films[0])
        {
            // Looking at the screen holds up everything that is drawn there, so this is what it takes while nobody looks.
            for (var i = 0; i < 5 && !app.Has("Playback speed, 1 times", 0); i++) Say('[');
            double Load(double seconds)
            {
                var (work, clock) = (app.Work, Stopwatch.StartNew());
                Rest(seconds);
                return (app.Work - work).TotalSeconds / clock.Elapsed.TotalSeconds * 100;
            }
            app.Keys(HomeKey);
            Rest(1);
            Desktop.Keys(Space);
            Desktop.Point(Desktop.Whole.Width / 2, Desktop.Whole.Height / 2);      // the controls stay while the pointer is on them
            Rest(0.3);
            var with = Load(2);
            Rest(2.5);
            Console.WriteLine($"        while nobody looks it takes {with:0} % with the controls, and {Load(5):0} % without them");
            using (var picture = Desktop.Capture(Desktop.Whole)) picture.Save(Path.Combine(Out, "controls-hidden.png"));
            app.Keys(Space);
        }
        Check(wrong.Count == 0, $"{film.Name}: pausing stays on the picture that was up{(wrong.Count == 0 ? "" : $", except {string.Join("; ", wrong)}")}");
        for (var i = 0; i < 5 && !app.Has("Playback speed, 1 times", 0); i++) Say('[');
        app.Keys(Alt, Left);
    }
    app.Close();
});

// MARK: Choosing clips

/// <summary>The highlights as the app has saved them, once there is a safe copy of everything.</summary>
List<Clip> Saved(int count)
{
    for (var clock = Stopwatch.StartNew(); ; Thread.Sleep(200))
    {
        try
        {
            var shots = JsonNode.Parse(File.ReadAllText(Path.Combine(home, "highlights.json")))!["shots"]!.AsArray();
            if (shots.Count == count && shots.All(s => s!["copy"] is not null))
                return [.. shots.Select(s => new Clip(films.First(f => f.Name == Path.GetFileNameWithoutExtension((string)s!["path"]!)), (double)s!["start"]!, (double)s!["end"]!))];
            if (clock.Elapsed.TotalSeconds > 20) throw new InvalidDataException($"The highlights list holds {shots.Count} clips, {shots.Count(s => s!["copy"] is not null)} of them with a copy, instead of {count}.");
        }
        catch (Exception e) when (e is IOException or System.Text.Json.JsonException && clock.Elapsed.TotalSeconds < 20) { }
    }
}

void Choose(Session app, string name, int five, int frames, int length)
{
    if (films.FirstOrDefault(f => f.Name == name) is not { } film) return;
    Show(app, film);
    for (var i = 0; i < five; i++) app.Letter('l');
    for (var i = 0; i < frames; i++) app.Keys(Shift, Right);
    app.Letter('i');
    // Four of these are a second.
    for (var i = 0; i < length; i++) app.Keys(Right);
    app.Letter('o');
    app.Keys(Enter);
    app.Get("Clip *");
    app.Keys(Alt, Left);
}

/// <summary>Plays all the highlights and compares every picture that comes up.</summary>
void Play(Session app, string what, Expected due)
{
    var seen = Look(app, due.Length + 2.5, () =>
    {
        for (var i = 0; i < 3 && !app.Has("Watch video, Crowd*", 0.5); i++) { app.Keys(Alt, Left); Rest(0.5); }
        Fill(app);
        // The button's tooltip has the same name, and lies over a video.
        var (x, y) = Middle(app.Get("Play highlights*", ControlType.Button));
        Desktop.Click(x, y);
    });
    var trouble = seen.Compare(due, 1, out var summary);
    Check(trouble is null, $"{what}: {summary}{(trouble is null ? "" : $". {trouble}")}");
    Console.WriteLine($"        the first picture is up after {seen.Begin(due, 1)?.At * 1000:0} ms, and the cuts are at {string.Join(", ", due.Cuts.Skip(1).Select(c => $"{c:0.00}"))} s");
    app.Keys(Alt, Left);
}

// MARK: Exporting

/// <summary>Types the name of a file into Windows' own window for files.</summary>
/// <param name="sign">What is only there while that window is.</param>
/// <returns>Runs since the name was complete.</returns>
Stopwatch Answer(Session app, string sign, string file)
{
    Rest(2);
    var clock = Stopwatch.StartNew();
    // A window of another program may come up and take some of what is typed. Then this puts the name in without the keyboard.
    for (var i = 0; i < 5; i++)
    {
        try
        {
            if (i > 0)
            {
                Desktop.Uncover();
                // Windows may have complained about half a name.
                if (app.Find("OK", ControlType.Button, 0) is { } ok) { ((InvokePattern)ok.GetCurrentPattern(InvokePattern.Pattern)).Invoke(); Rest(0.5); }
                ((ValuePattern)app.Get("File name:", ControlType.Edit, 2).GetCurrentPattern(ValuePattern.Pattern)).SetValue(file);
                clock.Restart();
                ((InvokePattern)app.Get(sign == "Save As" ? "Save" : sign, ControlType.Button, 2).GetCurrentPattern(InvokePattern.Pattern)).Invoke();
                for (var w = 0; w < 10 && app.Has(sign, 0); w++) Rest(0.3);
                if (!app.Has(sign, 0)) break;
                continue;
            }
            Desktop.Keys(Alt, 'N');
            Desktop.Keys(Ctrl, 'A');
            Desktop.Type(file);
            clock.Restart();
            Desktop.Keys(Enter);
        }
        catch (Exception) when (i < 4) { continue; }
        for (var w = 0; w < 10 && app.Has(sign, 0); w++) Rest(0.3);
        if (!app.Has(sign, 0)) break;
    }
    return clock;
}

string? Export(Session app, string choice, bool smaller, string name)
{
    app.Keys(Ctrl, 'E');
    app.Get("Export highlights");
    Rest(0.6);
    app.Click($"{choice}*", ControlType.RadioButton);
    if (smaller) app.Click("Smaller file", ControlType.Button);
    app.Shot($"choosing-{name}");
    app.Click("Export…", ControlType.Button);
    var file = Path.Combine(finished, $"{name}.mp4");
    var clock = Answer(app, "Save As", file);
    if (app.See(e => e.Current.Name is "Your highlights are ready" or "Something went wrong", 150)?.Current.Name is not "Your highlights are ready")
    {
        var said = string.Join(" ", app.Names().Where(n => n.Contains("“The ")));
        if (app.Has("OK", 1)) app.Click("OK", ControlType.Button);
        Check(false, $"{name} gets finished: {(said.Length > 0 ? said : string.Join(", ", app.Names().Take(30)))}");
        return null;
    }
    Console.WriteLine($"        {name}: finished after {clock.Elapsed.TotalSeconds:0.0} s, {new FileInfo(file).Length / 1048576.0:0.0} MB");
    app.Click("Done", ControlType.Button);
    return file;
}

/// <param name="fades">Whether the clips give way to one another in fades.</param>
/// <param name="song">How loud the test song is under them, or 0 when there is none.</param>
void Verify(string what, string? file, Expected due, bool fades = false, double song = 0)
{
    if (file is null) return;
    var found = Read(file);
    if (found.Trouble is not null) { Console.WriteLine($"        {what}: can't be looked at on this Windows ({found.Trouble})"); return; }
    var (pictures, beeps) = (found.Pictures, found.Beeps);
    var wrong = new List<string>();
    var near = 0;
    if (fades)
    {
        // A picture in the middle of a fade has no number, so this compares how bright each of its cells is.
        var offs = pictures.Select(p => (p.Time, Off: due.Off(p.Time, p.Cells))).ToList();
        wrong.AddRange(offs.Where(o => o.Off > 16).Select(o => $"{o.Off:0} of 219 too bright or too dark at {o.Time:0.0000} s"));
        var between = offs.Where(o => due.Fading(o.Time)).ToList();
        Check(wrong.Count == 0 && between.Count > 0, $"{what}: {pictures.Count} pictures, {between.Count} of them in fades, {wrong.Count} wrong, at most {offs.Max(o => o.Off):0} of 219 off, {(between.Count == 0 ? 0 : between.Average(o => o.Off)):0.0} on average in fades{(wrong.Count == 0 ? "" : $": {string.Join(", ", wrong.Take(6))}")}");
    }
    else
    {
        foreach (var (time, number, _) in pictures)
        {
            var right = due.At(time);
            // On the edge between two pictures either one is right.
            if (number == right) continue;
            if (number == due.At(time - 0.004) || number == due.At(time + 0.004)) near++;
            else wrong.Add($"#{number} instead of #{right} at {time:0.0000} s");
        }
        Check(wrong.Count == 0, $"{what}: {pictures.Count} pictures, {wrong.Count} wrong, {near} on an edge{(wrong.Count == 0 ? "" : $": {string.Join(", ", wrong.Take(6))}")}");
    }
    if (wrong.Count > 0) File.Copy(file, Path.Combine(Out, Path.GetFileName(file)), true);
    Check(Math.Abs(pictures[^1].Time - due.Pictures[^1].Time) < 0.04 && pictures[0].Time < 0.001, $"{what}: from {pictures[0].Time:0.0000} to {pictures[^1].Time:0.0000} s, as it should be ({due.Pictures[^1].Time:0.0000} s)");
    var silent = due.Beeps.Where(b => b > 0.05 && b < due.Length - 0.1 && !beeps.Any(x => Math.Abs(x - b) < 0.04)).ToList();
    var off = due.Beeps.SelectMany(b => beeps.Where(x => Math.Abs(x - b) < 0.04).Select(x => x - b)).ToList();
    Check(silent.Count == 0 && beeps.Count <= due.Heard.Count + 2 * due.Cuts.Count, $"{what}: {beeps.Count} beeps, at most {(off.Count == 0 ? 0 : off.Max(Math.Abs) * 1000):0} ms off{(silent.Count == 0 ? "" : $", but none at {string.Join(", ", silent.Select(b => $"{b:0.00}"))} s")}");
    if (song > 0)
    {
        var trouble = due.Song(found.Notes, song, out var summary);
        Check(trouble is null, $"{what}: {summary}{(trouble is null ? "" : $". {trouble}")}");
    }
}

Part("clips", () =>
{
    using var app = Open();
    Choose(app, "First half", 1, 17, 14);
    Choose(app, "Second half", 2, 7, 10);
    Choose(app, "First half", 0, 4, 6);
    var due = new Expected(Saved(3));
    app.Shot("three-clips");
    Play(app, "three clips of two videos", due);
    Verify("Original", Export(app, "Original", false, "Original"), due);
    Verify("1080p", Export(app, "1080p", false, "Full HD"), due);

    Choose(app, "Extra time", 0, 25, 14);
    Choose(app, "Penalties", 1, 11, 9);
    due = new(Saved(films.Count > 3 ? 5 : 4));
    Play(app, "with clips of other kinds", due);
    Verify("1080p of everything", Export(app, "1080p", false, "Everything"), due);
    app.Keys(Ctrl, 'E');
    app.Get("1080p*");
    app.Click("1080p*", ControlType.RadioButton);
    // 720p has the same words under it.
    var small = app.Find("Smaller file", ControlType.Button, 1) is not null;
    app.Keys(Esc);
    if (small) Verify("a smaller 1080p", Export(app, "1080p", true, "Smaller"), due);
    else Console.WriteLine("        This Windows can't make smaller files.");
    app.Close();
});

Part("kept", () =>
{
    var due = new Expected(Saved(films.Count > 3 ? 5 : 4));
    foreach (var film in films) File.Delete(Path.Combine(videos, $"{film.Name}.mp4"));
    using var app = Open();
    Check(app.Has("Watch video, Crowd*") && app.Gone("Trim video, First half*", 1), "deleted videos leave the library");
    Play(app, "the highlights without the videos they came from", due);
    Verify("720p without the videos", Export(app, "720p", false, "Kept"), due);

    app.Keys(Ctrl, 'E');
    app.Get("Export highlights");
    app.Click("1080p*", ControlType.RadioButton);
    app.Click("Export…", ControlType.Button);
    Rest(2);
    Desktop.Keys(Ctrl, 'A');
    Desktop.Type(Path.Combine(finished, "Never.mp4"));
    app.Keys(Enter);
    app.Get("Exporting highlights");
    app.Click("Cancel", ControlType.Button);
    Rest(1.5);
    Check(!File.Exists(Path.Combine(finished, "Never.mp4")) && !Directory.EnumerateFiles(finished, ".simple*").Any(), "a cancelled export leaves nothing behind");
    app.Close();
});

// MARK: Music and fades

/// <summary>Opens the list of clips, if it isn't open yet.</summary>
void OpenList(Session app)
{
    if (!app.Has("Close clips", 0)) app.Click("Show all*", ControlType.Button);
    app.Get("Close clips");
    Rest(0.6);
}

/// <summary>Chooses what happens between the clips.</summary>
void Join(Session app, string how)
{
    OpenList(app);
    app.Click("Fades between clips*", ControlType.Button);
    app.Click(how, ControlType.MenuItem);
    Check(app.Has($"Fades between clips, {how}", 3), $"“{how}” is chosen for all of the clips");
    app.Keys(Esc);
}

Part("finish", () =>
{
    var clips = Saved(films.Count > 3 ? 5 : 4);
    var song = Path.Combine(root, "Anthem.mp3");
    File.Copy(Path.Combine(made, "songs", "song.mp3"), song, true);
    var both = new Expected(clips, Between.Both);
    using (var app = Open())
    {
        var black = new Expected(clips, Between.Black);
        Join(app, "Fade through black");
        Play(app, "fades through black", black);
        Verify("720p with fades through black", Export(app, "720p", false, "Black"), black, fades: true);

        Join(app, "Crossfade");
        OpenList(app);
        app.Click("Add music", ControlType.Button);
        Answer(app, "Use music", song);
        app.Get("Music, Anthem, volume 50*", null, 20);
        app.Shot("music-and-fades");
        // The beeps in the videos can only be told from a quiet song.
        app.Click("Music, Anthem*", ControlType.Button);
        app.Get("Music volume", ControlType.Slider);
        app.Shot("music-volume");
        app.Keys(HomeKey);
        app.Keys(Right);
        app.Keys(Right);
        app.Keys(Esc);
        Check(app.Has("Music, Anthem, volume 10*", 3), "a song is under all of the clips, a tenth as loud as it was recorded");
        app.Keys(Esc);
        app.Keys(Ctrl, 'E');
        app.Get("1080p*", ControlType.RadioButton);
        Check(app.See(e => e.Current.Name.Contains("untouched copy can't hold music and fades"), 3) is not null && app.Find("Original*", ControlType.RadioButton, 0) is null, "an untouched copy isn't offered, and the window says why");
        app.Keys(Esc);
        Play(app, "crossfades with music", both);
        app.Close();
    }
    // The app has a copy of its own.
    File.Delete(song);
    using (var app = Open())
    {
        OpenList(app);
        Check(app.Has("Fades between clips, Crossfade", 3) && app.Has("Music, Anthem, volume 10*", 3), "both are still there after a restart");
        app.Keys(Esc);
        Verify("1080p with crossfades and music", Export(app, "1080p", false, "Music"), both, fades: true, song: 0.1);
        app.Close();
    }
});

Part("crowd", () =>
{
    using var app = Open();
    app.Click("Watch video, Crowd*");
    app.Get("Pause");
    app.Keys(Space);
    app.Keys(HomeKey);
    var clock = Stopwatch.StartNew();
    foreach (var loud in (int[])[30, 80])
    {
        app.Letter('n');
        var start = app.Value(app.Get("Start of the clip", null, 40));
        Check(Math.Abs(start - (loud - 8 * 0.65)) < 1.6, $"the loud moment at {loud} s is found, and its clip begins at {start:0.0} s");
        if (loud == 30) Console.WriteLine($"        listening to two minutes takes {clock.Elapsed.TotalSeconds:0.0} s");
        Rest(0.5);
    }
    app.Close();
});

// MARK: Updating

if (updating) Part("update", () =>
{
    void Install(string which)
    {
        var setup = Environment.GetEnvironmentVariable(which) ?? throw new($"{which} doesn't say where the installer is.");
        using var run = Process.Start(setup, ["/VERYSILENT", "/SUPPRESSMSGBOXES", "/NORESTART"]);
        run.WaitForExit();
        Check(run.ExitCode == 0 && File.Exists(exe), $"{Path.GetFileName(setup)} installs version {(File.Exists(exe) ? FileVersionInfo.GetVersionInfo(exe).ProductVersion : "none")} (code {run.ExitCode})");
    }
    List<(string Name, string Hash)> Copies() => [.. Directory.GetFiles(Path.Combine(home, "Shots")).Order().Select(f => (Path.GetFileName(f), Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(f)))))];
    List<string> Clips() => [.. JsonNode.Parse(File.ReadAllText(Path.Combine(home, "highlights.json")))!["shots"]!.AsArray()
        .Select(s => string.Join(", ", ((string[])["title", "start", "end", "path", "copy"]).Select(k => s![k]?.ToJsonString() ?? $"no {k}")))];

    // It may be the second time that this part begins.
    var remove = Path.Combine(Path.GetDirectoryName(exe)!, "unins000.exe");
    if (File.Exists(remove))
    {
        Process.Start(remove, ["/VERYSILENT", "/SUPPRESSMSGBOXES", "/NORESTART"]).WaitForExit();
        for (var i = 0; i < 50 && File.Exists(exe); i++) Rest(0.2);
    }
    foreach (var old in (string[])[home, local]) { if (Directory.Exists(old)) Directory.Delete(old, true); Directory.CreateDirectory(old); }
    Settle();

    Install("LAST_SETUP");
    var before = FileVersionInfo.GetVersionInfo(exe).ProductVersion;
    Expected due;
    using (var app = Open())
    {
        Choose(app, "First half", 1, 17, 14);
        Choose(app, "Second half", 2, 7, 10);
        Choose(app, "First half", 0, 4, 6);
        due = new(Saved(3));
        app.Shot("update-1-before");
        app.Close();
    }
    var (clips, copies) = (Clips(), Copies());
    foreach (var clip in clips) Console.WriteLine($"        {clip}");
    Check(copies.Count > 0, $"the old version has made {copies.Count} copies of the footage");

    // Now the new version has nothing but those.
    var elsewhere = Directory.CreateDirectory(Path.Combine(root, "Elsewhere")).FullName;
    foreach (var film in films) File.Move(Path.Combine(videos, $"{film.Name}.mp4"), Path.Combine(elsewhere, $"{film.Name}.mp4"));

    Install("NEW_SETUP");
    Console.WriteLine($"        from {before} to {FileVersionInfo.GetVersionInfo(exe).ProductVersion}");
    using (var app = Open())
    {
        Check(app.Has("Watch video, Crowd*") && app.Gone("Trim video, First half*", 1), "the new version starts, and finds the folder with videos that was chosen in the old one");
        if (!app.Has("Close clips", 0)) app.Click("Show all*", ControlType.Button);
        app.Get("Close clips");
        string[] titles = ["First half", "Second half", "First half"];
        for (var i = 0; i < titles.Length; i++) Check(app.Has($"Clip {i + 1} of {titles.Length}, {titles[i]}*", 4), $"clip {i + 1} is in the list, and is called {titles[i]}");
        app.Shot("update-2-after");
        app.Keys(Esc);
        Play(app, "the clips from the old version, from the copies it made", due);
        app.Close();
    }
    Check(Clips().SequenceEqual(clips), $"their names, starts, ends and copies are the same as before{(Clips().SequenceEqual(clips) ? "" : $", but: {string.Join(" | ", Clips())}")}");
    Check(Copies().SequenceEqual(copies), "and so is every byte of the copies");
});

Console.WriteLine($"\n{(Failures == 0 ? "Everything works." : $"{Failures} checks failed.")}");
Desktop.Dark(false);
return Failures == 0 ? 0 : 1;
