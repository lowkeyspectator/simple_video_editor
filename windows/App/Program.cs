using System.Diagnostics;
using Microsoft.UI.Dispatching;
using Microsoft.Windows.AppLifecycle;

namespace SimpleVideoEditor.Views;

public static class Program
{
    [STAThread]
    private static void Main()
    {
        WinRT.ComWrappersSupport.InitializeComWrappers();
        if (HandOver()) return;
        Application.Start(_ =>
        {
            SynchronizationContext.SetSynchronizationContext(new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread()));
            _ = new App();
        });
    }

    /// <summary>
    /// Two copies of the app would overwrite each other's list. A second one passes the video it was opened with to
    /// the first and brings that to the front.
    /// </summary>
    private static bool HandOver()
    {
        var first = AppInstance.FindOrRegisterForKey(App.Home.ToLowerInvariant().Replace('\\', '/'));
        if (first.IsCurrent) return false;
        var opened = AppInstance.GetCurrent().GetActivatedEventArgs();
        // Waiting right here would block the very thread the answer needs.
        Task.Run(() => first.RedirectActivationToAsync(opened).AsTask()).Wait(TimeSpan.FromSeconds(10));
        using var process = Process.GetProcessById((int)first.ProcessId);
        Native.BringToFront(process.MainWindowHandle);
        return true;
    }
}
