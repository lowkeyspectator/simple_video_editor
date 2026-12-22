using System.Numerics;
using System.Text;

namespace SimpleVideoEditor.Mp4;

/// <summary>
/// What an HEVC recording asks of a decoder. In a joined video, all of them ask for the most that any of them needs:
/// Android's own decoder can't begin with a picture that asks for other numbers of pictures than the file's header
/// does, and then shows nothing until the next one that stands on its own (ihevcd_parse_sps in its source). It does no
/// harm, because these numbers only say how many there can be at most. H.264 has no such trap: that decoder starts
/// afresh with every change.
/// </summary>
/// <param name="Level">How much it has to get done in a second.</param>
/// <param name="Kept">How many pictures it has to keep, because others lean on them or are shown before them.</param>
/// <param name="Ahead">How many pictures can be stored ahead of one that is shown before them.</param>
internal readonly record struct Demand(int Level, int Kept, int Ahead)
{
    /// <summary>The most that any of these recordings asks for, told from their sample entries. Nothing for other codecs.</summary>
    internal static Demand Most(IEnumerable<byte[]> entries)
    {
        var most = default(Demand);
        foreach (var entry in entries.Where(e => Picture.Packing(e)?.Box == "hvcC"))
            foreach (var set in Picture.Sets(entry))
                if (default(Demand).Raise(set) is (false, var own, _))
                    most = new(Math.Max(most.Level, own.Level), Math.Max(most.Kept, own.Kept), Math.Max(most.Ahead, own.Ahead));
        return most;
    }

    /// <summary>The sample entry, asking for at least this much.</summary>
    internal byte[] In(byte[] entry)
    {
        if (this == default) return entry;
        var w = new BoxWriter();
        w.Open(Encoding.Latin1.GetString(entry, 4, 4));
        w.Bytes(entry.AsSpan(8, 86 - 8));
        foreach (var (type, start, end) in Box.In(entry, 86, entry.Length))
        {
            w.Open(type);
            var p = start;
            if (type == "hvcC")
            {
                w.Bytes(entry.AsSpan(p, 12));
                w.U8(Math.Max((byte)Level, entry[p + 12]));
                w.Bytes(entry.AsSpan(p + 13, 10));
                p += 23;
                for (var lists = entry[p - 1]; lists > 0; lists--)
                {
                    w.Bytes(entry.AsSpan(p, 3));
                    int count = Box.U16(entry, p + 1);
                    for (p += 3; count > 0; count--)
                    {
                        var set = entry[(p + 2)..(p + 2 + Box.U16(entry, p))];
                        p += 2 + set.Length;
                        if (Raise(set) is (_, _, var raised)) set = raised;
                        w.U16(set.Length);
                        w.Bytes(set);
                    }
                }
            }
            w.Bytes(entry.AsSpan(p, end - p));
            w.Close();
        }
        w.Close();
        return w.Done();
    }

    /// <summary>What a VPS or SPS asks for, and the same one asking for at least this much. Null for everything else.</summary>
    internal (bool Vps, Demand Own, byte[] Raised)? Raise(byte[] set)
    {
        if (set.Length < 4 || (set[0] >> 1 & 63) is not ((32 or 33) and var kind)) return null;
        var vps = kind == 32;
        // Those for a second eye are laid out differently. With one, the VPS goes on after these numbers with parts that
        // have to begin at a whole byte. Only decoders that know about it look there, and they aren't meant here.
        if ((set[0] & 1) != 0 || set[1] >> 3 != 0 || vps && ((set[2] & 3) != 0 || set[3] >> 4 != 0)) return null;

        var bits = new Bits(set);
        bits.Skip(vps ? 28 : 20);
        // A recording can have layers that slow decoders leave out. This counts the ones below the highest.
        var below = bits.Take(3);
        bits.Skip((vps ? 17 : 1) + 88);
        var level = bits.Raise(Level, 8);
        if (below > 0)
        {
            var more = 2 * (8 - below);
            for (var i = 0; i < below; i++) more += bits.Take(1) * 88 + bits.Take(1) * 8;
            bits.Skip(more);
        }
        if (!vps)
        {
            bits.Number();                          // its own number
            if (bits.Number() == 3) bits.Skip(1);   // how colours are stored
            Pass(2);                                // width and height
            if (bits.Take(1) == 1) Pass(4);         // what is cut off at the edges
            Pass(3);                                // two depths, and how pictures are counted
        }
        if (bits.Take(1) == 1) Pass(3 * below);     // each layer says it for itself, and none needs more than the highest
        int kept = bits.Raise(Kept), ahead = bits.Raise(Ahead);
        // No decoder has room for more than 16.
        if (bits.Over || kept > 15 || ahead > kept) return null;
        return (vps, new(level, kept, ahead), bits.Changed ? bits.Done() : set);

        void Pass(int numbers) { for (; numbers > 0; numbers--) bits.Number(); }
    }
}

/// <summary>Reads a piece of start-up data (SPS, PPS and so on) bit by bit, and changes numbers in it.</summary>
internal sealed class Bits
{
    private readonly List<bool> bits = [];
    private int at;

    internal Bits(byte[] piece)
    {
        var zeros = 0;
        foreach (var b in piece)
        {
            // A 3 after two zeros is only there so that nothing looks like the beginning of a piece.
            if (zeros >= 2 && b == 3) { zeros = 0; continue; }
            zeros = b == 0 ? zeros + 1 : 0;
            for (var i = 7; i >= 0; i--) bits.Add((b >> i & 1) != 0);
        }
    }

    internal bool Changed { get; private set; }
    /// <summary>More was read than there is, so none of it means anything.</summary>
    internal bool Over => at > bits.Count;

    internal void Skip(int count) => at += count;

    internal int Take(int count)
    {
        var value = 0;
        for (; count > 0; count--, at++) value = value << 1 | (at < bits.Count && bits[at] ? 1 : 0);
        return value;
    }

    /// <summary>A number that takes as few bits as it can: one more than it, led by as many zeros as follow its first bit.</summary>
    internal int Number()
    {
        var zeros = 0;
        while (zeros < 32 && Take(1) == 0) zeros++;
        long value = 1;
        for (; zeros > 0; zeros--) value = value << 1 | (long)Take(1);
        return (int)Math.Min(value - 1, int.MaxValue);
    }

    /// <summary>Gives the number that comes next, and makes it at least this big.</summary>
    /// <param name="width">How many bits it has. Without, as many as it needs.</param>
    internal int Raise(int least, int width = 0)
    {
        var from = at;
        var own = width > 0 ? Take(width) : Number();
        if (own >= least || Over) return own;
        var value = width > 0 ? least : least + 1;
        if (width == 0) width = 2 * BitOperations.Log2((uint)value) + 1;
        bits.RemoveRange(from, at - from);
        bits.InsertRange(from, Enumerable.Range(1, width).Select(i => (value >> (width - i) & 1) != 0));
        at = from + width;
        Changed = true;
        return own;
    }

    /// <summary>The piece as it is stored.</summary>
    internal byte[] Done()
    {
        // The last 1 marks its end. Zeros after that fill up the byte.
        var length = bits.LastIndexOf(true) + 1;
        var data = new List<byte>(length / 8 + 8);
        var zeros = 0;
        for (var i = 0; i < length; i += 8)
        {
            var b = 0;
            for (var k = i; k < i + 8; k++) b = b << 1 | (k < length && bits[k] ? 1 : 0);
            if (zeros >= 2 && b <= 3) { data.Add(3); zeros = 0; }
            zeros = b == 0 ? zeros + 1 : 0;
            data.Add((byte)b);
        }
        return [.. data];
    }
}
