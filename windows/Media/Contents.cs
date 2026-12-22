using System.Buffers.Binary;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace SimpleVideoEditor.Media;

/// <summary>
/// An MP4 file's table of contents says where in the file each picture and sound is. Windows writes it last. With it in
/// front, a video can be watched while it is still being downloaded. (Windows has a setting for that, but then it ruins the file.)
/// </summary>
internal static class Contents
{
    /// <summary>Moves it to the front. A file that isn't laid out as expected stays as it is, because it plays anyway.</summary>
    /// <param name="progress">From 0 to 1. A long video takes a while on a hard disk.</param>
    public static void ToFront(string file, Action<double> progress, CancellationToken cancel)
    {
        using var disk = Open(file);
        var length = RandomAccess.GetLength(disk);
        long data = -1, table = -1, size;
        for (long at = 0; at < length; at += size)
        {
            (var name, size) = Header(disk, at, length);
            if (size < 8) return;
            if (name == "mdat" && data < 0) data = at;
            if (name == "moov") table = at;
        }
        // It has to be the last thing in the file, so that nothing but pictures and sounds has to make room for it.
        if (data < 0 || table < data || length - table > 1 << 30 || Header(disk, table, length).Size != length - table) return;
        var moved = new byte[length - table];
        Read(disk, moved, table);
        if (!Shift(moved.AsSpan(8), moved.Length)) return;

        // From the end to the beginning, so that nothing is overwritten before it was read.
        var some = new byte[Math.Min(8 << 20, table - data)];
        for (var left = table - data; left > 0;)
        {
            cancel.ThrowIfCancellationRequested();
            var part = some.AsSpan(0, (int)Math.Min(left, some.Length));
            left -= part.Length;
            Read(disk, part, data + left);
            RandomAccess.Write(disk, part, data + left + moved.Length);
            progress(1 - left / (double)(table - data));
        }
        RandomAccess.Write(disk, moved, data);
    }

    /// <summary>Waits for a moment if Windows hasn't let go of its new file yet.</summary>
    private static SafeFileHandle Open(string file)
    {
        for (var left = 20; ; left--)
        {
            try { return File.OpenHandle(file, FileMode.Open, FileAccess.ReadWrite, FileShare.Read); }
            catch (IOException) when (left > 0) { Thread.Sleep(100); }
        }
    }

    private static void Read(SafeFileHandle disk, Span<byte> to, long at)
    {
        for (int got; to.Length > 0; to = to[got..], at += got)
            if ((got = RandomAccess.Read(disk, to, at)) == 0) throw new EndOfStreamException();
    }

    /// <summary>An MP4 file is made of boxes. Each begins with its size and its name.</summary>
    private static (string Name, long Size) Header(SafeFileHandle disk, long at, long length)
    {
        Span<byte> start = stackalloc byte[16];
        start = start[..RandomAccess.Read(disk, start, at)];
        if (start.Length < 8) return ("", 0);
        long size = BinaryPrimitives.ReadUInt32BigEndian(start);
        if (size == 0) size = length - at;
        if (size == 1) size = start.Length < 16 ? 0 : BinaryPrimitives.ReadInt64BigEndian(start[8..]);
        return (Encoding.Latin1.GetString(start.Slice(4, 4)), size > length - at ? 0 : size);
    }

    /// <summary>Corrects the places in the table. False when one of them doesn't fit any more.</summary>
    private static bool Shift(Span<byte> boxes, long by)
    {
        while (boxes.Length >= 8)
        {
            var size = BinaryPrimitives.ReadUInt32BigEndian(boxes);
            if (size < 8 || size > boxes.Length) return false;
            var inside = boxes[8..(int)size];
            switch (Encoding.Latin1.GetString(boxes.Slice(4, 4)))
            {
                case "trak" or "mdia" or "minf" or "stbl":
                    if (!Shift(inside, by)) return false;
                    break;
                case "stco":
                    for (var place = inside[8..]; place.Length >= 4; place = place[4..])
                    {
                        var at = BinaryPrimitives.ReadUInt32BigEndian(place) + by;
                        if (at > uint.MaxValue) return false;
                        BinaryPrimitives.WriteUInt32BigEndian(place, (uint)at);
                    }
                    break;
                case "co64":
                    for (var place = inside[8..]; place.Length >= 8; place = place[8..]) BinaryPrimitives.WriteInt64BigEndian(place, BinaryPrimitives.ReadInt64BigEndian(place) + by);
                    break;
            }
            boxes = boxes[(int)size..];
        }
        return true;
    }
}
