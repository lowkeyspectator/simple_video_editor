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
        foreach (var mistake in Mistake.All)
        {
            await Check.Run($"Chip: {mistake.Name} are noticed", () => Noticed(mistake));
            await Check.Run($"Chip: {mistake.Name} don't get into small pictures", () => Small(mistake));
            await Check.Run($"Chip: {mistake.Name} don't get into an export", () => Exported(mistake));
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
        using var notes = new Notes();
        var green = Mistake.All[0].Make();
        var mistake = new Mistake("a green beginning", "x264.mp4", () =>
        {
            var count = 0;
            return picture => count++ < 2 ? green(picture) : picture;
        });
        using var gpu = Chips.Make(false, Chips.Watch(mistake), mistake);
        using var reader = new PictureReader(Films.Open(Films.At(mistake.Film)), gpu, sure: true);
        Check.That(reader.Ask() is not null && notes.All.Count == 0, "the chip isn't trusted any more: " + string.Join(" ", notes.All));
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
        var shots = moments.Select(m => new Shot { Path = video.File, Title = mistake.Film, Start = video.Frames.Snap(m - 0.5), End = video.Frames.Snap(m + 0.5) }).ToList();
        var reel = new Reel(shots, shots.ToDictionary(s => s.Id, s => new Footage(s.Path, 0)), new Dictionary<string, MediaInfo> { [video.File] = video });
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

/// <summary>Something that a broken graphics chip could do to its pictures without a word.</summary>
/// <param name="Film">A video that shows it.</param>
/// <param name="Make">Called for every video that is opened, for something that is then called with each of its pictures.</param>
internal sealed record Mistake(string Name, string Film, Func<Func<Com<IMFSample>, Com<IMFSample>>> Make)
{
    public static readonly Mistake[] All =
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
    public static Gpu Make(bool software, Judge? judge, Mistake? mistake) => software ? new(software: true) : new(share: true) { Real = true, Judge = judge, Spoil = mistake?.Make };

    /// <summary>Somebody who has never seen this chip before.</summary>
    public static Judge Watch(Mistake? mistake) => new(() => Make(false, null, mistake));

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
