using Microsoft.UI.Dispatching;

namespace SimpleVideoEditor.Views;

/// <summary>
/// Follows the video while it plays, but only as often as something would look different. Every change makes Windows
/// draw the whole window again, which costs battery, and keeps it from putting the picture on the screen directly.
/// </summary>
public sealed class Follower
{
    // In seconds. Nobody sees the first, and steps smaller than the second go along with the screen, so they look smooth.
    private const double Rarely = 0.25, Smooth = 0.03;

    private readonly Editor editor = App.Editor;
    private readonly Func<double, double> next;
    private readonly DispatcherQueueTimer timer = DispatcherQueue.GetForCurrentThread().CreateTimer();
    private bool smooth;

    /// <param name="next">The moment of the video, after the given one, when something on the screen looks different.</param>
    public Follower(Func<double, double> next)
    {
        this.next = next;
        timer.IsRepeating = false;
        timer.Tick += (_, _) => Careful.Do(Follow);
    }

    /// <summary>Catches up, and works out when to do that again. Also called when playing begins or ends, and when there is more to see.</summary>
    public void Follow()
    {
        timer.Stop();
        if (editor.Head.Playing) editor.Tick();     // this can be where it stops
        var playing = editor.Head.Playing;
        var wait = playing ? Math.Min(Rarely, editor.Until(next(editor.Head.Time))) : Rarely;
        if (smooth != wait < Smooth)
        {
            smooth = !smooth;
            if (smooth) CompositionTarget.Rendering += Drawing; else CompositionTarget.Rendering -= Drawing;
        }
        if (!playing || smooth) return;
        timer.Interval = TimeSpan.FromSeconds(wait);
        timer.Start();
    }

    private void Drawing(object? sender, object e) => Follow();
}
