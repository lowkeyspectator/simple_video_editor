using System.Buffers.Binary;
using System.Text;

namespace SimpleVideoEditor.Mp4;

/// <summary>
/// Another index for an MP4 or MOV file. It has only the pictures, and each of them is a piece of its own. Most programs
/// store a long video in hundreds of thousands of pieces, and Windows goes through the list of them from its beginning
/// for every picture it wants. At 50 or 60 pictures a second that takes half a second when it is an hour into the video.
/// Here the list has one line.
/// </summary>
internal static class Front
{
    /// <summary>What to put in front of the whole file. Null when that is no help, or when it can't be done.</summary>
    /// <param name="pictures">How many lines the list of the pictures' pieces must have.</param>
    /// <param name="others">The same for everything else in the file. That only costs time when it is opened.</param>
    public static byte[]? Of(string path, int pictures = 1000, int others = 10_000)
    {
        using var file = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var size = RandomAccess.GetLength(file);
        byte[]? kind = null, index = null;
        var head = new byte[16];
        for (long at = 0; at + 8 <= size;)
        {
            var got = RandomAccess.Read(file, head, at);
            if (got < 8) break;
            long length = Box.U32(head, 0);
            var header = 8;
            if (length == 1 && got == 16) { length = Box.I64(head, 8); header = 16; }
            else if (length == 0) length = size - at;
            if (length < header || length > size - at) break;
            var type = Encoding.Latin1.GetString(head, 4, 4);
            // Windows finds its way in another manner where a video is stored in pieces with an index each.
            if (type == "moof") return null;
            if (type == "ftyp") kind = Load(at + header, length - header);
            else if (type == "moov") index = Load(at + header, length - header);
            at += length;
        }
        if (kind is null || index is null) return null;
        byte[] d = index;

        int most = 0, rest = 0;
        foreach (var (type, start, end) in Box.In(d, 0, d.Length))
        {
            if (type == "mvex") return null;
            if (type != "trak" || Inside(start, end, "mdia", "minf", "stbl", "stsc") is not { } list) continue;
            var lines = Box.Rows(d, list.Start, list.End, 8, 12);
            if (Shows(start, end)) most = Math.Max(most, lines); else rest += lines;
        }
        if (most == 0 || (most < pictures && rest < others)) return null;

        var w = new BoxWriter();
        var places = new List<(int At, int Count)>();
        w.Open("ftyp"); w.Bytes(kind); w.Close();
        w.Open("moov");
        foreach (var (type, start, end) in Box.In(d, 0, d.Length))
        {
            if (type != "mvhd" && (type != "trak" || !Shows(start, end))) continue;
            w.Open(type);
            if (type == "mvhd") w.Bytes(d.AsSpan(start, end - start));
            else
            {
                var track = Track.Parse(d, start, end, size);
                // A damaged index can promise more pictures than it has places for.
                if ((Inside(start, end, "mdia", "minf", "stbl", "stsz") ?? Inside(start, end, "mdia", "minf", "stbl", "stz2")) is not { } sizes || Box.U32(d, sizes.Start + 8) != track.Count) return null;
                Copy(start, end, track);
            }
            w.Close();
        }
        w.Close();
        // The whole file is what this one holds.
        w.U32(1); w.Text("mdat"); w.I64(size + 16);
        var front = w.Done();
        foreach (var (at, count) in places)
            for (var i = 0; i < count; i++)
            {
                var place = front.AsSpan(at + 8 * i, 8);
                BinaryPrimitives.WriteInt64BigEndian(place, BinaryPrimitives.ReadInt64BigEndian(place) + front.Length);
            }
        return front;

        void Copy(int from, int to, Track track)
        {
            foreach (var (type, start, end) in Box.In(d, from, to))
            {
                w.Open(type == "stco" ? "co64" : type);
                if (type is "mdia" or "minf" or "stbl") Copy(start, end, track);
                else if (type == "stsc")
                {
                    // One picture in each piece. Another line is only needed where another camera's settings begin.
                    var lines = new List<(int First, int Entry)>();
                    for (var i = 0; i < track.Count; i++)
                        if (i == 0 || (track.EntryOf is { } all && all[i] != all[i - 1])) lines.Add((i + 1, (track.EntryOf?[i] ?? 0) + 1));
                    w.U32(0); w.U32(lines.Count);
                    foreach (var (first, entry) in lines) { w.U32(first); w.U32(1); w.U32(entry); }
                }
                else if (type is "stco" or "co64")
                {
                    w.U32(0); w.U32(track.Count);
                    places.Add((w.Length, track.Count));
                    foreach (var at in track.Offsets) w.I64(at);
                }
                else w.Bytes(d.AsSpan(start, end - start));
                w.Close();
            }
        }

        bool Shows(int start, int end) => Inside(start, end, "mdia", "hdlr") is { } handler && Encoding.Latin1.GetString(d, handler.Start + 8, 4) == "vide";

        (int Start, int End)? Inside(int start, int end, params string[] way)
        {
            foreach (var name in way)
            {
                var found = false;
                foreach (var (type, from, to) in Box.In(d, start, end))
                    if (type == name) { (start, end, found) = (from, to, true); break; }
                if (!found) return null;
            }
            return (start, end);
        }

        byte[]? Load(long at, long length)
        {
            if (length > 1 << 28) return null;
            var data = new byte[length];
            for (var read = 0; read < data.Length;)
            {
                var n = RandomAccess.Read(file, data.AsSpan(read), at + read);
                if (n == 0) return null;
                read += n;
            }
            return data;
        }
    }
}
