using System.Text.RegularExpressions;
using SimpleVideoEditor.Mp4;

namespace SimpleVideoEditor.Tests;

/// <summary>What HEVC recordings tell decoders before their pictures, and how those that say different things share a file.</summary>
public partial class HevcTests(ITestOutputHelper log) : Joining(log)
{
    private static int Kind(byte[] piece) => piece[0] >> 1 & 63;
    private static bool Counts(byte[] piece) => Kind(piece) is 32 or 33;
    private static Demand Asks(byte[] piece) => default(Demand).Raise(piece)!.Value.Own;
    private static byte[] Entry(string file) => Picture.Standard(Movie.Read(file).Video!.Entries[0]);

    /// <summary>
    /// Two that have as little in common as x265 can manage: one with nothing out of turn and large blocks, and one with
    /// small blocks, layers, pictures far out of turn and a timetable.
    /// </summary>
    private static readonly Lazy<string> Few = new(() => Record("few.mp4", "bframes=0:ref=1:level-idc=51:ctu=64:sao=0:signhide=0:strong-intra-smoothing=0:weightp=0:slices=2")),
        Many = new(() => Record("many.mp4", "bframes=4:b-pyramid=1:ref=4:temporal-layers=1:hrd=1:vbv-maxrate=3000:vbv-bufsize=3000:ctu=16:rect=1:amp=1:tskip=1:weightb=1"));

    private static string Record(string name, string how)
    {
        var file = Samples.Output(name);
        Samples.Run("ffmpeg", "-v", "error", "-nostdin", "-y", "-i", Samples.Get("count30.mp4"), "-t", "8", "-c:a", "copy", "-c:v", "libx265", "-preset", "superfast",
            "-x265-params", $"log-level=none:keyint=60:min-keyint=60:open-gop=0:{how}", "-tag:v", "hvc1", file);
        return file;
    }

    [Fact]
    public void StartUpDataComesBackAsItWas()
    {
        string[] files = [Samples.Get("hevc.mp4"), Samples.Get("hevc-open.mp4"), Samples.Get("hdr.mp4"), Samples.Other("apple-hevc.mp4"), Samples.Other("android-hevc-open-gop.mp4"), Few.Value, Many.Value];
        foreach (var file in files)
        {
            var entry = Entry(file);
            var sets = Picture.Sets(entry);
            Assert.Equal([32, 33, 34], sets.Select(Kind).Where(k => k is >= 32 and <= 34).Distinct());
            // Nothing is lost by taking it apart, and nothing changes when there is nothing to raise.
            foreach (var set in sets) Assert.Equal(set, new Bits(set).Done());
            var most = Demand.Most([entry]);
            Log.WriteLine($"{Path.GetFileName(file)}: {most}");
            Assert.True(most is { Level: >= 30 and <= 186, Kept: >= 1 and <= 15 } && most.Ahead <= most.Kept);
            Assert.Equal(entry, new Agreement([(entry, 1), (entry, 2)]).Entry(entry));

            foreach (var set in sets.Where(Counts))
                for (var kept = 0; kept <= 15; kept++)
                {
                    var least = new Demand(90 + kept, kept, kept / 2);
                    var raised = least.Raise(set)!.Value.Raised;
                    var own = Asks(set);
                    Assert.Equal(new Demand(Math.Max(own.Level, least.Level), Math.Max(own.Kept, least.Kept), Math.Max(own.Ahead, least.Ahead)), Asks(raised));
                    // Nothing in it may look like the beginning of a piece.
                    for (var i = 2; i < raised.Length; i++) Assert.False(raised[i - 2] == 0 && raised[i - 1] == 0 && raised[i] < 3);
                }
        }
        // Damaged data, and what isn't HEVC, is left alone.
        var whole = Picture.Sets(Entry(files[0])).First(Counts);
        for (var length = 0; length < whole.Length - 6; length++) Assert.Null(new Demand(255, 15, 15).Raise(whole[..length]));
        var h264 = Entry(Samples.Get("x264.mp4"));
        Assert.Equal(default, Demand.Most([h264]));
        Assert.Equal(h264, new Agreement([(h264, 1), (Entry(files[0]), 1)]).Entry(h264));
    }

    [Theory, InlineData(true), InlineData(false)]
    public void RecordingsWithOtherSettingsShareAFile(bool made)
    {
        string few = Few.Value, many = Many.Value;
        Demand a = Demand.Most([Entry(few)]), b = Demand.Most([Entry(many)]);
        Assert.True(a.Level > b.Level && a.Kept < b.Kept && a.Ahead < b.Ahead, $"{a}, {b}");       // or this would prove nothing

        Check("reorder.mp4", [new(few, 3.5, 5), new(many, 4.1, 7.1), new(few, 7.1, 7.9), new(many, 0.5, 1.2)], remake: With(made));
        var file = Samples.Output((made ? "made-" : "joined-") + "reorder.mp4");
        Assert.Equal(made ? 9 : 6, Settled(file));

        var (track, pictures) = Pieces(file);
        var starts = Enumerable.Range(0, track.Count).Where(track.IsKey).Select(i => pictures[i].Where(Counts).ToList()).ToList();
        Assert.All(starts, s => Assert.Equal([32, 33], s.Select(Kind)));
        // The pictures that were made again may ask for even more.
        var most = Demand.Most([track.Entries[0]]);
        Assert.True(most.Level >= a.Level && most.Kept >= b.Kept && most.Ahead >= b.Ahead, $"{most}");
        if (!made) Assert.Equal(new Demand(a.Level, b.Kept, b.Ahead), most);
        Assert.Equal(most.Level, track.Entries[0][track.Entries[0].AsSpan().IndexOf("hvcC"u8) + 4 + 12]);
        Assert.All(Picture.Sets(track.Entries[0]).Where(Counts).Concat(starts.SelectMany(s => s)), p => Assert.Equal(most, Asks(p)));
        Log.WriteLine($"{a} and {b} became {most} in {starts.Count} places");

        // As ffmpeg reads them, every other word of theirs still says the same.
        HashSet<string> before = [.. Words(few), .. Words(many)], after = [.. Words(file)];
        Assert.True(before.Count == 6 && before.All(w => w.Length > 200), string.Join('\n', before));
        if (made) Assert.Subset(after, before); else Assert.Equal(before.Order(), after.Order());
    }

    /// <summary>Most of its key pictures come before a few that are shown earlier and lean on the one before.</summary>
    [Theory, InlineData(true), InlineData(false)]
    public void OpenKeyPicturesStayWhatTheyAre(bool made)
    {
        Check("open-hevc.mp4", [new(Samples.Get("hevc-open.mp4"), 1.5, 9.7), new(Few.Value, 2.5, 7.3)], remake: With(made));
        Settled(Samples.Output((made ? "made-" : "joined-") + "open-hevc.mp4"));
    }

    [Theory, InlineData(true), InlineData(false)]
    public void JoinedOnesCanBeJoinedAgain(bool made)
    {
        var once = Samples.Output(made ? "once-made-hevc.mp4" : "once-hevc.mp4");
        Splicer.Join([new(Few.Value, 1.5, 5), new(Many.Value, 2.7, 7.1)], once, remake: With(made));
        // First it has the most pictures and keeps its numbers, then another recording does.
        Check("twice-hevc.mp4", [new(once, 0.2, 7.1), new(Samples.Get("hevc.mp4"), 5.1, 6.5)], remake: With(made), hidden: 4);
        Settled(Samples.Output((made ? "made-" : "joined-") + "twice-hevc.mp4"));
        Check("thrice-hevc.mp4", [new(Samples.Get("hevc.mp4"), 0.5, 12.5), new(once, 2.1, 5.3), new(Many.Value, 4.1, 5.1)], remake: With(made), hidden: 4);
        Settled(Samples.Output((made ? "made-" : "joined-") + "thrice-hevc.mp4"));
    }

    /// <summary>Everyone's VPS, SPS and PPS are in the header, each with a number of its own, and pictures name those they came with. Gives how many there are.</summary>
    private static int Settled(string file)
    {
        var (track, pictures) = Pieces(file);
        var header = Picture.Sets(track.Entries[0]).Where(s => Kind(s) <= 34).ToList();
        var numbers = header.ConvertAll(s => (Kind: Kind(s), Numbers: Numbers(s)));
        Assert.Equal(numbers.Count, numbers.Select(n => (n.Kind, n.Numbers.Own)).Distinct().Count());
        Assert.All(numbers.Where(n => n.Kind > 32), n => Assert.Contains((n.Kind - 1, n.Numbers.On), numbers.Select(m => (m.Kind, m.Numbers.Own))));
        HashSet<int> now = [];
        for (var i = 0; i < track.Count; i++)
        {
            var sets = pictures[i].Where(p => Kind(p) is >= 32 and <= 34).ToList();
            Assert.All(sets, s => Assert.Contains(header, h => h.AsSpan().SequenceEqual(s)));
            if (track.IsKey(i)) now = [.. sets.Where(s => Kind(s) == 34).Select(s => Numbers(s).Own)];
            var named = pictures[i].Where(p => Kind(p) < 32).Select(Named).ToHashSet();
            Assert.True(named.IsSubsetOf(now), $"Picture {i} names {string.Join(" and ", named)}, but it came with {string.Join(" and ", now)}");
        }
        return header.Count;
    }

    /// <summary>A set's own number, and that of the set it builds on.</summary>
    private static (int Own, int On) Numbers(byte[] set)
    {
        var bits = new Bits(set);
        bits.Skip(16);
        if (Kind(set) == 34) { var own = bits.Number(); return (own, bits.Number()); }
        var vps = bits.Take(4);
        if (Kind(set) == 32) return (vps, vps);
        var below = bits.Take(3);
        bits.Skip(1 + 88 + 8);
        if (below > 0)
        {
            var more = 2 * (8 - below);
            for (var i = 0; i < below; i++) more += bits.Take(1) * 88 + bits.Take(1) * 8;
            bits.Skip(more);
        }
        return (bits.Number(), vps);
    }

    /// <summary>The PPS that a picture, or a part of one, was made with.</summary>
    private static int Named(byte[] slice)
    {
        var bits = new Bits(slice[..Math.Min(slice.Length, 12)]);
        bits.Skip(Kind(slice) is >= 16 and <= 23 ? 18 : 17);
        return bits.Number();
    }

    [Fact]
    public void PicturesLearnTheirNewNumber()
    {
        var random = new Random(5);
        var count = 0;
        foreach (var file in (string[])[Few.Value, Many.Value, Samples.Get("hdr.mp4"), Samples.Other("android-hevc-open-gop.mp4")])
            foreach (var slice in Pieces(file).Pictures.SelectMany(p => p).Where(p => Kind(p) < 32)) Same(slice);
        Assert.True(count > 1000);
        // Zeros need care, and real ones don't have many of them.
        for (var i = 0; i < 50_000; i++)
        {
            var kind = random.GetItems([0, 1, 8, 9, 16, 19, 20, 21], 1)[0];
            int own = random.GetItems([0, 0, 0, 1, 2, 3, 6, 7, 15, 30, 31, 62, 63], 1)[0], used = (kind >= 16 ? 2 : 1) + Bits.Length(own), rest = (8 - used % 8) % 8;
            var bits = (random.Next(kind >= 16 ? 4 : 2) << Bits.Length(own) | own + 1) << rest | random.Next(1 << rest);
            byte[] raw = [.. used > 8 ? (byte[])[(byte)(bits >> 8), (byte)bits] : [(byte)bits], .. random.GetItems<byte>([0, 0, 0, 1, 2, 3, 3, 4, 255], random.Next(1, 30)), (byte)random.Next(1, 256)];
            var stored = new List<byte> { (byte)(kind << 1), 1 };
            var zeros = 0;
            foreach (var b in raw)
            {
                if (zeros == 2 && b <= 3) { stored.Add(3); zeros = 0; }
                zeros = b == 0 ? zeros + 1 : 0;
                stored.Add(b);
            }
            Assert.Equal(own, Named([.. stored]));
            if (stored.Count > 3) Same([.. stored]);
        }

        // The slow way is to take all of it apart, bit by bit.
        void Same(byte[] slice)
        {
            var own = Named(slice);
            var other = random.GetItems([.. Enumerable.Range(0, 64).Where(n => (Bits.Length(n) - Bits.Length(own)) % 8 == 0)], 1)[0];
            var bits = new Bits(slice);
            bits.Skip(Kind(slice) is >= 16 and <= 23 ? 18 : 17);
            Assert.Equal(own, bits.Change(_ => other));
            var start = slice.AsSpan(0, Math.Min(slice.Length, 24));
            var (length, made) = Agreement.Renumber(start, start.Length == slice.Length, n => n == own ? other : -1) ?? Agreement.Renumber(slice, true, _ => other)!.Value;
            byte[] whole = [.. made, .. slice[length..]];
            Assert.Equal(bits.Done(), whole);
            Assert.Equal(other, Named(whole));
            count++;
        }
    }

    [Fact]
    public void DolbyVisionNeedsEveryPictureToHaveIt()
    {
        byte[] plain = Entry(Samples.Get("hdr.mp4")), other = Entry(Many.Value);
        var w = new BoxWriter();
        w.Open("hvc1");
        w.Bytes(plain.AsSpan(8));
        w.Open("dvvC"); w.Zero(24); w.Close();
        w.Close();
        var dolby = w.Done();
        Assert.Equal(dolby, new Agreement([(dolby, 5), (dolby, 1)]).Entry(dolby));
        Assert.Equal(plain, new Agreement([(dolby, 5), (plain, 1)]).Entry(dolby));
        Assert.DoesNotContain("dvvC", System.Text.Encoding.Latin1.GetString(new Agreement([(dolby, 5), (other, 1)]).Entry(dolby)));
        // Nor is anything promised for a recording that no picture is left of.
        Assert.Equal(plain, new Agreement([(dolby, 0), (plain, 1)]).Entry(dolby));
        Assert.Equal(plain, new Agreement([(other, 0), (plain, 1)]).Entry(plain));
    }

    /// <summary>Every VPS, SPS and PPS of a video in words, without the numbers that joining raises, and the zeros that fill up the last byte.</summary>
    private static IEnumerable<string> Words(string file)
    {
        var text = Samples.Text(Samples.Run("bash", "-c", "ffmpeg -v info -nostats -nostdin -i \"$0\" -map 0:v -c copy -bsf:v filter_units=pass_types=32-34,trace_headers -f null - 2>&1", file));
        var sets = new List<List<string>>();
        List<string>? set = null;
        foreach (Match m in Word().Matches(text))
            if (m.Groups["title"] is { Success: true, Value: var title })
            {
                set = title is "Video Parameter Set" or "Sequence Parameter Set" or "Picture Parameter Set" ? [title] : null;
                if (set is not null) sets.Add(set);
            }
            else if (!Changed().IsMatch(m.Groups["name"].Value)) set?.Add($"{m.Groups["name"].Value} = {m.Groups["value"].Value}");
        return sets.Select(s => string.Join('\n', s));
    }

    [GeneratedRegex(@"^\[trace_headers[^\]]*\] (?:\d+ +(?<name>\S+) .*= (?<value>-?\d+)|(?<title>[A-Z].*?))\s*$", RegexOptions.Multiline)] private static partial Regex Word();
    [GeneratedRegex("^(general_level_idc|[vs]ps_max_(dec_pic_buffering_minus1|num_reorder_pics).*|rbsp_alignment_zero_bit|[vsp]ps_(video|seq|pic)_parameter_set_id)$")] private static partial Regex Changed();
}
