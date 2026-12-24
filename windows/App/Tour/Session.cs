using System.Diagnostics;
using System.Drawing.Imaging;

namespace SimpleVideoEditor.Tour;

/// <summary>One run of the app, used through what is on the screen.</summary>
internal sealed partial class Session : IDisposable
{
    public static string Out = ".";
    public static int Failures;
    private readonly Process process;
    public nint Window { get; }
    public double Started { get; }

    public static void Check(bool good, string what)
    {
        if (!good) Failures++;
        Console.WriteLine($"{(good ? "ok      " : "FAILED  ")}{what}");
    }

    /// <summary>
    /// Does one part of a test. A console that comes up in the middle of it takes a click or a key, or closes a menu. When
    /// something went wrong in such a part, nobody can tell why, so it starts over with all files as they were.
    /// </summary>
    /// <param name="root">Holds everything that the app reads and writes.</param>
    /// <param name="passing">A folder in it that no other part needs.</param>
    public static void Undisturbed(string root, string passing, Action part)
    {
        var kept = $"{root} kept";
        var whole = Copied(root, kept, passing);
        for (var again = 0; ; again++)
        {
            var (consoles, failures) = (Desktop.Consoles, Failures);
            part();
            if (Failures == failures || Desktop.Consoles == consoles || again == 4 || !whole || !Copied(kept, root, passing)) return;
            Failures = failures;
            Console.WriteLine("\n        A console came up in the middle of this part, so what went wrong in it doesn't count, and it starts over.");
        }
    }

    /// <summary>Makes a folder hold the same files as another one, if they can be read right now.</summary>
    private static bool Copied(string from, string to, string except)
    {
        try
        {
            Directory.CreateDirectory(to);
            foreach (var file in Directory.GetFiles(to, "*", SearchOption.AllDirectories)) File.Delete(file);
            foreach (var file in Directory.GetFiles(from, "*", SearchOption.AllDirectories))
            {
                var name = Path.GetRelativePath(from, file);
                if (name.StartsWith(except + Path.DirectorySeparatorChar)) continue;
                Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(to, name))!);
                File.Copy(file, Path.Combine(to, name));
            }
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Console.WriteLine($"        This part can't start over: {e.Message}");
            return false;
        }
    }

    /// <summary>Whether the app gets the rights it has for people, instead of those of an administrator.</summary>
    public static bool Plainly;

    /// <summary>Starts an app that isn't started by its file. One from a package has an id instead.</summary>
    public static Func<string, Process>? Starter;

    public static Process Launch(string exe, string home, params string[] arguments)
    {
        if (Starter is not null) return Starter(exe);
        if (Plainly)
        {
            Environment.SetEnvironmentVariable("SIMPLE_VIDEO_EDITOR_HOME", home);
            return Desktop.StartPlainly(exe, arguments);
        }
        var start = new ProcessStartInfo(exe) { UseShellExecute = false };
        start.Environment["SIMPLE_VIDEO_EDITOR_HOME"] = home;
        foreach (var a in arguments) start.ArgumentList.Add(a);
        return Process.Start(start)!;
    }

    public Session(string exe, string home, params string[] arguments)
    {
        var clock = Stopwatch.StartNew();
        process = Launch(exe, home, arguments);
        Desktop.Owner = (uint)process.Id;       // from now on, so that nobody puts its window out of sight before it is found
        // The app only shows its window once there is something in it.
        while ((Window == 0 || Desktop.Cloaked(Window)) && clock.Elapsed.TotalSeconds < 40 && !process.HasExited)
        {
            Thread.Sleep(5);
            process.Refresh();
            Window = process.MainWindowHandle;
        }
        Started = clock.Elapsed.TotalSeconds;
        if (Window == 0) throw new($"The app didn't open a window{(process.HasExited ? $", it ended with {process.ExitCode:X}" : "")}.");
        Desktop.Main = Window;
        try { Desktop.Activate(Window); }
        catch { Dispose(); throw; }     // or the next one would only wake this one up
        if (!Desktop.Front(0)) Check(false, "the app's window comes to the front");
        Thread.Sleep(300);      // Windows can lose a click in the first moment that the window is there
    }

    /// <summary>Watches the middle of the screen for some seconds, and keeps a picture whenever it has changed. Returns when that was.</summary>
    public static double[] Film(string name, double seconds) =>
        Film(name, seconds, System.Drawing.Rectangle.Inflate(Desktop.Whole, -Desktop.Whole.Width / 7, -Desktop.Whole.Height / 20));

    private static double[] Film(string name, double seconds, System.Drawing.Rectangle area)
    {
        var clock = Stopwatch.StartNew();
        System.Drawing.Bitmap? before = null;
        var taken = new List<(double At, System.Drawing.Bitmap Picture)>();
        while (clock.Elapsed.TotalSeconds < seconds)
        {
            var at = clock.Elapsed.TotalMilliseconds;
            var now = Desktop.Capture(area);
            if (before is not null && !Desktop.Differ(before, now)) { now.Dispose(); continue; }
            taken.Add((at, before = now));
        }
        Console.WriteLine($"        {name}: the screen changed after {string.Join(", ", taken.Skip(1).Select(t => $"{t.At:0}"))} ms");
        foreach (var (at, picture) in taken.Skip(1).Take(20))
        {
            using var small = new System.Drawing.Bitmap(picture, picture.Width * 2 / 5, picture.Height * 2 / 5);
            small.Save(Path.Combine(Out, $"{name}-{at:0000}.png"), ImageFormat.Png);
        }
        foreach (var (_, picture) in taken) picture.Dispose();
        return [.. taken.Skip(1).Select(t => t.At)];
    }

    /// <summary>Waits until nothing in the window changes any more, such as pictures that are still being read.</summary>
    public void Settle(double calm = 0.7, double most = 12)
    {
        var clock = Stopwatch.StartNew();
        var changed = 0.0;
        var before = Desktop.Capture(Desktop.Bounds(Window));
        while (clock.Elapsed.TotalSeconds - changed < calm && clock.Elapsed.TotalSeconds < most)
        {
            Thread.Sleep(50);
            var now = Desktop.Capture(Desktop.Bounds(Window));
            if (now.Size != before.Size || Desktop.Differ(before, now)) changed = clock.Elapsed.TotalSeconds;
            before.Dispose();
            before = now;
        }
        before.Dispose();
    }

    // MARK: Finding things

    /// <summary>Menus are windows of their own, so all windows of the app are searched.</summary>
    private IEnumerable<AutomationElement> Windows => AutomationElement.RootElement
        .FindAll(TreeScope.Children, new PropertyCondition(AutomationElement.ProcessIdProperty, process.Id)).Cast<AutomationElement>();

    public AutomationElement? See(Func<AutomationElement, bool> fits, double seconds = 8)
    {
        var until = Stopwatch.StartNew();
        do
        {
            try
            {
                foreach (var window in Windows)
                    foreach (AutomationElement e in window.FindAll(TreeScope.Subtree, Condition.TrueCondition))
                        if (!e.Current.IsOffscreen && fits(e)) return e;
            }
            catch (Exception x) when (x is ElementNotAvailableException or System.Runtime.InteropServices.COMException or InvalidOperationException) { }
            Thread.Sleep(60);
        }
        while (until.Elapsed.TotalSeconds < seconds);
        return null;
    }

    private static bool Named(AutomationElement e, string name) => name.EndsWith('*') ? e.Current.Name.StartsWith(name[..^1]) : e.Current.Name == name;

    public AutomationElement? Find(string name, ControlType? type = null, double seconds = 8) => See(e => (type is null || e.Current.ControlType == type) && Named(e, name), seconds);

    public AutomationElement Get(string name, ControlType? type = null, double seconds = 8)
    {
        if (Find(name, type, seconds) is { } found) return found;
        using (var picture = Desktop.Capture(Desktop.Whole)) picture.Save(Path.Combine(Out, "failed.png"));     // while the window is still there
        throw new($"There is no “{name}” ({type?.ProgrammaticName ?? "anything"}) on the screen. There is: {string.Join(", ", Names().Take(60))}");
    }

    public IEnumerable<string> Names() => Windows.SelectMany(w => w.FindAll(TreeScope.Subtree, Condition.TrueCondition).Cast<AutomationElement>())
        .Where(e => !e.Current.IsOffscreen && e.Current.Name.Length > 0).Select(e => $"{e.Current.LocalizedControlType} “{e.Current.Name}”").Distinct();

    public bool Has(string name, double seconds = 8) => Find(name, null, seconds) is not null;

    public bool Gone(string name, double seconds = 6)
    {
        var clock = Stopwatch.StartNew();
        while (clock.Elapsed.TotalSeconds < seconds) { if (Find(name, null, 0) is null) return true; Thread.Sleep(80); }
        return false;
    }

    // MARK: Using them

    public static (double X, double Y) Middle(AutomationElement e)
    {
        var r = e.Current.BoundingRectangle;
        return (r.X + r.Width / 2, r.Y + r.Height / 2);
    }

    public void Click(string name, ControlType? type = null) { var (x, y) = Middle(Get(name, type)); Desktop.Click(x, y); Rest(0.35); }
    public void RightClick(string name, ControlType? type = null) { var (x, y) = Middle(Get(name, type)); Desktop.Click(x, y, right: true); Rest(0.5); }
    public void Hover(string name) { var (x, y) = Middle(Get(name)); Desktop.Point(x, y); Desktop.Point(x + 2, y); Rest(0.4); }
    public void Keys(params ushort[] keys) { Desktop.Keys(keys); Rest(0.3); }
    public void Letter(char c) { Desktop.Keys((ushort)char.ToUpperInvariant(c)); Rest(0.3); }
    public static void Rest(double seconds) => Thread.Sleep(TimeSpan.FromSeconds(seconds));

    /// <summary>What is in a text box.</summary>
    public string Text(string name) => ((ValuePattern)Get(name, ControlType.Edit).GetCurrentPattern(ValuePattern.Pattern)).Current.Value;

    public double Value(AutomationElement e) => ((RangeValuePattern)e.GetCurrentPattern(RangeValuePattern.Pattern)).Current.Value;

    public void Size(int width, int height, int x = 40, int y = 20) { Desktop.MoveWindow(Window, x, y, width, height, true); Rest(0.7); }

    /// <summary>A picture of the window as it really is on the screen.</summary>
    public void Shot(string name)
    {
        Desktop.Uncover();
        using var picture = Desktop.Capture(Desktop.Bounds(Window));
        picture.Save(Path.Combine(Out, $"{name}.png"), ImageFormat.Png);
    }

    public TimeSpan Work { get { process.Refresh(); return process.TotalProcessorTime; } }
    public long Memory { get { process.Refresh(); return process.WorkingSet64; } }
    public bool Running { get { process.Refresh(); return !process.HasExited; } }

    private bool asked;
    public void AskToClose() { asked = true; process.CloseMainWindow(); }

    public void Close()
    {
        if (Running) AskToClose();
        Check(process.WaitForExit(12000), "the app closes");
    }

    public void Dispose()
    {
        var early = !Running && !asked;
        if (Running) AskToClose();
        if (!process.WaitForExit(6000)) process.Kill();
        // A crash leaves a number that says what kind it was.
        else if (process.ExitCode != 0) Check(false, $"the app crashed, it ended with 0x{process.ExitCode:X8}");
        else if (early) Console.WriteLine("        The app had ended before it was asked to.");
        process.Dispose();
    }
}
