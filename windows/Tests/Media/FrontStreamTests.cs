using System.Buffers.Binary;
using System.Diagnostics;
using SimpleVideoEditor.Mp4;

namespace SimpleVideoEditor.Media.Tests;

/// <summary>With another index in front of a long video, Windows has to find the same pictures in it, only sooner.</summary>
internal static class FrontStreamTests
{
    private static readonly (int, int) always = (0, 0), never = (int.MaxValue, int.MaxValue), usual = FrontStream.Lines;

    public static async Task All(Engine engine)
    {
        foreach (var file in new[] { "x264.mp4", "x264.mov", "camera.mov", "trimmed.mp4", "late.mp4", "opengop.mp4", "hevc.mp4", "hdr.mp4", "uneven.mp4", "rotated.mp4", "macreel.mp4", "fast60.mp4" }.Select(Films.At).Concat(new[] { "apple-original.mp4", "apple-hevc.mp4", "android-hevc-open-gop.mp4" }.Select(Films.Other)))
            await Check.Run($"Another index for {Path.GetFileName(file)}", () => Same(file));
        await Check.Run("Another index for three hours", () => Hours(engine));
        await Check.Run("Another index beyond 4 GB", Huge);
        await Check.Run("Lets go of a file that has another index", LetsGo);
    }

    /// <summary>Looks at videos with the other index, or without.</summary>
    private static T With<T>((int, int) lines, Func<T> what)
    {
        FrontStream.Forget();
        FrontStream.Lines = lines;
        try { return what(); }
        finally { FrontStream.Lines = usual; FrontStream.Forget(); }
    }

    private static void Same(string file)
    {
        MediaInfo video;
        try { video = Films.Open(file); }
        catch (MissingCodecException e) { throw new NotHere(e.Message); }
        Check.That(Front.Of(video.Playable, 0, 0) is not null, "there is none");
        var chance = new Random(6);
        var count = video.Frames.Count;
        int[] places = [.. Enumerable.Range(0, 50), .. Enumerable.Range(count - 20, 20), .. Enumerable.Range(0, 40).Select(_ => chance.Next(count))];
        using var gpu = new Gpu(software: true);
        List<(double Time, byte[] Pixels)> Look()
        {
            using var reader = new PictureReader(video, gpu);
            using var eye = new Eye(gpu, video);
            return [.. places.Select(i => (reader.At(video.Frames.At(i))?.Time ?? -1, eye.Look(video.Frames.At(i))))];
        }
        List<(double Time, byte[] Pixels)> theirs = With(never, Look), ours = With(always, Look);
        var off = theirs.Zip(ours).Max(p => Math.Abs(p.First.Time - p.Second.Time));
        var others = theirs.Zip(ours).Count(p => p.First.Pixels.Length == 0 || !p.First.Pixels.AsSpan().SequenceEqual(p.Second.Pixels));
        Check.That(off < 0.000001 && others == 0, $"{others} of {places.Length} pictures are others, and their times are up to {off:0.000000} off");
    }

    private static async Task Hours(Engine engine)
    {
        const int times = 1080;
        var file = await Task.Run(() => AacReaderTests.Film(Films.At("fast60.mp4"), times));
        var few = Movie.Read(Films.At("fast60.mp4")).Video!.Count;
        var watch = Stopwatch.StartNew();
        double Took(Action what) { watch.Restart(); what(); return watch.Elapsed.TotalMilliseconds; }
        double[] minutes = [0.5, 15, 60, 120, 179];

        foreach (var (name, lines) in new[] { ("Windows' way", never), ("another index", usual) })
        {
            FrontStream.Forget();
            FrontStream.Lines = lines;
            try
            {
                watch.Restart();
                var video = await engine.OpenAsync(file);
                Check.Note($"{name}: opens {video.Duration / 3600:0.00} hours with {video.Frames.Count} pictures in {watch.ElapsedMilliseconds} ms");
                await Task.Run(() =>
                {
                    using var gpu = new Gpu(software: true);
                    using var reader = new PictureReader(video, gpu);
                    reader.At(0);
                    var opening = Enumerable.Range(0, 3).Select(_ => Took(() => new PictureReader(video, gpu).Dispose())).Min();
                    // To pictures that can be decoded on their own, where the parts begin.
                    var jumps = minutes.Select(m => Enumerable.Range(0, 5).Select(i => Took(() => reader.At(video.Frames.At((int)(m * 6 / 1.0017 + i % 2) * few)))).Order().ElementAt(2)).ToList();
                    reader.At(video.Frames.At(200 * few));
                    var row = Took(() => { for (var i = 1; i <= 1000; i++) reader.At(video.Frames.At(200 * few + i)); });
                    Check.Note($"{name}: a reader is ready in {opening:0} ms, jumps to minute {string.Join(", ", minutes.Zip(jumps).Select(p => $"{p.First} in {p.Second:0}"))} ms, and gives 1000 pictures in {row:0} ms");
                    if (lines == usual) Check.That(jumps.Max() < 100, $"a jump took {jumps.Max():0} ms");
                    using var eye = new Eye(gpu, video);
                    var chance = new Random(7);
                    var wrong = Enumerable.Range(0, 25).Select(_ => chance.Next(video.Frames.Count)).Count(n => eye.Number(video.Frames.At(n)) != Math.Max(0, n % few - 1));
                    Check.That(wrong == 0, $"{wrong} wrong pictures");
                });
                watch.Restart();
                var small = await Task.WhenAll(Enumerable.Range(0, 30).Select(i => engine.PictureAsync(new(file, video.Duration * i / 30, 320))));
                Check.That(small.All(p => p is not null), "small pictures are missing");
                Check.Note($"{name}: 30 small pictures of the whole film in {watch.ElapsedMilliseconds} ms");
            }
            finally { FrontStream.Lines = usual; FrontStream.Forget(); }
        }
    }

    /// <summary>A file with five billion bytes of nothing before its pictures. Windows doesn't really store those.</summary>
    private static void Huge()
    {
        const long gap = 5_000_000_000;
        var small = File.ReadAllBytes(Films.At("fast60.mp4"));
        var index = Front.Of(Films.At("fast60.mp4"), 0, 0)!;
        Move(index, 0, index.Length);
        BinaryPrimitives.WriteInt64BigEndian(index.AsSpan(index.Length - 8), small.Length + gap + 16);
        var file = Path.Combine(Path.GetTempPath(), "more than 4 GB.mp4");
        File.Create(file).Dispose();
        using (var mark = Process.Start(new ProcessStartInfo("fsutil", ["sparse", "setflag", file]) { RedirectStandardOutput = true })!) mark.WaitForExit();
        using (var open = File.OpenHandle(file, FileMode.Open, FileAccess.Write))
        {
            RandomAccess.Write(open, index, 0);
            RandomAccess.Write(open, small, index.Length + gap);
        }
        try
        {
            var video = With(always, () => Films.Open(file));
            var chance = new Random(8);
            int[] places = [0, 1, 2, .. Enumerable.Range(0, 25).Select(_ => chance.Next(video.Frames.Count)), video.Frames.Count - 1];
            foreach (var (name, lines) in new[] { ("Windows' way", never), ("another index", always) })
            {
                var numbers = With(lines, () =>
                {
                    using var gpu = new Gpu(software: true);
                    using var eye = new Eye(gpu, video);
                    return places.Select(i => eye.Number(video.Frames.At(i))).ToList();
                });
                Check.That(numbers.SequenceEqual(places.Select(i => Math.Max(0, i - 1))), $"{name}: {string.Join(" ", numbers)} instead of {string.Join(" ", places)}");
            }
            Check.Note($"{new FileInfo(file).Length} bytes, {video.Frames.Count} pictures");
        }
        finally { File.Delete(file); }

        static void Move(byte[] d, int from, int to)
        {
            foreach (var (type, start, end) in Box.In(d, from, to))
                if (type is "moov" or "trak" or "mdia" or "minf" or "stbl") Move(d, start, end);
                else if (type == "co64")
                    for (var at = start + 8; at < end; at += 8) BinaryPrimitives.WriteInt64BigEndian(d.AsSpan(at), Box.I64(d, at) + gap);
        }
    }

    /// <summary>Whoever moves or deletes a video must not have to wait until this app has tidied up.</summary>
    private static void LetsGo()
    {
        var file = Path.Combine(Path.GetTempPath(), "let go.mp4");
        foreach (var (name, lines) in new[] { ("Windows' way", never), ("another index", always) })
        {
            File.Copy(Films.At("x264.mp4"), file, true);
            var video = Films.Open(file);
            var most = With(lines, () =>
            {
                using var gpu = new Gpu(software: true);
                return Enumerable.Range(0, 20).Max(i =>
                {
                    using (var reader = new PictureReader(video, gpu)) reader.At(i * 0.9);
                    var watch = Stopwatch.StartNew();
                    while (true)
                        try { File.Open(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None).Dispose(); return watch.Elapsed.TotalMilliseconds; }
                        catch (IOException) when (watch.ElapsedMilliseconds < 3000) { Thread.Sleep(1); }
                });
            });
            Check.Note($"{name}: free again after {most:0.0} ms");
            Check.That(most < 500, "it takes too long");
            File.Delete(file);
        }
    }
}
