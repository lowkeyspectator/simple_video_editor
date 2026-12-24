using System.Diagnostics;
using Windows.Win32;
using Windows.Win32.Graphics.Direct3D11;
using Windows.Win32.Graphics.Dxgi.Common;
using Windows.Win32.Media.MediaFoundation;

namespace SimpleVideoEditor.Media.Tests;

/// <summary>
/// A graphics chip that gets videos wrong must not be believed for longer than a moment, and nothing of it may end up in
/// an export. One that gets them right must never be suspected.
/// </summary>
internal static class JudgeTests
{
    public static async Task All()
    {
        await Check.Run("Chip: leaves out what lies around the pictures in its decoder's textures", () => Packed(slices: false));
        await Check.Run("Chip: finds pictures in every slice of its decoder's textures", () => Packed(slices: true));
        await Check.Run("Chip: finds nothing wrong with any of the test videos", Innocent);
        await Check.Run("Chip: a damaged beginning proves nothing", Damaged);
        await Check.Run("Chip: when it gives the check no pictures, a player may still have some", Refused);
        foreach (var mistake in Mistake.Decoding) await Check.Run($"Chip: {mistake.Name} are noticed", () => Noticed(mistake));
        await Check.Run($"Chip: {Mistake.Drawing.Name} are noticed", Blind);
        foreach (var mistake in Mistake.All)
        {
            await Check.Run($"Chip: {mistake.Name} don't get into small pictures", () => Small(mistake));
            await Check.Run($"Chip: {mistake.Name} don't get into an export", () => Exported(mistake));
        }
        await Check.Run("Chip: when it gives up, the processor goes on", GivesUp);
        await Check.Run("Chip: when it hangs, only one has to wait", Hangs);
        await Check.Run("Chip: when there are several, each can be used", Several);
        await Check.Run("Chip: when one is no use, an export takes another", Another);
        await Check.Run("Chip: when it can't compress, nobody claims that it does", Silent);
    }

    /// <summary>
    /// The decoder of a real chip puts each picture into one slice of a large texture, with padding around it. Here all the
    /// rest is full of rubbish, and none of that may ever be seen.
    /// </summary>
    /// <param name="slices">Otherwise there is only the padding.</param>
    private static unsafe void Packed(bool slices)
    {
        Chips.Need();
        if (slices)
        {
            var ways = Chips.Ways();
            Check.Note($"video textures with several slices can be made for these uses: {(ways.Count > 0 ? string.Join("; ", ways) : "none")}");
            if (ways.Count == 0) throw new NotHere("Windows makes video textures with several slices only for real decoders.");
        }
        foreach (var name in new[] { "x264.mp4", "cheers.mp4", "tall.mp4", "rotated.mp4", "big.mp4", "hdr.mp4" })
        {
            MediaInfo video;
            try { video = Films.Open(Films.At(name)); }
            catch (EditorException) { continue; }       // no decoder for it here
            using var gpu = Chips.Packing(slices);
            using var painter = new Painter(gpu);
            using PictureReader packed = new(video, gpu), usual = new(video, gpu, plain: true);
            Decoded picture = packed.At(video.Duration / 2)!, right = usual.At(video.Duration / 2)!;
            using (var texture = Mf.Texture(picture.Sample, out var slice))
            {
                texture!.Ptr->GetDesc(out var d);
                Check.That(slice > 0 == slices && d.ArraySize > slice && d.Width > picture.Format.Width && d.Height > picture.Format.Height, $"{name} isn't in the middle of a texture, so this proves nothing");
            }
            // An export that has nothing to change copies them on the chip, into a texture of the encoder's.
            var (shown, deep) = (picture.Format.Shown, picture.Format.Deep);
            var target = Chips.Slice(gpu, shown.Width, shown.Height, deep ? DXGI_FORMAT.DXGI_FORMAT_P010 : DXGI_FORMAT.DXGI_FORMAT_NV12, slices ? 2u : 0);
            using var copy = new Decoded(target, picture.Time, new(shown.Width, shown.Height, new(0, 0, shown.Width, shown.Height), deep, picture.Format.Colours));
            Check.That(Remaker.Copy(picture, target, gpu), $"{name} isn't copied on the chip");

            var off = new List<string>();
            foreach (var size in new[] { 0.5, 1, 1.5 })
            {
                byte[] wanted = Paint(right, size);
                int found = Apart(wanted, Paint(picture, size)), again = Apart(wanted, Paint(copy, size));
                off.Add($"{found} and {again}");
                Check.That(Math.Max(found, again) <= 4, $"{name} at {size} times its size is up to {found} of 255 off, and its copy {again}");
            }
            Check.Note($"{name}: at half, full and one and a half times its size, at most {string.Join(", ", off)} of 255 off");

            byte[] Paint(Decoded what, double size)
            {
                int width = (int)(video.Width * size) & ~1, height = (int)(video.Height * size) & ~1;
                using var canvas = new Canvas(gpu, width, height, whole: true);
                var pixels = new byte[width * height * 4];
                painter.Paint(what, packed.Turn, (0, 0, width, height), canvas);
                canvas.Read(pixels, width * 4);
                return pixels;
            }
        }

        // Exports get their pictures from there, too. One of these keeps the size and colours, the other has to draw.
        var folder = Directory.CreateTempSubdirectory("sve-chip-").FullName;
        var film = Films.Open(Films.At("x264.mp4"));
        using var truth = new Truth(film);
        double[] moments = [64.5 / 30, 160.5 / 30];
        var reel = Chips.Reel(film, moments);
        foreach (var height in new[] { 360, 480 })
        {
            var (file, heard) = (Path.Combine(folder, $"{height}.mp4"), new List<Chip>());
            new Exporter(reel, new() { Height = height }, (_, _, _, _) => null, null, default) { Chips = [() => Chips.Packing(slices)], Uses = heard.Add }.Run(file);
            var off = Off(file, reel, moments, truth);
            Check.Note($"an export with {height} rows is {string.Join(" and ", off.Select(o => $"{o:0.0}"))} of 255 off");
            Check.That(heard.Count > 0 && !heard.Contains(Chip.Unused), "the processor had to do it");
            Check.That(off.All(o => o < 5), "the finished video is wrong");
        }
        Directory.Delete(folder, true);

        static int Apart(byte[] a, byte[] b)
        {
            var most = 0;
            for (var i = 0; i < a.Length; i++) most = Math.Max(most, Math.Abs(a[i] - b[i]));
            return most;
        }
    }

    /// <summary>Every kind of video, HDR and turned ones too. This also tells what the check costs.</summary>
    private static unsafe void Innocent()
    {
        Chips.Need();
        using var notes = new Notes();
        var costs = new List<string>();
        foreach (var file in Films.All.Concat(Directory.EnumerateFiles(Path.GetDirectoryName(Films.Other("a"))!, "*.mp4").Order(StringComparer.Ordinal)))
        {
            var name = Path.GetFileName(file);
            MediaInfo video;
            try { video = Films.Open(file); }
            catch (EditorException) { continue; }       // no decoder for it here
            using var gpu = Chips.Make(false, Chips.Watch(null), null);
            using var reader = new PictureReader(video, gpu);
            string kind;
            try
            {
                using var texture = Mf.Texture(reader.At(0)!.Sample, out _);
                kind = texture is null ? " from memory" : "";
            }
            // Windows' stand-in for a chip isn't really one, after all.
            catch (Exception e) { Check.Note($"{name} can't be tested: {e.Message}"); continue; }
            var (work, start) = (Environment.CpuUsage.TotalTime, Stopwatch.GetTimestamp());
            reader.Ask()!.Wait();
            costs.Add($"{name}{kind} {Stopwatch.GetElapsedTime(start).TotalMilliseconds:0} ({(Environment.CpuUsage.TotalTime - work).TotalMilliseconds:0})");
            Check.That(!reader.Wrong, $"{name} is called wrong: {notes.All.LastOrDefault()}");
        }
        Check.Note($"how long each took in ms, and how much of the processor's time: {string.Join(", ", costs)}");
        Check.That(costs.Count > 10, $"only {costs.Count} videos were looked at");
    }

    /// <summary>The first pictures of a recording can be broken, and then every decoder makes up something else.</summary>
    private static void Damaged()
    {
        Chips.Need();
        var green = Mistake.Decoding[0].Make!();
        var mistake = new Mistake("a green beginning", "x264.mp4", () =>
        {
            var count = 0;
            return picture => count++ < 2 ? green(picture) : picture;
        });
        var video = Films.Open(Films.At(mistake.Film));
        // In some videos no other picture than the first stands on its own.
        var single = video with { Frames = new([.. Enumerable.Range(0, video.Frames.Count).Select(video.Frames.At)], video.Frames.End, [video.Frames.At(0)]) };
        foreach (var one in new[] { video, single })
        {
            using var notes = new Notes();
            using var gpu = Chips.Make(false, Chips.Watch(mistake), mistake);
            using var reader = new PictureReader(one, gpu, sure: true);
            Check.That(reader.Ask() is not null && notes.All.Count == 0, "the chip isn't trusted any more: " + string.Join(" ", notes.All));
        }
        // But one that goes on like that is.
        using var more = new Notes();
        using var wrong = Chips.Make(false, Chips.Watch(Mistake.Decoding[0]), Mistake.Decoding[0]);
        using var last = new PictureReader(single, wrong, sure: true);
        Check.That(last.Ask() is null && more.All.Count == 1, $"a chip that only makes green pictures is trusted, with {more.All.Count} notes");
    }

    /// <summary>Many chips refuse videos beyond some size, and some can only decode one at a time.</summary>
    private static void Refused()
    {
        Chips.Need();
        var green = Mistake.Decoding[0].Make!;
        var never = new Mistake("refusals", "x264.mp4", () => Refuse);
        // What is wrong at first can be the recording's fault, so together with a refusal it proves no more.
        var soon = new Mistake("two green pictures and then refusals", "x264.mp4", () =>
        {
            var (count, change) = (0, green());
            // The check takes two pictures at each place.
            return picture => count++ < 2 ? change(picture) : Refuse(picture);
        });
        var video = Films.Open(Films.At(never.Film));
        using var truth = new Truth(video);
        foreach (var mistake in new[] { never, soon })
        {
            using var notes = new Notes();
            var judge = Chips.Watch(mistake);
            using var gpu = Chips.Make(false, judge, mistake);
            using PictureReader first = new(video, gpu, sure: true), second = new(video, gpu, sure: true);
            Check.Note($"{mistake.Name}: {string.Join(" / ", notes.All)}");
            Check.That(notes.All.Count == 1 && first.Ask() is null && second.Ask() is null, $"it is tried again, with {notes.All.Count} notes");
            Check.That(notes.All[0].Contains(" off") == (mistake == soon), "the check saw something else");
            Check.That(truth.Off(first, 3) < 0.5 && truth.Off(second, 5) < 0.5, "the processor doesn't take over");
            Check.That(judge.Trusts(new(PInvoke.MFVideoFormat_H264, false, 1920, 1088)), "other sizes aren't tried any more");
            using var player = new PictureReader(video, gpu);
            Check.That(player.Ask() is { IsCompleted: true } && !player.Wrong, "a player has to do without the chip");
        }

        // Once can be bad luck. The first one is the check's own.
        var readers = 0;
        var unlucky = new Mistake("bad luck", never.Film, () => readers++ > 0 ? picture => picture : Refuse);
        using var more = new Notes();
        using var chip = Chips.Make(false, Chips.Watch(unlucky), unlucky);
        using var last = new PictureReader(video, chip, sure: true);
        Check.That(last.Ask() is not null && more.All.Count == 0 && readers == 3, $"the chip isn't trusted any more after {readers} readers: {string.Join(" ", more.All)}");

        static Com<IMFSample> Refuse(Com<IMFSample> picture)
        {
            picture.Dispose();
            throw new InvalidOperationException("This is too large.");
        }
    }

    private static void Noticed(Mistake mistake)
    {
        Chips.Need();
        using var notes = new Notes();
        var video = Films.Open(Films.At(mistake.Film));
        var judge = Chips.Watch(mistake);
        using var gpu = Chips.Make(false, judge, mistake);
        using var truth = new Truth(video);
        using var before = new PictureReader(video, gpu);
        Check.That(truth.Off(before, 3) > 1.5, "the mistake can't be seen, so this proves nothing");
        Check.That(!before.Wrong, "nobody has looked yet");

        var start = Stopwatch.GetTimestamp();
        using var after = new PictureReader(video, gpu, sure: true);
        Check.Note($"{Stopwatch.GetElapsedTime(start).TotalMilliseconds:0} ms: {string.Join(" / ", notes.All)}");
        Check.That(notes.All.Count == 1, $"{notes.All.Count} notes");
        Check.That(before.Wrong && after.Ask() is null, "the chip goes on");
        Check.That(truth.Off(after, 3) < 0.5, $"without the chip it is {truth.Off(after, 3):0.0} of 255 off");

        // The same goes for other sizes, but not for other kinds.
        var kind = new Kind(PInvoke.MFVideoFormat_H264, false, 1920, 1088);
        Check.That(!judge.Trusts(kind), "another size is trusted");
        Check.That(judge.Trusts(kind with { Deep = true }) && judge.Trusts(kind with { Codec = PInvoke.MFVideoFormat_HEVC }), "other kinds aren't trusted either");
        using var third = new PictureReader(video, gpu);
        Check.That(third.Ask() is null && notes.All.Count == 1, "it was tried again");
    }

    /// <summary>A chip that draws nonsense isn't used at all, whether it decodes videos or not.</summary>
    private static void Blind()
    {
        Chips.Need();
        var video = Films.Open(Films.At(Mistake.Drawing.Film));
        foreach (var decodes in new[] { true, false })
            foreach (var mistake in new[] { null, Mistake.Drawing })
            {
                using var notes = new Notes();
                using var gpu = Make(new Judge(() => Make(null)));
                var refused = false;
                try { using var reader = new PictureReader(video, gpu, sure: true); }
                catch (InvalidOperationException) { refused = true; }
                Check.Note($"{(decodes ? "with" : "without")} a decoder{(mistake is null ? ", but nothing wrong" : "")}: {string.Join(" / ", notes.All)}");
                Check.That(refused == mistake is not null && gpu.Lost == refused && notes.All.Count == (refused ? 1 : 0), $"it is {(refused ? "refused" : "used")}, with {notes.All.Count} notes");

                Gpu Make(Judge? judge) => new(share: decodes) { Real = true, Judge = judge, Smear = mistake?.Smear };
            }

        // Whoever needs a chip after that gets Windows' stand-in. Here that is what counts as the chip, too.
        using var usual = new Gpu(share: true);
        try
        {
            usual.Judge!.Draws = false;
            using var next = new Gpu(share: true);
            Check.That(usual.Lost && !next.Lost && next.Judge is null && !next.Real, "it is still used");
        }
        finally { usual.Judge!.Draws = true; }
    }

    /// <summary>Its driver reports an error in the middle of everything. All that anybody may notice is that it takes a little longer.</summary>
    private static async Task GivesUp()
    {
        Chips.Need();
        using var notes = new Notes();
        var folder = Directory.CreateTempSubdirectory("sve-chip-").FullName;
        var video = Films.Open(Films.At(Mistake.Stopping.Film));
        using var truth = new Truth(video);
        var judge = Chips.Watch(Mistake.Stopping);
        using (var stills = new Stills(new Gpus { Make = software => Chips.Make(software, judge, Mistake.Stopping) }))
        {
            var picture = await stills.Get(video, new(video.File, 3, 320, 0), default) ?? throw new InvalidOperationException("no picture");
            Check.Near(Glance.Difference(picture.Pixels, truth.At(3, picture.Width, picture.Height)), 0, 0.5, "a small picture is off by");
        }
        double[] moments = [2.5, 6.5];
        var reel = Chips.Reel(video, moments);
        foreach (var height in new int?[] { null, 480 })
        {
            var (file, heard) = (Path.Combine(folder, $"{height ?? 0}.mp4"), new List<Chip>());
            var (drafts, steps) = (new HashSet<string>(), new List<double>());
            new Exporter(reel, new() { Height = height }, (_, _, _, _) => null, new Exports.Direct(steps.Add), default)
            {
                Chips = [() => Chips.Make(false, judge, Mistake.Stopping)],
                Uses = chip => { heard.Add(chip); drafts.UnionWith(Directory.GetFiles(folder, ".simple_video_editor-*")); },
            }.Run(file);
            var off = Off(file, reel, moments, truth);
            var what = height is null ? "a copy" : "an export";
            Check.That(off.All(o => o < 5), $"{what} is {string.Join(" and ", off.Select(o => $"{o:0.0}"))} of 255 off");
            Check.Note($"what the chip does for {what}: {string.Join(", then ", heard)}");
            // A copy is only checked in the end, and that may be over before the chip gives up.
            Check.That(height is null ? heard is [not Chip.Unused, ..] : heard is [not Chip.Unused, .., Chip.Unused], $"nobody can tell what the chip does for {what}");
            if (height is null) continue;
            Check.That(drafts.Count == 2, $"there were {drafts.Count} unfinished files, but the driver could still hold the first one");
            Check.That(steps.LastIndexOf(0) is > 0 and var again && steps[again - 1] > 0 && steps[again + 1] < 0.5, "the progress doesn't begin again");
        }
        Check.That(notes.All.Count == 0, "what it did decode was right: " + string.Join(" ", notes.All));
        Directory.Delete(folder, true);
    }

    /// <summary>Whoever asks after that gets the processor at once, but only until the chip has given a good answer.</summary>
    private static void Hangs()
    {
        Chips.Need();
        using var notes = new Notes();
        using var free = new ManualResetEventSlim();
        var mistake = new Mistake("a decoder that hangs", "x264.mp4", () => picture =>
        {
            free.Wait(20_000);
            return picture;
        });
        var video = Films.Open(Films.At(mistake.Film));
        var judge = new Judge(() => Chips.Make(false, null, mistake)) { Patience = TimeSpan.FromSeconds(1) };
        using var gpu = Chips.Make(false, judge, mistake);
        using var truth = new Truth(video);
        var waits = new List<double>();
        for (var i = 0; i < 3; i++)
        {
            var start = Stopwatch.GetTimestamp();
            using var reader = new PictureReader(video, gpu, sure: true);
            Check.That(truth.Off(reader, 3) < 0.5, "the processor doesn't take over");
            waits.Add(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
        }
        Check.Note($"they waited {string.Join(", ", waits.Select(w => $"{w:0}"))} ms: {string.Join(" / ", notes.All)}");
        Check.That(waits[0] > 900 && waits.Skip(1).All(w => w < 500), "the others had to wait, too");
        Check.That(notes.All.Count == 1, $"{notes.All.Count} notes");
        // Nothing is proven, so a player goes on with the chip.
        using (var player = new PictureReader(video, gpu)) Check.That(player.Ask() is not null && !player.Wrong, "the player doesn't use the chip any more");

        free.Set();
        var trusted = false;
        for (var tries = 0; tries < 100 && !trusted; tries++)
        {
            Thread.Sleep(50);
            using var reader = new PictureReader(video, gpu, sure: true);
            trusted = reader.Ask() is not null;
        }
        Check.That(trusted && notes.All.Count == 1, $"the chip isn't trusted again, with {notes.All.Count} notes");
    }

    private static async Task Small(Mistake mistake)
    {
        Chips.Need();
        var video = Films.Open(Films.At(mistake.Film));
        using var truth = new Truth(video);
        foreach (var watched in new[] { false, true })
        {
            var judge = watched ? Chips.Watch(mistake) : null;
            using var stills = new Stills(new Gpus { Make = software => Chips.Make(software, judge, mistake) });
            var start = Stopwatch.GetTimestamp();
            var picture = await stills.Get(video, new(video.File, 3, 320, 0), default) ?? throw new InvalidOperationException("no picture");
            var took = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            var off = Glance.Difference(picture.Pixels, truth.At(3, picture.Width, picture.Height));
            Check.Note($"{(watched ? "checked" : "unchecked")}: {off:0.0} of 255 off, after {took:0} ms");
            Check.That(watched ? off < 0.5 : off > 1.5, watched ? "it is wrong" : "the mistake can't be seen, so this proves nothing");
        }
    }

    private static void Exported(Mistake mistake)
    {
        Chips.Need();
        var folder = Directory.CreateTempSubdirectory("sve-chip-").FullName;
        var video = Films.Open(Films.At(mistake.Film));
        // At these moments a lot of the number changes from one picture to the next.
        double[] moments = [64.5 / 30, 160.5 / 30];
        var reel = Chips.Reel(video, moments);
        using var truth = new Truth(video);
        foreach (var watched in new[] { false, true })
        {
            using var notes = new Notes();
            var judge = watched ? Chips.Watch(mistake) : null;
            var (file, heard) = (Path.Combine(folder, $"{watched}.mp4"), new List<Chip>());
            var start = Stopwatch.GetTimestamp();
            new Exporter(reel, new() { Height = 480 }, (_, _, _, _) => null, null, default) { Chips = [() => Chips.Make(false, judge, mistake)], Uses = heard.Add }.Run(file);
            var took = Stopwatch.GetElapsedTime(start).TotalSeconds;
            var off = Off(file, reel, moments, truth);
            Check.Note($"{(watched ? "checked" : "unchecked")}: {string.Join(" and ", off.Select(o => $"{o:0.0}"))} of 255 off, made in {took:0.0} s, {notes.All.Count} notes");
            // Without the check it depends on the mistake: a finished video is looked at with the same chip, and green pictures look like green ones.
            if (!watched) continue;
            Check.That(off.All(o => o < 5), "the finished video is wrong");
            Check.That(notes.All.Count == 1, "the chip wasn't used, so this proves nothing");
            // One that only decodes wrong can still draw.
            Check.That(heard is [not Chip.Unused, ..] && heard[^1] == Chip.Unused == (mistake == Mistake.Drawing), $"what the chip does: {string.Join(", then ", heard)}");
        }
        Directory.Delete(folder, true);
    }

    /// <summary>Windows lists its stand-in, too, so even a PC without a chip may have a second one to try this with.</summary>
    private static void Several()
    {
        var names = new List<string>();
        foreach (var make in Gpu.All)
        {
            using var gpu = make();
            names.Add($"{gpu.Name}{(gpu.Real ? "" : ", only a stand-in")}");
        }
        Check.Note(string.Join("; ", names));
        // Only one that could be opened has somebody to ask.
        using Gpu second = new(share: true, which: 1), none = new(share: true, which: 99);
        Check.That(none is { Real: false, Judge: null }, "a chip that isn't there can be used");
        if (second.Judge is null) throw new NotHere("Windows lists no second one here, or can't use it.");
    }

    /// <summary>As in a PC with one in its processor and one on a card.</summary>
    private static void Another()
    {
        Chips.Need();
        using var notes = new Notes();
        var folder = Directory.CreateTempSubdirectory("sve-chip-").FullName;
        var video = Films.Open(Films.At(Mistake.Drawing.Film));
        using var truth = new Truth(video);
        double[] moments = [2.5, 6.5];
        var reel = Chips.Reel(video, moments);
        var judge = Chips.Watch(Mistake.Drawing);
        var (file, heard) = (Path.Combine(folder, "a.mp4"), new List<Chip>());
        new Exporter(reel, new() { Height = 480 }, (_, _, _, _) => null, null, default)
        {
            Chips = [() => Chips.Make(false, judge, Mistake.Drawing), () => Chips.Make(false, null, null)],
            Uses = heard.Add,
        }.Run(file);
        Check.That(!judge.Draws && notes.All.Count == 1, "the first one wasn't used, so this proves nothing");
        Check.That(heard.Count > 1 && !heard.Contains(Chip.Unused), $"the processor had to do it: {string.Join(", then ", heard)}");
        Check.That(Off(file, reel, moments, truth).All(o => o < 5), "the finished video is wrong");
        Directory.Delete(folder, true);
    }

    /// <summary>Asked to use the graphics chip, Windows takes an encoder that runs on the processor when there is no other, and doesn't say so.</summary>
    private static void Silent()
    {
        if (Mf.Names(PInvoke.MFT_CATEGORY_VIDEO_ENCODER, PInvoke.MFVideoFormat_H264, input: false, hardware: true).Count > 0) throw new NotHere("The graphics chip here can compress videos.");
        using var gpu = new Gpu(software: true, share: true);
        if (gpu.Manager is null) throw new NotHere("Windows' stand-in for a graphics chip can't hold video pictures here.");
        var file = Path.Combine(Path.GetTempPath(), $"sve-silent-{Guid.NewGuid():N}.mp4");
        try
        {
            using var encoder = new Encoder(file, new(PInvoke.MFVideoFormat_H264, 640, 360, (30, 1), Colours.Usual, false, 3_000_000), gpu.Manager);
            Check.That(!encoder.ByChip, "a chip that isn't there is said to compress the video");
        }
        finally { File.Delete(file); }
    }

    /// <summary>How far each of these moments of a finished video is off on average, from 0 to 255.</summary>
    private static List<double> Off(string file, Reel reel, double[] moments, Truth truth)
    {
        using var made = new Truth(Films.Open(file));
        return [.. reel.Pieces.Zip(moments).Select(p => Glance.Difference(made.At(p.First.At + p.Second - p.First.Start, 160, 90), truth.At(p.Second, 160, 90)))];
    }
}

/// <summary>Something that a broken graphics chip could do.</summary>
/// <param name="Film">A video that shows it.</param>
/// <param name="Make">Called for every video that it decodes, for something that is then called with each of the pictures.</param>
/// <param name="Smear">Called with everything that it draws.</param>
internal sealed record Mistake(string Name, string Film, Func<Func<Com<IMFSample>, Com<IMFSample>>>? Make, Action<Gpu, Canvas>? Smear = null)
{
    /// <summary>Without a word.</summary>
    public static readonly Mistake[] Decoding =
    [
        new("green pictures", "x264.mp4", () => picture => Change(picture, Array.Clear)),
        new("swapped colours", "cheers.mp4", () => picture => Change(picture, bytes =>
        {
            for (var i = bytes.Length / 3 * 2; i + 1 < bytes.Length; i += 2) (bytes[i], bytes[i + 1]) = (bytes[i + 1], bytes[i]);
        })),
        new("late pictures", "x264.mp4", () =>
        {
            Com<IMFSample>? last = null;
            return picture =>
            {
                var shown = last ?? Change(picture, _ => { }, keep: true);
                last = Change(picture, _ => { });
                return shown;
            };
        }),
    ];
    public static readonly Mistake Drawing = new("wrong drawings", "x264.mp4", null, Fill);
    public static readonly Mistake[] All = [.. Decoding, Drawing];

    /// <summary>With an error, but only after a while.</summary>
    public static readonly Mistake Stopping = new("errors", "x264.mp4", () =>
    {
        var count = 0;
        return picture =>
        {
            if (count++ < 8) return picture;
            picture.Dispose();
            throw new InvalidOperationException("The decoder gave up.");
        };
    });

    private static unsafe void Fill(Gpu gpu, Canvas canvas)
    {
        ReadOnlySpan<float> green = [0, 0.5f, 0, 1];
        foreach (var view in canvas.Views) gpu.Context.Ptr->ClearRenderTargetView(view, green);
    }

    /// <summary>A copy in ordinary memory, with something wrong.</summary>
    /// <param name="keep">The original is needed again.</param>
    private static unsafe Com<IMFSample> Change(Com<IMFSample> picture, Action<byte[]> how, bool keep = false)
    {
        IMFMediaBuffer* found;
        picture.Ptr->ConvertToContiguousBuffer(&found);
        byte[] bytes;
        using (var old = new Com<IMFMediaBuffer>(found))
        {
            found->Lock(out var from, out _, out var length);
            bytes = new ReadOnlySpan<byte>(from, (int)length).ToArray();
            found->Unlock();
        }
        if (!keep) picture.Dispose();
        how(bytes);

        IMFMediaBuffer* memory;
        PInvoke.MFCreateMemoryBuffer((uint)bytes.Length, &memory).ThrowOnFailure();
        using var buffer = new Com<IMFMediaBuffer>(memory);
        memory->Lock(out var to, out _, out _);
        bytes.CopyTo(new Span<byte>(to, bytes.Length));
        memory->Unlock();
        memory->SetCurrentLength((uint)bytes.Length);
        IMFSample* made;
        PInvoke.MFCreateSample(&made).ThrowOnFailure();
        made->AddBuffer(memory);
        return new(made);
    }
}

/// <summary>
/// GitHub's machines have no graphics chip. But Windows' stand-in for one can be made out to be a real one that decodes
/// videos. It leaves that to the processor, and hands the pictures on as textures, just as a chip does.
/// </summary>
internal static class Chips
{
    private static D3D11_BIND_FLAG? way;

    public static Gpu Make(bool software, Judge? judge, Mistake? mistake) => software || judge is { Draws: false } ? new(software: true)
        : new(share: true) { Real = true, Judge = judge, Spoil = mistake?.Make, Smear = mistake?.Smear };

    /// <summary>One whose decoder puts every picture into a larger texture, as the real ones do.</summary>
    /// <param name="slices">Into some slice of it, but never into the first.</param>
    public static Gpu Packing(bool slices)
    {
        Gpu? made = null;
        uint count = 0;
        return made = new(share: true) { Real = true, Judge = null, Spoil = () => picture => Pack(made!, picture, slices ? 1 + count++ % 4 : 0) };
    }

    /// <summary>What Windows lets video textures with several slices be used for. It is choosy about that.</summary>
    public static List<D3D11_BIND_FLAG> Ways()
    {
        using var gpu = new Gpu(share: true);
        D3D11_BIND_FLAG[] all =
        [
            D3D11_BIND_FLAG.D3D11_BIND_DECODER, 0, D3D11_BIND_FLAG.D3D11_BIND_DECODER | D3D11_BIND_FLAG.D3D11_BIND_SHADER_RESOURCE,
            D3D11_BIND_FLAG.D3D11_BIND_SHADER_RESOURCE, D3D11_BIND_FLAG.D3D11_BIND_RENDER_TARGET,
        ];
        return [.. all.Where(use =>
        {
            using var made = Texture(gpu, 64, 64, DXGI_FORMAT.DXGI_FORMAT_NV12, use, 5);
            return made is not null;
        })];
    }

    /// <summary>Null when Windows doesn't want to.</summary>
    private static unsafe Com<ID3D11Texture2D>? Texture(Gpu gpu, int width, int height, DXGI_FORMAT format, D3D11_BIND_FLAG use, uint slices)
    {
        var d = new D3D11_TEXTURE2D_DESC
        {
            Width = (uint)width, Height = (uint)height, MipLevels = 1, ArraySize = slices, Format = format, SampleDesc = new() { Count = 1 },
            Usage = D3D11_USAGE.D3D11_USAGE_DEFAULT, BindFlags = use,
        };
        ID3D11Texture2D* made;
        try { gpu.Device.Ptr->CreateTexture2D(d, null, &made); }
        catch (Exception) { return null; }
        return new(made);
    }

    private static unsafe Com<IMFSample> Pack(Gpu gpu, Com<IMFSample> picture, uint slice)
    {
        using var old = Mf.Texture(picture, out var from) ?? throw new InvalidOperationException("The picture isn't in a texture.");
        old.Ptr->GetDesc(out var d);
        var made = Slice(gpu, (int)d.Width + 64, (int)d.Height + 32, d.Format, slice);
        using var texture = Mf.Texture(made, out var to)!;
        gpu.Context.Ptr->CopySubresourceRegion((ID3D11Resource*)texture.Ptr, to, 0, 0, 0, (ID3D11Resource*)old.Ptr, from, (D3D11_BOX*)null);
        picture.Dispose();
        return made;
    }

    /// <summary>One of five slices of a texture, or all of one that has no others. There is only rubbish in it.</summary>
    public static unsafe Com<IMFSample> Slice(Gpu gpu, int width, int height, DXGI_FORMAT format, uint slice)
    {
        var count = slice > 0 ? 5u : 1;
        way ??= Ways() is [var first, ..] ? first : D3D11_BIND_FLAG.D3D11_BIND_SHADER_RESOURCE;
        using var texture = Texture(gpu, width, height, format, count > 1 ? way.Value : D3D11_BIND_FLAG.D3D11_BIND_SHADER_RESOURCE, count) ?? throw new InvalidOperationException($"Windows makes no texture of {width} × {height} with {count} slices.");
        var row = width * (format == DXGI_FORMAT.DXGI_FORMAT_NV12 ? 1 : 2);
        var rubbish = new byte[row * height * 3 / 2];
        Array.Fill(rubbish, (byte)180);
        fixed (byte* data = rubbish)
            for (uint i = 0; i < count; i++) gpu.Context.Ptr->UpdateSubresource((ID3D11Resource*)texture.Ptr, i, (D3D11_BOX*)null, data, (uint)row, 0);

        IMFMediaBuffer* memory;
        var id = ID3D11Texture2D.IID_Guid;
        PInvoke.MFCreateDXGISurfaceBuffer(&id, texture.Unknown, slice, false, &memory).ThrowOnFailure();
        using var buffer = new Com<IMFMediaBuffer>(memory);
        IMFSample* sample;
        PInvoke.MFCreateSample(&sample).ThrowOnFailure();
        sample->AddBuffer(memory);
        return new(sample);
    }

    /// <summary>Somebody who has never seen this chip before.</summary>
    public static Judge Watch(Mistake? mistake) => new(() => Make(false, null, mistake));

    /// <summary>A second around each of these moments.</summary>
    public static Reel Reel(MediaInfo video, IEnumerable<double> moments)
    {
        var shots = moments.Select(m => new Shot { Path = video.File, Title = Path.GetFileName(video.File), Start = video.Frames.Snap(m - 0.5), End = video.Frames.Snap(m + 0.5) }).ToList();
        return new(shots, shots.ToDictionary(s => s.Id, s => new Footage(s.Path, 0)), new Dictionary<string, MediaInfo> { [video.File] = video });
    }

    public static void Need()
    {
        using var gpu = Make(false, null, null);
        if (gpu.Manager is null) throw new NotHere("Windows' stand-in for a graphics chip can't hold video pictures here.");
    }
}

/// <summary>What a video really shows, according to the processor alone.</summary>
internal sealed class Truth : IDisposable
{
    private readonly Gpu gpu = new(software: true);
    private readonly PictureReader reader;
    private readonly Painter painter;

    public Truth(MediaInfo video)
    {
        reader = new(video, gpu, plain: true);
        painter = new(gpu);
    }

    public byte[] At(double time, int width, int height) => Paint(reader, time, width, height);

    /// <summary>How far another reader's picture is off on average, from 0 to 255. It has to be in ordinary memory, where mistakes put it, too.</summary>
    public double Off(PictureReader other, double time) => Glance.Difference(Paint(other, time, 160, 90), At(time, 160, 90));

    private byte[] Paint(PictureReader from, double time, int width, int height)
    {
        using var canvas = new Canvas(gpu, width, height, whole: true);
        var pixels = new byte[width * height * 4];
        painter.Paint(from.At(time)!, from.Turn, (0, 0, width, height), canvas);
        canvas.Read(pixels, width * 4);
        return pixels;
    }

    public void Dispose() { painter.Dispose(); reader.Dispose(); gpu.Dispose(); }
}

/// <summary>What the engine wants to have written down.</summary>
internal sealed class Notes : IDisposable
{
    private readonly List<string> all = [];
    public Notes() => Engine.Noticed += Add;
    public IReadOnlyList<string> All { get { lock (all) return [.. all]; } }
    private void Add(Exception what) { lock (all) all.Add(what.Message); }
    public void Dispose() => Engine.Noticed -= Add;
}
