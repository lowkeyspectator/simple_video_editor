using System.Numerics;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace SimpleVideoEditor.Mp4;

/// <summary>Other bytes in the place of some of a stored picture's.</summary>
internal readonly record struct Change(int At, int Length, byte[] New);

/// <summary>
/// Lets recordings share a file that each need start-up data of their own. It goes in front of the pictures wherever
/// decoding can begin, and for H.264 that is all. For HEVC, decoders have two traps. Android's needs everyone to ask for
/// the same room (see Demand). And Apple's takes start-up data from the file's header only, so everyone's has to be in
/// there. It comes in three sets, VPS, SPS and PPS, that are told apart by their numbers. Nearly every encoder calls its
/// own 0, so all recordings but one get new numbers, and their pictures are told.
/// </summary>
internal sealed class Agreement
{
    private const int Vps = 32, Sps = 33, Pps = 34;

    /// <summary>Recordings with the same sets.</summary>
    private sealed class Group
    {
        /// <summary>As they were, except for asking for the most that anyone needs.</summary>
        public required List<byte[]> Sets;
        public int Pictures;
        public bool Renumbered;
        public readonly Dictionary<(int Set, int Number), int> Numbers = [];
    }

    private readonly List<byte[]> entries;
    private readonly byte[]?[] startUp;
    // What belongs to an entry. None for H.264, and for one that no picture came with.
    private readonly Group?[] groups;
    private readonly Demand most;
    private readonly HashSet<(int Set, int Number)> taken = [];
    /// <summary>Everyone's sets, as the header has them.</summary>
    private readonly List<byte[]> sets;

    /// <param name="kinds">The sample entries that pictures came with, and how many came with each.</param>
    internal Agreement(IReadOnlyList<(byte[] Entry, int Pictures)> kinds)
    {
        entries = [.. kinds.Select(k => k.Entry)];
        startUp = new byte[]?[kinds.Count];
        groups = new Group?[kinds.Count];
        most = Demand.Most(kinds.Where(k => k.Pictures > 0).Select(k => k.Entry));
        var all = new List<Group>();
        for (var i = 0; i < kinds.Count; i++)
        {
            var (entry, pictures) = kinds[i];
            if (pictures == 0 || Picture.Packing(entry)?.Box != "hvcC") continue;
            var own = Picture.Sets(entry).Where(IsSet).Select(s => most.Raise(s)?.Raised ?? s).ToList();
            groups[i] = all.Find(g => g.Sets.Count == own.Count && g.Sets.Zip(own).All(p => p.First.AsSpan().SequenceEqual(p.Second)));
            if (groups[i] is null) all.Add(groups[i] = new() { Sets = own });
            groups[i]!.Pictures += pictures;
        }
        // Every picture of the others has to change, so the one with the most of them keeps its numbers.
        foreach (var (rank, group) in all.OrderByDescending(g => g.Pictures).Index())
        {
            group.Renumbered = rank > 0;
            group.Sets = group.Sets.ConvertAll(s => Fit(group, s));
        }
        sets = [.. all.SelectMany(g => g.Sets)];
    }

    internal bool Renumbers(int kind) => groups[kind] is { Renumbered: true };

    /// <summary>The sample entry with everyone's sets in it.</summary>
    internal byte[] Entry(byte[] entry)
    {
        if (sets.Count == 0 || Picture.Packing(entry)?.Box != "hvcC") return entry;
        var used = entries.Where((_, i) => groups[i] is not null).ToList();
        var w = new BoxWriter();
        w.Open(Encoding.Latin1.GetString(entry, 4, 4));
        w.Bytes(entry.AsSpan(8, 86 - 8));
        foreach (var (type, start, end) in Box.In(entry, 86, entry.Length))
        {
            // Dolby's players expect Dolby's data with every picture, and those made here have none.
            if (Dolby(type) && !used.TrueForAll(e => Box.In(e, 86, e.Length).Any(b => Dolby(b.Type)))) continue;
            w.Open(type);
            if (type == "hvcC") Header(w, entry[start..end], used.ConvertAll(Config)); else w.Bytes(entry.AsSpan(start, end - start));
            w.Close();
        }
        w.Close();
        return w.Done();

        static bool Dolby(string type) => type is "dvcC" or "dvvC" or "dvwC";
        static byte[] Config(byte[] entry) => Box.In(entry, 86, entry.Length).Where(b => b.Type == "hvcC").Select(b => entry[b.Start..b.End]).First();
    }

    /// <summary>What hvcC says has to hold for every recording.</summary>
    private void Header(BoxWriter w, byte[] own, List<byte[]> all)
    {
        const int tier = 0x20, layers = 0x38;
        var highest = all.MaxBy(h => h[1] & 31)!;       // by its profile, which says what a decoder has to be able to do
        w.U8(own[0]);
        w.U8((byte)(highest[1] | all.Max(h => h[1] & tier)));
        w.Bytes(highest.AsSpan(2, 10));
        w.U8((byte)Math.Max(most.Level, all.Max(h => h[12])));
        w.Bytes(own.AsSpan(13, 8));
        // How many layers there are at most, or that nobody knows.
        w.U8((byte)(own[21] & ~layers | (all.Exists(h => (h[21] & layers) == 0) ? 0 : all.Max(h => h[21] & layers))));

        var lists = new List<(int Head, List<byte[]> Pieces)>();
        for (int i = 0, p = 23; i < own[22]; i++)
        {
            lists.Add((own[p], []));
            int count = Box.U16(own, p + 1);
            for (p += 3; count > 0; count--) { lists[^1].Pieces.Add(own[(p + 2)..(p + 2 + Box.U16(own, p))]); p += 2 + lists[^1].Pieces[^1].Length; }
        }
        // The three kinds of sets come before anything else.
        foreach (var kind in (int[])[Pps, Sps, Vps])
        {
            var head = lists.Find(l => (l.Head & 63) == kind).Head | kind;
            lists.RemoveAll(l => (l.Head & 63) == kind);
            if (sets.FindAll(s => Kind(s) == kind) is { Count: > 0 } mine) lists.Insert(0, (head, mine));
        }
        w.U8((byte)lists.Count);
        foreach (var (head, pieces) in lists)
        {
            w.U8((byte)head);
            w.U16(pieces.Count);
            foreach (var p in pieces) { w.U16(p.Length); w.Bytes(p); }
        }
    }

    /// <summary>What goes in front of a picture that decoding can begin with.</summary>
    internal byte[]? StartUp(int kind)
    {
        if (startUp[kind] is not null || Picture.Packing(entries[kind]) is not (_, var prefix)) return startUp[kind];
        var own = Picture.Sets(entries[kind]);
        if (groups[kind] is { } group)
        {
            // Some encoders add a note with the numbers of the sets in use. Nobody needs it, and now it would be wrong.
            if (group.Renumbered) own.RemoveAll(s => s is [39 << 1, _, 129, ..]);
            own = own.ConvertAll(s => Fit(group, s));
        }
        return startUp[kind] = Picture.Pack(own, prefix);
    }

    /// <summary>What has to change in a stored picture. Null when nothing does.</summary>
    /// <param name="start">Decoding can begin with it, so start-up data goes in front.</param>
    /// <param name="fresh">Decoders should forget everything before it.</param>
    internal Change[]? Changes(int kind, SafeFileHandle file, long at, int size, bool start, bool fresh)
    {
        var (entry, group) = (entries[kind], groups[kind]);
        var changes = new List<Change>();
        // Windows takes a mark after that data for the start of another picture, one without a time.
        if (start && Picture.Mark(entry, file, at, size) is > 0 and var mark) changes.Add(new(0, mark, []));
        if (group is not null)
        {
            var prefix = Picture.Packing(entry)!.Value.Prefix;
            foreach (var piece in Picture.Pieces(entry, file, at, size))
            {
                if (piece.Kind > Pps || piece.Length < 4 || !IsBase(piece.Header)) continue;
                if (piece.Kind >= Vps)
                {
                    var own = Whole(piece);
                    if (Fit(group, own) is var set && !set.AsSpan().SequenceEqual(own)) Replace(piece, piece.Length, set);
                    continue;
                }
                var open = fresh && piece.Kind == Picture.OpenStart;
                if (!open && !group.Renumbered) continue;
                (int Length, byte[] New) first = !group.Renumbered ? (1, [piece.Start[0]])
                    : Renumber(piece.Start, piece.Start.Count == piece.Length, n => Number(group, Pps, n)) ?? Renumber(Whole(piece), true, n => Number(group, Pps, n))!.Value;
                if (open) first.New[0] = Picture.Fresh(first.New[0]);
                Replace(piece, first.Length, first.New);
            }

            byte[] Whole(Picture.Piece p)
            {
                var data = new byte[p.Length];
                for (var n = 0; n < data.Length;)
                    if (RandomAccess.Read(file, data.AsSpan(n), at + p.At + n) is > 0 and var got) n += got; else throw new EndOfStreamException();
                return data;
            }

            void Replace(Picture.Piece p, int length, byte[] made)
            {
                // Its length comes first.
                var whole = p.Length - length + made.Length;
                if (prefix < 4 && whole >> 8 * prefix != 0) throw Unlike();
                changes.Add(new(p.At - prefix, prefix + length, [.. Enumerable.Range(1, prefix).Select(i => (byte)(whole >> 8 * (prefix - i))), .. made]));
            }
        }
        return changes.Count > 0 ? [.. changes] : null;
    }

    /// <summary>
    /// The beginning of a slice, which is a picture or a part of one, with another PPS number: how many bytes it had, and
    /// the new ones. Null when that can't be told without more of the slice.
    /// </summary>
    internal static (int Length, byte[] New)? Renumber(ReadOnlySpan<byte> slice, bool whole, Func<int, int> number)
    {
        // The number follows one flag, or two where decoding can begin.
        var flags = (slice[0] >> 1 & 63) is >= 16 and <= 23 ? 2 : 1;
        var next = slice[2] << 8 | slice[3];
        var zeros = BitOperations.LeadingZeroCount((uint)next << 16 + flags);
        if (zeros > 6) return (2, slice[..2].ToArray());        // there are only 64 numbers, so this isn't one
        var own = ((next >> 15 - flags - 2 * zeros) & (2 << zeros) - 1) - 1;
        int value = number(own), used = flags + Bits.Length(own), bytes = (used + 7) / 8, rest = 8 * bytes - used;
        // The flags, the number, and what else is in its last byte.
        var bits = ((next >> 16 - flags) << Bits.Length(value) | value + 1) << rest | next >> 16 - 8 * bytes & (1 << rest) - 1;

        var made = new List<byte>(12) { slice[0], slice[1] };
        // A 3 has to follow every two zeros if a small number does, so that nothing looks like the beginning of a piece.
        // Where the zeros are not the same any more, those have to be set anew.
        int before = 0, after = 0, at = 2 + bytes;
        for (var i = 2; i < at; i++) before = slice[i] == 0 ? before + 1 : 0;
        for (var i = bytes + (Bits.Length(value) - Bits.Length(own)) / 8 - 1; i >= 0; i--) Put((byte)(bits >> 8 * i));
        while (before != after)
        {
            if (at == slice.Length)
            {
                if (!whole) return null;
                if (after > 0) made.Add(3);
                break;
            }
            var b = slice[at++];
            if (before >= 2 && b == 3) { before = 0; continue; }
            before = b == 0 ? before + 1 : 0;
            Put(b);
        }
        return (at, [.. made]);

        void Put(byte b)
        {
            if (after >= 2 && b <= 3) { made.Add(3); after = 0; }
            after = b == 0 ? after + 1 : 0;
            made.Add(b);
        }
    }

    /// <summary>A set as it is in the new file. Everything else is left alone.</summary>
    private byte[] Fit(Group group, byte[] set)
    {
        if (!IsSet(set) || !IsBase(set[0] << 8 | set[1])) return set;
        byte[]? made;
        if (Kind(set) == Pps)
        {
            var bits = new Bits(set);
            bits.Skip(16);
            bits.Change(n => Number(group, Pps, n));
            bits.Change(n => Number(group, Sps, n));
            made = bits.Over ? null : bits.Changed ? bits.Done() : set;
        }
        else made = most.Raise(set, (kind, n) => Number(group, kind, n))?.Raised;
        return made ?? (group.Renumbered ? throw Unlike() : set);
    }

    /// <summary>The number in the new file of a set that a group calls by its own.</summary>
    private int Number(Group group, int kind, int own)
    {
        if (group.Numbers.TryGetValue((kind, own), out var known)) return known;
        // Pictures name their PPS in their first bits. So that the rest of them can stay as it is, the new number has to
        // take as many bits, or whole bytes more. 0 takes one bit, and 15 to 30 take nine.
        IEnumerable<int> choices = !group.Renumbered ? [own] : Enumerable.Range(0, kind == Pps ? 64 : 16).Where(n => kind != Pps || (Bits.Length(n) - Bits.Length(own)) % 8 == 0);
        foreach (var n in choices)
            if (taken.Add((kind, n))) return group.Numbers[(kind, own)] = n;
        throw Unlike();
    }

    private static EditorException Unlike() => new("These clips come from too many different cameras or apps to be joined untouched. Choose another quality.");

    private static int Kind(byte[] piece) => piece[0] >> 1 & 63;
    private static bool IsSet(byte[] piece) => piece.Length > 2 && Kind(piece) is Vps or Sps or Pps;
    /// <summary>Not one that is only for a second eye. Whoever looks for those has data of its own about them.</summary>
    private static bool IsBase(int header) => (header >> 3 & 63) == 0;
}
