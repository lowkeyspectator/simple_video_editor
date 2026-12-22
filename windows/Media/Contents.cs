using System.Buffers.Binary;
using System.Text;
using Microsoft.Win32.SafeHandles;
using SimpleVideoEditor.Mp4;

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
        // The length above is the table as it was stored. The note below may make it longer.
        moved = Note(moved);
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

    /// <summary>
    /// Windows 10's encoder never says which colours the pictures use, so players guess from the height and small ones look wrong.
    /// Only converted exports come through here, and they are always BT.709, so this is the same note Windows 11 writes.
    /// </summary>
    private static byte[] Note(byte[] moov)
    {
        // Size, name, nclx, BT.709 primaries, curve and matrix, and limited range.
        ReadOnlySpan<byte> note = [0x00, 0x00, 0x00, 0x13, 0x63, 0x6F, 0x6C, 0x72, 0x6E, 0x63, 0x6C, 0x78, 0x00, 0x01, 0x00, 0x01, 0x00, 0x01, 0x00];
        if (moov.Length < 16 || Box.U32(moov, 0) != (uint)moov.Length) return moov;
        Span<int> grow = stackalloc int[7];
        grow.Clear();
        var entry = Find(moov, 8, moov.Length, 0, grow);
        // A missing box stays at 0. The table itself is the one box that really does begin at the first byte.
        if (entry <= 0 || grow[1] == 0 || grow[2] == 0 || grow[3] == 0 || grow[4] == 0 || grow[5] == 0) return moov;
        var end = entry + (int)Box.U32(moov, entry);
        if (end < entry + 86 || end > moov.Length) return moov;
        for (var covered = entry + 86; covered != end;)
        {
            if (covered + 8 > end) return moov;
            var size = (int)Box.U32(moov, covered);
            if (size < 8 || covered > end - size) return moov;
            if (Encoding.Latin1.GetString(moov, covered + 4, 4) == "colr") return moov;
            covered += size;
        }

        var grown = new byte[moov.Length + note.Length];
        moov.AsSpan(0, end).CopyTo(grown);
        note.CopyTo(grown.AsSpan(end));
        moov.AsSpan(end).CopyTo(grown.AsSpan(end + note.Length));
        grow[6] = entry;
        foreach (var at in grow) BinaryPrimitives.WriteUInt32BigEndian(grown.AsSpan(at), BinaryPrimitives.ReadUInt32BigEndian(grown.AsSpan(at)) + (uint)note.Length);
        return grown;

        // Starts of trak, mdia, minf, stbl and stsd land in boxes. The picture's sample entry is what comes back.
        static int Find(byte[] moov, int from, int to, int depth, Span<int> boxes)
        {
            foreach (var (type, start, boxEnd) in Box.In(moov, from, to))
            {
                var at = start - 8;
                if (at < 0 || Box.U32(moov, at) != (uint)(boxEnd - at)) continue;
                if (depth == 5)
                {
                    if (type is "avc1" or "hvc1" or "hev1") return at;
                    continue;
                }
                if (type != (depth switch { 0 => "trak", 1 => "mdia", 2 => "minf", 3 => "stbl", _ => "stsd" })) continue;
                boxes[depth + 1] = at;
                var inner = depth == 4 ? start + 8 : start;
                if (inner > boxEnd) continue;
                var found = Find(moov, inner, boxEnd, depth + 1, boxes);
                if (found > 0) return found;
            }
            return 0;
        }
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
