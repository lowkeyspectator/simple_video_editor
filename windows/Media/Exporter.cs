using System.Collections.Concurrent;
using SimpleVideoEditor.Mp4;
using SimpleVideoEditor.Sound;
using Windows.Win32;
using Windows.Win32.Media.MediaFoundation;

namespace SimpleVideoEditor.Media;

/// <summary>Writes a finished video.</summary>
internal sealed class Exporter(Reel reel, ExportSettings settings, Remake remake, IProgress<double>? progress, CancellationToken cancel)
{
    /// <summary>One for each graphics chip, the usual one first. Tests can bring their own.</summary>
    public IReadOnlyList<Func<Gpu>> Chips { get; init; } = Gpu.All;
    /// <summary>Hears what the graphics chip does, whenever that may have changed.</summary>
    public Action<Chip>? Uses { get; init; }

    /// <summary>Writes it next to the destination first, and replaces what is there only once it is complete and checked.</summary>
    /// <returns>Where it is.</returns>
    public string Run(string destination)
    {
        var folder = Path.GetDirectoryName(Path.GetFullPath(destination))!;
        using var awake = new Awake("Exporting a video");
        try
        {
            Free(destination);
            Tidy(folder);
            string draft;
            if (settings.IsOriginal)
            {
                draft = Draft(folder);
                Splicer.Join([.. reel.Pieces.Select(p => new Cut(p.Source.File, p.Start, p.End))], draft, new Hiding(draft, progress), cancel, remake);
                foreach (var software in new[] { false, true })
                {
                    using var gpu = software ? new Gpu(software: true) : Chips[0]();
                    Uses?.Invoke(gpu.Real ? Chip.Draws : Chip.Unused);
                    try { Check(draft, gpu); break; }
                    // If the graphics chip gives up or finds something wrong, the processor has the last word.
                    catch (Exception e) when (!software && Worth(e)) { }
                }
            }
            else draft = Convert(folder);
            File.SetAttributes(draft, FileAttributes.Archive);
            return Keep(draft, destination);
        }
        catch (Exception e) when (e is not (OperationCanceledException or EditorException)) { throw Explain(e, folder); }
        finally { foreach (var draft in drafts) Delete(draft); }
    }

    // MARK: Files

    private readonly List<string> drafts = [];

    /// <summary>A name for the unfinished file, next to the finished one. Each attempt gets its own, because a driver that gave up may still hold the last one.</summary>
    private string Draft(string folder)
    {
        drafts.Add(Path.Combine(folder, $".simple_video_editor-{Guid.NewGuid():N}.mp4"));
        return drafts[^1];
    }

    /// <summary>Finds out before the work, not after it, that the file to replace is in use.</summary>
    private static void Free(string destination)
    {
        if (!File.Exists(destination)) return;
        if (File.GetAttributes(destination).HasFlag(FileAttributes.ReadOnly)) throw new EditorException($"“{Path.GetFileName(destination)}” is write-protected. Choose another name.");
        using var open = File.Open(destination, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
    }

    /// <summary>Deletes what is left from exports that were cut short because the PC lost its power.</summary>
    private static void Tidy(string folder)
    {
        foreach (var old in Directory.EnumerateFiles(folder, ".simple_video_editor-*.mp4").Where(f => File.GetLastWriteTimeUtc(f) < DateTime.UtcNow.AddDays(-1)).ToList())
            try { File.Delete(old); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    /// <returns>Where it is now.</returns>
    private static string Keep(string draft, string destination)
    {
        // Virus scanners like to look at new files, which takes them a moment.
        for (var left = 20; left > 0; left--)
        {
            try { File.Move(draft, destination, overwrite: true); return destination; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Thread.Sleep(100); }
        }
        // Somebody opened the old file in the meantime. That is no reason to throw away the new one.
        var name = Path.GetFileNameWithoutExtension(destination);
        var free = Enumerable.Range(2, 1000).Select(n => Path.Combine(Path.GetDirectoryName(Path.GetFullPath(destination))!, $"{name} {n}.mp4")).First(f => !File.Exists(f));
        File.Move(draft, free);
        return free;
    }

    private static void Delete(string file)
    {
        for (var left = 20; left > 0 && File.Exists(file); left--)
        {
            try { File.Delete(file); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Thread.Sleep(100); }
        }
    }

    /// <summary>Hides the unfinished file as soon as there is one.</summary>
    private sealed class Hiding(string file, IProgress<double>? progress) : IProgress<double>
    {
        private bool hidden;
        public void Report(double value)
        {
            if (!hidden && File.Exists(file)) { File.SetAttributes(file, FileAttributes.Hidden); hidden = true; }
            progress?.Report(value);
        }
    }

    private static EditorException Explain(Exception problem, string folder) => (uint)problem.HResult switch
    {
        0x80070070 or 0x80070027 => new("There isn't enough free space on the disk.", problem),
        0x80070020 or 0x80070021 => new("The file you want to replace is open in another app. Close it there, or choose another name.", problem),
        // Windows can guard some folders. Then it says that they don't exist.
        0x80070005 or 0x80070002 or 0x80070003 => new($"Files can't be saved in “{Path.GetFileName(folder)}”. Choose another folder.", problem),
        _ => new(problem is IOException or UnauthorizedAccessException ? problem.Message : $"Windows couldn't make the video (0x{problem.HResult:X8}).", problem),
    };

    // MARK: Converting

    /// <summary>
    /// The graphics chip does as much as it can. If its driver lets us down, another chip starts over, or the processor. A
    /// chip that only draws is the second choice, because compressing is most of the work.
    /// </summary>
    /// <returns>The finished video.</returns>
    private string Convert(string folder)
    {
        var left = Chips.ToList();
        foreach (var compresses in new[] { true, false })
        {
            foreach (var make in left.ToList())
            {
                var draft = Draft(folder);
                try
                {
                    using var gpu = make();
                    if (!gpu.Real || compresses && !(Encoder.OnChip(PInvoke.MFVideoFormat_H264, gpu) || settings.Smaller && Encoder.OnChip(PInvoke.MFVideoFormat_HEVC, gpu))) continue;
                    Convert(draft, gpu, compresses);
                    return draft;
                }
                catch (Exception e) when (Worth(e))
                {
                    Delete(draft);
                    progress?.Report(0);        // so that nobody thinks it got stuck
                    // It would only get stuck at the same place again.
                    if (e is Unreadable) left.Remove(make);
                }
            }
        }
        using var processor = new Gpu(software: true);
        var last = Draft(folder);
        Convert(last, processor, false);
        return last;
    }

    // The sound can't be mixed. That has nothing to do with the graphics chip.
    private bool hopeless;

    /// <summary>Whether trying again in another way could help.</summary>
    private bool Worth(Exception problem) => !hopeless && problem is not (OperationCanceledException or IOException or UnauthorizedAccessException)
        && (uint)problem.HResult is not (0x80070070 or 0x80070027);

    /// <param name="chip">Let the graphics chip compress it, too.</param>
    private void Convert(string draft, Gpu gpu, bool chip)
    {
        var size = reel.Size(settings);
        // Every PC can make H.264, but some can't make HEVC, or not at every size.
        var hevc = PInvoke.MFVideoFormat_HEVC;
        var smaller = settings.Smaller && (Encoder.InSoftware(hevc, size) || chip && Encoder.OnChip(hevc, gpu));
        var kind = smaller ? hevc : PInvoke.MFVideoFormat_H264;
        Write(draft, gpu, chip && Encoder.OnChip(kind, gpu), new(kind, size.Width, size.Height, reel.Timing(settings), Colours.Usual, false,
            (settings with { Smaller = smaller }).PictureBits(size.Width, size.Height, reel.RateFor(settings), reel.Flow), Sound: reel.HasSound));
        Contents.ToFront(draft, done => progress?.Report(0.96 + 0.03 * done), cancel);
        Check(draft, gpu);
    }

    private void Write(string draft, Gpu gpu, bool chip, Recipe recipe)
    {
        var size = (recipe.Width, recipe.Height);
        using var encoder = new Encoder(draft, recipe, chip ? gpu.Manager : null);
        File.SetAttributes(draft, FileAttributes.Hidden);
        // Windows leaves the compressing to the processor. Another chip may be able to do it, and nothing is lost yet.
        if (chip && !encoder.ByChip && Chips.Count > 1) throw new InvalidOperationException("The graphics chip can't compress this video.");
        Uses?.Invoke(encoder.Use(gpu));
        using var canvas = chip ? null : new Canvas(gpu, size.Width, size.Height, whole: false);
        using var scene = new Scene(reel, gpu, size, settings.Fill);
        using var sound = reel.HasSound ? new Ahead(reel, cancel) : null;
        List<Sight> drawn = [];
        foreach (var layers in reel.Frames(settings))
        {
            cancel.ThrowIfCancellationRequested();
            var sights = scene.Read(layers, cancel);
            using (var blank = encoder.Blank(cancel))
            {
                // Often there is nothing to draw, because the recording has the right size and colours already.
                if (sights is not [{ Shown: 1.0 } only] || !Painter.Keeps(only.Picture, only.Turn, only.Place, size) || !Remaker.Copy(only.Picture, blank, gpu)) Draw(blank);
                encoder.Add(blank);
            }
            // The sound stays a little ahead, because the file holds both side by side.
            while (sound is not null && encoder.SoundTime < encoder.Time + 0.5 && Next() is { } packet) encoder.Add(packet.Span);
            progress?.Report(Math.Min(1, encoder.Time / reel.Duration) * 0.96);

            void Draw(Com<IMFSample> blank)
            {
                if (canvas is null)
                {
                    using var texture = Canvas.On(gpu, blank, size.Width, size.Height);
                    scene.Paint(sights, texture);
                    gpu.Flush();
                    return;
                }
                if (!sights.SequenceEqual(drawn)) scene.Paint(sights, canvas);
                canvas.Read(blank);
                drawn = sights;
            }
        }
        while (Next() is { } rest) encoder.Add(rest.Span);
        encoder.Finish();

        ReadOnlyMemory<byte>? Next()
        {
            try { return sound?.Next(); }
            catch { hopeless = true; throw; }
        }
    }

    /// <summary>Mixes the sound and turns it into packets on a thread of its own, a few seconds ahead.</summary>
    private sealed class Ahead : IDisposable
    {
        private readonly BlockingCollection<ReadOnlyMemory<byte>> ready = new(140); // about three seconds
        private readonly CancellationTokenSource stop;
        private readonly Task work;

        public Ahead(Reel reel, CancellationToken cancel)
        {
            stop = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            work = Task.Factory.StartNew(() =>
            {
                try
                {
                    var files = reel.Pieces.Select(p => p.Source).DistinctBy(s => s.File).ToDictionary(s => s.File);
                    using var sounds = new SoundEncoder();
                    foreach (var packet in sounds.Pack(Mixdown.Render(reel, file => files.TryGetValue(file, out var video) ? Sounds.Open(video) : Songs.Open(file), stop.Token)))
                        ready.Add(packet, stop.Token);
                }
                finally { ready.CompleteAdding(); }
            }, stop.Token, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        }

        /// <summary>Null at the end.</summary>
        public ReadOnlyMemory<byte>? Next()
        {
            if (ready.TryTake(out var packet, Timeout.Infinite)) return packet;
            work.GetAwaiter().GetResult();      // passes on whatever went wrong
            return null;
        }

        public void Dispose()
        {
            stop.Cancel();
            try { work.Wait(); } catch (AggregateException) { }
            ready.Dispose();
            stop.Dispose();
        }
    }

    // MARK: Checking

    /// <summary>The finished file isn't what it should be.</summary>
    private sealed class Broken(string what, string? details = null) : EditorException($"The finished video has {what}, so it was thrown away.", details is null ? null : new InvalidDataException(details));

    private void Check(string draft, Gpu gpu)
    {
        var movie = Movie.TryRead(draft);
        if (movie is null || MediaInfo.From(movie) is not { } made) throw new Broken("no pictures");
        // Every cut may move a little, to where a picture begins, and the end by a whole picture.
        if (Math.Abs(made.Duration - reel.Duration) > 0.1 + 0.01 * reel.Pieces.Count + 1 / made.Frames.Rate) throw new Broken("the wrong length", $"{made.Duration:0.000} s instead of {reel.Duration:0.000}");
        if (reel.HasSound && movie.Sound is null) throw new Broken("no sound");
        // Some encoders let pictures lean on later ones, whatever they are told. Then all of them come too late for the sound.
        if (!settings.IsOriginal && made.Frames.At(0) > 0.001) throw new Broken("pictures that come too late", $"The first one comes at {made.Frames.At(0):0.0000}.");

        // Encoders can go wrong without saying so. Small pictures are enough to notice, after the last few cuts and at the end.
        made = Opener.Measure(made, movie);
        var k = 128.0 / Math.Max(made.Width, made.Height);
        var size = (Width: Math.Max(2, (int)(made.Width * k)), Height: Math.Max(2, (int)(made.Height * k)));
        using var glance = new Glance(gpu, size.Width, size.Height);
        using var pictures = new PictureReader(made, gpu, sure: true);
        using var scene = new Scene(reel, gpu, size, settings.IsOriginal || settings.Fill);
        // Some encoders round sizes and leave a strip at the edge.
        if (!settings.IsOriginal && pictures.At(0, 0, cancel)?.Format.Shown.Size is { } shown && (shown.Width, shown.Height) != reel.Size(settings)) throw new Broken("the wrong size", $"{shown}");
        // Clips that begin or end beside a picture move a little when they are copied. Counted from the end, that hardly adds up.
        var moved = settings.IsOriginal ? made.Duration - reel.Duration : 0;
        // For the same reason, a moment after a cut tells more than the cut itself.
        foreach (var (piece, moment) in reel.Pieces.TakeLast(3).Select(p => (p, p.At + Math.Min(0.1, p.Duration / 2) + moved)).Append((reel.Pieces[^1], made.Frames.Last)))
        {
            cancel.ThrowIfCancellationRequested();
            // Where the picture begins, because a recording with a higher rate shows several while it lasts.
            var at = made.Frames.At(made.Frames.Index(moment));
            var found = glance.Take(pictures, at, cancel);
            // A neighbour is good enough. Throwing away a good video would be worse than being one picture off.
            var step = 1 / (piece.Source.Frames.Rate * piece.Shot.Pace);
            var wanted = new[] { -1, 0, 1 }.Select(n => glance.Take(scene, Math.Clamp(at - moved + n * step, 0, reel.Duration), cancel)).MinBy(p => Glance.Difference(p, found))!;
            if (Glance.Difference(wanted, found) is > 20 and var off) throw new Broken("wrong pictures", $"The one at {at:0.0000} is {off:0.0} of 255 off: {Glance.Average(found)} instead of {Glance.Average(wanted)}.");
        }
    }
}

/// <summary>Takes small pictures, to tell whether two look alike.</summary>
internal sealed class Glance(Gpu gpu, int width, int height) : IDisposable
{
    private readonly Painter painter = new(gpu);
    private readonly Canvas canvas = new(gpu, width, height, whole: true);

    /// <summary>What a video shows at a moment.</summary>
    public byte[] Take(PictureReader reader, double time, CancellationToken cancel)
    {
        if (reader.At(time, 0, cancel) is not { } picture) return Blur(new byte[width * height * 4]);
        painter.Paint(picture, reader.Turn, (0, 0, width, height), canvas);
        return Read();
    }

    /// <summary>What it should show.</summary>
    public byte[] Take(Scene scene, double time, CancellationToken cancel)
    {
        scene.Paint(scene.Read(time, cancel), canvas);
        return Read();
    }

    private byte[] Read()
    {
        var pixels = new byte[width * height * 4];
        canvas.Read(pixels, width * 4);
        return Blur(pixels);
    }

    /// <summary>A crowd or a net looks different in every picture while the camera moves. The average of every 4 by 4 points doesn't.</summary>
    private byte[] Blur(byte[] pixels)
    {
        const int few = 4;
        int across = (width + few - 1) / few, down = (height + few - 1) / few;
        var blurred = new byte[across * down * 4];
        for (var i = 0; i < blurred.Length; i++)
        {
            int left = i / 4 % across * few, top = i / 4 / across * few, sum = 0, count = 0;
            for (var y = top; y < Math.Min(top + few, height); y++)
                for (var x = left; x < Math.Min(left + few, width); x++, count++) sum += pixels[(y * width + x) * 4 + i % 4];
            blurred[i] = (byte)(sum / count);
        }
        return blurred;
    }

    /// <summary>From 0 to 255, on average.</summary>
    public static double Difference(byte[] a, byte[] b)
    {
        long sum = 0;
        for (var i = 0; i < a.Length; i++) sum += Math.Abs(a[i] - b[i]);
        return sum / (a.Length * 0.75);     // the fourth value is always the same
    }

    /// <summary>Red, green and blue.</summary>
    public static string Average(byte[] a) => string.Join("/", new[] { 2, 1, 0 }.Select(c => $"{a.Where((_, i) => i % 4 == c).Average(v => (double)v):0}"));

    public void Dispose() { canvas.Dispose(); painter.Dispose(); }
}
