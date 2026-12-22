using System.Buffers.Binary;
using System.Text;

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

    /// <summary>One packet of digital silence, for clips that have no sound of their own.</summary>
    internal static byte[]? Silence(byte[] entry)
    {
        if (Settings(entry) is not { Length: >= 2 } s || s[0] >> 3 != 2) return null;      // plain AAC only
        return ((s[1] >> 3) & 15) switch
        {
            1 => [0x00, 0xC8, 0x00, 0x80, 0x23, 0x80],
            2 => [0x21, 0x00, 0x49, 0x90, 0x02, 0x19, 0x00, 0x23, 0x80],
            _ => null,
        };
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

    /// <summary>
    /// The decoder's start-up data (SPS, PPS and so on) as it would appear inside the picture data. Repeated where
    /// footage from another recording begins, for players that only read it once at the start of a file.
    /// </summary>
    internal static byte[]? StartUp(byte[] entry)
    {
        foreach (var (type, start, _) in Box.In(entry, 86, entry.Length))
        {
            var sets = new List<byte[]>();
            int prefix, p;
            if (type == "avcC")
            {
                prefix = (entry[start + 4] & 3) + 1;
                p = start + 5;
                Take(entry[p++] & 31);
                Take(entry[p++]);
            }
            else if (type == "hvcC")
            {
                prefix = (entry[start + 21] & 3) + 1;
                p = start + 23;
                for (int i = 0, n = entry[start + 22]; i < n; i++) { p++; var count = Box.U16(entry, p); p += 2; Take(count); }
            }
            else continue;
            var w = new BoxWriter();
            foreach (var set in sets)
            {
                for (var i = prefix - 1; i >= 0; i--) w.U8((byte)(set.Length >> (8 * i)));
                w.Bytes(set);
            }
            return w.Done();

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
        return null;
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
}
