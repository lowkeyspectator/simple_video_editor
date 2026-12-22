using System.Collections.Concurrent;
using SimpleVideoEditor.Mp4;
using SimpleVideoEditor.Sound;
using Windows.Win32;
using Windows.Win32.Media.MediaFoundation;

namespace SimpleVideoEditor.Media;

/// <summary>Writes a finished video.</summary>
internal sealed class Exporter(Reel reel, ExportSettings settings, Remake remake, IProgress<double>? progress, CancellationToken cancel)
{
    /// <summary>Tests can bring their own. True means to leave the graphics chip alone.</summary>
    public Func<bool, Gpu> Make { get; init; } = software => new Gpu(software);

    /// <summary>Writes it next to the destination first, and replaces what is there only once it is complete and checked.</summary>
    public void Run(string destination)
    {
        var folder = Path.GetDirectoryName(Path.GetFullPath(destination))!;
        var draft = Path.Combine(folder, $".simple_video_editor-{Guid.NewGuid():N}.mp4");
        using var awake = new Awake("Exporting a video");
        try
        {
            Free(destination);
            Tidy(folder);
            if (settings.IsOriginal)
            {
                Splicer.Join([.. reel.Pieces.Select(p => new Cut(p.Source.File, p.Start, p.End))], draft, new Hiding(draft, progress), cancel, remake);
                // A copy can begin a few thousandths of a second off, so look a moment later.
                foreach (var p in reel.Pieces)
                {
                    var later = Math.Min(0.1, p.Duration / 2);
                    marks.Add((p.At + later, p, p.Start + later));
                }
                foreach (var software in new[] { false, true })
                {
                    using var gpu = Make(software);
                    try { Check(draft, gpu); break; }
                    // If the graphics chip gives up or finds something wrong, the processor has the last word.
                    catch (Exception e) when (!software && Worth(e)) { }
                }
            }
            else Convert(draft);
            File.SetAttributes(draft, FileAttributes.Archive);
            Keep(draft, destination);
        }
        catch (Exception e) when (e is not (OperationCanceledException or EditorException)) { throw Explain(e, folder); }
        finally { Delete(draft); }
    }

    // MARK: Files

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

    private static void Keep(string draft, string destination)
    {
        // Virus scanners like to look at new files, which takes them a moment.
        for (var left = 20; left > 0; left--)
        {
            try { File.Move(draft, destination, overwrite: true); return; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Thread.Sleep(100); }
        }
        // Somebody opened the old file in the meantime. That is no reason to throw away the new one.
        var name = Path.GetFileNameWithoutExtension(destination);
        var free = Enumerable.Range(2, 1000).Select(n => Path.Combine(Path.GetDirectoryName(Path.GetFullPath(destination))!, $"{name} {n}.mp4")).First(f => !File.Exists(f));
        File.Move(draft, free);
        throw new EditorException($"“{Path.GetFileName(destination)}” is open in another app, so the finished video is called “{Path.GetFileName(free)}” instead.");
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

    /// <summary>The graphics chip does as much as it can. If its driver lets us down, the processor starts over.</summary>
    private void Convert(string draft)
    {
        var unreadable = false;
        foreach (var (draws, compresses) in new[] { (true, true), (true, false), (false, false) })
        {
            using var gpu = Make(!draws);
            if (compresses && !(Encoder.OnChip(PInvoke.MFVideoFormat_H264, gpu) || settings.Smaller && Encoder.OnChip(PInvoke.MFVideoFormat_HEVC, gpu))) continue;
            if (draws && (unreadable || !gpu.Real)) continue;
            try { Convert(draft, gpu, compresses); return; }
            catch (Exception e) when (draws && Worth(e)) { Delete(draft); unreadable = e is Unreadable; }
        }
    }

    /// <summary>Whether trying again in another way could help.</summary>
    private static bool Worth(Exception problem) => problem is not (OperationCanceledException or IOException or UnauthorizedAccessException)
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

    /// <summary>A recording is damaged.</summary>
    private sealed class Unreadable(Piece piece, double time, Exception problem) : EditorException($"“{piece.Shot.Title}” can't be read at {Clock.Text(time)}. The file seems to be damaged.", problem);

    private void Write(string draft, Gpu gpu, bool chip, Recipe recipe)
    {
        var size = (recipe.Width, recipe.Height);
        using var encoder = new Encoder(draft, recipe, chip ? gpu.Manager : null);
        File.SetAttributes(draft, FileAttributes.Hidden);
        using var painter = new Painter(gpu);
        using var canvas = chip ? null : new Canvas(gpu, size.Width, size.Height, whole: false);
        using var readers = new Readers(gpu);
        using var sound = reel.HasSound ? new Ahead(reel, cancel) : null;
        Decoded? drawn = null;
        marks.Clear();
        foreach (var (piece, time) in reel.Pictures(recipe.Timing))
        {
            cancel.ThrowIfCancellationRequested();
            if (marks.Count == 0 || marks[^1].Piece != piece) marks.Add((encoder.Time, piece, time));
            var reader = readers.For(piece.Source);
            Decoded? picture;
            try { picture = reader.At(time, 0, cancel); }
            catch (Exception e) when (e is not OperationCanceledException) { throw new Unreadable(piece, time, e); }
            if (picture is null) throw EditorException.NoVideo(piece.Shot.Title);
            var place = Reel.Place(piece.Source, size, settings.Fill);
            using (var blank = encoder.Blank(cancel))
            {
                // Often there is nothing to draw, because the recording has the right size and colours already.
                if (!Painter.Keeps(picture, reader.Turn, place, size) || !Remaker.Copy(picture, blank, gpu)) Draw(blank);
                encoder.Add(blank);
            }
            // The sound stays a little ahead, because the file holds both side by side.
            while (sound is not null && encoder.SoundTime < encoder.Time + 0.5 && sound.Next() is { } block) encoder.Add(block.Span);
            progress?.Report(Math.Min(1, encoder.Time / reel.Duration) * 0.96);

            void Draw(Com<IMFSample> blank)
            {
                if (canvas is null)
                {
                    using var texture = Canvas.On(gpu, blank, size.Width, size.Height);
                    painter.Paint(picture, reader.Turn, place, texture);
                    gpu.Flush();
                    return;
                }
                if (picture != drawn) painter.Paint(picture, reader.Turn, place, canvas);
                canvas.Read(blank);
                drawn = picture;
            }
        }
        while (sound?.Next() is { } rest) encoder.Add(rest.Span);
        encoder.Finish();
    }

    /// <summary>Mixes the sound on a thread of its own, a few seconds ahead.</summary>
    private sealed class Ahead : IDisposable
    {
        private readonly BlockingCollection<ReadOnlyMemory<float>> ready = new(30);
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
                    foreach (var block in Mixdown.Render(reel, file => new SoundReader(files[file].Playable, files[file].SoundLead), stop.Token)) ready.Add(block, stop.Token);
                }
                finally { ready.CompleteAdding(); }
            }, stop.Token, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        }

        /// <summary>Null at the end.</summary>
        public ReadOnlyMemory<float>? Next()
        {
            if (ready.TryTake(out var block, Timeout.Infinite)) return block;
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

    /// <summary>Where each clip begins in the finished video, and which second of its recording that shows.</summary>
    private readonly List<(double At, Piece Piece, double Time)> marks = [];

    private void Check(string draft, Gpu gpu)
    {
        var movie = Movie.TryRead(draft);
        if (movie is null || MediaInfo.From(movie) is not { } made) throw new Broken("no pictures");
        // Every cut may move a little, to where a picture begins, and the end by a whole picture.
        if (Math.Abs(made.Duration - reel.Duration) > 0.1 + 0.01 * reel.Pieces.Count + 1 / made.Frames.Rate) throw new Broken("the wrong length", $"{made.Duration:0.000} s instead of {reel.Duration:0.000}");
        if (reel.HasSound && movie.Sound is null) throw new Broken("no sound");
        // Some encoders let pictures lean on later ones, whatever they are told. Then all of them come too late for the sound.
        if (!settings.IsOriginal && made.Frames.At(0) > 0.001) throw new Broken("pictures that come too late", $"The first one comes at {made.Frames.At(0):0.0000}.");

        // Encoders can go wrong without saying so. Small pictures are enough to notice, right after the last few cuts and at the end.
        made = Opener.Measure(made, movie);
        var k = 128.0 / Math.Max(made.Width, made.Height);
        var size = (Width: Math.Max(2, (int)(made.Width * k)), Height: Math.Max(2, (int)(made.Height * k)));
        using var glance = new Glance(gpu, size.Width, size.Height);
        using var pictures = new PictureReader(made, gpu, sure: true);
        using var readers = new Readers(gpu);
        // Some encoders round sizes and leave a strip at the edge.
        if (!settings.IsOriginal && pictures.At(0, 0, cancel)?.Format.Shown.Size is { } shown && (shown.Width, shown.Height) != reel.Size(settings)) throw new Broken("the wrong size", $"{shown}");
        // Clips that begin or end beside a picture move a little when they are copied. Counted from the end, that hardly adds up.
        var moved = settings.IsOriginal ? made.Duration - reel.Duration : 0;
        var end = reel.Pieces[^1];
        foreach (var (at, piece, time) in marks.TakeLast(3).Select(m => (m.At + moved, m.Piece, m.Time)).Append((made.Frames.Last, end, end.Start + (made.Frames.Last - moved - end.At) * end.Shot.Pace)))
        {
            cancel.ThrowIfCancellationRequested();
            var place = settings.IsOriginal ? (0, 0, size.Width, size.Height) : Reel.Place(piece.Source, size, settings.Fill);
            var found = glance.Take(pictures, at, (0, 0, size.Width, size.Height), cancel);
            // A neighbour is good enough. Throwing away a good video would be worse than being one picture off.
            var wanted = new[] { -1, 0, 1 }.Select(n => glance.Take(readers.For(piece.Source), Math.Clamp(time + n / piece.Source.Frames.Rate, 0, piece.End), place, cancel)).MinBy(p => Glance.Difference(p, found))!;
            if (Glance.Difference(wanted, found) is > 20 and var off) throw new Broken("wrong pictures", $"The one at {at:0.0000} is {off:0.0} of 255 off: {Glance.Average(found)} instead of {Glance.Average(wanted)}.");
        }
    }
}

/// <summary>Takes small pictures, to tell whether two look alike.</summary>
internal sealed class Glance(Gpu gpu, int width, int height) : IDisposable
{
    private readonly Painter painter = new(gpu);
    private readonly Canvas canvas = new(gpu, width, height, whole: true);

    public byte[] Take(PictureReader reader, double time, (double, double, double, double) place, CancellationToken cancel)
    {
        var pixels = new byte[width * height * 4];
        if (reader.At(time, 0, cancel) is not { } picture) return Blur(pixels);
        painter.Paint(picture, reader.Turn, place, canvas);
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

/// <summary>Keeps the videos that were read last open, because the next clip often comes from one of them.</summary>
internal sealed class Readers(Gpu gpu) : IDisposable
{
    private readonly List<(MediaInfo Video, PictureReader Reader)> open = [];

    public PictureReader For(MediaInfo video)
    {
        var i = open.FindIndex(o => ReferenceEquals(o.Video, video));
        // Nobody looks at every picture of an export, so the chip has to be known to get this kind right.
        var found = i >= 0 ? open[i] : (video, new PictureReader(video, gpu, sure: true));
        if (i >= 0) open.RemoveAt(i);
        open.Add(found);
        if (open.Count > 3) { open[0].Reader.Dispose(); open.RemoveAt(0); }
        return found.Item2;
    }

    public void Dispose() { foreach (var (_, reader) in open) reader.Dispose(); }
}
