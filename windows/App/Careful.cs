using Microsoft.UI.Dispatching;

namespace SimpleVideoEditor.Views;

/// <summary>
/// Looks after everything on the window's thread that isn't an event of XAML: timers, events of the window, what was put
/// off, and the rest of methods that waited. WinUI never hears of a mistake in one of those. It would end the app at
/// once and without a word, and a running export with it.
/// </summary>
internal sealed class Careful(DispatcherQueue queue) : SynchronizationContext
{
    public static void Do(Action what)
    {
        try { what(); }
        catch (Exception e) { App.Note(e); }
    }

    /// <summary>Does something once the window's thread is done with what it is at.</summary>
    public static void Later(Action what, DispatcherQueuePriority priority = DispatcherQueuePriority.Normal) =>
        App.Window?.DispatcherQueue.TryEnqueue(priority, () => Do(what));

    // Methods that wait come back this way.
    public override void Post(SendOrPostCallback what, object? with) => queue.TryEnqueue(() => Do(() => what(with)));
    public override void Send(SendOrPostCallback what, object? with) => throw new NotSupportedException();
    public override SynchronizationContext CreateCopy() => new Careful(queue);
}
