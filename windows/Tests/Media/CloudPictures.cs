using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using Microsoft.Win32;
using Windows.Win32.Graphics.Gdi;

namespace SimpleVideoEditor.Media.Tests;

/// <summary>
/// Gives Windows pictures of files that are only in the cloud, as OneDrive's own program does. Windows asks for one when
/// somebody wants to see such a file. Here it is always the same picture, with a number in it like those of the test videos.
/// </summary>
[GeneratedComClass]
internal sealed unsafe partial class CloudPictures : IPictureFactory, IPictureItem, IPictureSource, IDisposable
{
    public const int Number = 0b1011_0011_1100_0101;
    private static readonly Guid me = new("5b8a2f0c-3d7e-4c61-9b52-0f6e2a7d4c19");

    private readonly nint self;
    private readonly uint cookie;
    /// <summary>How often Windows wanted a picture.</summary>
    public int Asked => asked;
    private int asked;

    public CloudPictures()
    {
        self = new StrategyBasedComWrappers().GetOrCreateComInterfaceForObject(this, CreateComInterfaceFlags.None);
        var id = me;
        uint made;
        Marshal.ThrowExceptionForHR(CoRegisterClassObject(&id, self, 4, 1, &made));     // for other programs, too, and as often as they like
        cookie = made;
    }

    /// <summary>Tells Windows that this program has the pictures for a folder.</summary>
    /// <param name="root">The folder's name in Windows' list of clouds.</param>
    /// <returns>What Windows knows about the folder.</returns>
    public static string Serve(string root)
    {
        using var key = Registry.LocalMachine.OpenSubKey($@"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\SyncRootManager\{root}", writable: true)
            ?? throw new NotHere("Windows didn't put the folder on its list.");
        key.SetValue("ThumbnailProvider", me.ToString("B"));
        return string.Join(", ", key.GetValueNames().Select(name => $"{name}={key.GetValue(name)}"));
    }

    public void Dispose()
    {
        CoRevokeClassObject(cookie);
        Marshal.Release(self);
    }

    public int CreateInstance(nint outer, in Guid kind, out nint made) => Marshal.QueryInterface(self, in kind, out made);
    public int LockServer(int on) => 0;
    public int Initialize(nint item, uint mode) => 0;

    public int GetThumbnail(uint side, out nint bitmap, out int alpha)
    {
        Interlocked.Increment(ref asked);
        int width = (int)side, height = width * 9 / 16;
        var layout = new BITMAPINFO();
        layout.bmiHeader = new() { biSize = (uint)sizeof(BITMAPINFOHEADER), biWidth = width, biHeight = -height, biPlanes = 1, biBitCount = 32 };
        uint* pixels;
        (bitmap, alpha) = (CreateDIBSection(0, &layout, 0, &pixels, 0, 0), 1);      // 1: nothing shines through
        if (bitmap == 0) return unchecked((int)0x80004005);
        for (var i = 0; i < width * height; i++) pixels[i] = i / width < height / 4 && (Number >> 15 - i % width * 16 / width & 1) == 0 ? 0xFF101010 : 0xFFF0F0F0;
        return 0;
    }

    [DllImport("ole32.dll")] private static extern int CoRegisterClassObject(Guid* id, nint factory, uint where, uint how, uint* cookie);
    [DllImport("ole32.dll")] private static extern int CoRevokeClassObject(uint cookie);
    [DllImport("gdi32.dll")] private static extern nint CreateDIBSection(nint screen, BITMAPINFO* layout, uint usage, uint** pixels, nint section, uint offset);
}

// The three sides of it that Windows talks to. Its own names for them are IClassFactory, IInitializeWithItem and IThumbnailProvider.

[GeneratedComInterface, Guid("00000001-0000-0000-c000-000000000046")]
internal partial interface IPictureFactory
{
    [PreserveSig] int CreateInstance(nint outer, in Guid kind, out nint made);
    [PreserveSig] int LockServer(int on);
}

[GeneratedComInterface, Guid("7f73be3f-fb79-493c-a6c7-7ee14e245841")]
internal partial interface IPictureItem
{
    [PreserveSig] int Initialize(nint item, uint mode);
}

[GeneratedComInterface, Guid("e357fccd-a995-4576-b01f-234630154e96")]
internal partial interface IPictureSource
{
    [PreserveSig] int GetThumbnail(uint side, out nint bitmap, out int alpha);
}
