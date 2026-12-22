using System.Diagnostics;
using Windows.Win32;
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
        await Check.Run("Chip: finds nothing wrong with any of the test videos", Innocent);
        await Check.Run("Chip: a damaged beginning proves nothing", Damaged);
        foreach (var mistake in Mistake.Decoding) await Check.Run($"Chip: {mistake.Name} are noticed", () => Noticed(mistake));
        await Check.Run($"Chip: {Mistake.Drawing.Name} are noticed", Blind);
        foreach (var mistake in Mistake.All)
        {
            await Check.Run($"Chip: {mistake.Name} don't get into small pictures", () => Small(mistake));
            await Check.Run($"Chip: {mistake.Name} don't get into an export", () => Exported(mistake));
        }
        await Check.Run("Chip: when it gives up, the processor goes on", GivesUp);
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
            var file = Path.Combine(folder, $"{height ?? 0}.mp4");
            new Exporter(reel, new() { Height = height }, (_, _, _, _) => null, null, default) { Make = software => Chips.Make(software, judge, Mistake.Stopping) }.Run(file);
            using var made = new Truth(Films.Open(file));
            var off = reel.Pieces.Zip(moments).Select(p => Glance.Difference(made.At(p.First.At + p.Second - p.First.Start, 160, 90), truth.At(p.Second, 160, 90))).ToList();
            Check.That(off.All(o => o < 5), $"{(height is null ? "a copy" : "an export")} is {string.Join(" and ", off.Select(o => $"{o:0.0}"))} of 255 off");
        }
        Check.That(notes.All.Count == 0, "what it did decode was right: " + string.Join(" ", notes.All));
        Directory.Delete(folder, true);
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
            var file = Path.Combine(folder, $"{watched}.mp4");
            var start = Stopwatch.GetTimestamp();
            new Exporter(reel, new() { Height = 480 }, (_, _, _, _) => null, null, default) { Make = software => Chips.Make(software, judge, mistake) }.Run(file);
            var took = Stopwatch.GetElapsedTime(start).TotalSeconds;
            using var made = new Truth(Films.Open(file));
            var off = reel.Pieces.Zip(moments).Select(p => Glance.Difference(made.At(p.First.At + p.Second - p.First.Start, 160, 90), truth.At(p.Second, 160, 90))).ToList();
            Check.Note($"{(watched ? "checked" : "unchecked")}: {string.Join(" and ", off.Select(o => $"{o:0.0}"))} of 255 off, made in {took:0.0} s, {notes.All.Count} notes");
            // Without the check it depends on the mistake: a finished video is looked at with the same chip, and green pictures look like green ones.
            if (!watched) continue;
            Check.That(off.All(o => o < 5), "the finished video is wrong");
            Check.That(notes.All.Count == 1, "the chip wasn't used, so this proves nothing");
        }
        Directory.Delete(folder, true);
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
    public static Gpu Make(bool software, Judge? judge, Mistake? mistake) => software || judge is { Draws: false } ? new(software: true)
        : new(share: true) { Real = true, Judge = judge, Spoil = mistake?.Make, Smear = mistake?.Smear };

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
