using System.Text.RegularExpressions;
using SimpleVideoEditor.Mp4;

namespace SimpleVideoEditor.Tests;

/// <summary>What recordings ask of a decoder, and that all of them ask for the same once they are joined.</summary>
public partial class HevcTests(ITestOutputHelper log) : Joining(log)
{
    private static bool Counts(byte[] piece) => (piece[0] >> 1 & 63) is 32 or 33;
    private static Demand Asks(byte[] piece) => default(Demand).Raise(piece)!.Value.Own;

    /// <summary>One with nothing out of turn, and one with all that x265 can do: layers, pictures far out of turn, a timetable.</summary>
    private static readonly Lazy<string> Few = new(() => Record("few.mp4", "bframes=0:ref=1:level-idc=51")),
        Many = new(() => Record("many.mp4", "bframes=4:b-pyramid=1:ref=4:temporal-layers=1:hrd=1:vbv-maxrate=3000:vbv-bufsize=3000"));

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
            var entry = Picture.Standard(Movie.Read(file).Video!.Entries[0]);
            var sets = Picture.Sets(entry);
            Assert.Equal([32, 33, 34], sets.Select(s => s[0] >> 1 & 63).Where(k => k is >= 32 and <= 34).Distinct());
            // Nothing is lost by taking it apart, and nothing changes when there is nothing to raise.
            foreach (var set in sets) Assert.Equal(set, new Bits(set).Done());
            var most = Demand.Most([entry]);
            Log.WriteLine($"{Path.GetFileName(file)}: {most}");
            Assert.True(most is { Level: >= 30 and <= 186, Kept: >= 1 and <= 15 } && most.Ahead <= most.Kept);
            Assert.Equal(entry, most.In(entry));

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
        var whole = Picture.Sets(Movie.Read(files[0]).Video!.Entries[0]).First(Counts);
        for (var length = 0; length < whole.Length - 6; length++) Assert.Null(new Demand(255, 15, 15).Raise(whole[..length]));
        var h264 = Picture.Standard(Movie.Read(Samples.Get("x264.mp4")).Video!.Entries[0]);
        Assert.Equal(default, Demand.Most([h264]));
        Assert.Equal(h264, new Demand(255, 15, 15).In(h264));
    }

    [Theory, InlineData(true), InlineData(false)]
    public void RecordingsThatNeedDifferentRoomAllAskForTheMost(bool made)
    {
        string few = Few.Value, many = Many.Value;
        Demand a = Demand.Most([Movie.Read(few).Video!.Entries[0]]), b = Demand.Most([Movie.Read(many).Video!.Entries[0]]);
        Assert.True(a.Level > b.Level && a.Kept < b.Kept && a.Ahead < b.Ahead, $"{a}, {b}");       // or this would prove nothing

        Check("reorder.mp4", [new(few, 3.5, 5), new(many, 4.1, 7.1), new(few, 7.1, 7.9), new(many, 0.5, 1.2)], remake: With(made));
        var file = Samples.Output((made ? "made-" : "joined-") + "reorder.mp4");
        var (track, pictures) = Pieces(file);
        var starts = Enumerable.Range(0, track.Count).Where(track.IsKey).Select(i => pictures[i].Where(Counts).ToList()).ToList();
        Assert.All(starts, s => Assert.Equal([32, 33], s.Select(p => p[0] >> 1 & 63)));
        // The pictures that were made again may ask for even more.
        var most = Demand.Most([track.Entries[0]]);
        Assert.True(most.Level >= a.Level && most.Kept >= b.Kept && most.Ahead >= b.Ahead, $"{most}");
        if (!made) Assert.Equal(new Demand(a.Level, b.Kept, b.Ahead), most);
        Assert.Equal(most.Level, track.Entries[0][track.Entries[0].AsSpan().IndexOf("hvcC"u8) + 4 + 12]);
        Assert.All(Picture.Sets(track.Entries[0]).Where(Counts).Concat(starts.SelectMany(s => s)), p => Assert.Equal(most, Asks(p)));
        Log.WriteLine($"{a} and {b} became {most} in {starts.Count} places");

        // As ffmpeg reads them, every other word of theirs still says the same.
        HashSet<string> before = [.. Words(few), .. Words(many)], after = [.. Words(file)];
        Assert.True(before.Count == 4 && before.All(w => w.Length > 200), string.Join('\n', before));
        if (made) Assert.Subset(after, before); else Assert.Equal(before.Order(), after.Order());
    }

    /// <summary>Every VPS and SPS of a video in words, without the numbers that joining raises, and the zeros that fill up the last byte.</summary>
    private static IEnumerable<string> Words(string file)
    {
        var text = Samples.Text(Samples.Run("bash", "-c", "ffmpeg -v info -nostats -nostdin -i \"$0\" -map 0:v -c copy -bsf:v filter_units=pass_types=32-33,trace_headers -f null - 2>&1", file));
        var sets = new List<List<string>>();
        List<string>? set = null;
        foreach (Match m in Word().Matches(text))
            if (m.Groups["title"] is { Success: true, Value: var title })
            {
                set = title is "Video Parameter Set" or "Sequence Parameter Set" ? [title] : null;
                if (set is not null) sets.Add(set);
            }
            else if (!Raised().IsMatch(m.Groups["name"].Value)) set?.Add($"{m.Groups["name"].Value} = {m.Groups["value"].Value}");
        return sets.Select(s => string.Join('\n', s));
    }

    [GeneratedRegex(@"^\[trace_headers[^\]]*\] (?:\d+ +(?<name>\S+) .*= (?<value>-?\d+)|(?<title>[A-Z].*?))\s*$", RegexOptions.Multiline)] private static partial Regex Word();
    [GeneratedRegex("^(general_level_idc|[vs]ps_max_(dec_pic_buffering_minus1|num_reorder_pics).*|rbsp_alignment_zero_bit)$")] private static partial Regex Raised();
}
