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

    /// <summary>Clips from two cameras, whose settings differ.</summary>
    [Fact]
    public void KeepsTheSettingsOfEachCamera()
    {
        var file = Samples.Output("two-cameras.mp4");
        Splicer.Join([new(Samples.Get("x264.mp4"), 3.5, 5), new(Samples.Get("count30.mp4"), 10.2, 12.2), new(Samples.Get("x264.mp4"), 7.1, 8)], file);
        Assert.NotNull(Movie.Read(file).Video!.EntryOf);
        Compare(file, "two-cameras");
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
