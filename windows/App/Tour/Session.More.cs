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

    /// <summary>Whether the window's own title becomes this.</summary>
    public bool Titled(string title, double seconds = 6)
    {
        for (var clock = Stopwatch.StartNew(); clock.Elapsed.TotalSeconds < seconds; Thread.Sleep(50)) if (Desktop.Title(Window) == title) return true;
        return false;
    }

    /// <summary>Whether a yellow button can really be seen. Those that have faded away are still in the list of controls.</summary>
    public bool Yellow(string name)
    {
        var r = Get(name, ControlType.Button).Current.BoundingRectangle;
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
