using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using Microsoft.Win32;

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

    private static Rectangle Handout => new(Whole.Width - 260, Whole.Height - 220, 160, 100);

    /// <summary>
    /// Drags files out of a small window, as out of File Explorer, and lets them go. Returns what the program they fell
    /// on made of it. The window belongs to a program with the rights that people usually have: the tour itself has more,
    /// and Windows doesn't let other programs see what such a one offers them.
    /// </summary>
    /// <param name="before">Called while they hang over the place.</param>
    /// <param name="plain">Only as a list of names, as some other programs do it.</param>
    public static string DropFiles(string[] files, double x, double y, Action before, bool plain = false)
    {
        var note = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid()}.txt");
        using var source = StartPlainly(Environment.ProcessPath!, ["offer", note, plain ? "names" : "files", .. files]);
        Helper = (uint)source.Id;
        try
        {
            int fromX = Handout.X + 80, fromY = Handout.Y + 50;
            var clock = System.Diagnostics.Stopwatch.StartNew();
            while (!Mine(WindowFromPoint(new() { X = fromX, Y = fromY })))
            {
                if (clock.Elapsed.TotalSeconds > 10) return "the window to drag from never came";
                Thread.Sleep(100);
            }
            Thread.Sleep(500);
            Point(fromX, fromY);
            Send(At(fromX, fromY, 0x2));
            for (var i = 1; i <= 24; i++) { Thread.Sleep(20); Point(fromX + (x - fromX) * i / 24, fromY + (y - fromY) * i / 24); }
            Thread.Sleep(500);
            before();
            Release(x, y);
            return source.WaitForExit(5000) && File.Exists(note) ? File.ReadAllText(note) : "the drag never ended";
        }
        finally
        {
            if (!source.HasExited) source.Kill();
            Helper = 0;
            File.Delete(note);
        }
    }

    /// <summary>The other program: shows the small window, and writes down how the drag ended.</summary>
    public static void Offer(string note, bool plain, string[] files)
    {
        SetProcessDpiAwarenessContext(-4);
        var thread = new Thread(() =>
        {
            var data = new System.Windows.Forms.DataObject(System.Windows.Forms.DataFormats.FileDrop, files);
            if (!plain) data.SetData("Shell IDList Array", Described(files));
            var answers = new List<string>();
            using var source = new System.Windows.Forms.Form
            {
                FormBorderStyle = System.Windows.Forms.FormBorderStyle.None, StartPosition = System.Windows.Forms.FormStartPosition.Manual, Bounds = Handout, TopMost = true, ShowInTaskbar = false,
            };
            source.GiveFeedback += (_, e) => { if (answers.LastOrDefault() != $"{e.Effect}") answers.Add($"{e.Effect}"); };
            source.MouseDown += (_, _) =>
            {
                var end = source.DoDragDrop(data, System.Windows.Forms.DragDropEffects.Copy);
                File.WriteAllText(note, $"on the way {string.Join(" / ", answers)}, in the end {end}");
                source.Close();
            };
            System.Windows.Forms.Application.Run(source);
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
    }

    [DllImport("user32")] private static extern bool RegisterHotKey(nint window, int id, uint with, uint key);
    [DllImport("user32")] private static extern bool UnregisterHotKey(nint window, int id);

    /// <summary>Whether another program keeps these keys for itself, so that no app hears of them. Shift is 4.</summary>
    public static bool Taken(uint with, ushort key) => !(RegisterHotKey(0, 1, with, key) && UnregisterHotKey(0, 1));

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
        foreach (var path in paths)
        {
            nint Below() => GetAncestor(WindowFromPoint(new() { X = (int)path[0].X, Y = (int)path[0].Y }), 2);
            if (!Ours(Below())) Uncover();
            if (!Ours(Below())) throw new($"Another window is at {path[0].X:0}, {path[0].Y:0}, so it wasn't touched: {Describe(Below())}");
        }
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

    /// <summary>Whether windows may be see-through, as in Settings. Returns what it was before.</summary>
    public static bool SeeThrough(bool on)
    {
        using var key = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
        var was = key.GetValue("EnableTransparency") is not 0;
        key.SetValue("EnableTransparency", on ? 1 : 0, RegistryValueKind.DWord);
        Tell("ImmersiveColorSet");
        Thread.Sleep(900);
        return was;
    }

    /// <summary>Does something while a window of our own covers the whole screen.</summary>
    public static void Covered(Action what)
    {
        System.Windows.Forms.Form cover = null!;
        using var there = new ManualResetEventSlim();
        var thread = new Thread(() =>
        {
            cover = new() { FormBorderStyle = System.Windows.Forms.FormBorderStyle.None, StartPosition = System.Windows.Forms.FormStartPosition.Manual, Bounds = Whole, TopMost = true, ShowInTaskbar = false };
            cover.Shown += (_, _) => there.Set();
            System.Windows.Forms.Application.Run(cover);
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        there.Wait();
        try { what(); } finally { cover.Invoke(cover.Close); thread.Join(); }
    }

    // MARK: Reading the screen dot by dot

    /// <summary>A line of dots on the screen, from left to right.</summary>
    public static Color[] Row(double x, double y, double width)
    {
        using var row = Capture(new((int)Math.Round(x), (int)y, (int)Math.Round(width), 1));
        return [.. Enumerable.Range(0, row.Width).Select(i => row.GetPixel(i, 0))];
    }

    /// <summary>How bright a dot is, up to 765.</summary>
    public static int Light(Color c) => c.R + c.G + c.B;
    private static int Apart(Color a, Color b) => Math.Abs(a.R - b.R) + Math.Abs(a.G - b.G) + Math.Abs(a.B - b.B);

    /// <summary>The sides of a place on the screen where the outermost dots don't go with the ones next to them, as if there was a thin line.</summary>
    public static string Seams(Rectangle area)
    {
        using var all = Capture(area);
        int right = all.Width - 1, low = all.Height - 1;
        return Side("left", all.Height, i => all.GetPixel(0, i), i => all.GetPixel(1, i)) + Side("right", all.Height, i => all.GetPixel(right, i), i => all.GetPixel(right - 1, i))
            + Side("top", all.Width, i => all.GetPixel(i, 0), i => all.GetPixel(i, 1)) + Side("bottom", all.Width, i => all.GetPixel(i, low), i => all.GetPixel(i, low - 1));

        static string Side(string name, int length, Func<int, Color> outer, Func<int, Color> inner)
        {
            var odd = Enumerable.Range(0, length).Where(i => Apart(outer(i), inner(i)) > 24).ToList();
            return odd.Count <= length / 40 ? "" : $" {name}: {odd.Count} of {length} dots, such as {outer(odd[odd.Count / 2])} next to {inner(odd[odd.Count / 2])};";
        }
    }

    /// <summary>How many dots differ clearly between two pictures of the same place.</summary>
    public static int Changed(Bitmap a, Bitmap b)
    {
        var all = new Rectangle(default, a.Size);
        BitmapData x = a.LockBits(all, ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb), y = b.LockBits(all, ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
        var changed = 0;
        for (var row = 0; row < all.Height; row++)
        {
            byte* p = (byte*)x.Scan0 + (long)row * x.Stride, q = (byte*)y.Scan0 + (long)row * y.Stride;
            for (var i = 0; i < all.Width * 3; i += 3)
                if (Math.Abs(p[i] - q[i]) > 12 || Math.Abs(p[i + 1] - q[i + 1]) > 12 || Math.Abs(p[i + 2] - q[i + 2]) > 12) changed++;
        }
        a.UnlockBits(x);
        b.UnlockBits(y);
        return changed;
    }

    // MARK: Windows bigger than the screen

    [DllImport("user32")] private static extern bool SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint how);
    [DllImport("user32")] private static extern bool PrintWindow(nint window, nint dc, uint how);

    /// <summary>Gives a window any size. It isn't asked first, or it would insist on one that fits on the screen.</summary>
    public static void Stretch(nint window, int x, int y, int width, int height) => SetWindowPos(window, 0, x, y, width, height, 0x414);

    /// <summary>All of a window, also what is beyond the edge of the screen. Windows draws it once more for this.</summary>
    public static Bitmap Print(nint window)
    {
        int* r = stackalloc int[4], inside = stackalloc int[4];
        GetWindowRect(window, r);
        // Without the frame, which is only half there in such a picture.
        GetWindowRect(FindWindowExW(window, 0, "Microsoft.UI.Content.DesktopChildSiteBridge", null) is not 0 and var part ? part : window, inside);
        using var all = new Bitmap(r[2] - r[0], r[3] - r[1], PixelFormat.Format32bppRgb);
        using (var g = Graphics.FromImage(all))
        {
            var dc = g.GetHdc();
            PrintWindow(window, dc, 2);
            g.ReleaseHdc(dc);
        }
        return all.Clone(new Rectangle(inside[0] - r[0], inside[1] - r[1], inside[2] - inside[0], inside[3] - inside[1]), PixelFormat.Format24bppRgb);
    }

    // MARK: Files and windows

    [DllImport("kernel32", CharSet = CharSet.Unicode)] private static extern bool CreateHardLinkW(string name, string file, nint nothing);
    /// <summary>Another name for the same file, which takes no room.</summary>
    public static void Link(string name, string file) => CreateHardLinkW(name, file, 0);

    [DllImport("user32")] private static extern bool GetClientRect(nint window, int* rect);
    [DllImport("user32")] private static extern bool ClientToScreen(nint window, Place* point);

    /// <summary>Where a window is, which part of it isn't frame, and where the windows inside it are.</summary>
    public static string Frame(nint window)
    {
        int* all = stackalloc int[4], inside = stackalloc int[4];
        Place corner = default;
        GetWindowRect(window, all);
        GetClientRect(window, inside);
        ClientToScreen(window, &corner);
        var text = $"window {all[0]}, {all[1]} to {all[2]}, {all[3]}, inside {corner.X}, {corner.Y} to {corner.X + inside[2]}, {corner.Y + inside[3]}";
        for (var part = FindWindowExW(window, 0, null, null); part != 0; part = FindWindowExW(window, part, null, null))
        {
            GetWindowRect(part, all);
            text += $", {Kind(part)} {all[0]}, {all[1]} to {all[2]}, {all[3]}";
        }
        return text;
    }

    [DllImport("user32")] public static extern bool IsZoomed(nint window);
    public static void Maximize(nint window) => ShowWindow(window, 3);

    /// <summary>Presses one key without bringing the tested program to the front. A media key is for whoever is playing.</summary>
    public static void MediaKey(ushort key)
    {
        Input Stroke(bool up) => new() { Type = 1, Key = key, Scan = (ushort)MapVirtualKeyW(key, 0), KeyFlags = up ? 2u : 0 };
        Send(Stroke(false));
        Thread.Sleep(15);
        Send(Stroke(true));
    }

    /// <summary>Puts the tested window out of the way, and tells whether that worked. Minimizing works while it is in front; taking the keyboard from it does not.</summary>
    public static bool Minimize(nint window) => ShowWindow(window, 6) && IsIconic(window);

    [DllImport("ntdll")] private static extern int NtSuspendProcess(nint process);
    [DllImport("ntdll")] private static extern int NtResumeProcess(nint process);

    /// <summary>Stops a program for a while. All it can notice afterwards is that the clock has gone on, as after a PC's sleep.</summary>
    public static void Freeze(nint process, double seconds)
    {
        NtSuspendProcess(process);
        try { Thread.Sleep(TimeSpan.FromSeconds(seconds)); }
        finally { NtResumeProcess(process); }
    }

    [DllImport("kernel32")] private static extern bool GetSystemTimes(out long idle, out long kernel, out long user);

    /// <summary>How long all processor cores together have been busy since the PC started, with everything that runs on it.</summary>
    public static TimeSpan Busy { get { GetSystemTimes(out var idle, out var kernel, out var user); return new(kernel + user - idle); } }

    [DllImport("user32")] private static extern nint SendMessageTimeoutW(nint window, uint message, nint w, nint l, uint flags, uint time, out nint result);

    /// <summary>What a window answers when Windows asks it whether it may shut down. It is only asked, and nothing follows. Null when no answer comes.</summary>
    public static bool? MayShutDown(nint window) => SendMessageTimeoutW(window, 0x11, 0, 0, 2, 5000, out var answer) == 0 ? null : answer != 0;

    /// <summary>Brings what covers the tested program to the front with a click. A busy machine can take a while for it.</summary>
    public static void Leave(nint window)
    {
        double x = Whole.Width / 2.0, y = Whole.Height / 2.0;
        for (var tries = 0; tries < 6 && Front(0); tries++)
        {
            Point(x, y);
            Send(At(x, y, 0x2));
            Thread.Sleep(40);
            Send(At(x, y, 0x4));
            Thread.Sleep(250);
        }
        if (!Front(0.3)) return;
        Console.WriteLine($"        a click on {Describe(GetAncestor(WindowFromPoint(new() { X = (int)x, Y = (int)y }), 2))} left {Describe(GetForegroundWindow())} in front, so that is minimised");
        Minimize(window);
    }
}

/// <summary>Hears when a taskbar button blinks. Windows only tells a window that asked, and only on that window's own thread.</summary>
internal sealed class Flashes : IDisposable
{
    private readonly Thread thread;
    private readonly ManualResetEventSlim ready = new();
    private readonly List<nint> seen = [];
    private readonly object gate = new();
    private uint threadId;
    public bool Hears { get; private set; }

    public Flashes()
    {
        thread = new Thread(Listen) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        ready.Wait(TimeSpan.FromSeconds(10));
    }

    public bool Saw(nint window) { lock (gate) return seen.Contains(window); }
    public void Forget() { lock (gate) seen.Clear(); }
    /// <summary>Which windows blinked, so a missed one can be told apart from none at all.</summary>
    public string Report { get { lock (gate) return seen.Count == 0 ? "no blink" : string.Join(" ", seen.Select(h => h.ToString("X"))); } }

    public void Dispose()
    {
        if (Hears) PostThreadMessageW(threadId, 0x12, 0, 0);     // WM_QUIT, so the loop ends
        if (thread.Join(5000)) ready.Dispose();
    }

    private void Note(nint window) { lock (gate) if (!seen.Contains(window)) seen.Add(window); }

    private void Listen()
    {
        Hook? window = null;
        var registered = false;
        try
        {
            threadId = GetCurrentThreadId();
            var message = RegisterWindowMessageW("SHELLHOOK");
            window = new Hook(message, Note);
            window.CreateHandle(new System.Windows.Forms.CreateParams());
            registered = message != 0 && FindWindowW("Shell_TrayWnd", null) != 0 && RegisterShellHookWindow(window.Handle);
            Hears = registered;
            ready.Set();
            if (!registered) return;
            System.Windows.Forms.Application.Run();
        }
        catch (Exception e)
        {
            Hears = false;
            Console.WriteLine($"        the taskbar button can't be watched ({e.Message})");
        }
        finally
        {
            if (window is { Handle: not 0 })
            {
                if (registered) DeregisterShellHookWindow(window.Handle);
                window.DestroyHandle();
            }
            ready.Set();
        }
    }

    [DllImport("user32", CharSet = CharSet.Unicode)] private static extern uint RegisterWindowMessageW(string name);
    [DllImport("user32")] private static extern bool RegisterShellHookWindow(nint window);
    [DllImport("user32")] private static extern bool DeregisterShellHookWindow(nint window);
    [DllImport("user32")] private static extern bool PostThreadMessageW(uint thread, uint message, nint w, nint l);
    [DllImport("kernel32")] private static extern uint GetCurrentThreadId();
    [DllImport("user32", CharSet = CharSet.Unicode)] private static extern nint FindWindowW(string? kind, string? title);

    private sealed class Hook(uint message, Action<nint> note) : System.Windows.Forms.NativeWindow
    {
        protected override void WndProc(ref System.Windows.Forms.Message m)
        {
            // 0x8006 is the news that a taskbar button blinked, and lParam is that window.
            if ((uint)m.Msg == message && m.WParam == 0x8006) note(m.LParam);
            base.WndProc(ref m);
        }
    }
}
