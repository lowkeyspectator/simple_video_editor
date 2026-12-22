using System.Diagnostics;
using System.Runtime.InteropServices;

namespace SimpleVideoEditor.Tour;

/// <summary>An app that was installed from a package, such as the one for the Microsoft Store. The Start menu starts it by its id, and so does this.</summary>
internal static class Package
{
    [ComImport, Guid("2E941141-7F97-4756-BA1D-9DECDE894A3D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IStarter
    {
        [PreserveSig] int ActivateApplication([MarshalAs(UnmanagedType.LPWStr)] string id, [MarshalAs(UnmanagedType.LPWStr)] string? arguments, int options, out int process);
    }

    [ComImport, Guid("45BA127D-10A8-46EA-8AB7-56EA9078943C")] private class Starter { }

    /// <param name="id">Such as “Name_code!App”.</param>
    public static Process Start(string id)
    {
        Marshal.ThrowExceptionForHR(((IStarter)new Starter()).ActivateApplication(id, null, 0, out var process));
        var app = Process.GetProcessById(process);
        _ = app.SafeHandle;     // or its exit code can't be read later
        return app;
    }

    /// <summary>Where it keeps its settings. Windows gives every package a folder of its own for that.</summary>
    public static string Settings(string id) => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Packages", id[..id.IndexOf('!')], "LocalCache", "Local", "simple_video_editor");
}
