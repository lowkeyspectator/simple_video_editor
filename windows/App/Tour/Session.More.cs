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
    }
}
