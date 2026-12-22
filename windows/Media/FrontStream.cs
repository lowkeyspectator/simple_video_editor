using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using SimpleVideoEditor.Mp4;
using Windows.Win32;
using Windows.Win32.Media.MediaFoundation;
using Windows.Win32.System.Com;

namespace SimpleVideoEditor.Media;

/// <summary>
/// Shows Windows a file with another index in front of it, as if both were one file. Windows holds on to this like to
/// any of its own objects, and the file is closed as soon as it lets go.
/// </summary>
internal sealed unsafe class FrontStream
{
    /// <summary>Those of the videos used last. The one for three hours at 60 pictures a second takes 13 MB.</summary>
    private static readonly Remembered<byte[]> fronts = new(file => Front.Of(file, Lines.Pictures, Lines.Others), f => f.Length, 40_000_000);
    /// <summary>From how many lines on a list is long enough to be worth it.</summary>
    internal static (int Pictures, int Others) Lines = (1000, 10_000);
    internal static void Forget() => fronts.Clear();

    private readonly byte[] front;
    private readonly SafeFileHandle file;
    private readonly long length;
    private readonly Lock turn = new();
    private long place;
    private int holders = 1;

    /// <summary>What Windows sees of it. Like everything it can call, that begins with a list of functions.</summary>
    private struct Face { public void** Functions; public nint Self; }

    /// <summary>Reads the pictures of a video, and nothing else. Throws when there is no other index, or Windows can't use it.</summary>
    public static Com<IMFSourceReader> Reader(string file, Com<IMFAttributes> options)
    {
        using var stream = Open(file);
        IMFByteStream* made;
        PInvoke.MFCreateMFByteStreamOnStream(stream, &made).ThrowOnFailure();
        using var bytes = new Com<IMFByteStream>(made);
        IMFSourceReader* reader;
        PInvoke.MFCreateSourceReaderFromByteStream(bytes, options, &reader).ThrowOnFailure();
        return new(reader);
    }

    /// <summary>Whether there is another index for a file. False when it can't be made.</summary>
    public static bool Helps(string file)
    {
        try { return Movie.Knows(file) && fronts.Of(file) is not null; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or IndexOutOfRangeException or ArgumentException or OverflowException or OutOfMemoryException) { return false; }
    }

    private static Com<IStream> Open(string path)
    {
        if (!Movie.Knows(path) || fronts.Of(path) is not { } front) throw new InvalidDataException("There is no other index for this video.");
        var self = new FrontStream(path, front);
        var face = (Face*)NativeMemory.Alloc((nuint)sizeof(Face));
        *face = new() { Functions = functions, Self = GCHandle.ToIntPtr(GCHandle.Alloc(self)) };
        return new((IStream*)face);
    }

    private FrontStream(string path, byte[] front)
    {
        file = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        (this.front, length) = (front, front.Length + RandomAccess.GetLength(file));
    }

    private static FrontStream Of(Face* face) => (FrontStream)GCHandle.FromIntPtr(face->Self).Target!;

    // MARK: What Windows calls. Nothing may be thrown at it.

    private const int Fine = 0, Less = 1, NoSuchSide = unchecked((int)0x80004002), Never = unchecked((int)0x80004001), Unreadable = unchecked((int)0x8003001E), NoSuchPlace = unchecked((int)0x80030001);
    private static readonly Guid[] sides = [new("00000000-0000-0000-C000-000000000046"), new("0C733A30-2A1C-11CE-ADE5-00AA0044773D"), new("0000000C-0000-0000-C000-000000000046")];
    private static readonly void** functions = Functions();

    /// <summary>In the order in which Windows declares them for an IStream.</summary>
    private static void** Functions()
    {
        var all = (void**)NativeMemory.Alloc(14, (nuint)sizeof(void*));
        all[0] = (delegate* unmanaged<Face*, Guid*, void**, int>)&QueryInterface;
        all[1] = (delegate* unmanaged<Face*, uint>)&AddRef;
        all[2] = (delegate* unmanaged<Face*, uint>)&Release;
        all[3] = (delegate* unmanaged<Face*, byte*, uint, uint*, int>)&Read;
        all[4] = (delegate* unmanaged<Face*, byte*, uint, uint*, int>)&Write;
        all[5] = (delegate* unmanaged<Face*, long, uint, long*, int>)&Seek;
        all[6] = (delegate* unmanaged<Face*, long, int>)&SetSize;
        all[7] = (delegate* unmanaged<Face*, void*, long, long*, long*, int>)&CopyTo;
        all[8] = (delegate* unmanaged<Face*, uint, int>)&Commit;
        all[9] = (delegate* unmanaged<Face*, int>)&Revert;
        all[10] = (delegate* unmanaged<Face*, long, long, uint, int>)&LockRegion;
        all[11] = (delegate* unmanaged<Face*, long, long, uint, int>)&LockRegion;
        all[12] = (delegate* unmanaged<Face*, byte*, uint, int>)&Stat;
        all[13] = (delegate* unmanaged<Face*, void**, int>)&Clone;
        return all;
    }

    [UnmanagedCallersOnly]
    private static int QueryInterface(Face* face, Guid* side, void** found)
    {
        *found = null;
        if (!sides.AsSpan().Contains(*side)) return NoSuchSide;
        Interlocked.Increment(ref Of(face).holders);
        *found = face;
        return Fine;
    }

    [UnmanagedCallersOnly]
    private static uint AddRef(Face* face) => (uint)Interlocked.Increment(ref Of(face).holders);

    [UnmanagedCallersOnly]
    private static uint Release(Face* face)
    {
        var self = Of(face);
        var left = Interlocked.Decrement(ref self.holders);
        if (left > 0) return (uint)left;
        self.file.Dispose();
        GCHandle.FromIntPtr(face->Self).Free();
        NativeMemory.Free(face);
        return 0;
    }

    [UnmanagedCallersOnly]
    private static int Read(Face* face, byte* to, uint count, uint* read)
    {
        var self = Of(face);
        var got = 0;
        try
        {
            lock (self.turn)
            {
                var room = new Span<byte>(to, (int)Math.Min(count, int.MaxValue));
                if (self.place < self.front.Length)
                {
                    got = Math.Min(room.Length, self.front.Length - (int)self.place);
                    self.front.AsSpan((int)self.place, got).CopyTo(room);
                }
                for (int n; got < room.Length && (n = RandomAccess.Read(self.file, room[got..], self.place + got - self.front.Length)) > 0;) got += n;
                self.place += got;
            }
        }
        catch (Exception) { return Unreadable; }
        if (read is not null) *read = (uint)got;
        return got == count ? Fine : Less;
    }

    [UnmanagedCallersOnly]
    private static int Seek(Face* face, long by, uint from, long* now)
    {
        var self = Of(face);
        lock (self.turn)
        {
            var to = by + from switch { 0 => 0, 1 => self.place, _ => self.length };
            if (to < 0) return NoSuchPlace;
            self.place = to;
            if (now is not null) *now = to;
            return Fine;
        }
    }

    [UnmanagedCallersOnly]
    private static int Stat(Face* face, byte* about, uint flags)
    {
        // A STATSTG: no name, 2 for a stream, and its length. The rest stays empty.
        new Span<byte>(about, 80).Clear();
        *(uint*)(about + 8) = 2;
        *(long*)(about + 16) = Of(face).length;
        return Fine;
    }

    [UnmanagedCallersOnly]
    private static int Write(Face* face, byte* from, uint count, uint* written) => Never;
    [UnmanagedCallersOnly]
    private static int SetSize(Face* face, long size) => Never;
    [UnmanagedCallersOnly]
    private static int CopyTo(Face* face, void* other, long count, long* read, long* written) => Never;
    [UnmanagedCallersOnly]
    private static int Commit(Face* face, uint flags) => Fine;
    [UnmanagedCallersOnly]
    private static int Revert(Face* face) => Never;
    [UnmanagedCallersOnly]
    private static int LockRegion(Face* face, long from, long count, uint kind) => Never;
    [UnmanagedCallersOnly]
    private static int Clone(Face* face, void** made) => Never;
}

/// <summary>Remembers what was found out about the files that were used last, for as long as nobody changes them.</summary>
/// <param name="find">Finds it out. Null is worth remembering, too.</param>
/// <param name="size">How many bytes one takes.</param>
/// <param name="most">How many bytes all of them may take.</param>
internal sealed class Remembered<T>(Func<string, T?> find, Func<T, long> size, long most) where T : class
{
    // The one that was used last comes last.
    private readonly List<((string File, long Bytes, DateTime Modified) Key, Lazy<T?> What)> known = [];

    public T? Of(string file)
    {
        var now = new FileInfo(file);
        var key = (file, now.Exists ? now.Length : 0, now.Exists ? now.LastWriteTimeUtc : default);
        Lazy<T?> what;
        lock (known)
        {
            var i = known.FindIndex(k => k.Key == key);
            what = i < 0 ? new(() => find(file)) : known[i].What;
            known.RemoveAll(k => k.Key.File == file);
            known.Add((key, what));
        }
        try
        {
            var found = what.Value;
            lock (known) while (known.Count > 1 && known.Sum(k => k.What is { IsValueCreated: true, Value: { } v } ? size(v) + 1000 : 1000) > most) known.RemoveAt(0);
            return found;
        }
        catch
        {
            lock (known) known.RemoveAll(k => k.What == what);
            throw;
        }
    }

    public void Clear() { lock (known) known.Clear(); }
}
