// Takes the pictures for the Microsoft Store of a finished app, which it uses from outside like a person does. The tools
// for that are the ones of App/Tour. The window may be bigger than the screen, so the pictures are finer than the screen.
//
//   pictures <simple_video_editor.exe> <folder with the small films> <folder for the pictures>

using System.Buffers.Binary;
using System.Text.Json;
using SimpleVideoEditor.Tour;
using static SimpleVideoEditor.Tour.Session;

var (exe, films, root) = (Path.GetFullPath(args[0]), Path.GetFullPath(args[1]), Directory.CreateTempSubdirectory("pictures").FullName);
Out = Path.GetFullPath(args[2]);
Directory.CreateDirectory(Out);
Console.OutputEncoding = System.Text.Encoding.UTF8;
const ushort Ctrl = 0x11, Alt = 0x12, Esc = 0x1B, Space = 0x20, Left = 0x25;

// The app shows the date of the file. Git doesn't keep it, but the films also have it inside, and their length next to it.
var videos = Directory.CreateDirectory(Path.Combine(root, "Videos")).FullName;
var lengths = new Dictionary<string, double>();
foreach (var film in Directory.GetFiles(films, "*.mp4"))
{
    var copy = Path.Combine(videos, Path.GetFileName(film));
    File.Copy(film, copy);
    var head = File.ReadAllBytes(film)[..256];
    var about = head.AsSpan().IndexOf("mvhd"u8) + 8;
    uint Number(int at) => BinaryPrimitives.ReadUInt32BigEndian(head.AsSpan(about + at));
    File.SetLastWriteTimeUtc(copy, new DateTime(1904, 1, 1).AddSeconds(Number(0)));
    lengths[Path.GetFileNameWithoutExtension(film)] = Number(12) / (double)Number(8);
}

// The clips in the highlights. Each is shown with its picture after 4 seconds, or in its middle if it is shorter than 8.
object Clip(string film, double start, double length, double speed = 1)
{
    var file = Path.Combine(videos, $"{film}.mp4");
    return new { id = Guid.NewGuid(), path = file, title = film, start, end = start + length, sourceDuration = lengths[film], sourceSize = new FileInfo(file).Length, speed };
}
object[] Clips(double speed) =>
[
    Clip("Balloon festival", 86, 9.5), Clip("Sunday match", 104.25, 8, speed), Clip("Fireworks over the bay", 126, 8),
    Clip("Evening at the lake", 60, 6.4), Clip("Northern lights", 150, 8), Clip("First snow", 40, 5.4),
];

var homes = 0;
Session Open(object[] clips)
{
    var home = Directory.CreateDirectory(Path.Combine(root, $"home {++homes}")).FullName;
    File.WriteAllText(Path.Combine(home, "settings.json"), JsonSerializer.Serialize(new { folder = videos }));
    File.WriteAllText(Path.Combine(home, "highlights.json"), JsonSerializer.Serialize(new { shots = clips }));
    return new Session(exe, home);
}

/// <summary>Makes what is inside the window's frame exactly this big. The upper right corner stays on the screen, with room beside it.</summary>
void Fit(Session app, int width, int height)
{
    var (w, h) = (width, height);
    for (var tries = 0; tries < 5; tries++)
    {
        Desktop.Stretch(app.Window, Desktop.Whole.Width - 60 - w, 40, w, h);
        Rest(0.6);
        using var now = Desktop.Print(app.Window);
        if (now.Size == new System.Drawing.Size(width, height)) return;
        (w, h) = (w + width - now.Width, h + height - now.Height);
    }
    throw new($"The window doesn't become {width}×{height}.");
}

void Take(Session app, string name)
{
    // Beside the window, so that nothing in it is lit up. The scroll bar needs a moment to leave.
    Desktop.Point(Desktop.Whole.Width - 10, Desktop.Whole.Height / 2);
    Rest(2.5);
    app.Settle();
    Desktop.Uncover();
    using var picture = Desktop.Print(app.Window);
    picture.Save(Path.Combine(Out, $"{name}.png"), System.Drawing.Imaging.ImageFormat.Png);
    Console.WriteLine($"        {name}: {picture.Width}×{picture.Height}");
}

void Go(Session app, double seconds) => ((RangeValuePattern)app.Get("Position in video", ControlType.Slider).GetCurrentPattern(RangeValuePattern.Pattern)).SetValue(seconds);
void Pause(Session app) { if (app.Has("Pause", 0)) app.Keys(Space); app.Get("Play"); }

void Album(string name, int width, int height)
{
    using (var app = Open(Clips(0.5)))
    {
        Fit(app, width, height);
        app.Get("Watch video, Balloon festival*");
        Take(app, $"{name}1-library");

        app.Press("Watch video, Sunday match*");
        app.Get("Pause");
        app.Letter('n');
        app.Get("Start of the clip", null, 60);
        app.Keys(Esc);
        app.Gone("Start of the clip");
        Pause(app);
        Go(app, 252.25);
        Take(app, $"{name}2-watch");
        app.Keys(Alt, Left);

        app.Press("Watch video, Balloon festival*");
        app.Get("Pause");
        app.Letter('n');
        app.Get("Start of the clip", null, 60);
        app.Keys(Esc);
        app.Gone("Start of the clip");
        Pause(app);
        Go(app, 253);
        Take(app, $"{name}2-watch-balloons");
        app.Keys(Alt, Left);

        app.Press("Watch video, Fireworks over the bay*");
        app.Get("Pause");
        Pause(app);
        Go(app, 290);
        app.Letter('n');
        app.Get("Start of the clip", null, 60);
        Rest(1);
        Pause(app);
        Go(app, 298);
        Take(app, $"{name}3-trim");
        app.Keys(Esc);
        app.Keys(Alt, Left);

        // With the mouse, or a frame would show what has the keyboard.
        app.Click("Show all 6 clips");
        app.Gone("Saving a copy of the footage", 60);
        Take(app, $"{name}4-clips");
        app.Keys(Esc);

        app.Press("Play highlights*");
        app.Get("Pause", null, 30);
        Pause(app);
        Go(app, 36.5);
        app.Click("Show all 6 clips");
        Take(app, $"{name}4-clips-playing");
        app.Close();
    }
    using (var app = Open(Clips(1)))
    {
        Fit(app, width, height);
        app.Get("Watch video, Balloon festival*");
        app.Settle();
        app.Keys(Ctrl, 'E');
        app.Click("1080p, Best for sharing");
        Take(app, $"{name}5-export");
        app.Keys(Esc);
        app.Press("Play highlights*");
        app.Get("Pause", null, 30);
        Pause(app);
        Go(app, 41);
        app.Keys(Ctrl, 'E');
        app.Click("1080p, Best for sharing");
        Take(app, $"{name}5-export-playing");
        app.Keys(Esc);
        app.Close();
    }
}

Desktop.Guard();
Plainly = true;
Console.WriteLine($"Screen: {Desktop.Enlarge()}");
Desktop.Dark(true);
Console.WriteLine($"Scale: {Desktop.Scale(175)} %");
try
{
    Album("a-", 2240, 1260);
    Album("b-", 2560, 1440);
    using var app = Open(Clips(0.5));
    foreach (var width in (int[])[2720, 2880, 3200, 3360, 3520]) { Fit(app, width, width * 9 / 16); Take(app, $"c-library-{width}"); }
    app.Close();
}
catch (Exception e)
{
    Check(false, $"{e.Message}\n{e.StackTrace}");
}
return Failures == 0 ? 0 : 1;
