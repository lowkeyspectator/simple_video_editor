using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using Microsoft.UI.Input;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;
using Windows.System;
using Windows.UI.Core;

namespace SimpleVideoEditor.Views;

/// <summary>The few things only Windows itself can do.</summary>
internal static partial class Native
{
    public static bool Down(VirtualKey key) => InputKeyboardSource.GetKeyStateForCurrentThread(key).HasFlag(CoreVirtualKeyStates.Down);

    [LibraryImport("user32")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool SetForegroundWindow(nint window);
    [LibraryImport("user32")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool ShowWindow(nint window, int how);
    [LibraryImport("user32")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool IsIconic(nint window);
    [LibraryImport("user32")] private static partial int ShowCursor([MarshalAs(UnmanagedType.Bool)] bool show);
    [LibraryImport("user32")] public static partial uint GetDpiForWindow(nint window);

    public static void BringToFront(nint window)
    {
        if (window == 0) return;
        if (IsIconic(window)) ShowWindow(window, 9);
        SetForegroundWindow(window);
    }

    [LibraryImport("user32")] [return: MarshalAs(UnmanagedType.Bool)] private static unsafe partial bool GetWindowPlacement(nint window, int* place);
    /// <summary>Whether a window is maximised, or will be again when it comes back from the taskbar.</summary>
    public static unsafe bool Maximised(nint window)
    {
        // Its own size in bytes, notes, how the window is shown, and eight numbers about where.
        var place = stackalloc int[11];
        place[0] = 44;
        return GetWindowPlacement(window, place) && (place[2] == 3 || place[2] == 2 && (place[1] & 2) != 0);
    }

    [LibraryImport("kernel32")] private static partial nint GetCurrentProcess();
    [LibraryImport("kernel32")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool TerminateProcess(nint process, uint code);
    /// <summary>Ends the app at once, without asking any part of it. Whatever matters has to be saved by now.</summary>
    public static void End() => TerminateProcess(GetCurrentProcess(), 0);
    public static void Hide(nint window) => ShowWindow(window, 0);

    [LibraryImport("kernel32")] private static unsafe partial int GetCurrentPackageFullName(ref uint length, char* name);
    /// <summary>Whether the app was installed as a package, as the Microsoft Store does it.</summary>
    public static unsafe bool Packaged { get { uint length = 0; return GetCurrentPackageFullName(ref length, null) != 15700; } }

    [LibraryImport("dwmapi")] private static partial int DwmSetWindowAttribute(nint window, int what, in int value, int size);
    /// <summary>A cloaked window is there in every way, only nobody can see it.</summary>
    public static void Cloak(nint window, bool on) => DwmSetWindowAttribute(window, 13, on ? 1 : 0, sizeof(int));

    [LibraryImport("comctl32")] [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool SetWindowSubclass(nint window, delegate* unmanaged<nint, uint, nint, nint, nuint, nuint, nint> run, nuint id, nuint data);
    [LibraryImport("comctl32")] private static partial nint DefSubclassProc(nint window, uint message, nint w, nint l);

    [LibraryImport("user32", StringMarshalling = StringMarshalling.Utf16)] private static partial nint FindWindowExW(nint parent, nint after, string kind, string? title);

    private static bool filling;
    /// <summary>
    /// Right before the window fills the screen, or stops doing so. WinUI leaves the topmost line free for the window's
    /// frame, even where there is none (issue 12138 of microsoft-ui-xaml), so it is given to its own window inside ours.
    /// </summary>
    public static unsafe void FillScreen(nint window, bool on)
    {
        filling = on;
        SetWindowSubclass(FindWindowExW(window, 0, "Microsoft.UI.Content.DesktopChildSiteBridge", null), &Place, 1, 0);        // more than once is the same as once
    }

    [UnmanagedCallersOnly]
    private static unsafe nint Place(nint window, uint message, nint w, nint l, nuint id, nuint data)
    {
        if (message == 0x46 && filling)     // WM_WINDOWPOSCHANGING, with two handles before the numbers
        {
            var place = (int*)(l + 2 * sizeof(nint));       // x, y, width, height, and what stays as it is
            if (place[1] > 0 && (place[4] & 3) == 0) { place[3] += place[1]; place[1] = 0; }
        }
        return DefSubclassProc(window, message, w, l);
    }

    [LibraryImport("user32", StringMarshalling = StringMarshalling.Utf16)] [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ShutdownBlockReasonCreate(nint window, string reason);
    [LibraryImport("user32")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool ShutdownBlockReasonDestroy(nint window);

    private static bool holding;
    /// <summary>
    /// So that shutting down, restarting or signing out can't throw away an export without a word: Windows names the app
    /// and the reason, and lets the person decide. Only for the thread that made the window.
    /// </summary>
    public static unsafe void HoldShutdown(nint window, bool on)
    {
        holding = on;
        SetWindowSubclass(window, &EndSession, 2, 0);
        if (on) ShutdownBlockReasonCreate(window, "Exporting a video");
        else ShutdownBlockReasonDestroy(window);
    }

    [UnmanagedCallersOnly]
    private static nint EndSession(nint window, uint message, nint w, nint l, nuint id, nuint data)
    {
        // WM_QUERYENDSESSION. When it is critical (0x40000000), Windows won't wait for anybody.
        if (message == 0x11 && holding && (l & 0x40000000) == 0) return 0;
        return DefSubclassProc(window, message, w, l);
    }

    private static bool hidden;
    /// <summary>Hides the pointer over our own window while a video plays undisturbed.</summary>
    public static void HidePointer(bool hide)
    {
        if (hidden == hide) return;
        hidden = hide;
        ShowCursor(!hide);
    }

    public static void ShowInExplorer(string file) => Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{file}\"") { UseShellExecute = false })?.Dispose();

    public static void OpenFile(string file) => Process.Start(new ProcessStartInfo(file) { UseShellExecute = true })?.Dispose();

    // MARK: Sharing

    private static string? shared;
    private static DataTransferManager? sharing;

    /// <summary>Windows' own share window, for sending the finished video to an app or a nearby device.</summary>
    public static void Share(nint window, string file)
    {
        shared = file;
        if (sharing is null)
        {
            sharing = DataTransferManagerInterop.GetForWindow(window);
            sharing.DataRequested += async (_, e) =>
            {
                var wait = e.Request.GetDeferral();
                try
                {
                    e.Request.Data.Properties.Title = Path.GetFileName(shared);
                    e.Request.Data.SetStorageItems(new IStorageItem[] { await StorageFile.GetFileFromPathAsync(shared) });
                }
                catch (Exception x) { e.Request.FailWithDisplayText(x.Message); }
                finally { wait.Complete(); }
            };
        }
        DataTransferManagerInterop.ShowShareUIForWindow(window);
    }

    // MARK: Progress on the taskbar button

    [GeneratedComInterface, Guid("ea1afb91-9e28-4b86-90e9-9e9f8a5eefaf")]
    internal partial interface ITaskbar
    {
        void HrInit();
        void AddTab(nint window);
        void DeleteTab(nint window);
        void ActivateTab(nint window);
        void SetActiveAlt(nint window);
        void MarkFullscreenWindow(nint window, [MarshalAs(UnmanagedType.Bool)] bool full);
        void SetProgressValue(nint window, ulong done, ulong total);
        void SetProgressState(nint window, int state);
    }

    [LibraryImport("ole32")]
    private static partial int CoCreateInstance(in Guid type, nint outer, uint context, in Guid part, out ITaskbar made);

    private static ITaskbar? taskbar;

    /// <summary>Null takes the progress away again.</summary>
    public static void Progress(nint window, double? done)
    {
        if (taskbar is null)
        {
            if (done is null) return;
            if (CoCreateInstance(new("56fdf344-fd6d-11d0-958a-006097c9a090"), 0, 1, new("ea1afb91-9e28-4b86-90e9-9e9f8a5eefaf"), out var made) < 0) return;
            made.HrInit();
            taskbar = made;
        }
        taskbar.SetProgressState(window, done is null ? 0 : 2);
        if (done is { } d) taskbar.SetProgressValue(window, (ulong)(Math.Clamp(d, 0, 1) * 1000), 1000);
    }

    // MARK: Calling the person back

    [LibraryImport("user32")] private static partial nint GetForegroundWindow();

    [StructLayout(LayoutKind.Sequential)]
    private struct FlashInfo
    {
        public uint Size;
        public nint Window;
        public uint Flags;
        public uint Count;
        public uint Timeout;
    }

    [LibraryImport("user32")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool FlashWindowEx(in FlashInfo info);

    /// <summary>Blinks the taskbar button until the person comes back. Nothing happens when this window is already the one in front.</summary>
    public static unsafe void CallBack(nint window)
    {
        if (window == 0 || GetForegroundWindow() == window) return;
        // 2 | 12 is the taskbar button, a few times, then left lit until the window is in front. Windows' own programs pass 3.
        var info = new FlashInfo { Size = (uint)sizeof(FlashInfo), Window = window, Flags = 2 | 12, Count = 3 };
        FlashWindowEx(in info);
    }

    // MARK: The film

    /// <summary>Lets an element show what the player draws, which goes straight to the screen without XAML in between.</summary>
    /// <param name="chain">The player's swap chain, or 0.</param>
    public static unsafe void Show(SwapChainPanel element, nint chain)
    {
        var panel = WinRT.MarshalInspectable<object>.FromManaged(element);
        try
        {
            var id = new Guid("63aad0b8-7c24-40ff-85a8-640d944cc325");      // ISwapChainPanelNative
            Marshal.ThrowExceptionForHR(Marshal.QueryInterface(panel, in id, out var native));
            // Its only function of its own, SetSwapChain, comes after the three that every such object has.
            var result = ((delegate* unmanaged[Stdcall]<nint, nint, int>)(*(void***)native)[3])(native, chain);
            Marshal.Release(native);
            Marshal.ThrowExceptionForHR(result);
        }
        finally { WinRT.MarshalInspectable<object>.DisposeAbi(panel); }
    }
}
