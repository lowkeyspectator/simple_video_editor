using System.Buffers.Binary;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace SimpleVideoEditor.Mp4;

/// <summary>The sound half of a sample entry, whichever of Apple's or the standard's forms it was stored in.</summary>
internal static class Audio
{
    // Version 1 and 2 entries, which only QuickTime files have, carry extra fields before the inner boxes.
    private static int Inner(byte[] e) => Box.U16(e, 16) switch { 1 => 52, 2 => 72, _ => 36 };

    internal static (int Channels, int SampleRate) Format(byte[] e)
    {
        if (Box.U16(e, 16) == 2) return ((int)Box.U32(e, 48), (int)BinaryPrimitives.ReadDoubleBigEndian(e.AsSpan(40)));
        var channels = (int)Box.U16(e, 24);
        var rate = (int)(Box.U32(e, 32) >> 16);
        // The decoder's own settings are more reliable than the entry's.
        if (Settings(e) is { Length: >= 2 } s)
        {
            int[] rates = [96000, 88200, 64000, 48000, 44100, 32000, 24000, 22050, 16000, 12000, 11025, 8000, 7350];
            int index = ((s[0] & 7) << 1) | (s[1] >> 7), layout = (s[1] >> 3) & 15;
            if (index < rates.Length && (s[0] >> 3) is 2 or 5) rate = Math.Max(rate, rates[index]);
            if (layout is > 0 and < 7) channels = layout;
        }
        return (channels, rate);
    }

    private static byte[]? Descriptor(byte[] e)
    {
        return Find(Inner(e), e.Length);

        byte[]? Find(int from, int to)
        {
            foreach (var (type, start, end) in Box.In(e, from, to))
            {
                if (type == "esds") return e[(start - 8)..end];
                if (type == "wave" && Find(start, end) is { } inside) return inside;
            }
            return null;
        }
    }

    /// <summary>AAC's own two or more bytes of settings, or null for other codecs.</summary>
    internal static byte[]? Settings(byte[] entry)
    {
        if (Encoding.Latin1.GetString(entry, 4, 4) != "mp4a" || Descriptor(entry) is not { } d) return null;
        // esds: descriptors of tag, length, content. 5 inside 4 inside 3 holds the settings.
        for (int p = 12, end = d.Length; p + 2 <= end;)
        {
            var tag = d[p++];
            var length = 0;
            for (var i = 0; i < 4 && p < end; i++) { var b = d[p++]; length = (length << 7) | (b & 0x7F); if ((b & 0x80) == 0) break; }
            if (tag == 3) { var flags = d[p + 2]; p += 3 + ((flags & 0x80) != 0 ? 2 : 0) + ((flags & 0x20) != 0 ? 2 : 0); if ((flags & 0x40) != 0) p += 1 + d[p]; }
            else if (tag == 4) { if (d[p] != 0x40 && d[p] is < 0x66 or > 0x68) return null; p += 13; }
            else if (tag == 5) return p + length <= end ? d[p..(p + length)] : null;
            else p += length;
        }
        return null;
    }

    /// <summary>The entry in the form an MP4 file must use, or null when MP4 has no place for this sound.</summary>
    internal static byte[]? Standard(byte[] e)
    {
        var codec = Encoding.Latin1.GetString(e, 4, 4);
        if (codec != "mp4a") return codec is "ac-3" or "ec-3" or "Opus" or "fLaC" or "alac" && Box.U16(e, 16) == 0 ? e : null;
        if (Descriptor(e) is not { } esds) return null;
        var (channels, rate) = Format(e);
        var w = new BoxWriter();
        w.Open("mp4a");
        w.Zero(6); w.U16(1);                // data reference
        w.Zero(8);
        w.U16(channels); w.U16(16); w.Zero(4);
        w.U32(rate < 65536 ? (uint)rate << 16 : 0);
        w.Bytes(esds);
        w.Close();
        return w.Done();
    }

    /// <summary>One packet of digital silence, for clips that have no sound of their own. Null when the format has none that is sure to work.</summary>
    internal static byte[]? Silence(byte[] entry)
    {
        // AAC, with or without its two add-ons for low bit rates.
        if (Settings(entry) is not { Length: >= 2 } s || s[0] >> 3 is not (2 or 5 or 29)) return null;
        // What each speaker layout is made of: 0 is one channel, 1 a pair, 3 the bass channel.
        int[]? elements = ((s[1] >> 3) & 15) switch { 1 => [0], 2 => [1], 3 => [0, 1], 4 => [0, 1, 0], 5 => [0, 1, 1], 6 => [0, 1, 1, 3], 7 => [0, 1, 1, 1, 3], _ => null };
        if (elements is null) return null;

        var bits = new System.Text.StringBuilder();
        var seen = new int[4];
        foreach (var e in elements)
        {
            Put(e, 3);
            Put(seen[e]++, 4);
            if (e == 1) { Put(1, 1); Window(); Put(0, 2); Channel(); Channel(); }       // a pair shares its window
            else { Put(140, 8); Window(); Put(0, 3); }
        }
        Put(7, 3);
        while (bits.Length % 8 != 0) bits.Append('0');
        return Convert.FromHexString(string.Concat(bits.ToString().Chunk(8).Select(b => Convert.ToByte(new string(b), 2).ToString("X2"))));

        void Put(int value, int count) => bits.Append(Convert.ToString(value, 2).PadLeft(count, '0'));
        void Window() => Put(0b00010000000, 11);        // one long window with nothing in it
        void Channel() { Put(140, 8); Put(0, 3); }      // a volume, and none of the optional parts
    }

    /// <summary>Whether two recordings' sound can follow each other in one track.</summary>
    internal static bool SoundsLike(byte[] a, byte[] b)
    {
        if (Encoding.Latin1.GetString(a, 4, 4) != Encoding.Latin1.GetString(b, 4, 4) || Format(a) != Format(b)) return false;
        byte[]? x = Settings(a), y = Settings(b);
        return (x is null) == (y is null) && (x is null || x[0] >> 3 == y![0] >> 3);
    }

    /// <summary>Seconds of sound in one packet.</summary>
    internal static double PacketLength(Track t)
    {
        var lengths = new long[Math.Min(t.Count, 99)];
        for (var i = 0; i < lengths.Length; i++) lengths[i] = t.Times[i + 1] - t.Times[i];
        Array.Sort(lengths);
        return lengths[lengths.Length / 2] / (double)t.Timescale;
    }

    /// <summary>Whether a video's sound can be cut and joined packet by packet.</summary>
    internal static bool CanCut(Movie movie)
    {
        if (movie.Sound is not { } t) return true;
        if (Standard(t.Entries[0]) is null || !t.Entries.TrueForAll(e => SoundsLike(t.Entries[0], e))) return false;
        // Long packets would put the sound too far from the picture.
        if (PacketLength(t) is <= 0 or > 0.05) return false;
        // Where silence can't be made, there must be sound from beginning to end.
        return Silence(t.Entries[0]) is not null || (t.Timeline.Length == 1 && t.Timeline[0].At < 0.05 && t.Duration > movie.Duration - 0.05);
    }
}

/// <summary>The picture half of a sample entry.</summary>
internal static class Picture
{
    private static readonly HashSet<string> Known = ["avc1", "avc3", "hvc1", "hev1", "dvh1", "dvhe", "av01", "vp09", "mp4v"];
    internal static bool FitsMp4(string codec) => Known.Contains(codec);

    /// <summary>Drops what only QuickTime files carry. The picture data itself is never touched.</summary>
    internal static byte[] Standard(byte[] e)
    {
        var w = new BoxWriter();
        w.Open(Encoding.Latin1.GetString(e, 4, 4));
        w.Bytes(e.AsSpan(8, 8));
        w.Zero(16);                         // QuickTime's vendor and quality fields
        w.Bytes(e.AsSpan(32, 86 - 32));
        foreach (var (type, start, end) in Box.In(e, 86, e.Length))
        {
            if (type == "colr" && end - start == 10 && Encoding.Latin1.GetString(e, start, 4) == "nclc")
            {
                w.Open("colr"); w.Text("nclx"); w.Bytes(e.AsSpan(start + 4, 6)); w.U8(0); w.Close();
            }
            else w.Bytes(e.AsSpan(start - 8, end - start + 8));
        }
        w.Close();
        return w.Done();
    }

    /// <summary>Whether two recordings can share a file without one of them getting the other's colours.</summary>
    internal static bool LooksLike(byte[] a, byte[] b) => Look(a) == Look(b);

    /// <summary>Primaries, curve, matrix and full range, in the numbers of the standard. Null when the entry doesn't say, or the note is cut short.</summary>
    internal static (int Primaries, int Curve, int Matrix, bool Full)? Note(byte[] entry)
    {
        (int, int, int, bool)? found = null;
        foreach (var (type, start, end) in Box.In(entry, 86, entry.Length))
        {
            if (type != "colr" || end - start < 10) continue;
            var kind = Encoding.Latin1.GetString(entry, start, 4);
            // The older kind has no last byte, so its numbers don't use the full range.
            if (kind == "nclc") found = (Box.U16(entry, start + 4), Box.U16(entry, start + 6), Box.U16(entry, start + 8), false);
            else if (kind == "nclx" && end - start >= 11) found = (Box.U16(entry, start + 4), Box.U16(entry, start + 6), Box.U16(entry, start + 8), (entry[start + 10] & 0x80) != 0);
        }
        return found;
    }

    /// <summary>
    /// Grain is how finely colours are stored: the bits of each, and how many pixels share one (1 for 4:2:0, 2 for 4:2:2,
    /// 3 for 4:4:4). No decoder can change that on the way.
    /// </summary>
    private static ((int Depth, int Pixels) Grain, bool Hdr) Look(byte[] e)
    {
        int depth = 8, pixels = 1;
        foreach (var (type, start, _) in Box.In(e, 86, e.Length))
        {
            if (type == "avcC") (depth, pixels) = e[start + 1] switch { 110 => (10, 1), 122 => (10, 2), 244 => (10, 3), _ => (8, 1) };
            else if (type == "hvcC") (depth, pixels) = (8 + (e[start + 17] & 7), Math.Max(1, e[start + 16] & 3));
            else if (type == "vpcC") (depth, pixels) = (e[start + 6] >> 4, Math.Max(1, e[start + 6] >> 1 & 7));
            else if (type == "av1C") (depth, pixels) = ((e[start + 2] & 0x40) != 0 ? 10 : 8, (e[start + 2] >> 2 & 3) switch { 0 => 3, 2 => 2, _ => 1 });
        }
        return ((depth, pixels), Note(e)?.Curve is 16 or 18);
    }

    /// <summary>How the pieces of a picture are packed, for the two codecs whose start-up data can go in front of pictures.</summary>
    internal static (string Box, int Prefix)? Packing(byte[] entry)
    {
        foreach (var (type, start, _) in Box.In(entry, 86, entry.Length))
        {
            if (type == "avcC") return (type, (entry[start + 4] & 3) + 1);
            if (type == "hvcC") return (type, (entry[start + 21] & 3) + 1);
        }
        return null;
    }

    /// <summary>Whether pictures made here can go in between a recording's own.</summary>
    internal static bool Mixes(byte[] made, byte[] own) => Packing(made) is { } a && a == Packing(own) && Look(made).Grain == Look(own).Grain;

    internal enum Role
    {
        Unknown,
        Ordinary,
        /// <summary>No other picture leans on it.</summary>
        Spare,
        /// <summary>Decoders forget everything before it.</summary>
        Fresh,
        /// <summary>Decoding can start here, but decoders that are already running don't forget. Only HEVC has these.</summary>
        Open,
    }

    /// <summary>What a stored picture means to a decoder, told from its first bytes.</summary>
    internal static Role RoleOf(byte[] entry, SafeFileHandle file, long at, int size)
    {
        foreach (var p in Pieces(entry, file, at, size))
        {
            if (p.Hevc)
            {
                var layer = (p.Header & 7) - 1;
                if (p.Kind < 32) return p.Kind == OpenStart ? Role.Open : p.Kind is >= 16 and <= 20 ? Role.Fresh : p.Kind <= 14 && p.Kind % 2 == 0 && layer == p.Layers - 1 ? Role.Spare : Role.Ordinary;
            }
            else if (p.Kind is >= 1 and <= 5) return p.Kind == 5 ? Role.Fresh : (p.Header >> 13 & 3) == 0 ? Role.Spare : Role.Ordinary;
        }
        return Role.Unknown;
    }

    /// <summary>
    /// How many bytes the mark takes that some encoders put before every picture. By the rules nothing may come before
    /// it, but it isn't needed.
    /// </summary>
    internal static int Mark(byte[] entry, SafeFileHandle file, long at, int size)
    {
        var first = Pieces(entry, file, at, size).Take(2).ToList();
        if (first.Count < 2 || first[0].Kind != (first[0].Hevc ? 35 : 9)) return 0;
        return first[1].At - Packing(entry)!.Value.Prefix;
    }

    /// <summary>What HEVC calls a picture that is an open start, and one that makes decoders forget everything before it.</summary>
    internal const byte OpenStart = 21, FreshStart = 18;

    /// <summary>What sort of key picture one is, in HEVC's numbers from 16 to 23. 0 for other pictures and codecs.</summary>
    internal static byte StartOf(byte[] entry, SafeFileHandle file, long at, int size) =>
        Packing(entry)?.Box == "hvcC" ? (byte)Pieces(entry, file, at, size).Select(p => p.Kind).FirstOrDefault(k => k is >= 16 and <= 23) : (byte)0;

    /// <summary>The first byte of a part of an open start, which makes it a fresh one.</summary>
    internal static byte Fresh(byte first) => (byte)(first & 0x81 | FreshStart << 1);

    /// <summary>The changes that make decoders forget everything before a picture that is only an open start.</summary>
    internal static Change[] Freshen(byte[] entry, SafeFileHandle file, long at, int size) =>
        [.. Pieces(entry, file, at, size).Where(p => p.Hevc && p.Kind == OpenStart).Select(p => new Change(p.At, 1, [Fresh(p.Start[0])]))];

    /// <summary>One of the pieces that a stored picture is made of.</summary>
    /// <param name="At">Where it begins, after its length.</param>
    /// <param name="Header">Its first two bytes.</param>
    /// <param name="Layers">How many layers the recording has that slow decoders can leave out, with the one they can't.</param>
    /// <param name="Start">As much of it as was read. The next piece takes the place of this.</param>
    internal readonly record struct Piece(int At, int Length, int Header, bool Hevc, int Layers, ArraySegment<byte> Start)
    {
        /// <summary>What it is, in its codec's numbers.</summary>
        internal int Kind => Hevc ? Header >> 9 & 63 : Header >> 8 & 31;
    }

    /// <summary>A stored picture is a row of pieces, each led by its length.</summary>
    internal static IEnumerable<Piece> Pieces(byte[] entry, SafeFileHandle file, long at, int size)
    {
        if (Packing(entry) is not (var box, var prefix)) yield break;
        var hevc = box == "hvcC";
        var layers = 0;
        foreach (var (type, start, _) in Box.In(entry, 86, entry.Length)) if (type == "hvcC") layers = (entry[start + 21] >> 3) & 7;
        var head = new byte[prefix + 24];
        for (long p = 0; p + prefix + 2 <= size;)
        {
            var got = RandomAccess.Read(file, head.AsSpan(0, (int)Math.Min(head.Length, size - p)), at + p);
            if (got < prefix + 2) yield break;
            long length = 0;
            for (var i = 0; i < prefix; i++) length = length << 8 | head[i];
            // Nothing but zeros, as in a download with a hole, or damaged.
            if (length == 0 || p + prefix + length > size) yield break;
            yield return new((int)p + prefix, (int)length, head[prefix] << 8 | head[prefix + 1], hevc, layers, new(head, prefix, (int)Math.Min(length, got - prefix)));
            p += prefix + length;
        }
    }

    /// <summary>Pieces as they are stored in a picture.</summary>
    internal static byte[] Pack(List<byte[]> pieces, int prefix)
    {
        var w = new BoxWriter();
        foreach (var piece in pieces)
        {
            for (var i = prefix - 1; i >= 0; i--) w.U8((byte)(piece.Length >> (8 * i)));
            w.Bytes(piece);
        }
        return w.Done();
    }

    /// <summary>The start-up data of H.264 and HEVC, piece by piece.</summary>
    internal static List<byte[]> Sets(byte[] entry)
    {
        var sets = new List<byte[]>();
        var p = 0;
        foreach (var (type, start, _) in Box.In(entry, 86, entry.Length))
        {
            if (type == "avcC")
            {
                p = start + 5;
                Take(entry[p++] & 31);
                Take(entry[p++]);
            }
            else if (type == "hvcC")
            {
                p = start + 23;
                for (int i = 0, n = entry[start + 22]; i < n; i++) { p += 3; Take(Box.U16(entry, p - 2)); }
            }
            else continue;
            break;
        }
        return sets;

        void Take(int count)
        {
            for (var i = 0; i < count; i++)
            {
                int length = Box.U16(entry, p);
                sets.Add(entry[(p + 2)..(p + 2 + length)]);
                p += 2 + length;
            }
        }
    }
}

/// <summary>Builds MP4 boxes in memory. Lengths are filled in when a box is closed.</summary>
internal sealed class BoxWriter
{
    private byte[] data = new byte[1024];
    private int at;
    private readonly Stack<int> open = new();

    internal int Length => at;

    private Span<byte> Next(int n)
    {
        if (at + n > data.Length) Array.Resize(ref data, Math.Max(data.Length * 2, at + n));
        at += n;
        return data.AsSpan(at - n, n);
    }

    internal void Open(string type) { open.Push(at); U32(0); Text(type); }
    internal void Open(string type, int version, uint flags = 0) { Open(type); U32((uint)version << 24 | flags); }
    internal void Close() { var from = open.Pop(); BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(from), (uint)(at - from)); }
    internal void U8(byte v) => Next(1)[0] = v;
    internal void U16(int v) => BinaryPrimitives.WriteUInt16BigEndian(Next(2), (ushort)v);
    internal void U32(uint v) => BinaryPrimitives.WriteUInt32BigEndian(Next(4), v);
    internal void U32(long v) => U32(checked((uint)v));
    internal void I32(int v) => BinaryPrimitives.WriteInt32BigEndian(Next(4), v);
    internal void I64(long v) => BinaryPrimitives.WriteInt64BigEndian(Next(8), v);
    internal void Zero(int n) => Next(n).Clear();
    internal void Bytes(ReadOnlySpan<byte> v) => v.CopyTo(Next(v.Length));
    internal void Text(string v) => Encoding.Latin1.GetBytes(v, Next(v.Length));
    internal byte[] Done() => data[..at];
    internal void Clear() => at = 0;
}
