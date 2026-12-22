// Takes the pictures for the Microsoft Store of a finished app, which it uses from outside like a person does. The tools
// for that are the ones of App/Tour. The window may be bigger than the screen, so the pictures are finer than the screen.
//
//   pictures <simple_video_editor.exe, or the id of an installed package> <folder with the small films> <folder for the pictures>

using System.Buffers.Binary;
using System.Text.Json;
using SimpleVideoEditor.Tour;
using static SimpleVideoEditor.Tour.Session;

// The app from the Microsoft Store has an id, such as “Name_code!App”, and only that one shows its name from there. It can't
// be told to keep its things elsewhere, so it uses the usual folders. The films stay out of those that Windows redirects.
var packaged = args[0].Contains('!');
if (packaged) Starter = Package.Start;
var (exe, films) = (packaged ? args[0] : Path.GetFullPath(args[0]), Path.GetFullPath(args[1]));
var root = Directory.CreateDirectory(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), $"pictures {Guid.NewGuid():N}")).FullName;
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
Session Open(object[] clips, string? song = null)
{
    var home = packaged ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyVideos), "simple_video_editor") : Path.Combine(root, $"home {homes}");
    var settings = packaged ? Package.Settings(exe) : home;
    var saved = Path.Combine(home, "highlights.json");
    if (homes++ == 0 && File.Exists(saved)) throw new("Somebody has highlights on this PC, and this would replace them. Use one that nobody needs.");
    Directory.CreateDirectory(Path.Combine(home, "Shots"));
    Directory.CreateDirectory(settings);
    File.WriteAllText(Path.Combine(settings, "settings.json"), JsonSerializer.Serialize(new { folder = videos }));
    var list = new Dictionary<string, object> { ["shots"] = clips };
    if (song is not null)
    {
        var file = $"music-{Guid.NewGuid()}.wav";
        Compose(Path.Combine(home, "Shots", file), 12);
        list["music"] = new { file, title = song, volume = 0.5 };
        list["fade"] = "crossfade";
    }
    File.WriteAllText(saved, JsonSerializer.Serialize(list));
    return new Session(exe, home);
}

/// <summary>A song of our own: a few quiet chords.</summary>
void Compose(string file, int seconds)
{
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

/// <summary>The buttons that close and shrink a window are grey while another one is in front of it.</summary>
bool Active(System.Drawing.Bitmap picture) =>
    Enumerable.Range(picture.Width - 55, 37).Any(x => Enumerable.Range(18, 34).Any(y => picture.GetPixel(x, y).GetBrightness() > 0.8));

void Take(Session app, string name)
{
    for (var tries = 0; tries < 6; tries++)
    {
        // Beside the window, so that nothing in it is lit up. The scroll bar needs a moment to leave.
        Desktop.Point(Desktop.Whole.Width - 10, Desktop.Whole.Height / 2);
        Rest(2.5);
        app.Settle();
        Desktop.Uncover();
        using var picture = Desktop.Print(app.Window);
        if (Active(picture))
        {
            picture.Save(Path.Combine(Out, $"{name}.png"), System.Drawing.Imaging.ImageFormat.Png);
            Console.WriteLine($"        {name}: {picture.Width}×{picture.Height}");
            return;
        }
        Console.WriteLine($"        {name}: another window was in front");
        Desktop.Click(Desktop.Whole.Width - 60 - 735, 40 + 42);        // the empty part of the title bar
    }
    throw new($"The app's window doesn't stay in front for {name}.");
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

/// <summary>Plays the highlights and stops at this moment.</summary>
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
    // The song has a short name, so that its button in the list shows all of it.
    using (var app = Open(Clips(0.5), "Sunrise"))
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
        // Version 1.0 only noticed while it played that another clip had begun.
        Go(app, 12);
        Check(app.Has("Go back, Highlights  ·  2 of 6", 4), "a jump while it's paused marks the clip there");
        Go(app, 36.5);
        Check(app.Has("Go back, Highlights  ·  4 of 6", 4), "and so does the jump back");
        Take(app, "4-clips");
        app.Close();
    }
    // Without the slow clip, the song and the fades: the app would explain why it can't export the original quality.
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
}
catch (Exception e)
{
    Check(false, $"{e.Message}\n{e.StackTrace}");
}
return Failures == 0 ? 0 : 1;
