# What install.ps1 needs to use the installer on the screen the way a person does. Only for GitHub's throwaway machines,
# because it changes their screen and hides what covers it.
if ($env:GITHUB_ACTIONS -ne 'true') { exit 1 }
Add-Type -AssemblyName System.Drawing, UIAutomationClient, UIAutomationTypes
Add-Type -IgnoreWarnings -TypeDefinition @'
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;

public sealed class Shown
{
    public IntPtr Handle; public string Kind, Title, Program; public int X, Y, Width, Height;
    public override string ToString() => $"{Program}: \"{Title}\" ({Kind}) at {X}, {Y}, {Width} x {Height}";
}

public static class Desk
{
    // MARK: Screen

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct Mode
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Device;
        public ushort Spec, Driver, Size, Extra;
        public uint Fields;
        public int X, Y;
        public uint Orientation, Fixed;
        public short Color, Duplex, YResolution, TTOption, Collate;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Form;
        public ushort LogPixels;
        public uint Bits, Width, Height, Flags, Frequency, M1, M2, M3, M4, M5, M6, M7, M8;
    }

    [DllImport("user32")] static extern bool SetProcessDpiAwarenessContext(IntPtr context);
    [DllImport("user32", CharSet = CharSet.Unicode)] static extern bool EnumDisplaySettingsW(string device, int index, ref Mode mode);
    [DllImport("user32", CharSet = CharSet.Unicode)] static extern int ChangeDisplaySettingsW(ref Mode mode, uint flags);
    [DllImport("user32")] static extern int GetSystemMetrics(int what);
    [DllImport("user32")] static extern int GetDisplayConfigBufferSizes(uint flags, out uint paths, out uint modes);
    [DllImport("user32")] static extern int QueryDisplayConfig(uint flags, ref uint paths, [Out] byte[] path, ref uint modes, [Out] byte[] mode, IntPtr topology);
    [DllImport("user32")] static extern int DisplayConfigGetDeviceInfo([In, Out] int[] packet);
    [DllImport("user32")] static extern int DisplayConfigSetDeviceInfo([In] int[] packet);

    public static int Width => GetSystemMetrics(0);
    public static int Height => GetSystemMetrics(1);

    /// <summary>The biggest screen this machine offers, and the biggest scale up to 200 %.</summary>
    public static string Enlarge()
    {
        SetProcessDpiAwarenessContext((IntPtr)(-4));
        Mode best = default;
        for (int i = 0; ; i++)
        {
            var mode = new Mode { Size = 220 };
            if (!EnumDisplaySettingsW(null, i, ref mode)) break;
            if (mode.Bits == 32 && (long)mode.Width * mode.Height > (long)best.Width * best.Height) best = mode;
        }
        if (best.Width != Width || best.Height != Height)
        {
            ChangeDisplaySettingsW(ref best, 0);
            System.Threading.Thread.Sleep(1500);
        }

        // What Settings > Display does. Microsoft doesn't describe it, so nothing depends on it.
        int[] steps = { 100, 125, 150, 175, 200, 225, 250, 300, 350, 400, 450, 500 };
        GetDisplayConfigBufferSizes(2, out var paths, out var modes);
        var path = new byte[paths * 72];
        QueryDisplayConfig(2, ref paths, path, ref modes, new byte[modes * 64], IntPtr.Zero);
        if (path.Length == 0) return $"{Width} x {Height}, scale unknown";
        int a = BitConverter.ToInt32(path, 0), b = BitConverter.ToInt32(path, 4), id = BitConverter.ToInt32(path, 8);
        int[] scale = { -3, 32, a, b, id, 0, 0, 0 };
        if (DisplayConfigGetDeviceInfo(scale) != 0) return $"{Width} x {Height}, scale unknown";
        int usual = -scale[5], most = usual + scale[7], wanted = Math.Min(4, most);
        var error = 0;
        if (scale[6] != wanted - usual)
        {
            error = DisplayConfigSetDeviceInfo(new[] { -4, 24, a, b, id, wanted - usual });
            System.Threading.Thread.Sleep(2500);
        }
        return $"{Width} x {Height} at {steps[wanted]} % of at most {steps[most]} %" + (error == 0 ? "" : $", error {error}");
    }

    // MARK: Windows

    delegate bool Each(IntPtr window, IntPtr extra);
    [StructLayout(LayoutKind.Sequential)] struct Place { public int X, Y; }
    [DllImport("user32")] static extern bool EnumWindows(Each each, IntPtr extra);
    [DllImport("user32")] static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32", CharSet = CharSet.Unicode)] static extern int GetClassNameW(IntPtr window, StringBuilder text, int size);
    [DllImport("user32", CharSet = CharSet.Unicode)] static extern int GetWindowTextW(IntPtr window, StringBuilder text, int size);
    [DllImport("user32")] static extern uint GetWindowThreadProcessId(IntPtr window, out uint process);
    [DllImport("dwmapi")] static extern int DwmGetWindowAttribute(IntPtr window, int what, [Out] int[] value, int size);
    [DllImport("user32")] static extern IntPtr WindowFromPoint(Place point);
    [DllImport("user32")] static extern IntPtr GetAncestor(IntPtr window, uint which);
    [DllImport("user32")] static extern bool ShowWindowAsync(IntPtr window, int how);
    [DllImport("user32")] static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint how);
    [DllImport("user32")] static extern bool SetCursorPos(int x, int y);
    [DllImport("user32")] static extern void mouse_event(uint what, int x, int y, int data, IntPtr extra);

    static Shown Look(IntPtr window)
    {
        StringBuilder kind = new(256), title = new(512);
        GetClassNameW(window, kind, 256);
        GetWindowTextW(window, title, 512);
        GetWindowThreadProcessId(window, out var id);
        var r = new int[4];
        DwmGetWindowAttribute(window, 9, r, 16);
        string program;
        try { program = System.Diagnostics.Process.GetProcessById((int)id).ProcessName; } catch (ArgumentException) { program = "?"; }
        return new() { Handle = window, Kind = kind.ToString(), Title = title.ToString(), Program = program, X = r[0], Y = r[1], Width = r[2] - r[0], Height = r[3] - r[1] };
    }

    /// <summary>The windows that can be seen, the front one first.</summary>
    public static List<Shown> Windows()
    {
        var all = new List<Shown>();
        EnumWindows((window, _) =>
        {
            var hidden = new int[1];
            DwmGetWindowAttribute(window, 14, hidden, 4);
            if (IsWindowVisible(window) && hidden[0] == 0 && Look(window) is { Width: > 1, Height: > 1 } shown) all.Add(shown);
            return true;
        }, IntPtr.Zero);
        return all;
    }

    /// <summary>Puts whatever lies in the middle of the screen out of sight, except our app. GitHub's machines are so new that Windows still asks its first questions there.</summary>
    public static void Uncover() => Hide(Width / 2, Height / 2, top => Look(top) is { Kind: "Progman" or "WorkerW" } or { Program: "simple_video_editor" });

    /// <summary>A real click, but only if it lands on that window. On a console it would stop the program inside, and one of them is GitHub's own.</summary>
    public static bool Click(Shown window, int x, int y)
    {
        SetWindowPos(window.Handle, (IntPtr)(-1), 0, 0, 0, 0, 0x4013);      // above the others, without waiting for it
        System.Threading.Thread.Sleep(200);
        if (!Hide(x, y, top => top == window.Handle || Look(top).Kind == window.Kind)) return false;
        SetCursorPos(x, y);
        System.Threading.Thread.Sleep(80);
        mouse_event(2, 0, 0, 0, IntPtr.Zero);
        System.Threading.Thread.Sleep(40);
        mouse_event(4, 0, 0, 0, IntPtr.Zero);
        return true;
    }

    /// <summary>Hides the windows at a place until the right one is on top.</summary>
    static bool Hide(int x, int y, Func<IntPtr, bool> right)
    {
        for (var i = 0; i < 10; i++)
        {
            var top = GetAncestor(WindowFromPoint(new() { X = x, Y = y }), 2);
            if (top == IntPtr.Zero) return false;
            if (right(top)) return true;
            Console.WriteLine($"Hidden: {Look(top)}");
            ShowWindowAsync(top, 0);
            System.Threading.Thread.Sleep(700);
        }
        return false;
    }

    /// <summary>Ends the script if it takes too long, and says what is on the screen then.</summary>
    public static void Limit(int seconds)
    {
        void After(int time, Action what) => new System.Threading.Thread(() =>
        {
            System.Threading.Thread.Sleep(time * 1000);
            what();
            System.Diagnostics.Process.GetCurrentProcess().Kill();
        }) { IsBackground = true }.Start();
        After(seconds, () => Console.WriteLine($"Stopped after {seconds} s. On the screen:\n  {string.Join("\n  ", Windows())}"));
        After(seconds + 10, () => { });
    }

    [StructLayout(LayoutKind.Sequential)] struct Memory { public uint Size, Load; public ulong Total, Free, Pages, FreePages, Virtual, FreeVirtual, Extra; }
    [DllImport("kernel32")] static extern bool GlobalMemoryStatusEx(ref Memory memory);

    /// <summary>Says what a program takes, and stops it before it brings the whole machine down.</summary>
    public static void Guard(string name)
    {
        System.Diagnostics.Process.GetCurrentProcess().PriorityClass = System.Diagnostics.ProcessPriorityClass.High;
        new System.Threading.Thread(() =>
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            double before = 0;
            for (var busy = 0; ;)
            {
                System.Threading.Thread.Sleep(2000);
                double time = 0, own = 0;
                var all = System.Diagnostics.Process.GetProcessesByName(name);
                foreach (var one in all) try { time += one.TotalProcessorTime.TotalSeconds; own += one.PrivateMemorySize64 / 1048576.0; } catch (Exception) { }
                var share = 100 * Math.Max(0, time - before) / clock.Elapsed.TotalSeconds;
                before = time;
                clock.Restart();
                if (all.Length == 0) continue;
                var memory = new Memory { Size = 64 };
                GlobalMemoryStatusEx(ref memory);
                busy = share > 250 ? busy + 1 : 0;
                Console.WriteLine($"        [{all.Length} x {name}: {own:0} MB, {share:0} % of a core. Free: {memory.Free >> 20} MB, {memory.FreePages >> 20} MB with the paging file]");
                if (busy < 15 && memory.Free >> 20 > 1500 && memory.FreePages >> 20 > 1500) continue;
                Console.WriteLine("        [That is too much, so it is stopped.]");
                foreach (var one in all) try { one.Kill(); } catch (Exception) { }
            }
        }) { IsBackground = true, Priority = System.Threading.ThreadPriority.Highest }.Start();
    }

    [DllImport("user32", CharSet = CharSet.Unicode)] static extern IntPtr SendMessageTimeoutW(IntPtr window, uint message, IntPtr w, string l, uint flags, uint time, out IntPtr result);

    public static void Dark(bool on)
    {
        using (var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
            foreach (var name in new[] { "AppsUseLightTheme", "SystemUsesLightTheme" }) key.SetValue(name, on ? 0 : 1, Microsoft.Win32.RegistryValueKind.DWord);
        SendMessageTimeoutW((IntPtr)0xffff, 0x1A, IntPtr.Zero, "ImmersiveColorSet", 2, 3000, out _);
        System.Threading.Thread.Sleep(900);
    }

    // MARK: Open with

    [ComImport, Guid("F04061AC-1659-4a3f-A954-775AA57FC083"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAssocHandler
    {
        void GetName([MarshalAs(UnmanagedType.LPWStr)] out string path);
        void GetUIName([MarshalAs(UnmanagedType.LPWStr)] out string name);
        void GetIconLocation([MarshalAs(UnmanagedType.LPWStr)] out string path, out int index);
        [PreserveSig] int IsRecommended();
    }
    [ComImport, Guid("973810ae-9599-4b88-9e4d-6ee98c9552da"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IEnumAssocHandlers { [PreserveSig] int Next(uint count, out IAssocHandler handler, out uint fetched); }
    [DllImport("shell32", CharSet = CharSet.Unicode, PreserveSig = false)] static extern void SHAssocEnumHandlers(string kind, int filter, out IEnumAssocHandlers list);
    [DllImport("shlwapi", CharSet = CharSet.Unicode)] static extern int AssocQueryStringW(int flags, int what, string kind, string extra, StringBuilder text, ref int size);

    /// <summary>What File Explorer lists under "Open with".</summary>
    public static List<string> Offered(string kind)
    {
        var all = new List<string>();
        SHAssocEnumHandlers(kind, 0, out var list);
        while (list.Next(1, out var handler, out var fetched) == 0 && fetched == 1)
        {
            handler.GetName(out var path);
            handler.GetUIName(out var name);
            all.Add($"{name} ({path}{(handler.IsRecommended() == 0 ? ", recommended" : "")})");
        }
        return all;
    }

    /// <summary>What opens this kind of file by itself.</summary>
    public static string Usual(string kind)
    {
        var size = 1000;
        var text = new StringBuilder(size);
        return AssocQueryStringW(0, 2, kind, null, text, ref size) == 0 ? text.ToString() : "nothing";
    }
}
'@

$pictures = New-Item -ItemType Directory -Force windows\artifacts\pictures
"Screen: $([Desk]::Enlarge())"
[Desk]::Uncover()

# Windows come and go while they are looked at, so a try that fails is only a try.
function Wait-For($what, $seconds = 20) {
    for ($clock = [Diagnostics.Stopwatch]::StartNew(); $clock.Elapsed.TotalSeconds -lt $seconds; Start-Sleep -Milliseconds 50) {
        try { if ($found = & $what) { return $found } } catch { }
    }
}

function Save-Picture($name, $of) {
    if (!$of) { $of = @{ X = 0; Y = 0; Width = [Desk]::Width; Height = [Desk]::Height } }
    $picture = [Drawing.Bitmap]::new($of.Width, $of.Height)
    [Drawing.Graphics]::FromImage($picture).CopyFromScreen($of.X, $of.Y, 0, 0, $picture.Size)
    $picture.Save("$pictures\$name-$($env:PROCESSOR_ARCHITECTURE.ToLower()).png")
}

function Find-Part($window, $name) {
    $all = [Windows.Automation.AutomationElement]::FromHandle($window.Handle).FindAll('Descendants', [Windows.Automation.Condition]::TrueCondition)
    $all | Where-Object { ($_.Current.Name -replace '&') -eq $name } | Select-Object -Last 1
}

# Clicks on something until it has gone, as every button here goes when it is pressed. Gives the number of clicks.
function Invoke-Click($window, $name) {
    foreach ($click in 1..4) {
        $part = Wait-For { Find-Part $window $name } 5
        if (!$part) { break }
        $place = $part.Current.BoundingRectangle
        if (![Desk]::Click($window, $place.X + $place.Width / 2, $place.Y + $place.Height / 2)) { break }
        if (Wait-For { try { !(Find-Part $window $name) } catch { $true } } 4) { return $click }
    }
    Save-Picture 'no-click'
    throw "Can't press $name in $window. On the screen:`n  $([Desk]::Windows() -join "`n  ")"
}
