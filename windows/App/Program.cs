using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using Microsoft.UI.Dispatching;
using Microsoft.Windows.AppLifecycle;

namespace SimpleVideoEditor.Views;

public static class Program
{
    [STAThread]
    private static void Main()
    {
        App.Reached("the program");
        WinRT.ComWrappersSupport.InitializeComWrappers();
        if (HandOver()) return;
        App.Reached("no other copy");
        Application.Start(_ =>
        {
            SynchronizationContext.SetSynchronizationContext(new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread()));
            new App();
        });
    }

    private static Mutex? only;

    /// <summary>
    /// Two copies of the app would overwrite each other's list. A second one passes the video it was opened with to
    /// the first and brings that to the front.
    /// </summary>
    private static bool HandOver()
    {
        var home = App.Home.ToLowerInvariant().Replace('\\', '/');
        var first = AppInstance.FindOrRegisterForKey(home);
        if (first.IsCurrent)
        {
            // Windows only knows of copies that were started from the same place. This also sees one that was unpacked
            // somewhere else or comes from the Microsoft Store. No video can be passed to that one.
            only = new(false, $"simple_video_editor-{Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(home)))}", out var alone);
            if (alone) return false;
            foreach (var other in Process.GetProcessesByName("simple_video_editor"))
                using (other)
                    if (other.Id != Environment.ProcessId) Native.BringToFront(other.MainWindowHandle);
            return true;
        }
        var opened = AppInstance.GetCurrent().GetActivatedEventArgs();
        // Waiting right here would block the very thread the answer needs.
        Task.Run(() => first.RedirectActivationToAsync(opened).AsTask()).Wait(TimeSpan.FromSeconds(10));
        using var process = Process.GetProcessById((int)first.ProcessId);
        Native.BringToFront(process.MainWindowHandle);
        return true;
    }
}
