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
        // trimmed.mp4 stays out of Same. Windows' own way isn't right for its hidden pictures on every version, and Reads.cs checks the number in each of its pictures.
        foreach (var file in new[] { "x264.mp4", "x264.mov", "camera.mov", "late.mp4", "opengop.mp4", "hevc.mp4", "hdr.mp4", "uneven.mp4", "rotated.mp4", "macreel.mp4", "fast60.mp4" }.Select(Films.At).Concat(new[] { "apple-original.mp4", "apple-hevc.mp4", "android-hevc-open-gop.mp4" }.Select(Films.Other)))
            await Check.Run($"Another index for {Path.GetFileName(file)}", () => Same(file));
        await Check.Run("Another index for three hours", Hours);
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
        Check.That(Front.Of(file, 0, 0) is not null, "there is none");
        var chance = new Random(6);
        int[]? chosen = null;
        List<(double Time, byte[] Pixels)> Look()
        {
            MediaInfo video;
            try { video = Films.Open(file); }
            catch (MissingCodecException e) { throw new NotHere(e.Message); }
            int[] places;
            if (chosen is { } already) places = already;
            else
            {
                var count = video.Frames.Count;
                chosen = places = [.. Enumerable.Range(0, 50), .. Enumerable.Range(count - 20, 20), .. Enumerable.Range(0, 40).Select(_ => chance.Next(count))];
            }
            using var gpu = new Gpu(software: true);
            using var reader = new PictureReader(video, gpu);
            using var eye = new Eye(gpu, video);
            return [.. places.Select(i => (reader.At(video.Frames.At(i))?.Time ?? -1, eye.Look(video.Frames.At(i))))];
        }
        List<(double Time, byte[] Pixels)> theirs = With(never, Look), ours = With(always, Look);
        var off = theirs.Zip(ours).Max(p => Math.Abs(p.First.Time - p.Second.Time));
        var others = theirs.Zip(ours).Count(p => p.First.Pixels.Length == 0 || !p.First.Pixels.AsSpan().SequenceEqual(p.Second.Pixels));
        Check.That(off < 0.000001 && others == 0, $"{others} of {theirs.Count} pictures are others, and their times are up to {off:0.000000} off");
    }

    private static async Task Hours()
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
                // A shared engine remembers the file, so the second way would open as if it cost nothing.
                using var engine = new Engine(Directory.CreateTempSubdirectory("sve-cache-").FullName);
                watch.Restart();
                var video = await engine.OpenAsync(file);
                var opened = watch.Elapsed.TotalMilliseconds;
                double first = 0, later = 0, row = 0, middle = 0, quick = 0, slow = 0;
                List<double> jumps = [];
                await Task.Run(() =>
                {
                    using var gpu = new Gpu(software: true);
                    // The first reader may have to make the other index. The quickest of the next three is a later one.
                    first = Took(() => new PictureReader(video, gpu).Dispose());
                    later = Enumerable.Range(0, 3).Select(_ => Took(() => new PictureReader(video, gpu).Dispose())).Min();
                    using var reader = new PictureReader(video, gpu);
                    reader.At(0);
                    // To pictures that can be decoded on their own, where the parts begin.
                    jumps = minutes.Select(m => Enumerable.Range(0, 5).Select(i => Took(() => reader.At(video.Frames.At((int)(m * 6 / 1.0017 + i % 2) * few)))).Order().ElementAt(2)).ToList();
                    reader.At(video.Frames.At(200 * few));
                    row = Took(() => { for (var i = 1; i <= 1000; i++) reader.At(video.Frames.At(200 * few + i)); });
                    // As while it plays: each picture is asked for only once it is due. One clock waits, another times the answer.
                    reader.At(video.Frames.At(200 * few - 1));
                    var pace = Stopwatch.StartNew();
                    var taken = new double[240];
                    for (var i = 0; i < taken.Length; i++)
                    {
                        while (pace.Elapsed.TotalSeconds < i / 60.0) Thread.Sleep(1);
                        var index = 200 * few + i;
                        taken[i] = Took(() => reader.At(video.Frames.At(index)));
                    }
                    var order = taken.Order().ToArray();
                    (middle, quick, slow) = (order[order.Length / 2], order[(int)(order.Length * 0.95)], order[^1]);
                    if (lines == usual) Check.That(jumps.Max() < 100, $"a jump took {jumps.Max():0} ms");
                    using var eye = new Eye(gpu, video);
                    var chance = new Random(7);
                    var wrong = Enumerable.Range(0, 25).Select(_ => chance.Next(video.Frames.Count)).Count(n => eye.Number(video.Frames.At(n)) != Math.Max(0, n % few - 1));
                    Check.That(wrong == 0, $"{wrong} wrong pictures");
                });
                watch.Restart();
                var small = await Task.WhenAll(Enumerable.Range(0, 30).Select(i => engine.PictureAsync(new(file, video.Duration * i / 30, 320))));
                var thumbs = watch.ElapsedMilliseconds;
                Check.That(small.All(p => p is not null), "small pictures are missing");
                Check.Note($"{name}: opens in {opened:0} ms, the first reader is ready in {first:0} ms and later ones in {later:0} ms, jumps to minute {string.Join(", ", minutes.Zip(jumps).Select(p => $"{p.First} in {p.Second:0}"))} ms, 1000 pictures in a row in {row:0} ms, 30 small pictures of the whole film in {thumbs} ms");
                Check.Note($"{name}: asked when due, the middle one takes {middle:0.00} ms, 95% are quicker than {quick:0.00} ms, and the slowest takes {slow:0.00} ms");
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
            var count = 0;
            foreach (var (name, lines) in new[] { ("Windows' way", never), ("another index", always) })
                With(lines, () =>
                {
                    var video = Films.Open(file);
                    count = video.Frames.Count;
                    var chance = new Random(8);
                    int[] places = [0, 1, 2, .. Enumerable.Range(0, 25).Select(_ => chance.Next(count)), count - 1];
                    using var gpu = new Gpu(software: true);
                    using var eye = new Eye(gpu, video);
                    var found = places.Select(i => eye.Number(video.Frames.At(i))).ToList();
                    Check.That(found.SequenceEqual(places.Select(i => Math.Max(0, i - 1))), $"{name}: {string.Join(" ", found)} instead of {string.Join(" ", places)}");
                    return 0;
                });
            Check.Note($"{new FileInfo(file).Length} bytes, {count} pictures");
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
            var most = With(lines, () =>
            {
                var video = Films.Open(file);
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
