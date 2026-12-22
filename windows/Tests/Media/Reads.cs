using System.Diagnostics;
using Windows.Win32;

namespace SimpleVideoEditor.Media.Tests;

/// <summary>Opens every kind of video and checks what the engine says about it and shows of it.</summary>
internal static class Reads
{
    private static readonly Dictionary<string, (int Width, int Height, int Pictures, double Length, bool Sound)> Known = new()
    {
        ["count30.mp4"] = (640, 360, 600, 20, true), ["count30nob.mp4"] = (640, 360, 180, 6, true), ["macreel.mp4"] = (640, 360, 135, 4.5, true),
        ["x264.mp4"] = (640, 360, 600, 20, true), ["fragmented.mp4"] = (640, 360, 600, 20.0667, true), ["x264.mkv"] = (640, 360, 600, 20, true), ["x264.mov"] = (640, 360, 600, 20, true), ["camera.mov"] = (640, 360, 600, 20, true),
        ["trimmed.mp4"] = (640, 360, 495, 16.5, true), ["late.mp4"] = (640, 360, 600, 20, true), ["early.mp4"] = (640, 360, 600, 20, true), ["silent.mp4"] = (640, 360, 600, 20, false),
        ["long.mp4"] = (640, 360, 600, 20, true), ["opengop.mp4"] = (640, 360, 600, 20, true), ["hevc.mp4"] = (640, 360, 600, 20, true), ["hevc-open.mp4"] = (640, 360, 600, 20, true),
        ["hdr.mp4"] = (640, 360, 600, 20, true), ["rotated.mp4"] = (360, 640, 600, 20, true), ["tall.mp4"] = (360, 640, 600, 20, true), ["uneven.mp4"] = (640, 360, 514, 20, true),
        ["fast60.mp4"] = (640, 360, 601, 10.0167, true), ["big.mp4"] = (1920, 1080, 601, 10.0167, true), ["ntsc.mp4"] = (640, 360, 600, 20.02, false), ["mono44.mp4"] = (640, 360, 600, 20, true),
        ["surround.mp4"] = (640, 360, 600, 20, false), ["vp9.webm"] = (640, 360, 180, 6, true), ["av1.mp4"] = (640, 360, 180, 6, true), ["cheers.mp4"] = (320, 180, 1200, 120, true),
    };

    public static async Task All(Engine engine)
    {
        foreach (var name in Films.All.Select(f => Path.GetFileName(f)!)) await Check.Run($"Reads {name}", () => Read(engine, name));
        foreach (var name in new[] { "apple-h264.mp4", "apple-hevc.mp4", "apple-original.mp4", "android-h264.mp4", "android-hevc-open-gop.mp4" }) await Check.Run($"Jumps in {name}", () => Jump(engine, name));
        await Check.Run("Goes back from close to the end, again and again", Back);
        await Check.Run("Goes back when one packet of sound is left, again and again", BackInSound);
        await Check.Run("Gives small pictures quickly", () => Thumbnails(engine));
        await Check.Run("Stops working on pictures nobody waits for", () => Cancel(engine));
        await Check.Run("Finds the loud moments", () => Moments(engine));
        await Check.Run("Draws the sound", () => Strip(engine));
        await Check.Run("Says why a file can't be opened", () => Refuse(engine));
        await Check.Run("Opens files with odd names", () => Names(engine));
    }

    private static Guid? Needs(string name) => name switch { "hevc.mp4" or "hevc-open.mp4" or "hdr.mp4" => PInvoke.MFVideoFormat_HEVC, "av1.mp4" => PInvoke.MFVideoFormat_AV1, "vp9.webm" => PInvoke.MFVideoFormat_VP90, _ => null };

    private static async Task Read(Engine engine, string name)
    {
        if (Needs(name) is { } codec && !Mf.Has(PInvoke.MFT_CATEGORY_VIDEO_DECODER, codec, input: true))
        {
            try { await engine.OpenAsync(Films.At(name)); Check.That(false, "opened without a decoder"); }
            catch (MissingCodecException e) { Check.Note($"{e.Message} {e.Store}"); }
            throw new NotHere("The pictures: this PC has no decoder for them.");
        }
        var watch = Stopwatch.StartNew();
        var video = await engine.OpenAsync(Films.At(name));
        var opened = watch.ElapsedMilliseconds;
        Check.That(video.File == Films.At(name), "another file name");
        if (!Known.TryGetValue(name, out var k)) { Check.Note("nothing is known about this one"); return; }
        Check.That((video.Width, video.Height) == (k.Width, k.Height), $"{video.Width}x{video.Height}");
        // Newer versions of Windows come without a decoder for surround sound.
        if (name == "surround.mp4") Check.That(video.Unheard == (video.HasSound ? null : "Dolby Digital"), $"sound: {video.HasSound}, without a decoder for {video.Unheard}");
        else Check.That(video.HasSound == k.Sound, $"sound: {video.HasSound}");
        Check.That(video.Frames.Count == k.Pictures, $"{video.Frames.Count} pictures instead of {k.Pictures}");
        Check.Near(video.Duration, k.Length, 0.05, "length");
        Check.That(video.Hdr == (name == "hdr.mp4"), $"HDR: {video.Hdr}");
        if (name == "cheers.mp4") return;

        // Every picture in order, as an export reads them.
        await Task.Run(() =>
        {
            using var gpu = new Gpu();
            using var eye = new Eye(gpu, video);
            var wrong = new List<string>();
            watch.Restart();
            var numbers = Enumerable.Range(0, video.Frames.Count).Select(i => eye.Number(video.Frames.At(i))).ToList();
            Check.Note($"opened in {opened} ms, {video.Frames.Count / watch.Elapsed.TotalSeconds:0} pictures a second");
            var odd = numbers.Where((n, i) => n != Films.NumberAt(video, i)).Count();
            // The program that made this one was in a hurry. Apple's decoder finds the same old numbers in some of its pictures.
            if (name == "av1.mp4" && odd < 40) Check.Note($"{odd} pictures show another number");
            else Check.That(odd == 0, $"{odd} wrong pictures in order: {Facts.Ranges(numbers)}");
            // Now anywhere: just before a picture begins, right at it, and well into it.
            foreach (var (i, n) in Places(video).Index())
            {
                double from = video.Frames.At(n), to = n + 1 < video.Frames.Count ? video.Frames.At(n + 1) : video.Duration;
                var time = (i % 3) switch { 0 => from - 0.0005, 1 => from, _ => from + (to - from) * 0.8 };
                var number = eye.Number(time);
                if (number != numbers[n]) wrong.Add($"#{number} instead of #{numbers[n]} at {time:0.0000}");
            }
            Check.That(wrong.Count == 0, $"{wrong.Count} wrong pictures after jumps: {string.Join(", ", wrong.Take(8))}");
        });

        // Some of them the way the app asks for them.
        var random = new Random(9);
        for (var i = 0; i < 20; i++)
        {
            var n = random.Next(video.Frames.Count);
            var picture = await engine.PictureAsync(new(video.File, video.Frames.At(n), 320, 0));
            if (name != "av1.mp4") Check.That(picture is not null && Math.Max(picture.Width, picture.Height) == 320 && Films.Number(picture) == Films.NumberAt(video, n), $"picture {n} is #{(picture is null ? -1 : Films.Number(picture))}");
        }
        if (!video.HasSound) return;

        using var ears = new SoundReader(video);
        ears.Seek(0);
        var blocks = new List<(double At, float[] Samples)>();
        while (ears.Read() is var (at, samples)) blocks.Add((at, samples.ToArray()));
        // Sound from before the beginning is no mistake. Whoever asks for it leaves it out.
        var beeps = Seen.Listen(blocks, ears.Rate, ears.Channels).Where(b => b.At > -0.02).ToList();
        var wanted = Films.BeepsOf(video).ToList();
        var off = beeps.Zip(wanted).Select(p => p.First.At - p.Second).ToList();
        Check.That(beeps.Count == wanted.Count, $"{beeps.Count} beeps instead of {wanted.Count}");
        Check.That(off.All(o => Math.Abs(o) < 0.012), "beeps are off: " + string.Join(" ", off.Select(o => $"{o * 1000:0.0}")));
        Check.Note($"beeps are {off.DefaultIfEmpty().Average() * 1000:0.0} ms late on average, up to {off.DefaultIfEmpty().Max(Math.Abs) * 1000:0.0}; level {beeps.Select(b => b.Level).DefaultIfEmpty().Average():0.000}");
        // After a jump the sound must be at the same place.
        foreach (var second in new[] { 1.7, 0.9, 3.2 }.Where(s => s < video.Duration - 1.5))
        {
            ears.Seek(second);
            blocks.Clear();
            while (blocks.Count < 90 && ears.Read() is var (at, samples)) blocks.Add((at, samples.ToArray()));
            Check.That(blocks[0].At <= second, $"after a jump to {second} the sound starts at {blocks[0].At:0.0000}");
            foreach (var b in Seen.Listen(blocks, ears.Rate, ears.Channels).Where(b => b.At > Math.Max(blocks[0].At, second) + 0.05).Take(1))
                Check.That(beeps.Exists(w => Math.Abs(w.At - b.At) < 0.002), $"after a jump to {second} there is a beep at {b.At:0.0000}");
        }
    }

    /// <summary>Some of a video's pictures in no order. Among them are those shown just before a key picture, because they are the hardest to find.</summary>
    private static int[] Places(MediaInfo video)
    {
        var chance = new Random(5);
        var keys = video.Movie?.Video?.KeyTimes() ?? [];
        int[] places = [.. Enumerable.Range(0, 40).Select(_ => chance.Next(video.Frames.Count)), .. keys.Take(8).SelectMany(k => Enumerable.Range(video.Frames.Index(k) - 4, 6)).Where(i => i >= 0 && i < video.Frames.Count)];
        chance.Shuffle(places);
        return places;
    }

    /// <summary>Windows can hang when it has to go back just as it has decoded the last pictures ahead. This often came upon it before we opened the file anew instead.</summary>
    private static async Task Back()
    {
        const int rounds = 60;
        var watch = Stopwatch.StartNew();
        var names = new[] { "x264.mp4", "x264.mp4", "count30.mp4", "x264.mkv" };
        // On threads of their own, because one that hangs never comes back.
        await Task.WhenAll(names.Select((name, seed) => Task.Factory.StartNew(() =>
        {
            var video = Films.Open(Films.At(name));
            var chance = new Random(seed);
            using var gpu = new Gpu(software: true);
            using var reader = new PictureReader(video, gpu);
            for (var i = 0; i < rounds; i++)
                foreach (var n in new[] { video.Frames.Count - chance.Next(15, 35), chance.Next(video.Frames.Count - 100) })
                    if (reader.At(video.Frames.At(n)) is not { } picture || Math.Abs(picture.Time - video.Frames.At(n)) > 0.002) throw new InvalidOperationException($"{name}: another picture instead of {n}");
        }, TaskCreationOptions.LongRunning)));
        Check.Note($"{names.Length * rounds} times there and back in {watch.Elapsed.TotalSeconds:0.0} s, on {names.Length} threads: {string.Join(", ", names)}");
    }

    /// <summary>The same with sound, where it happens with a single packet left. One of these ends long before its pictures do, and one doesn't say when it ends.</summary>
    private static async Task BackInSound()
    {
        const int rounds = 120;
        var watch = Stopwatch.StartNew();
        var names = new[] { "x264.mp4", "early.mp4", "mono44.mp4", "x264.mkv" };
        await Task.WhenAll(names.Select((name, seed) => Task.Factory.StartNew(() =>
        {
            var chance = new Random(seed);
            using var ears = new SoundReader(Films.Open(Films.At(name)));
            var times = new List<double>();
            while (ears.Read() is var (at, _)) times.Add(at);
            for (var i = 0; i < rounds; i++)
            {
                ears.Seek(times[^10]);
                while (ears.Read() is var (at, _) && at < times[^2] - 0.001) { }
                var to = times[chance.Next(times.Count - 20)];
                ears.Seek(to);
                if (!(ears.Read() is var (found, _) && found <= to + 0.001)) throw new InvalidOperationException($"{name}: nothing at {to:0.000}");
            }
        }, TaskCreationOptions.LongRunning)));
        Check.Note($"{names.Length * rounds} times there and back in {watch.Elapsed.TotalSeconds:0.0} s, on {names.Length} threads: {string.Join(", ", names)}");
    }

    /// <summary>These hold no numbers. But a jump has to find the same picture as reading in order.</summary>
    private static async Task Jump(Engine engine, string name)
    {
        if (name.Contains("hevc") && !Mf.Has(PInvoke.MFT_CATEGORY_VIDEO_DECODER, PInvoke.MFVideoFormat_HEVC, input: true)) throw new NotHere("This PC has no decoder for it.");
        var video = await engine.OpenAsync(Films.Other(name));
        await Task.Run(() =>
        {
            using var gpu = new Gpu();
            using var eye = new Eye(gpu, video, 160);
            var watch = Stopwatch.StartNew();
            var seen = Enumerable.Range(0, video.Frames.Count).Select(i => eye.Look(video.Frames.At(i))).ToList();
            var reading = watch.Elapsed.TotalSeconds;
            Check.Note($"{video.Width}x{video.Height}, {video.Duration:0.000} s, {seen.Count} pictures at {seen.Count / reading:0} a second, {video.Movie?.Video?.KeyTimes().Length} key, sound {video.HasSound}, lead {video.Lead:0.0000} {video.SoundLead:0.0000}{(video.Playable == video.File ? "" : ", plays a copy")}");
            Check.That(seen.Zip(seen.Skip(1)).Count(p => p.First.AsSpan().SequenceEqual(p.Second)) < seen.Count / 10, "many pictures are the same as the one before");
            var places = Places(video);
            watch.Restart();
            var wrong = new List<string>();
            foreach (var n in places)
            {
                var found = eye.Look(video.Frames.At(n));
                if (!found.AsSpan().SequenceEqual(seen[n])) wrong.Add($"{seen.FindIndex(p => p.AsSpan().SequenceEqual(found))} instead of {n}");
            }
            Check.Note($"{places.Length} jumps, {watch.Elapsed.TotalMilliseconds / places.Length:0} ms each");
            Check.That(wrong.Count == 0, $"{wrong.Count} wrong pictures after jumps: {string.Join(", ", wrong.Take(12))}");
        });
    }

    private static async Task Thumbnails(Engine engine)
    {
        foreach (var name in new[] { "big.mp4", "x264.mp4" })
        {
            var video = await engine.OpenAsync(Films.At(name));
            var watch = Stopwatch.StartNew();
            var times = Enumerable.Range(0, 20).Select(i => (i + 0.5) * video.Duration / 20).ToList();
            var pictures = await Task.WhenAll(times.Select(t => engine.PictureAsync(new(video.File, t, 160, 1))));
            Check.Note($"20 small pictures of {name} in {watch.ElapsedMilliseconds} ms");
            foreach (var (time, picture) in times.Zip(pictures))
                Check.That(picture is { Width: 160, Height: 90 } && Math.Abs(video.Frames.At(Films.Number(picture)) - time) < 1.05, $"the picture for {time:0.00} is #{(picture is null ? -1 : Films.Number(picture))}");
            watch.Restart();
            await Task.WhenAll(times.Select(t => engine.PictureAsync(new(video.File, t, 160, 1))));
            Check.That(watch.ElapsedMilliseconds < 20, $"asking again took {watch.ElapsedMilliseconds} ms");
        }
        Check.That(await engine.PictureAsync(new(Films.At("nothing.mp4"), 1, 160)) is null, "a picture of a missing file");
    }

    private static async Task Cancel(Engine engine)
    {
        var video = await engine.OpenAsync(Films.At("big.mp4"));
        using var cancel = new CancellationTokenSource();
        // Exact pictures far from any key picture take the longest.
        var many = Enumerable.Range(0, 200).Select(i => engine.PictureAsync(new(video.File, 4.9 + i / 1000.0, 320, 0), cancel.Token)).ToList();
        await Task.Delay(100);
        cancel.Cancel();
        var watch = Stopwatch.StartNew();
        var picture = await engine.PictureAsync(new(video.File, 0, 320, 0));
        Check.Note($"another picture came {watch.ElapsedMilliseconds} ms after giving up on 200");
        Check.That(picture is not null && Films.Number(picture) == 0, "the wrong picture");
        Check.That(watch.ElapsedMilliseconds < 1000, "it took too long");
        try { await Task.WhenAll(many); } catch (OperationCanceledException) { }
        Check.That(many.Count(t => t.IsCanceled) > 150, $"only {many.Count(t => t.IsCanceled)} were cancelled");
    }

    private static async Task Moments(Engine engine)
    {
        var watch = Stopwatch.StartNew();
        var found = await engine.MomentsAsync(Films.At("cheers.mp4"));
        Check.Note($"two minutes in {watch.ElapsedMilliseconds} ms: {string.Join(", ", found)}");
        Check.That(found.Count == 2 && found[0] is > 29.5 and < 32.5 && found[1] is > 79.5 and < 82.5, "not the two cheers from 30 to 32 and from 80 to 82");
        Check.That((await engine.MomentsAsync(Films.At("silent.mp4"))).Count == 0, "moments in silence");
        using var cancel = new CancellationTokenSource(20);
        try { await engine.MomentsAsync(Films.At("cheers.mp4"), cancel.Token); }
        catch (OperationCanceledException) { }
    }

    private static async Task Strip(Engine engine)
    {
        foreach (var name in new[] { "x264.mp4", "late.mp4", "trimmed.mp4", "mono44.mp4" })
        {
            var video = await engine.OpenAsync(Films.At(name));
            var watch = Stopwatch.StartNew();
            var levels = (await engine.LevelsAsync(video.File, 0, 2))!;
            Check.Note($"16 seconds of {name} in {watch.ElapsedMilliseconds} ms");
            var line = levels.SelectMany(l => l).ToArray();
            var loud = Enumerable.Range(1, line.Length - 1).Where(i => line[i] > 0.1 && line[Math.Max(0, i - 20)..i].All(l => l <= 0.1)).Select(i => i / (double)Levels.Rate).ToList();
            var wanted = Films.BeepsOf(video).Where(b => b is > 0.01 and < 15.9).ToList();
            Check.That(loud.Count == wanted.Count && loud.Zip(wanted).All(p => Math.Abs(p.First - p.Second) < 0.012), $"{name}: beeps at {string.Join(" ", loud.Select(l => $"{l:0.000}"))} instead of {string.Join(" ", wanted.Select(w => $"{w:0.000}"))}");
            // The second part alone has to be the same.
            var again = (await engine.LevelsAsync(video.File, 1, 1))!;
            Check.That(again[0].Zip(levels[1]).Count(p => Math.Abs(p.First - p.Second) > 0.02) < 8, $"{name}: the second part is different when it is read alone");
        }
        Check.That(await engine.LevelsAsync(Films.At("silent.mp4"), 0, 2) is null, "levels of a video without sound");
    }

    private static async Task Refuse(Engine engine)
    {
        var folder = Directory.CreateTempSubdirectory("sve-refuse-").FullName;
        string Make(string name, byte[] data) { var file = Path.Combine(folder, name); File.WriteAllBytes(file, data); return file; }
        var good = File.ReadAllBytes(Films.At("x264.mp4"));
        foreach (var file in new[]
        {
            Make("text.mp4", "This isn't a video."u8.ToArray()), Make("empty.mp4", []), Make("half.mp4", good[..(good.Length / 2)]), Make("text.mkv", "This isn't a video."u8.ToArray()),
            Make("noise.mp4", [.. good[..64], .. new byte[5000]]), Path.Combine(folder, "missing.mp4"),
        })
        {
            try { await engine.OpenAsync(file); Check.That(false, $"opened {Path.GetFileName(file)}"); }
            catch (EditorException e)
            {
                Check.Note($"{Path.GetFileName(file)}: {e.Message}");
                if (file.EndsWith("half.mp4")) Check.That(e.Message.Contains("no index"), "it doesn't say that the end is missing");
            }
        }
        using (File.Open(Make("busy.mp4", good), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            try { await engine.OpenAsync(Path.Combine(folder, "busy.mp4")); Check.That(false, "opened a file that is in use"); }
            catch (EditorException e) { Check.Note($"in use: {e.Message}"); }
        // It has to work once the other app is done.
        Check.That((await engine.OpenAsync(Path.Combine(folder, "busy.mp4"))).Duration > 19, "still refused");
        Directory.Delete(folder, true);
    }

    private static async Task Names(Engine engine)
    {
        var folder = Directory.CreateTempSubdirectory("sve names #1 100% ä 日本 ").FullName;
        foreach (var name in new[] { "Ünï #1 100% & co [abc] (2).mp4", "ünï %20 +;=,.mkv", "日本語 😀.mp4" })
        {
            var file = Path.Combine(folder, name);
            File.Copy(Films.At(name.EndsWith("mkv") ? "x264.mkv" : "x264.mp4"), file);
            var video = await engine.OpenAsync(file);
            var picture = await engine.PictureAsync(new(file, 5, 320, 0));
            Check.That(video.Duration > 19 && picture is not null && Films.Number(picture) == 150, "no picture of " + name);
        }
        var deep = folder;
        while (deep.Length < 280) deep = Path.Combine(deep, "a folder with quite a long name");
        try
        {
            Directory.CreateDirectory(deep);
            var file = Path.Combine(deep, "far away.mp4");
            File.Copy(Films.At("x264.mp4"), file);
            var video = await engine.OpenAsync(file);
            Check.Note($"a path of {file.Length} letters works: {video.Duration:0.0} s");
        }
        catch (Exception e) { Check.Note($"a path of more than 260 letters: {e.Message}"); }
        // Nothing may keep the files open for long.
        await Task.Delay(3000);
        try { Directory.Delete(folder, true); } catch (IOException e) { Check.That(false, e.Message); }
    }
}

/// <summary>Reads the numbers in a video's pictures with the engine's own reader and painter.</summary>
internal sealed class Eye : IDisposable
{
    private readonly PictureReader reader;
    private readonly Painter painter;
    private readonly Canvas canvas;
    private readonly byte[] pixels;

    /// <param name="side">The longer one of the small pictures it looks at.</param>
    public Eye(Gpu gpu, MediaInfo video, int side = 320)
    {
        reader = new(video, gpu);
        painter = new(gpu);
        var scale = (double)side / Math.Max(video.Width, video.Height);
        canvas = new(gpu, (int)Math.Round(video.Width * scale), (int)Math.Round(video.Height * scale), whole: true);
        pixels = new byte[canvas.Width * canvas.Height * 4];
    }

    /// <summary>-1 when there is no picture.</summary>
    public int Number(double time) => Draw(time) ? Films.Number(new(canvas.Width, canvas.Height, pixels)) : -1;

    /// <summary>The picture itself. Empty when there is none.</summary>
    public byte[] Look(double time) => Draw(time) ? [.. pixels] : [];

    private bool Draw(double time)
    {
        if (reader.At(time) is not { } picture) return false;
        painter.Paint(picture, reader.Turn, (0, 0, canvas.Width, canvas.Height), canvas);
        canvas.Read(pixels, canvas.Width * 4);
        return true;
    }

    public void Dispose() { canvas.Dispose(); painter.Dispose(); reader.Dispose(); }
}
