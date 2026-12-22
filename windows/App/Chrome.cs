using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml.Automation.Peers;
using Windows.Foundation;

namespace SimpleVideoEditor.Views;

/// <summary>
/// Decides when the controls over a playing video may go away. The pointer only moves a deadline, so it costs
/// nothing however fast it moves.
/// </summary>
public sealed class Chrome
{
    private static readonly TimeSpan patience = TimeSpan.FromSeconds(2.6);
    private readonly HashSet<object> holding = [];
    private readonly DispatcherQueueTimer timer = DispatcherQueue.GetForCurrentThread().CreateTimer();
    private long until;
    private Point? pointer;
    private bool keyboard;

    public bool Idle { get; private set; }
    public event Action? Changed;

    public Chrome()
    {
        timer.IsRepeating = false;
        timer.Tick += (_, _) => Careful.Do(Due);
    }

    private void Due()
    {
        var left = until - Environment.TickCount64;
        if (left > 0) { timer.Interval = TimeSpan.FromMilliseconds(left); timer.Start(); }
        // Narrator reads what is on screen, so nothing may vanish while it runs.
        else if (holding.Count == 0 && !keyboard && !AutomationPeer.ListenerExists(AutomationEvents.AutomationFocusChanged)) Set(true);
    }

    private void Set(bool idle)
    {
        if (Idle == idle) return;
        Idle = idle;
        Changed?.Invoke();
    }

    /// <summary>Hiding the controls makes Windows report a resting pointer again. Only real movement brings them back.</summary>
    public void Moved(Point point)
    {
        if (pointer is { } p && Math.Abs(p.X - point.X) < 1 && Math.Abs(p.Y - point.Y) < 1) return;
        pointer = point;
        Reveal();
    }

    public void Reveal()
    {
        until = Environment.TickCount64 + (long)patience.TotalMilliseconds;
        Set(false);
        if (timer.IsRunning) return;
        timer.Interval = patience;
        timer.Start();
    }

    /// <summary>The pointer is on a control, or a menu is open.</summary>
    public void Hold(object what, bool on)
    {
        if (on ? holding.Add(what) : holding.Remove(what)) Reveal();
    }

    /// <summary>Someone who moves through the controls with the keyboard needs to see them, until the mouse is used again.</summary>
    public bool Keyboard { set { keyboard = value; Reveal(); } }

    /// <summary>A tap on the picture shows the controls, or puts them away.</summary>
    public void Toggle()
    {
        keyboard = false;
        if (Idle) Reveal(); else Set(true);
    }
}
