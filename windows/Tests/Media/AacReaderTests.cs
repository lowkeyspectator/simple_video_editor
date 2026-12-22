using System.Diagnostics;
using SimpleVideoEditor.Mp4;
using SimpleVideoEditor.Sound;

namespace SimpleVideoEditor.Media.Tests;

/// <summary>Our own way to the sound of MP4 files has to give exactly what Windows' reader gives, only sooner.</summary>
internal static class AacReaderTests
{
    public static async Task All(Engine engine)
    {
        foreach (var file in Films.All.Where(Movie.Knows).Concat(new[] { "apple-h264.mp4", "apple-hevc.mp4", "apple-original.mp4", "android-h264.mp4", "android-hevc-open-gop.mp4" }.Select(Films.Other)))
            await Check.Run($"Quick sound is the same in {Path.GetFileName(file)}", () => Same(file));
        // Sound alone, two of them with the add-ons for low bit rates.
        foreach (var file in new[] { Films.At("songs/apple.m4a"), Films.At("songs/apple-he.m4a"), Films.Other("apple-he2.m4a") })
            await Check.Run($"Quick sound is the same in {Path.GetFileName(file)}", () => Compare(() => new(file, 0), file, true));
        await Check.Run("Quick sound is the same after damage", Damaged);
        await Check.Run("Quick sound is the same where a file was cut short", Short);
        await Check.Run("Quick sound of three hours", () => Hours(engine));
        await Check.Run("Quick loud moments of three hours", () => Loud(engine));
        await Check.Run("Quick loud moments are the same", Levels);
    }

    private static List<(double At, float[] Samples)> Rest(ISoundSource sound, int most = int.MaxValue)
    {
        var blocks = new List<(double At, float[] Samples)>();
        while (blocks.Count < most && sound.Read() is var (at, samples)) blocks.Add((at, samples.ToArray()));
        return blocks;
    }

    /// <summary>The largest difference between two readers from a time on, up to where one of them stops, or a reason why they can't be compared.</summary>
    private static (float Off, string? Why) Apart(List<(double At, float[] Samples)> wanted, List<(double At, float[] Samples)> found, double from, ISoundSource format)
    {
        if (wanted.Count == 0 || found.Count == 0) return (0, wanted.Count == found.Count ? null : $"{found.Count} blocks instead of {wanted.Count}");
        var (rate, channels, until) = (format.Rate, format.Channels, Math.Min(wanted[^1].At, found[^1].At) + 0.0001);
        // What was decoded before that time only had to be, and one of them may have gone back further.
        List<(double At, float[] Samples)> Between(List<(double At, float[] Samples)> all) => all.FindAll(b => b.At <= until && b.At + b.Samples.Length / channels / (double)rate > from + 0.0005);
        var (a, b) = (Between(wanted), Between(found));
        var off = 0f;
        for (var i = 0; i < Math.Min(a.Count, b.Count); i++)
        {
            // Windows' own times are sometimes a sample off in videos that are stored in pieces.
            if (Math.Abs(a[i].At - b[i].At) > 1.1 / rate) return (off, $"block {i} begins at {b[i].At:0.000000} instead of {a[i].At:0.000000}");
            if (a[i].Samples.Length != b[i].Samples.Length) return (off, $"{b[i].Samples.Length} samples instead of {a[i].Samples.Length} at {a[i].At:0.0000}");
            for (var k = Math.Max(0, (int)Math.Ceiling((from - a[i].At) * rate)) * channels; k < a[i].Samples.Length; k++) off = Math.Max(off, Math.Abs(a[i].Samples[k] - b[i].Samples[k]));
        }
        return (off, a.Count == b.Count ? null : $"{b.Count} blocks instead of {a.Count}");
    }

    private static void Same(string file)
    {
        MediaInfo video;
        try { video = Films.Open(file); }
        catch (MissingCodecException e) { throw new NotHere(e.Message); }
        using var sound = video.HasSound ? Sounds.Open(video) : null;
        var quick = video.HasSound && video.Movie?.Sound?.Codec == "mp4a";
        Check.That(sound is AacReader == quick, $"the app uses {sound?.GetType().Name}");
        if (quick) Compare(() => new(video), video.Playable, false);
    }

    /// <param name="alone">There is nothing but sound in the file.</param>
    private static void Compare(Func<SoundReader> open, string file, bool alone)
    {
        var packets = Sounds.PacketsOf(file)!;
        using var theirs = open();
        using var ours = new AacReader(file, packets);
        Check.That((ours.Rate, ours.Channels) == (theirs.Rate, theirs.Channels), $"{ours.Rate} Hz and {ours.Channels} channels instead of {theirs.Rate} and {theirs.Channels}");
        List<(double At, float[] Samples)> all = Rest(theirs), own = Rest(ours);
        var (off, why) = Apart(all, own, 0, ours);
        // Windows 10's decoder rounds a little differently from one time to the next, by up to three steps of 16 bits. In a
        // trimmed video it also begins with another packet, and then the noise that every decoder makes up is another one.
        var alike = file.EndsWith("trimmed.mp4", StringComparison.Ordinal) ? 0.006 : 0.0001;
        Check.That(off < alike && why is null && Math.Abs(all[^1].At - own[^1].At) < 0.0001, $"in order: up to {off:0.0000000} off, to {own[^1].At:0.000} instead of {all[^1].At:0.000}; {why}");
        var added = (ours.Rate, ours.Channels) != (packets.Rate, packets.Channels);
        Check.That(added == (alone && !file.EndsWith("apple.m4a", StringComparison.Ordinal)), $"stored as {packets.Rate} Hz with {packets.Channels} channels");

        var chance = new Random(3);
        var end = packets.At(packets.Count);
        double[] times = [.. Enumerable.Range(0, 40).Select(_ => chance.NextDouble() * end), 0, end - 0.01, end - 0.1, end / 2, 0.02, 0.1];
        float most = 0, windows = 0, here = 0;
        var exact = 0;
        foreach (var time in times)
        {
            theirs.Seek(time);
            ours.Seek(time);
            List<(double At, float[] Samples)> a = Rest(theirs, 40), b = Rest(ours, added ? 100 : 40);
            Check.That(b.Count > 0 && (b[0].At <= time || b[0].At == own[0].At), $"after a jump to {time:0.0000} it begins at {b.FirstOrDefault().At:0.0000}");
            (off, why) = Apart(a, b, time, ours);
            Check.That(why is null, $"after a jump to {time:0.0000} {why}");
            if (off == 0) exact++;
            most = Math.Max(most, off);
            windows = Math.Max(windows, Apart(all, a, time, ours).Off);
            here = Math.Max(here, Apart(own, b, time, ours).Off);
        }
        Check.Note($"{packets.Count} packets, {ours.Rate} Hz, {ours.Channels} channels; {exact} of {times.Length} jumps give exactly the same, the others up to {most:0.00000} off. Compared with reading in order Windows is up to {windows:0.00000} off, this up to {here:0.00000}");
        // Decoders make up some of the noise themselves, and it depends on where they began. One of the videos has nothing but noise.
        if (added) Check.That(here < 0.001, "something is missing after jumps");
        else Check.That(most < (file.EndsWith("cheers.mp4", StringComparison.Ordinal) ? 0.03 : 0.006), "after jumps it sounds different");
    }

    /// <summary>What a camera with an empty battery or a bad card leaves behind.</summary>
    private static void Damaged()
    {
        var whole = Films.Open(Films.At("x264.mp4"));
        var sound = Movie.Read(whole.File).Sound!;
        var chance = new Random(4);
        foreach (var (what, change) in new (string, Action<byte[]>)[] { ("zeros", b => Array.Clear(b)), ("other bytes", chance.NextBytes), ("a wrong first byte", b => b[0] ^= 0xE0) })
        {
            var file = Path.Combine(Path.GetTempPath(), $"damaged by {what}.mp4");
            File.Copy(whole.File, file, true);
            using (var open = File.OpenHandle(file, FileMode.Open, FileAccess.ReadWrite))
                foreach (var i in (int[])[100, 101, 102, 300, 600, 601])
                {
                    var bytes = new byte[sound.Sizes[i]];
                    RandomAccess.Read(open, bytes, sound.Offsets[i]);
                    change(bytes);
                    RandomAccess.Write(open, bytes, sound.Offsets[i]);
                }
            Compare(() => new(whole with { File = file }), file, false);
            File.Delete(file);
        }
    }

    private static void Short()
    {
        var file = Path.Combine(Path.GetTempPath(), "cut-short.mp4");
        Splicer.Join([new(Films.At("x264.mp4"), 0, 20)], file);
        var whole = Films.Open(file);
        using (var open = File.Open(file, FileMode.Open)) open.SetLength(open.Length * 6 / 10);
        using (var theirs = new SoundReader(whole.File, whole.SoundLead))
        using (var ours = new AacReader(file, Sounds.PacketsOf(file)!))
        {
            List<(double At, float[] Samples)> all = Rest(theirs), own = Rest(ours);
            var (off, why) = Apart(all, own, 0, ours);
            Check.Note($"{own.Count} blocks to {own[^1].At:0.000}");
            Check.That(off == 0 && why is null && Math.Abs(all[^1].At - own[^1].At) < 0.0001, $"Windows has {all.Count} blocks to {all[^1].At:0.000}; {off:0.00000} off; {why}");
        }
        File.Delete(file);
    }

    /// <summary>Hours of a video, stored the way most programs do it: a picture, the sound up to the next one, that one, and so on.</summary>
    internal static string Film(string from, int times)
    {
        var file = Path.Combine(Path.GetTempPath(), $"{times} times {Path.GetFileNameWithoutExtension(from)}.mp4");
        if (File.Exists(file)) return file;
        var movie = Movie.Read(from);
        using var plan = new Plan([.. Enumerable.Range(0, times).Select(_ => new Cut(from, 0, movie.Duration))], new() { [from] = movie }, movie.Sound);
        plan.Finish(default);
        plan.Chunks.Clear();
        var (pictures, sound) = (plan.Video, plan.Sound!);
        for (int v = 0, s = 0; v < pictures.Packets.Count || s < sound.Packets.Count;)
        {
            var first = v;
            while (v < pictures.Packets.Count && At(pictures, v) <= At(sound, s)) v++;
            if (v > first) plan.Chunks.Add((pictures, first, v - first));
            first = s;
            while (s < sound.Packets.Count && At(sound, s) < At(pictures, v)) s++;
            if (s > first) plan.Chunks.Add((sound, first, s - first));
        }
        new Output(plan).Write(file, null, default);
        return file;

        static double At(Lane lane, int i) => i < lane.Packets.Count ? lane.Packets[i].Decoded / (double)lane.Timescale : double.PositiveInfinity;
    }

    private static async Task Hours(Engine engine)
    {
        var file = await Task.Run(() => Film(Films.At("x264.mp4"), 540));
        var watch = Stopwatch.StartNew();
        var video = await engine.OpenAsync(file);
        Check.Note($"opens {video.Duration / 3600:0.00} hours in {watch.ElapsedMilliseconds} ms");
        await Task.Run(() =>
        {
            double[] minutes = [0.5, 15, 60, 120, 179];
            double Took(Action what) { watch.Restart(); what(); return watch.Elapsed.TotalMilliseconds; }
            (List<List<(double At, float[] Samples)>> Heard, double Slowest) Try(string name, int rounds, Func<ISoundSource> open)
            {
                using var ears = open();
                var opening = Took(() => open().Dispose());
                var jumps = minutes.Select(m => Enumerable.Range(0, rounds).Select(i => Took(() => { ears.Seek(m * 60 + i * 0.37); ears.Read(); })).Order().ElementAt(rounds / 2)).ToList();
                Check.Note($"{name} opens it in {opening:0.0} ms and jumps to minute {string.Join(", ", minutes.Zip(jumps).Select(p => $"{p.First} in {p.Second:0.0}"))} ms");
                return ([.. minutes.Select(m => { ears.Seek(m * 60 + 0.4); return Rest(ears, 60); })], jumps.Max());
            }
            var theirs = Try("Windows", 1, () => new SoundReader(video));
            var ours = Try("this", 9, () => Sounds.Open(video));
            Check.That(ours.Slowest < 15, $"a jump took {ours.Slowest:0.0} ms");
            using var one = Sounds.Open(video);
            foreach (var (i, minute) in minutes.Index())
            {
                var (off, why) = Apart(theirs.Heard[i], ours.Heard[i], minute * 60 + 0.4, one);
                Check.That(off < 0.006 && why is null, $"at minute {minute}: up to {off:0.00000} off; {why}");
                var beep = Seen.Listen(ours.Heard[i], one.Rate, one.Channels).FirstOrDefault(b => b.At > minute * 60 + 0.5).At;
                Check.Near(beep, minute * 60 + 1, 0.025, $"the beep after minute {minute}");
            }
        });
        watch.Restart();
        await engine.LevelsAsync(file, 900, 2);
        Check.Note($"draws 16 seconds from two hours on in {watch.Elapsed.TotalMilliseconds:0} ms");
    }

    private static async Task Loud(Engine engine)
    {
        var file = await Task.Run(() => Film(Films.At("cheers.mp4"), 90));
        await engine.OpenAsync(file);
        using var self = Process.GetCurrentProcess();
        var (watch, work) = (Stopwatch.StartNew(), self.TotalProcessorTime);
        var found = await engine.MomentsAsync(file);
        self.Refresh();
        Check.Note($"{found.Count} loud moments of three hours in {watch.Elapsed.TotalSeconds:0.0} s on {Environment.ProcessorCount} cores, {(self.TotalProcessorTime - work).TotalSeconds:0.0} s of work");
        var others = found.Where(t => !(t % 120 is > 29.5 and < 32.5 or > 79.5 and < 82.5)).ToList();
        Check.That(found.Count == 60 && others.Count == 0, $"{found.Count} moments, and those at {string.Join(" ", others)} aren't cheers");
        Check.That(watch.Elapsed.TotalSeconds < 40, "it took too long");
        using var cancel = new CancellationTokenSource(100);
        watch.Restart();
        try { await engine.MomentsAsync(file, cancel.Token); Check.That(false, "it can't be stopped"); }
        catch (OperationCanceledException) { Check.That(watch.ElapsedMilliseconds < 1500, $"it only stopped after {watch.ElapsedMilliseconds} ms"); }
    }

    /// <summary>In parts and from the quick reader, or in one go from Windows'.</summary>
    private static void Levels()
    {
        foreach (var name in new[] { "cheers.mp4", "x264.mp4", "late.mp4", "trimmed.mp4", "early.mp4", "mono44.mp4", "fragmented.mp4" })
        {
            var video = Films.Open(Films.At(name));
            using var ears = new SoundReader(video);
            var (levels, wanted) = (Listener.Levels(video, default), Listener.Listen(ears, 0, int.MaxValue, default));
            var off = levels.Zip(wanted).Max(p => Math.Abs(p.First - p.Second));
            Check.That(Math.Abs(levels.Count - wanted.Count) < 2 && off < 0.5, $"{name}: {levels.Count} levels instead of {wanted.Count}, up to {off:0.000} dB off");
            Check.Note($"{name}: up to {off:0.000} dB off");
        }
    }
}
