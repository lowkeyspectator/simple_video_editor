using System.Diagnostics;
using SimpleVideoEditor.Mp4;

namespace SimpleVideoEditor.Tests;

/// <summary>Not at the same time as other tests, which would be measured along with it.</summary>
[CollectionDefinition("alone", DisableParallelization = true)]
public class Alone;

/// <summary>
/// What very long videos and lists cost. The numbers are for reading in the log; the limits only catch what has become
/// many times worse, because these machines are slow and never the same.
/// </summary>
[Collection("alone")]
public class SpeedTests
{
    // The runner only prints what a test writes to its own log when that test fails.
    private static readonly TextWriter log = Console.Out;
    private static readonly string folder = Directory.CreateTempSubdirectory("simple_video_editor-long-").FullName;

    /// <summary>A real recording over and over, without encoding it again.</summary>
    private static string Repeat(string name, string output, int seconds, params string[] sound)
    {
        var file = Path.Combine(folder, output);
        if (!File.Exists(file)) Samples.Run("ffmpeg", ["-v", "fatal", "-nostdin", "-y", "-stream_loop", "-1", "-i", Samples.Get(name), "-t", $"{seconds}", "-c", "copy", .. sound, file]);
        return file;
    }

    /// <summary>Runs something a few times. Gives the shortest time, what it allocates, and what stays in memory after the first time.</summary>
    private (double Ms, double Made, double Kept) Measure<T>(string what, Func<T> work, int times = 3)
    {
        double ms = double.MaxValue, made = 0, kept = 0;
        for (var i = 0; i < times; i++)
        {
            var before = GC.GetTotalMemory(true);
            var allocated = GC.GetTotalAllocatedBytes(true);
            var clock = Stopwatch.StartNew();
            var result = work();
            ms = Math.Min(ms, clock.Elapsed.TotalMilliseconds);
            made = (GC.GetTotalAllocatedBytes(true) - allocated) / 1e6;
            if (i == 0) kept = (GC.GetTotalMemory(true) - before) / 1e6;       // later, the one before is still there
            GC.KeepAlive(result);
        }
        log.WriteLine($"{what}: {ms:0.0} ms, {made:0.0} MB made, {kept:0.0} MB kept");
        return (ms, made, kept);
    }

    [Fact]
    public void OpensAVideoOfThreeHours()
    {
        var file = Repeat("fast60.mp4", "long.mp4", 3 * 3600);
        var movie = Movie.Read(file);
        log.WriteLine($"{new FileInfo(file).Length / 1e6:0} MB, {movie.Video!.Count} pictures, {movie.Sound!.Count} packets of sound, {movie.Duration:0.0} s");
        Measure("index", () => Movie.Read(file));
        Measure("times", () => MediaInfo.From(movie));
        Measure("both", () => MediaInfo.From(Movie.Read(file)));

        var size = new FileInfo(file).Length;
        var n = 0;
        Measure("safe copy", () => new Store(Path.Combine(folder, $"home{n++}")).Protect(new Shot { Path = file, Start = 9000.4, End = 9008, SourceDuration = movie.Duration, SourceSize = size }));
        var whole = Path.Combine(folder, "whole.mp4");
        Measure("copying nearly all of it", () => { Splicer.Join([new(file, 1.5, movie.Duration - 1.5)], whole); return 0; }, 1);
        File.Delete(whole);
    }

    [Fact]
    public void OpensACameraFileWithUncompressedSound()
    {
        var file = Repeat("x264.mp4", "camera.mov", 300, "-c:a", "pcm_s16le");
        var movie = Movie.Read(file);
        log.WriteLine($"{movie.Sound!.Count} pieces of uncompressed sound");
        Assert.True(movie.Sound.Loose);
        Assert.InRange(movie.Sound.Count, 1, 50_000);           // fourteen million samples
        Assert.Equal(300, movie.Sound.Duration, 0.1);
        Assert.NotNull(Splicer.Obstacle(movie, movie, movie));
        var (_, made, _) = Measure("five minutes with uncompressed sound", () => MediaInfo.From(Movie.Read(file)));
        Assert.True(made < 50, $"{made} MB");
    }

    [Fact]
    public void KeepsFiveHundredClips()
    {
        var home = Path.Combine(folder, "list");
        var random = new Random(1);
        var shots = Enumerable.Range(0, 500).Select(i => new Shot
        {
            Path = Path.Combine(folder, $"Some video with a long name {i % 40}.mp4"), Title = $"Some video with a long name {i % 40}", Start = random.NextDouble() * 1000, End = 1001 + i,
            SourceDuration = 3600, SourceSize = 123456789, Copy = new($"{Guid.NewGuid():D}-1-2.mp4", 1, 2000),
        }).ToList();
        var store = new Store(home);
        Measure("saving", () => { store.Save(shots); return 0; });
        Measure("loading", () => new Store(home).Load());
        Measure("looking for the footage", () => store.Locate(shots));
    }

    [Fact]
    public void JoinsTwoHundredClips()
    {
        var random = new Random(5);
        var cuts = Enumerable.Range(0, 200).Select(i =>
        {
            var start = random.Next(0, 480) / 60.0;
            return new Cut(Samples.Get("fast60.mp4"), start, start + random.Next(30, 120) / 60.0);
        }).ToList();
        var output = Path.Combine(folder, "many.mp4");
        Measure("joining 200 clips", () => { Splicer.Join(cuts, output); return 0; });
        Measure("deciding what to make again", () => { IReadOnlyList<Patch>? wanted = null; Splicer.Join(cuts, output, remake: (_, patches, _, _) => { wanted = patches; return null; }); return wanted; });
        var far = Enumerable.Range(0, 200).Select(i => new Cut(Repeat("fast60.mp4", "long.mp4", 3 * 3600), i * 50 + 1.3, i * 50 + 9.7)).ToList();
        Measure("joining 200 clips from three hours", () => { Splicer.Join(far, output); return 0; }, 1);
        Measure("deciding for 200 clips from three hours", () => { Splicer.Join(far, output, remake: (_, _, _, _) => null); return 0; }, 1);
    }
}
