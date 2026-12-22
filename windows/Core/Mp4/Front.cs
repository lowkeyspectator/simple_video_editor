using System.Buffers.Binary;
using System.Text;

namespace SimpleVideoEditor.Mp4;

/// <summary>
/// Another index for an MP4 or MOV file. Windows is shown it in front of the file. It has only the pictures, and each
/// of them is a piece of its own. Two things make that worth doing.
/// Most programs store a long video in hundreds of thousands of pieces, and Windows goes through the list of them
/// from its beginning for every picture it wants. At 50 or 60 pictures a second that takes half a second when it is
/// an hour into the video. Here the list has one line.
/// Phones trim a video by saying that it begins later, and leave what comes before in the file. The edit list says
/// where it really begins. Versions of Windows disagree about those hidden pictures: some give them all out at the
/// beginning, and some start at the next key picture after it. This index leaves the edit list out, so nothing lies
/// before the beginning, every picture has a plain time, and every version does the same.
/// </summary>
internal static class Front
{
    /// <summary>What to put in front of the whole file. Null when that is no help, or when it can't be done.</summary>
    /// <param name="pictures">How many lines the list of the pictures' pieces must have. Pictures hidden before the beginning are worth it anyway.</param>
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

        uint movieScale = 1000;
        foreach (var (type, start, _) in Box.In(d, 0, d.Length))
            if (type == "mvhd") movieScale = Math.Max(1, Box.U32(d, start + (d[start] == 1 ? 20 : 12)));

        int most = 0, rest = 0;
        var videos = new List<(int Start, int End, Track Track)>();
        var hidden = false;
        foreach (var (type, start, end) in Box.In(d, 0, d.Length))
        {
            if (type == "mvex") return null;
            if (type != "trak" || Inside(start, end, "mdia", "minf", "stbl", "stsc") is not { } list) continue;
            var lines = Box.Rows(d, list.Start, list.End, 8, 12);
            if (!Shows(start, end)) { rest += lines; continue; }
            most = Math.Max(most, lines);
            // Parse once: the copy below uses this same track.
            var track = Track.Parse(d, start, end, size);
            if ((Inside(start, end, "mdia", "minf", "stbl", "stsz") ?? Inside(start, end, "mdia", "minf", "stbl", "stz2")) is not { } sizes || Box.U32(d, sizes.Start + 8) != track.Count) return null;
            track.Finish(movieScale);
            if (track.Timeline is [var begin, ..] && track.ShownAt(0) < begin.Media) hidden = true;
            videos.Add((start, end, track));
        }
        // A long list is slow to walk, and pictures left before a trim make versions of Windows disagree.
        if (videos.Count == 0 || (most < pictures && rest < others && !hidden)) return null;

        long covered = 0;
        foreach (var (_, _, track) in videos) covered = Math.Max(covered, PictureEnd(track));

        var w = new BoxWriter();
        var places = new List<(int At, int Count)>();
        w.Open("ftyp"); w.Bytes(kind); w.Close();
        w.Open("moov");
        var next = 0;
        foreach (var (type, start, end) in Box.In(d, 0, d.Length))
        {
            if (type == "mvhd") { w.Open(type); PutLength(start, end, covered, movie: true); w.Close(); }
            else if (type == "trak" && next < videos.Count && videos[next].Start == start)
            {
                var track = videos[next++].Track;
                w.Open(type);
                Copy(start, end, track);
                w.Close();
            }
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

        // Where the last picture ends, in the movie's units, rounded up.
        long PictureEnd(Track track)
        {
            long end = 0;
            for (var i = 0; i < track.Count; i++) end = Math.Max(end, track.ShownAt(i) + track.Times[i + 1] - track.Times[i]);
            return (long)Math.Min(Math.Ceiling(end * (double)movieScale / track.Timescale), 1e18);
        }

        // With the hidden pictures it lasts longer than it said, and Windows doesn't jump past the length that it is told.
        void PutLength(int start, int end, long least, bool movie)
        {
            // The newer kind has eight bytes instead of four for two dates and the length.
            var wide = d[start] == 1;
            var at = (movie ? 16 : 20) + (wide ? 8 : 0);
            var copy = d.AsSpan(start, end - start).ToArray();
            if (wide) BinaryPrimitives.WriteInt64BigEndian(copy.AsSpan(at), Math.Max(Box.I64(copy, at), least));
            else BinaryPrimitives.WriteUInt32BigEndian(copy.AsSpan(at), (uint)Math.Min(Math.Max(Box.U32(copy, at), least), uint.MaxValue));
            w.Bytes(copy);
        }

        void Copy(int from, int to, Track track)
        {
            foreach (var (type, start, end) in Box.In(d, from, to))
            {
                // An edit list would hide pictures again, and a reference names a track this index doesn't have.
                if (type is "edts" or "tref") continue;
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
                else if (type == "tkhd") PutLength(start, end, PictureEnd(track), movie: false);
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
