using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace SimpleVideoEditor.Tour;

/// <summary>The screen, the mouse, the keyboard and the settings of this Windows. Only meant for throwaway test machines.</summary>
internal static unsafe partial class Desktop
{
    // MARK: Screen

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct Mode
    {
        public fixed char Device[32];
        public ushort Spec, Driver, Size, Extra;
        public uint Fields;
        public int X, Y;
        public uint Orientation, FixedOutput;
        public short Color, Duplex, YResolution, TTOption, Collate;
        public fixed char Form[32];
        public ushort LogPixels;
        public uint Bits, Width, Height, Flags, Frequency, M1, M2, M3, M4, M5, M6, M7, M8;
    }

    [DllImport("user32", CharSet = CharSet.Unicode)] private static extern bool EnumDisplaySettingsW(string? device, int index, Mode* mode);
    [DllImport("user32", CharSet = CharSet.Unicode)] private static extern int ChangeDisplaySettingsW(Mode* mode, uint flags);
    [DllImport("user32")] private static extern nint SetProcessDpiAwarenessContext(nint context);
    [DllImport("user32")] private static extern int GetSystemMetrics(int what);

    public static Rectangle Whole => new(0, 0, GetSystemMetrics(0), GetSystemMetrics(1));

    /// <summary>The biggest picture this machine offers, up to an ordinary laptop's or the given size.</summary>
    public static string Enlarge(int most = 1920, int tallest = 1200)
    {
        SetProcessDpiAwarenessContext(-4);
        Mode best = default;
        var sizes = new SortedSet<(uint, uint)>();
        for (var i = 0; ; i++)
        {
            var mode = new Mode { Size = (ushort)sizeof(Mode) };
            if (!EnumDisplaySettingsW(null, i, &mode)) break;
            sizes.Add((mode.Width, mode.Height));
            if (mode.Bits == 32 && mode.Width <= most && mode.Height <= tallest && (long)mode.Width * mode.Height > (long)best.Width * best.Height) best = mode;
        }
        if (best.Width > 0) ChangeDisplaySettingsW(&best, 0);
        Thread.Sleep(1500);
        return $"{Whole.Width}×{Whole.Height}, out of {string.Join(", ", sizes.Select(s => $"{s.Item1}×{s.Item2}"))}";
    }

    public static Bitmap Capture(Rectangle area)
    {
        var picture = new Bitmap(area.Width, area.Height, PixelFormat.Format24bppRgb);
        using var g = Graphics.FromImage(picture);
        g.CopyFromScreen(area.Location, default, area.Size);
        return picture;
    }

    /// <summary>Whether something visible has changed between two pictures of the same place.</summary>
    public static bool Differ(Bitmap a, Bitmap b)
    {
        var all = new Rectangle(default, a.Size);
        BitmapData x = a.LockBits(all, ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb), y = b.LockBits(all, ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
        var changed = 0;
        for (var row = 0; row < all.Height; row += 7)
        {
            byte* p = (byte*)x.Scan0 + (long)row * x.Stride, q = (byte*)y.Scan0 + (long)row * y.Stride;
            for (var i = 0; i < all.Width * 3; i += 21) if (Math.Abs(p[i] - q[i]) > 6) changed++;
        }
        a.UnlockBits(x);
        b.UnlockBits(y);
        return changed > 40;
    }

    [StructLayout(LayoutKind.Sequential)] private struct Place { public int X, Y; }
    [DllImport("user32")] private static extern nint WindowFromPoint(Place point);
    [DllImport("user32")] private static extern nint GetAncestor(nint window, uint which);
    [DllImport("user32")] private static extern bool ShowWindow(nint window, int how);
    [DllImport("user32")] private static extern bool IsIconic(nint window);
    [DllImport("user32")] private static extern bool IsWindowVisible(nint window);
    [DllImport("user32", CharSet = CharSet.Unicode)] private static extern nint FindWindowExW(nint parent, nint after, string? kind, string? title);

    /// <summary>
    /// GitHub's machines are so new that Windows still asks its first questions, over every other window, and other
    /// programs open theirs at any time. They are put out of sight: not answered, and nothing is ended. Never on
    /// another PC, whose windows are somebody's.
    /// </summary>
    public static void Uncover()
    {
        if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true") return;
        // Asking for the next window of any kind also finds Windows' own full-screen ones, which every list of windows leaves out.
        var all = new List<nint>();
        for (var window = FindWindowExW(0, 0, null, null); window != 0 && all.Count < 5000; window = FindWindowExW(0, window, null, null)) all.Add(window);
        foreach (var window in all)
        {
            if (!IsWindowVisible(window) || Ours(window) || Mine(window) || Cloaked(window) || Bounds(window) is not { Width: > 100, Height: > 60 } || Kind(window) is "Progman" or "WorkerW" or "Shell_TrayWnd") continue;
            Console.WriteLine($"        put out of sight: {Describe(window)}");
            ShowWindow(window, 0);
            Thread.Sleep(200);
        }
    }

    /// <summary>How many consoles of other programs came up by themselves so far.</summary>
    public static int Consoles;

    /// <summary>GitHub's machine for Arm opens a console every few minutes, right over the app. From now on, each is put out of sight at once.</summary>
    public static void Guard()
    {
        if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") != "true") return;
        new Thread(() =>
        {
            for (; ; Thread.Sleep(20))
                foreach (var kind in (string[])["ConsoleWindowClass", "CASCADIA_HOSTING_WINDOW_CLASS"])
                    for (var window = FindWindowExW(0, 0, kind, null); window != 0; window = FindWindowExW(0, window, kind, null))
                    {
                        if (!IsWindowVisible(window) || Mine(window) || Ours(window)) continue;
                        ShowWindow(window, 0);
                        Consoles++;
                        Console.WriteLine($"        a console came up: {Describe(window)}, started by {Starter(window)}");
                    }
        }) { IsBackground = true }.Start();
    }

    [DllImport("ntdll")] private static extern int NtQueryInformationProcess(nint process, int kind, nint* info, int size, int* length);
    /// <summary>The program that started the one with this window.</summary>
    private static string Starter(nint window)
    {
        GetWindowThreadProcessId(window, out var id);
        var info = stackalloc nint[6];
        try
        {
            using var program = System.Diagnostics.Process.GetProcessById((int)id);
            if (NtQueryInformationProcess(program.Handle, 0, info, 6 * sizeof(nint), null) != 0) return "something unknown";
            using var starter = System.Diagnostics.Process.GetProcessById((int)info[5]);
            return $"{starter.ProcessName} ({starter.MainModule?.FileName})";
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { return "a program that has ended"; }
    }

    /// <summary>Another program that belongs to the test, while there is one.</summary>
    public static uint Helper;
    private static bool Mine(nint window) { GetWindowThreadProcessId(window, out var id); return id == Environment.ProcessId || id == Helper; }
    /// <summary>Whether a window is there but can't be seen.</summary>
    public static bool Cloaked(nint window) { int how; return DwmGetWindowAttribute(window, 14, &how, 4) == 0 && how != 0; }

    // MARK: Mouse and keyboard

    [StructLayout(LayoutKind.Explicit, Size = 40)]
    private struct Input
    {
        [FieldOffset(0)] public uint Type;
        [FieldOffset(8)] public int X;
        [FieldOffset(12)] public int Y;
        [FieldOffset(16)] public int Data;
        [FieldOffset(20)] public uint Flags;
        [FieldOffset(8)] public ushort Key;
        [FieldOffset(10)] public ushort Scan;
        [FieldOffset(12)] public uint KeyFlags;
    }

    [DllImport("user32")] private static extern uint SendInput(uint count, Input* inputs, int size);
    [DllImport("user32")] private static extern uint MapVirtualKeyW(uint code, uint kind);

    /// <summary>The program that is being tested. The mouse is only used over its windows, and the keyboard while one of them is in front.</summary>
    public static uint Owner;
    /// <summary>Its main window.</summary>
    public static nint Main;

    private static void Send(params Input[] inputs) { fixed (Input* p = inputs) SendInput((uint)inputs.Length, p, sizeof(Input)); }

    private static void Type(params Input[] keys)
    {
        if (!Front(0.5))
        {
            Uncover();
            Activate(Main);
            if (!Front(1)) throw new($"Another window is in front, so nothing was typed: {Describe(GetForegroundWindow())}");
        }
        Send(keys);
    }

    private static bool Ours(nint window) { GetWindowThreadProcessId(window, out var id); return id == Owner; }

    /// <summary>Brings a minimized window back to the size it had.</summary>
    public static void Restore(nint window) => ShowWindow(window, 9);

    /// <summary>
    /// A window that was put out of sight can still have the keyboard, and Windows doesn't let another program take it
    /// away. A click on the empty part of the title bar does.
    /// </summary>
    public static void Activate(nint window)
    {
        if (IsIconic(window)) Restore(window);
        SetForegroundWindow(window);
        if (Front(0.6)) return;
        var place = Bounds(window);
        Click(place.X + 300, place.Y + 24);
        Front(3);
    }

    /// <summary>Whether a window of the tested program is in front, waiting a moment if not.</summary>
    public static bool Front(double seconds)
    {
        for (var clock = System.Diagnostics.Stopwatch.StartNew(); ; Thread.Sleep(50))
        {
            if (Ours(GetForegroundWindow())) return true;
            if (clock.Elapsed.TotalSeconds > seconds) return false;
        }
    }

    private static string Kind(nint window)
    {
        var text = stackalloc char[256];
        GetClassNameW(window, text, 256);
        return new(text);
    }

    public static string Describe(nint window)
    {
        if (window == 0) return "none";
        GetWindowThreadProcessId(window, out var id);
        var program = "a program that has ended";
        try { program = System.Diagnostics.Process.GetProcessById((int)id).ProcessName; } catch (Exception e) when (e is ArgumentException or InvalidOperationException) { }
        return $"“{Title(window)}” ({Kind(window)}) of {program}, {Bounds(window)}";
    }

    public static string Title(nint window)
    {
        var text = stackalloc char[256];
        GetWindowTextW(window, text, 256);
        return new(text);
    }

    [DllImport("user32")] private static extern nint GetForegroundWindow();
    [DllImport("user32")] private static extern uint GetWindowThreadProcessId(nint window, out uint process);
    [DllImport("user32", CharSet = CharSet.Unicode)] private static extern int GetClassNameW(nint window, char* name, int size);
    [DllImport("user32", CharSet = CharSet.Unicode)] private static extern int GetWindowTextW(nint window, char* text, int size);

    private static Input At(double x, double y, uint flags, int data = 0) =>
        new() { X = (int)Math.Round(x * 65535 / (Whole.Width - 1)), Y = (int)Math.Round(y * 65535 / (Whole.Height - 1)), Flags = flags | 0x8000 | 0x1, Data = data };

    public static void Point(double x, double y) { Send(At(x, y, 0)); Thread.Sleep(30); }
    public static void Press(double x, double y, bool right = false)
    {
        Clear(x, y);
        Send(At(x, y, right ? 0x8u : 0x2u));
    }
    /// <summary>Makes sure that what the mouse does here is done to the tested program.</summary>
    private static void Clear(double x, double y)
    {
        nint Below() => GetAncestor(WindowFromPoint(new() { X = (int)x, Y = (int)y }), 2);
        if (!Ours(Below())) Uncover();
        if (!Ours(Below())) throw new($"Another window is at {x:0}, {y:0}, so the mouse wasn't used there: {Describe(Below())}");
    }
    public static void Release(double x, double y, bool right = false) => Send(At(x, y, right ? 0x10u : 0x4u));

    public static void Click(double x, double y, bool right = false)
    {
        Point(x, y);
        Press(x, y, right);
        Thread.Sleep(40);
        Release(x, y, right);
    }

    public static void Drag(double x, double y, double toX, double toY, int steps = 12)
    {
        Point(x, y);
        Press(x, y);
        for (var i = 1; i <= steps; i++) { Send(At(x + (toX - x) * i / steps, y + (toY - y) * i / steps, 0)); Thread.Sleep(16); }
        Thread.Sleep(60);
        Release(toX, toY);
    }

    public static void Wheel(double x, double y, int notches) { Point(x, y); Clear(x, y); Send(At(x, y, 0x800, notches * 120)); }

    /// <summary>Presses keys together, such as 0x11 (Ctrl) and 'Z'.</summary>
    public static void Keys(params ushort[] keys)
    {
        // Arrows, Delete, Home and the like share their scan codes with the number pad.
        static uint Extended(ushort k) => k is >= 0x21 and <= 0x28 or 0x2D or 0x2E ? 1u : 0;
        Input Key(ushort k, bool up) => new() { Type = 1, Key = k, Scan = (ushort)MapVirtualKeyW(k, 0), KeyFlags = Extended(k) | (up ? 2u : 0) };
        foreach (var k in keys) { Type(Key(k, false)); Thread.Sleep(15); }
        foreach (var k in keys.Reverse()) { Send(Key(k, true)); Thread.Sleep(15); }
    }

    public static void Type(string text)
    {
        foreach (var c in text) { Type(new Input { Type = 1, Scan = c, KeyFlags = 4 }, new Input { Type = 1, Scan = c, KeyFlags = 6 }); Thread.Sleep(15); }
    }

    // MARK: Starting the app

    [DllImport("advapi32", SetLastError = true)] private static extern bool SaferCreateLevel(uint scope, uint level, uint open, out nint made, nint nothing);
    [DllImport("advapi32")] private static extern bool SaferCloseLevel(nint level);
    [DllImport("advapi32", SetLastError = true)] private static extern bool SaferComputeTokenFromLevel(nint level, nint from, out nint token, uint how, nint nothing);
    [DllImport("advapi32", CharSet = CharSet.Unicode, SetLastError = true)] private static extern bool ConvertStringSidToSidW(string name, out nint made);
    [DllImport("advapi32", SetLastError = true)] private static extern bool SetTokenInformation(nint token, int what, nint* data, int size);
    [DllImport("advapi32", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CreateProcessAsUserW(nint token, string program, char* line, nint a, nint b, bool inherit, uint how, nint environment, string? folder, byte* start, nint* made);
    [DllImport("kernel32")] private static extern bool CloseHandle(nint handle);
    [DllImport("kernel32")] private static extern nint LocalFree(nint memory);

    /// <summary>
    /// GitHub's account is an administrator, and all it starts may do anything. The programs of people may not, and
    /// some of Windows only works for those: files can't be dropped on an administrator's app, for example.
    /// This starts a program with the rights that it has for people.
    /// </summary>
    public static System.Diagnostics.Process StartPlainly(string program, params string[] arguments)
    {
        static void Must(bool worked) { if (!worked) throw new System.ComponentModel.Win32Exception(); }
        Must(SaferCreateLevel(2, 0x20000, 1, out var level, 0));
        Must(SaferComputeTokenFromLevel(level, 0, out var token, 0, 0));
        SaferCloseLevel(level);     // Windows only has room for a few dozen of them
        Must(ConvertStringSidToSidW("S-1-16-8192", out var medium));
        var label = stackalloc nint[] { medium, 0x20 };
        Must(SetTokenInformation(token, 25, label, 16));
        LocalFree(medium);
        var start = stackalloc byte[104];
        *(int*)start = 104;
        var made = stackalloc nint[3];
        fixed (char* line = string.Join(' ', arguments.Prepend(program).Select(a => $"\"{a}\"")) + '\0')
            Must(CreateProcessAsUserW(token, program, line, 0, 0, false, 0x08000000, 0, null, start, made));     // no console of its own
        var process = System.Diagnostics.Process.GetProcessById((int)made[2]);
        _ = process.SafeHandle;     // or its exit code can't be read later
        CloseHandle(made[0]);
        CloseHandle(made[1]);
        CloseHandle(token);
        return process;
    }

    // MARK: Settings

    [DllImport("user32", CharSet = CharSet.Unicode)] private static extern nint SendMessageTimeoutW(nint window, uint message, nint w, string l, uint flags, uint time, out nint result);
    [DllImport("user32", CharSet = CharSet.Unicode)] private static extern bool SystemParametersInfoW(uint action, uint size, Contrast* data, uint how);
    [StructLayout(LayoutKind.Sequential)] private struct Contrast { public uint Size, Flags; public char* Scheme; }

    private static void Tell(string what) => SendMessageTimeoutW(0xffff, 0x1A, 0, what, 2, 3000, out _);

    public static void Dark(bool on)
    {
        using var key = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
        foreach (var name in (string[])["AppsUseLightTheme", "SystemUsesLightTheme"]) key.SetValue(name, on ? 0 : 1, RegistryValueKind.DWord);
        Tell("ImmersiveColorSet");
        Thread.Sleep(900);
    }

    public static void HighContrast(bool on)
    {
        fixed (char* scheme = "High Contrast Black")
        {
            var contrast = new Contrast { Size = (uint)sizeof(Contrast), Flags = on ? 1u : 0, Scheme = scheme };
            SystemParametersInfoW(0x43, contrast.Size, &contrast, 3);
        }
        Thread.Sleep(3500);
    }

    /// <summary>Text size in Settings, as a percentage. Read by apps when they start.</summary>
    public static void TextSize(int percent)
    {
        using var key = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Accessibility");
        key.SetValue("TextScaleFactor", percent, RegistryValueKind.DWord);
        Tell("Accessibility");
        Thread.Sleep(600);
    }

    // MARK: Windows

    [DllImport("user32")] public static extern bool MoveWindow(nint window, int x, int y, int width, int height, bool repaint);
    [DllImport("user32")] public static extern bool SetForegroundWindow(nint window);
    [DllImport("user32")] private static extern int GetWindowRect(nint window, int* rect);
    [DllImport("dwmapi")] private static extern int DwmGetWindowAttribute(nint window, int what, int* rect, int size);

    /// <summary>What can be seen of a window, without its invisible edges.</summary>
    public static Rectangle Bounds(nint window)
    {
        var r = stackalloc int[4];
        if (DwmGetWindowAttribute(window, 9, r, 16) != 0) GetWindowRect(window, r);
        return Rectangle.Intersect(Rectangle.FromLTRB(r[0], r[1], r[2], r[3]), Whole);
    }
}
