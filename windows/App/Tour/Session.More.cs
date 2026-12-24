using System.Diagnostics;

namespace SimpleVideoEditor.Tour;

// What only the tour does. Session.cs is shared with the test of the whole app.
internal sealed partial class Session
{
    /// <summary>Clicks something, and watches what moves in the window because of it.</summary>
    public void FilmClick(string name, string what, double seconds = 1.2)
    {
        var (x, y) = Middle(Get(what));
        Desktop.Click(x, y);
        Film(name, seconds, Desktop.Bounds(Window));
    }

    /// <summary>Presses a button without the mouse, wherever it is.</summary>
    public void Press(string name)
    {
        ((InvokePattern)Get(name, ControlType.Button).GetCurrentPattern(InvokePattern.Pattern)).Invoke();
        Rest(0.35);
    }

    /// <summary>Closes the app and tells how it ended. Zero is how it should be, and -1 means that it didn't.</summary>
    public int End()
    {
        AskToClose();
        return process.WaitForExit(12000) ? process.ExitCode : -1;
    }

    /// <summary>What Windows wrote down about programs that ended by a mistake.</summary>
    public static string Crashes(DateTime since)
    {
        Thread.Sleep(3000);     // it takes a moment
        using var log = new EventLog("Application");
        var found = new List<string>();
        for (var i = log.Entries.Count - 1; i >= 0 && log.Entries[i] is var entry && entry.TimeGenerated >= since; i--)
            if (entry.Message.Contains("simple_video_editor")) found.Add($"{entry.TimeGenerated:HH:mm:ss} {entry.Source}: {entry.Message[..Math.Min(1500, entry.Message.Length)]}");
        var left = Process.GetProcessesByName("simple_video_editor").Length;
        return $"        {left} of the app still running. {(found.Count == 0 ? "Windows noted no crash." : string.Join("\n", found))}";
    }

    /// <summary>What one of Windows' own tools says.</summary>
    public static string Ask(string tool, string what)
    {
        using var run = Process.Start(new ProcessStartInfo(tool, what) { RedirectStandardOutput = true, CreateNoWindow = true })!;
        var said = run.StandardOutput.ReadToEnd();
        run.WaitForExit();
        return said;
    }

    /// <summary>Lets the app stand still for so many seconds, as if the PC slept.</summary>
    public void Freeze(double seconds) => Desktop.Freeze(process.Handle, seconds);

    /// <summary>The memory the app has asked for, also what isn't in use right now.</summary>
    public long Private { get { process.Refresh(); return process.PrivateMemorySize64; } }

    /// <summary>What the app is busy with, see there.</summary>
    public string Busy(double seconds) => Tour.Busy.Look(process, seconds);

    /// <summary>What the app costs for some seconds, and what Windows needs meanwhile to put the windows on the screen, both in parts of one processor core.</summary>
    public string Cost(double seconds)
    {
        static TimeSpan Drawing()
        {
            try { return Process.GetProcessesByName("dwm").Aggregate(TimeSpan.Zero, (sum, p) => sum + p.TotalProcessorTime); }
            catch (System.ComponentModel.Win32Exception) { return TimeSpan.Zero; }      // it belongs to Windows
        }
        var (work, drawing, clock) = (Work, Drawing(), Stopwatch.StartNew());
        Rest(seconds);
        var time = clock.Elapsed;
        return $"{(Work - work) / time * 100:0.0} % of one processor core, and Windows' own drawing {(Drawing() - drawing) / time * 100:0} %";
    }

    /// <summary>How long it takes until the app's window can be seen, in milliseconds.</summary>
    public static Task<double> Appears(Process app, Stopwatch clock) => Task.Run(() =>
    {
        for (; clock.Elapsed.TotalSeconds < 15; Thread.Sleep(2))
        {
            app.Refresh();
            if (app.MainWindowHandle is not 0 and var window && !Desktop.Cloaked(window)) return clock.Elapsed.TotalMilliseconds;
        }
        return double.NaN;
    });

    /// <summary>Whether the window's own title becomes this.</summary>
    public bool Titled(string title, double seconds = 6)
    {
        for (var clock = Stopwatch.StartNew(); clock.Elapsed.TotalSeconds < seconds; Thread.Sleep(50)) if (Desktop.Title(Window) == title) return true;
        return false;
    }

    /// <summary>How many of these are on the screen, in every window of the app. Reading the tree can fail while a window changes, so that is tried again.</summary>
    public int Count(string name, ControlType type)
    {
        for (var until = Stopwatch.StartNew();;)
        {
            try
            {
                var n = 0;
                foreach (var window in Windows)
                    foreach (AutomationElement e in window.FindAll(TreeScope.Subtree, Condition.TrueCondition))
                        if (e.Current is { IsOffscreen: false } c && c.ControlType == type && c.Name == name) n++;
                return n;
            }
            catch (Exception x) when (x is ElementNotAvailableException or System.Runtime.InteropServices.COMException or InvalidOperationException)
            {
                if (until.Elapsed.TotalSeconds > 2) return 0;
                Thread.Sleep(60);
            }
        }
    }

    /// <summary>Whether a yellow button can really be seen. One that is fading away is still in the list of controls.</summary>
    public bool Yellow(string name)
    {
        if (Find(name, ControlType.Button, 0) is not { } button) return false;
        var r = button.Current.BoundingRectangle;
        using var spot = Desktop.Capture(new((int)r.X + 6, (int)(r.Y + r.Height / 2), 1, 1));
        var c = spot.GetPixel(0, 0);
        return c is { R: > 200, G: > 160, B: < 120 };
    }

    /// <summary>What has the keyboard.</summary>
    public static string Focused
    {
        get
        {
            try { var e = AutomationElement.FocusedElement; return $"{e.Current.LocalizedControlType} “{e.Current.Name}” ({e.Current.ClassName})"; }
            catch (Exception e) { return e.Message; }
        }
    }

    /// <summary>Someone who can't see the screen only knows a control by its name.</summary>
    public void CheckNames(string screen)
    {
        var nameless = Windows.SelectMany(w => w.FindAll(TreeScope.Subtree, Condition.TrueCondition).Cast<AutomationElement>())
            .Where(e => e.Current is { IsOffscreen: false, IsKeyboardFocusable: true, Name.Length: 0 } && e.Current.ControlType != ControlType.Window && e.Current.ControlType != ControlType.Pane)
            .Select(e => $"{e.Current.LocalizedControlType} {e.Current.ClassName} {e.Current.AutomationId} at {e.Current.BoundingRectangle}").ToList();
        Check(nameless.Count == 0, $"every control has a name: {screen}{string.Concat(nameless.Select(n => $"\n            {n}"))}");
        Audit(screen);
    }

    // MARK: Accessibility

    /// <summary>The screens that were looked at already. That takes seconds, and the dark theme has no rules of its own.</summary>
    private static readonly HashSet<string> audited = [];

    /// <summary>Lets Microsoft's own rules for people who can't see the screen look at the app. A scan that can't be done is only written down.</summary>
    public void Audit(string screen)
    {
        if (!audited.Add(screen)) return;
        var clock = Stopwatch.StartNew();
        try
        {
            var config = Axe.Windows.Automation.Config.Builder.ForProcessId(process.Id).WithOutputFileFormat(Axe.Windows.Automation.OutputFileFormat.None).WithDPIAwareness(new SameScale()).Build();
            var found = Axe.Windows.Automation.ScannerFactory.CreateScanner(config).Scan(null).WindowScanOutputs.SelectMany(w => w.Errors)
                .GroupBy(e => (Rule: $"{e.Rule.ID}", Kind: Said(e.Element, "ClassName"))).ToList();
            var report = $"Accessibility, {screen}: {(found.Count == 0 ? "nothing" : $"{found.Sum(f => f.Count())} mistakes")} found in {clock.Elapsed.TotalSeconds:0.0} s";
            foreach (var same in found)
            {
                report += $"\n          {same.Key.Rule}, {same.Count()} times: {same.First().Rule.Description}";
                foreach (var e in same.Take(3))
                    report += $"\n            {Said(e.Element, "LocalizedControlType")} “{Said(e.Element, "Name")}”, {same.Key.Kind} {Said(e.Element, "AutomationId")} at {Said(e.Element, "BoundingRectangle")}, in “{Said(e.Element.Parent, "Name")}”, {Said(e.Element.Parent, "ClassName")}";
            }
            Check(found.Count == 0, report);
        }
        catch (Exception e) { Console.WriteLine($"        Accessibility, {screen}: couldn't be tested after {clock.Elapsed.TotalSeconds:0.0} s. {e.GetType().Name}: {e.Message}"); }

        static string Said(Axe.Windows.Automation.ElementInfo? element, string what) => element?.Properties?.GetValueOrDefault(what)?.ReplaceLineEndings(" ") ?? "";
    }

    /// <summary>The tour knows the screen's scale already, and must not think that it is another one from now on.</summary>
    private sealed class SameScale : Axe.Windows.Automation.IDPIAwareness
    {
        public object Enable() => this;
        public void Restore(object dpiState) { }
    }
}
