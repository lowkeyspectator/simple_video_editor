using SimpleVideoEditor.Mp4;

namespace SimpleVideoEditor.Tests;

/// <summary>With the other index in front of it, a file has to have the same pictures at the same times.</summary>
public class FrontTests
{
    [Theory, InlineData("x264.mp4"), InlineData("x264.mov"), InlineData("camera.mov"), InlineData("trimmed.mp4"), InlineData("late.mp4"), InlineData("opengop.mp4"), InlineData("hevc.mp4"), InlineData("hdr.mp4"), InlineData("rotated.mp4"),
        InlineData("uneven.mp4"), InlineData("fast60.mp4"), InlineData("ntsc.mp4"), InlineData("av1.mp4"), InlineData("macreel.mp4"), InlineData("silent.mp4")]
    public void HasTheSamePictures(string name) => Compare(Samples.Get(name), Path.GetFileNameWithoutExtension(name));

    [Theory, InlineData("apple-original.mp4"), InlineData("apple-hevc.mp4"), InlineData("android-hevc-open-gop.mp4")]
    public void HasTheSamePicturesOfOtherSystems(string name) => Compare(Samples.Other(name), Path.GetFileNameWithoutExtension(name));

    /// <summary>A video whose second part has settings of its own in the index. Our own joins never need that, but others' do.</summary>
    [Fact]
    public void KeepsTheSettingsOfEachPart()
    {
        var data = File.ReadAllBytes(Samples.Get("x264.mp4"));
        var (_, from, to) = Box.In(data, 0, data.Length).First(b => b.Type == "moov");
        var w = new BoxWriter();
        w.Open("moov");
        Copy(from, to, false);
        w.Close();
        // The old index becomes empty space, so that nothing moves.
        "free"u8.CopyTo(data.AsSpan(from - 4));
        var file = Samples.Output("two-settings.mp4");
        File.WriteAllBytes(file, [.. data, .. w.Done()]);
        var entries = Movie.Read(file).Video!.EntryOf!;
        Assert.Equal([0, 1], entries.Distinct().Select(e => (int)e));
        Compare(file, "two-settings");
        File.Delete(file);

        void Copy(int start, int end, bool pictures)
        {
            foreach (var (type, s, e) in Box.In(data, start, end))
            {
                w.Open(type);
                if (type == "trak") Copy(s, e, data.AsSpan(s, e - s).IndexOf("vmhd"u8) > 0);
                else if (type is "mdia" or "minf" or "stbl") Copy(s, e, pictures);
                else if (pictures && type == "stsd") { w.U32(0); w.U32(2); w.Bytes(data.AsSpan(s + 8, e - s - 8)); w.Bytes(data.AsSpan(s + 8, e - s - 8)); }
                else if (pictures && type == "stsc")
                {
                    var rows = Enumerable.Range(0, (e - s - 8) / 12).Select(i => (First: Box.U32(data, s + 8 + 12 * i), Count: Box.U32(data, s + 12 + 12 * i))).ToList();
                    const uint second = 50;
                    var before = rows.FindAll(r => r.First < second);
                    var after = rows.FindAll(r => r.First > second);
                    w.U32(0); w.U32(rows.Count(r => r.First != second) + 1);
                    foreach (var (first, count) in before) { w.U32(first); w.U32(count); w.U32(1); }
                    w.U32(second); w.U32(rows.Last(r => r.First <= second).Count); w.U32(2);
                    foreach (var (first, count) in after) { w.U32(first); w.U32(count); w.U32(2); }
                }
                else w.Bytes(data.AsSpan(s, e - s));
                w.Close();
            }
        }
    }

    private static void Compare(string file, string name)
    {
        var front = Front.Of(file, 0, 0)!;
        var made = Samples.Output($"front-{name}.mp4");
        File.WriteAllBytes(made, [.. front, .. File.ReadAllBytes(file)]);
        Assert.Equal(Packets(file), Packets(made));
        Movie before = Movie.Read(file), after = Movie.Read(made);
        Assert.Null(after.Sound);
        Assert.Equal(before.Video!.ShownTimes().All, after.Video!.ShownTimes().All);
        Assert.Equal(before.Video.Offsets.Select(o => o + front.Length), after.Video.Offsets);
        Assert.Equal(before.Video.EntryOf, after.Video.EntryOf);
        Assert.Equal((before.Video.Rotation, before.Video.Shown, before.Video.Codec), (after.Video.Rotation, after.Video.Shown, after.Video.Codec));
        File.Delete(made);
    }

    private static string Packets(string file) =>
        Samples.Text(Samples.Run("ffprobe", "-v", "error", "-select_streams", "v", "-show_data_hash", "md5", "-show_entries", "packet=pts_time,dts_time,duration_time,size,flags,data_hash", "-of", "csv=p=0", file));

    [Theory, InlineData("x264.mp4", 1000, 10_000, false), InlineData("x264.mp4", 1000, 300, true), InlineData("fast60.mp4", 1000, 10_000, false), InlineData("fast60.mp4", 100, 10_000, true), InlineData("fragmented.mp4", 0, 0, false), InlineData("x264.mkv", 0, 0, false)]
    public void OnlyHelpsWhereAListIsLong(string name, int pictures, int others, bool helps) => Assert.Equal(helps, Front.Of(Samples.Get(name), pictures, others) is not null);
}
