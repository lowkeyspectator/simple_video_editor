using System.Drawing;
using System.Runtime.InteropServices;

namespace SimpleVideoEditor.Tour;

// What only the tour does. Desktop.cs is shared with the test of the whole app.
internal static unsafe partial class Desktop
{
    [DllImport("shell32", CharSet = CharSet.Unicode)] private static extern nint ILCreateFromPathW(string path);
    [DllImport("shell32")] private static extern uint ILGetSize(nint list);

    /// <summary>How File Explorer describes files to a program: a count, where each description begins, and the descriptions, seen from the desktop.</summary>
    private static MemoryStream Described(string[] files)
    {
        var all = files.Select(f =>
        {
            var list = ILCreateFromPathW(f);
            var bytes = new byte[ILGetSize(list)];
            Marshal.Copy(list, bytes, 0, bytes.Length);
            Marshal.FreeCoTaskMem(list);
            return bytes;
        }).Prepend(new byte[2]).ToList();
        var made = new MemoryStream();
        var writer = new BinaryWriter(made);
        writer.Write(files.Length);
        var at = 4 + 4 * all.Count;
        foreach (var bytes in all) { writer.Write(at); at += bytes.Length; }
        foreach (var bytes in all) writer.Write(bytes);
        return made;
    }

    /// <summary>Drags files out of a small window of our own, as out of File Explorer, and lets them go. Returns what the program they fell on made of it.</summary>
    /// <param name="before">Called while they hang over the place.</param>
    /// <param name="plain">Only as a list of names, as some other programs do it.</param>
    public static string DropFiles(string[] files, double x, double y, Action before, bool plain = false)
    {
        var data = new System.Windows.Forms.DataObject(System.Windows.Forms.DataFormats.FileDrop, files);
        if (!plain) data.SetData("Shell IDList Array", Described(files));
        var end = "the drag never began";
        var answers = new List<string>();
        var place = new Rectangle(Whole.Width - 260, Whole.Height - 220, 160, 100);
        var thread = new Thread(() =>
        {
            using var source = new System.Windows.Forms.Form
            {
                FormBorderStyle = System.Windows.Forms.FormBorderStyle.None, StartPosition = System.Windows.Forms.FormStartPosition.Manual, Bounds = place, TopMost = true, ShowInTaskbar = false,
            };
            source.GiveFeedback += (_, e) => { if (answers.LastOrDefault() != e.Effect.ToString()) answers.Add(e.Effect.ToString()); };
            source.MouseDown += (_, _) =>
            {
                end = "the drag goes on";
                end = source.DoDragDrop(data, System.Windows.Forms.DragDropEffects.Copy).ToString();
                source.Close();
            };
            System.Windows.Forms.Application.Run(source);
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Thread.Sleep(1000);
        double fromX = place.X + 80, fromY = place.Y + 50;
        Point(fromX, fromY);
        Send(At(fromX, fromY, 0x2));
        for (var i = 1; i <= 24; i++) { Thread.Sleep(20); Point(fromX + (x - fromX) * i / 24, fromY + (y - fromY) * i / 24); }
        Thread.Sleep(500);
        before();
        Release(x, y);
        thread.Join(5000);
        return $"on the way {string.Join(", ", answers)}, in the end {end}";
    }

    /// <summary>Does something while a key is down.</summary>
    public static void Holding(ushort key, Action what)
    {
        Type(new Input { Type = 1, Key = key, Scan = (ushort)MapVirtualKeyW(key, 0) });
        Thread.Sleep(40);
        what();
        Thread.Sleep(40);
        Send(new Input { Type = 1, Key = key, Scan = (ushort)MapVirtualKeyW(key, 0), KeyFlags = 2 });
    }

    /// <summary>One of the two buttons on the side of a mouse.</summary>
    public static void Side(double x, double y, bool forward)
    {
        Point(x, y);
        Send(At(x, y, 0x80, forward ? 2 : 1));
        Thread.Sleep(40);
        Send(At(x, y, 0x100, forward ? 2 : 1));
    }

    [DllImport("user32")] private static extern bool PostMessageW(nint window, uint message, nint w, nint l);

    /// <summary>Closes the share window that the app has opened over itself, as its own X does.</summary>
    public static void CloseShare(double x, double y)
    {
        var window = GetAncestor(WindowFromPoint(new() { X = (int)x, Y = (int)y }), 2);
        if (Kind(window) == "ApplicationFrameWindow") PostMessageW(window, 0x10, 0, 0);
        Thread.Sleep(1500);
    }

    // MARK: Fingers

    [StructLayout(LayoutKind.Sequential)]
    private struct Finger
    {
        public uint Kind, Id, Frame, State;
        public nint Device, Window;
        public int X, Y, HimetricX, HimetricY, RawX, RawY, RawHimetricX, RawHimetricY;
        public uint Time, History;
        public int Data;
        public uint Keys;
        public ulong Counter;
        public uint Change, Gap;
        public uint Flags, Mask;
        public int Left, Top, Right, Bottom, RawLeft, RawTop, RawRight, RawBottom;
        public uint Orientation, Pressure;
    }

    [DllImport("user32", SetLastError = true)] private static extern bool InitializeTouchInjection(uint fingers, uint feedback);
    [DllImport("user32", SetLastError = true)] private static extern bool InjectTouchInput(uint count, Finger* fingers);
    private static bool touching;

    /// <summary>Fingers that touch the screen together, each along its own points, one every 16 ms.</summary>
    public static void Touch(params (double X, double Y)[][] paths)
    {
        if (!touching && !InitializeTouchInjection(10, 3)) throw new System.ComponentModel.Win32Exception();
        touching = true;
        var steps = paths[0].Length;
        for (var i = 0; i <= steps; i++)
        {
            var fingers = new Finger[paths.Length];
            for (var f = 0; f < paths.Length; f++)
            {
                var (x, y) = ((int)paths[f][Math.Min(i, steps - 1)].X, (int)paths[f][Math.Min(i, steps - 1)].Y);
                fingers[f] = new() { Kind = 2, Id = (uint)f, State = i == 0 ? 0x10006u : i < steps ? 0x20006u : 0x40000u, X = x, Y = y, Mask = 1, Left = x - 4, Top = y - 4, Right = x + 4, Bottom = y + 4 };
            }
            fixed (Finger* p = fingers) if (!InjectTouchInput((uint)paths.Length, p)) throw new System.ComponentModel.Win32Exception();
            Thread.Sleep(16);
        }
    }

    public static void Tap(double x, double y) => Touch(Line(x, y, x, y, 2));

    /// <summary>The points of a finger that rests, then moves.</summary>
    public static (double X, double Y)[] Line(double x, double y, double toX, double toY, int steps = 20, int rest = 2) =>
        [.. Enumerable.Repeat((x, y), rest), .. Enumerable.Range(1, steps).Select(i => (x + (toX - x) * i / steps, y + (toY - y) * i / steps))];

    // MARK: Scale

    [DllImport("user32")] private static extern int GetDisplayConfigBufferSizes(uint flags, out uint paths, out uint modes);
    [DllImport("user32")] private static extern int QueryDisplayConfig(uint flags, ref uint paths, byte[] path, ref uint modes, byte[] mode, nint topology);
    [DllImport("user32")] private static extern int DisplayConfigGetDeviceInfo(int[] packet);
    [DllImport("user32")] private static extern int DisplayConfigSetDeviceInfo(int[] packet);

    /// <summary>Changes how big everything is drawn, as Settings > Display does. Microsoft doesn't describe how, so only the pictures depend on it. Returns the percentage it became.</summary>
    public static int Scale(int percent)
    {
        int[] steps = [100, 125, 150, 175, 200, 225, 250, 300, 350, 400, 450, 500];
        GetDisplayConfigBufferSizes(2, out var paths, out var modes);
        var path = new byte[paths * 72];
        QueryDisplayConfig(2, ref paths, path, ref modes, new byte[modes * 64], 0);
        if (path.Length == 0) return 0;
        int low = BitConverter.ToInt32(path, 0), high = BitConverter.ToInt32(path, 4), id = BitConverter.ToInt32(path, 8);
        int[] now = [-3, 32, low, high, id, 0, 0, 0];
        if (DisplayConfigGetDeviceInfo(now) != 0) return 0;
        int usual = -now[5], most = usual + now[7], wanted = Math.Min(Array.IndexOf(steps, percent), most);
        if (DisplayConfigSetDeviceInfo([-4, 24, low, high, id, wanted - usual]) != 0) return 0;
        Thread.Sleep(2500);
        return steps[wanted];
    }

    // MARK: Files and windows

    [DllImport("kernel32", CharSet = CharSet.Unicode)] private static extern bool CreateHardLinkW(string name, string file, nint nothing);
    /// <summary>Another name for the same file, which takes no room.</summary>
    public static void Link(string name, string file) => CreateHardLinkW(name, file, 0);

    [DllImport("user32")] private static extern bool GetClientRect(nint window, int* rect);
    [DllImport("user32")] private static extern bool ClientToScreen(nint window, Place* point);

    /// <summary>Where a window is, and which part of it isn't frame.</summary>
    public static string Frame(nint window)
    {
        int* all = stackalloc int[4], inside = stackalloc int[4];
        Place corner = default;
        GetWindowRect(window, all);
        GetClientRect(window, inside);
        ClientToScreen(window, &corner);
        return $"window {all[0]}, {all[1]} to {all[2]}, {all[3]}, inside {corner.X}, {corner.Y} to {corner.X + inside[2]}, {corner.Y + inside[3]}";
    }

    [DllImport("user32")] public static extern bool IsZoomed(nint window);
    public static void Maximize(nint window) => ShowWindow(window, 3);
}
