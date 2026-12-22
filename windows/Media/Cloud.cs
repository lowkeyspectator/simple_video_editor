using System.ComponentModel;
using System.Runtime.InteropServices;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Storage.CloudFilters;
using Windows.Win32.Storage.FileSystem;

namespace SimpleVideoEditor.Media;

/// <summary>
/// Videos that are only in the cloud, such as OneDrive's. They look like any other file, but Windows downloads the whole
/// of one as soon as somebody reads anything in it.
/// </summary>
internal static unsafe class Cloud
{
    // Reading it downloads it. Only Windows itself can say this about a file, so it is always true.
    private const FileAttributes OnRead = (FileAttributes)0x400000;
    // Opening it downloads it. In some places the same number means something harmless.
    private const FileAttributes OnOpen = (FileAttributes)0x40000;

    /// <summary>Whether a file, or a part of it, is only in the cloud.</summary>
    public static bool Away(FileInfo file)
    {
        try
        {
            if (!file.Exists) return false;
            var what = file.Attributes;
            // The other two can be left over from long ago, or mean something else. Then all of the file is here.
            return what.HasFlag(OnRead) || (what & (OnOpen | FileAttributes.Offline)) != 0 && Stored(file.FullName) < file.Length;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>How many bytes of a file are on the disk itself. Null when nobody can tell.</summary>
    public static long? Stored(string file)
    {
        uint low, high;
        fixed (char* path = file) low = PInvoke.GetCompressedFileSize(path, &high);
        return low == uint.MaxValue && Marshal.GetLastPInvokeError() != 0 ? null : (long)high << 32 | low;
    }

    // What Windows says when the cloud can't deliver, or isn't allowed to.
    private const uint Stopped = 398, Forbidden = 395, Full = 112;
    private static readonly uint[] refusals = [Stopped, Forbidden, Full, 362, 386, 388, 389, 393, 404, 426, 475];

    /// <summary>Downloads a file, and comes back when all of it is here.</summary>
    public static void Fetch(string file, IProgress<double>? progress, CancellationToken cancel)
    {
        var error = Ask(file, progress, cancel);
        // Some companies keep old files elsewhere, with programs that only notice when somebody reads.
        if (error != 0 && !cancel.IsCancellationRequested && !refusals.Contains(error)) error = Read(file, progress, cancel);
        cancel.ThrowIfCancellationRequested();
        if (error is 0 or 2 or 3) return;       // whoever opens a file that is gone will say so
        // Windows shows a message about downloads, too, and somebody stopped this one there.
        if (error == Stopped) throw new OperationCanceledException();
        var title = new ClipName(file).Title;
        throw new EditorException(error switch
        {
            Forbidden => $"“{title}” is only in the cloud, and Windows doesn't let this app download it. In Settings, search for “automatic file downloads” and allow it again.",
            Full => $"“{title}” is only in the cloud, and there isn't enough free disk space to download it.",
            _ => $"“{title}” is only in the cloud, and can't be downloaded right now. Make sure that you are online and that OneDrive, or whichever app it comes from, is running. ({new Win32Exception((int)error).Message.TrimEnd('.')})",
        });
    }

    /// <summary>Asks Windows for all of a file. Returns 0 when it is here, and otherwise why not.</summary>
    private static uint Ask(string file, IProgress<double>? progress, CancellationToken cancel)
    {
        const uint reading = 0x80000000;
        HANDLE handle;
        fixed (char* path = file)
            handle = PInvoke.CreateFile(path, reading, FILE_SHARE_MODE.FILE_SHARE_READ | FILE_SHARE_MODE.FILE_SHARE_WRITE | FILE_SHARE_MODE.FILE_SHARE_DELETE, null,
                FILE_CREATION_DISPOSITION.OPEN_EXISTING, FILE_FLAGS_AND_ATTRIBUTES.FILE_FLAG_OVERLAPPED, default);
        if ((nint)handle == -1) return (uint)Marshal.GetLastPInvokeError();
        try
        {
            using var done = new ManualResetEvent(false);
            var waiting = new NativeOverlapped { EventHandle = done.SafeWaitHandle.DangerousGetHandle() };
            var error = Code(PInvoke.CfHydratePlaceholder(handle, 0, -1, CF_HYDRATE_FLAGS.CF_HYDRATE_FLAG_NONE, &waiting));
            if (error != 997) return error;     // it isn't on its way
            var length = Math.Max(1, new FileInfo(file).Length);
            while (WaitHandle.WaitAny([done, cancel.WaitHandle], 250) == WaitHandle.WaitTimeout)
                if (Stored(file) is { } here) progress?.Report(Math.Min(1, (double)here / length));
            if (cancel.IsCancellationRequested) PInvoke.CancelIoEx(handle, &waiting);
            uint size;
            return PInvoke.GetOverlappedResult(handle, &waiting, &size, true) ? 0 : (uint)Marshal.GetLastPInvokeError();
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException) { return 50; }      // not supported
        finally { PInvoke.CloseHandle(handle); }
    }

    /// <summary>The number that Windows wraps up in its answer.</summary>
    private static uint Code(HRESULT result) => result.Succeeded ? 0 : (uint)result.Value & 0xFFFF;

    private static uint Read(string file, IProgress<double>? progress, CancellationToken cancel)
    {
        try
        {
            using var from = File.OpenHandle(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, FileOptions.Asynchronous | FileOptions.SequentialScan);
            var buffer = GC.AllocateUninitializedArray<byte>(1 << 20);
            long length = RandomAccess.GetLength(from), told = 0;
            for (long at = 0; at < length;)
            {
                var n = RandomAccess.ReadAsync(from, buffer, at, cancel).AsTask().GetAwaiter().GetResult();
                if (n == 0) break;
                at += n;
                if (Environment.TickCount64 - told < 250) continue;
                told = Environment.TickCount64;
                progress?.Report((double)at / length);
            }
            return 0;
        }
        catch (OperationCanceledException) { return Stopped; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return (uint)e.HResult & 0xFFFF; }
    }
}
