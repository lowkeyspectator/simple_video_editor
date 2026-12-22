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

// MARK: The films

/// <summary>
/// A small film holds 24 seconds, which its index repeats until the film is over. Windows can't jump in such a film, so this
/// makes a usual one of it, with everything in it as often as it is played. Returns how many seconds it lasts.
/// </summary>
double Unroll(string small, string film)
{
    var data = File.ReadAllBytes(small);
    int Number(int at) => BinaryPrimitives.ReadInt32BigEndian(data.AsSpan(at));
    void Change(int at, int number) => BinaryPrimitives.WriteInt32BigEndian(data.AsSpan(at), number);
    IEnumerable<(string Name, int From, int To)> Boxes(int from, int to)
    {
        for (var at = from; at < to; at += Number(at)) yield return (System.Text.Encoding.ASCII.GetString(data, at + 4, 4), at + 8, at + Number(at));
    }
    (int From, int To) Find(int from, int to, params string[] path)
    {
        foreach (var name in path) (_, from, to) = Boxes(from, to).First(b => b.Name == name);
        return (from, to);
    }

    // Every second of pictures and every piece of sound: when it is played, where it is, and which entry of the index says so.
    var pieces = new List<(double When, int Place, int Size, int Entry)>();
    var (index, content) = (Find(0, data.Length, "moov"), Find(0, data.Length, "mdat").From);
    foreach (var track in Boxes(index.From, index.To).Where(b => b.Name == "trak"))
    {
        var (from, to) = Find(track.From, track.To, "mdia", "minf", "stbl");
        var (sizes, places, each) = (Find(from, to, "stsz").From + 12, Find(from, to, "stco").From + 8, Number(Find(from, to, "stsc").From + 12));
        var (samples, count) = (Number(sizes - 4), Number(places - 4));
        for (var i = 0; i < count; i++)
            pieces.Add(((double)i / count, Number(places + 4 * i), Enumerable.Range(i * each, Math.Min(each, samples - i * each)).Sum(n => Number(sizes + 4 * n)), places + 4 * i));
    }
    pieces.Sort();
    var end = content;
    foreach (var piece in pieces) { Change(piece.Entry, end); end += piece.Size; }
    Change(content - 8, end - content + 8);
    using (var file = File.Create(film))
    {
        file.Write(data, 0, content);
        foreach (var piece in pieces) file.Write(data, piece.Place, piece.Size);
    }
    // The app shows the date of the file, which Git doesn't keep. It is also in the film, counted from 1904.
    var about = Find(index.From, index.To, "mvhd").From;
    File.SetLastWriteTimeUtc(film, new DateTime(1904, 1, 1).AddSeconds((uint)Number(about + 4)));
    return (double)Number(about + 16) / Number(about + 12);
}

var videos = Directory.CreateDirectory(Path.Combine(root, "Videos")).FullName;
var lengths = Directory.GetFiles(films, "*.mp4").ToDictionary(f => Path.GetFileNameWithoutExtension(f), f => Unroll(f, Path.Combine(videos, Path.GetFileName(f))));
Console.WriteLine($"Films: {string.Join(", ", new DirectoryInfo(videos).GetFiles().Select(f => $"{f.Name} {f.Length / 1e6:0} MB, {f.LastWriteTime:d MMMM yyyy HH:mm}"))}");

// MARK: The app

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
        if (now.Size == new System.Drawing.Size(width, height))
        {
            // On the empty part of the title bar, or the buttons beside it stay grey.
            Desktop.Click(Desktop.Whole.Width - 60 - 735, 40 + 42);
            return;
        }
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
// While it plays, the buttons hide after a while, so there may be no "Pause" to find.
void Pause(Session app) { if (!app.Has("Play", 0)) app.Keys(Space); app.Get("Play"); }

/// <summary>Stops at this moment. The click takes the keyboard's frame away from the time line.</summary>
void Stop(Session app, double seconds)
{
    Pause(app);
    app.Click("Forward*");
    Go(app, seconds);
}

/// <summary>Plays the highlights and stops at this moment. The app only notices while it plays that another clip has begun.</summary>
void StopHighlights(Session app, double seconds)
{
    app.Press("Play highlights*");
    app.Get("Pause", null, 30);
    Go(app, seconds - 0.5);
    Rest(1);
    Stop(app, seconds);
}

// MARK: The pictures

Desktop.Guard();
Plainly = true;
Console.WriteLine($"Screen: {Desktop.Enlarge()}");
Desktop.Dark(true);
Console.WriteLine($"Scale: {Desktop.Scale(175)} %");
// As wide as the library can be with four videos in a row, so that a whole row fits below the big one.
const int Width = 2432, Height = 1368;
try
{
    using (var app = Open(Clips(0.5)))
    {
        Fit(app, Width, Height);
        app.Get("Watch video, Balloon festival*");
        Take(app, "1-library");

        // The app listens for loud moments when it is asked for the next one. They stay marked.
        app.Press("Watch video, Sunday match*");
        app.Get("Pause");
        app.Letter('n');
        app.Get("Start of the clip", null, 60);
        app.Keys(Esc);
        app.Gone("Start of the clip");
        Stop(app, 252.25);
        Take(app, "2-watch");
        app.Keys(Alt, Left);

        app.Press("Watch video, Fireworks over the bay*");
        app.Get("Pause");
        Pause(app);
        Go(app, 290);
        app.Letter('n');
        app.Get("Start of the clip", null, 60);
        Rest(1);
        Stop(app, 298);
        Take(app, "3-trim");
        app.Keys(Esc);
        app.Keys(Alt, Left);

        StopHighlights(app, 36.5);
        app.Click("Show all 6 clips");
        Take(app, "4-clips");
        app.Close();
    }
    // Without the slow clip: the app would explain why it can't export the original quality.
    using (var app = Open(Clips(1)))
    {
        Fit(app, Width, Height);
        StopHighlights(app, 36);
        app.Keys(Ctrl, 'E');
        app.Click("1080p, Best for sharing");
        Take(app, "5-export");
        app.Keys(Esc);
        app.Close();
    }
//TEST
    using (var app = Open([]))
    {
        Fit(app, 3520, 1980);
        foreach (var (film, length) in lengths)
        {
            app.Press($"Watch video, {film}*");
            app.Get("Pause");
            Rest(1);
            foreach (var from in (double[])[22, Math.Floor(length / 48) * 24 - 2, length - 6])
            {
                Go(app, from);
                Rest(4);
                Desktop.Point(900 + from % 50, 500);       // brings the buttons back
                var now = app.Value(app.Get("Position in video", ControlType.Slider));
                Check(now > from + 2.5 && now < from + 5.9, $"{film} plays from {from:0} s to {now:0.0} s");
            }
            app.Keys(Alt, Left);
        }
        app.Close();
    }
//END
}
catch (Exception e)
{
    Check(false, $"{e.Message}\n{e.StackTrace}");
}
return Failures == 0 ? 0 : 1;
