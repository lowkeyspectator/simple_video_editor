namespace SimpleVideoEditor.Media;

/// <summary>What is open: parts of videos laid end to end, each at its own pace.</summary>
internal sealed class Programme
{
    private readonly double[] starts;
    private readonly IReadOnlyDictionary<string, MediaInfo> files;

    public IReadOnlyList<Part> Parts { get; }
    public double Length { get; }

    /// <param name="files">What is known about every file in it.</param>
    public Programme(IReadOnlyList<Part> parts, IReadOnlyDictionary<string, MediaInfo> files)
    {
        (Parts, this.files) = (parts, files);
        starts = new double[parts.Count];
        for (var i = 0; i < parts.Count; i++)
        {
            starts[i] = Length;
            Length += parts[i].Duration;
        }
    }

    public MediaInfo Video(string file) => files[file];
    public MediaInfo Video(int part) => files[Parts[part].File];
    public double Start(int part) => starts[part];

    /// <summary>The part that is on screen at a time.</summary>
    public int PartAt(double time)
    {
        var i = Array.BinarySearch(starts, time + 1e-6);
        return Math.Max(0, i >= 0 ? i : ~i - 1);
    }

    /// <summary>The same moment in the part's own file. A picture that begins where the part ends doesn't belong to it any more.</summary>
    public double SourceAt(int part, double time)
    {
        var p = Parts[part];
        var last = p.End - Math.Min(0.4 / Video(part).Frames.Rate, 0.004);
        return Math.Max(p.Start, Math.Min(last, p.Start + (time - starts[part]) * p.Pace));
    }

    /// <summary>When a moment of the part's file is on screen. The picture it begins with may have begun before it.</summary>
    public double TimeAt(int part, double source) => starts[part] + Math.Max(0, source - Parts[part].Start) / Parts[part].Pace;
}

/// <summary>
/// Finds the picture for every moment of what is open. The next part is opened before it is needed, even if it comes
/// from the same file, so that it follows without a pause.
/// </summary>
/// <param name="plain">Leave the decoding to the processor.</param>
internal sealed class Projector(Gpu gpu, Programme show, bool plain) : IDisposable
{
    /// <summary>How long before it begins the next part is opened, in seconds.</summary>
    private const double Soon = 3;
    /// <summary>Further behind than this, jumping is the only way to catch up. In seconds.</summary>
    private const double Lost = 2;

    private int part = -1, wanted;
    private PictureReader? reader, asked;
    private Opening? next;
    private bool ended;

    public Programme Show => show;
    public Decoded? Picture { get; private set; }
    /// <summary>Clockwise, in degrees, to make the picture upright.</summary>
    public int Turn => reader!.Turn;
    public MediaInfo Video => show.Video(part);
    /// <summary>The one it is reading, or trying to.</summary>
    public string File => show.Parts[wanted].File;
    /// <summary>When the picture appears, in the time of what is open.</summary>
    public double Time => show.TimeAt(part, Picture!.Time);

    /// <summary>The graphics chip shows wrong pictures of this video. A new projector will do without it.</summary>
    public bool Wrong => reader?.Wrong == true;

    /// <summary>To be called once a picture is on the screen, because then there is time to find out whether it was right.</summary>
    /// <param name="wrong">Called on another thread if it wasn't.</param>
    public void Verify(Action wrong)
    {
        if (reader is not { } used || used == asked) return;
        asked = used;
        used.Ask()?.ContinueWith(_ => { if (used.Wrong || gpu.Judge is { Draws: false }) wrong(); }, TaskScheduler.Default);
    }

    /// <summary>Gets the exact picture for a time, however long that takes.</summary>
    /// <param name="passing">Called for every picture on the way there. It is the current one meanwhile.</param>
    public void Find(double time, CancellationToken cancel, Action? passing = null)
    {
        wanted = show.PartAt(time);
        var source = show.SourceAt(wanted, time);
        Enter(wanted, source, cancel);
        Take(reader!.At(source, 0, cancel, passing is null ? null : Pass));

        void Pass(Decoded picture)
        {
            // What was cut off before the part must not be seen.
            if (picture.Time < show.Parts[part].Start) return;
            (Picture, ended) = (picture, false);
            passing?.Invoke();
        }
    }

    /// <summary>Moves on to the following picture if its time has come. It was decoded before, so this takes no time.</summary>
    public void Follow(double time, CancellationToken cancel)
    {
        wanted = show.PartAt(time);
        if (wanted != part)
        {
            if (next?.Part != wanted) { Find(time, cancel); return; }
            Enter(wanted, 0, cancel);
        }
        var source = show.SourceAt(part, time);
        Take(Behind(time) && source - reader!.Now!.Time > Lost ? reader.At(source, Lost / 2, cancel) : reader!.Follow(source));
    }

    private void Take(Decoded? found)
    {
        if (found == Picture && found is not null) return;
        Picture = found ?? throw EditorException.NoVideo(new ClipName(Video.File).Title);
        ended = false;
    }

    /// <summary>The time of this picture has come. Right after a pause it can be one ahead.</summary>
    public bool Due(double time) => Picture!.Time <= show.SourceAt(part, time) + 0.002;

    /// <summary>The picture after this one is due as well.</summary>
    public bool Behind(double time)
    {
        if (show.PartAt(time) != part) return true;
        if (ended) return false;
        // Until it is decoded, the video's index says when it comes.
        var frames = Video.Frames;
        var after = frames.Index(reader!.Now!.Time) + 1;
        return (reader.Next?.Time ?? (after < frames.Count ? frames.At(after) : double.MaxValue)) <= show.SourceAt(part, time);
    }

    /// <summary>Decodes the following picture, and gets the next part ready if it comes soon.</summary>
    /// <param name="rate">How fast all of it plays.</param>
    public void Prepare(double time, double rate, CancellationToken cancel)
    {
        // Paused right at the end of a part, when the first picture of the next one was already here.
        if (show.PartAt(time) != part) Find(time, cancel);
        ended = !reader!.Ahead();
        if (next is not null && (next.Part != part + 1 || next.Wrong))
        {
            next.Drop();
            next = null;
        }
        if (next is null && part + 1 < show.Parts.Count && time > show.Start(part + 1) - Soon * rate) next = new(part + 1, show.Parts[part + 1].Start, show, gpu, plain);
    }

    /// <summary>Makes a part the current one.</summary>
    /// <param name="source">Where in its file the first picture is wanted.</param>
    private void Enter(int i, double source, CancellationToken cancel)
    {
        if (i == part) return;
        if (next?.Part != i)
        {
            // In the same video, jumping there is quicker than opening it again.
            if (reader is not null && show.Parts[i].File == show.Parts[part].File) { part = i; return; }
            next?.Drop();
            next = new(i, source, show, gpu, plain);
        }
        // If something newer is wanted meanwhile, it goes on opening, because that may well be in the same part.
        var opened = next.Take(cancel);
        next = null;
        Drop(reader);
        (reader, part) = (opened, i);
    }

    /// <summary>Closing a video takes a moment, which nobody has to wait for.</summary>
    private static void Drop(PictureReader? reader)
    {
        if (reader is not null) Task.Run(reader.Dispose);
    }

    public void Dispose()
    {
        next?.Drop();
        Drop(reader);
        (next, reader, Picture) = (null, null, null);
    }

    /// <summary>A part that is being opened on another thread, together with its first picture.</summary>
    private sealed class Opening
    {
        private readonly CancellationTokenSource stop = new();
        private readonly Task<PictureReader> work;
        public int Part { get; }

        public Opening(int part, double source, Programme show, Gpu gpu, bool plain)
        {
            Part = part;
            work = Task.Run(() =>
            {
                var reader = new PictureReader(show.Video(part), gpu, plain);
                try
                {
                    reader.At(source, 0, stop.Token);
                    // With luck this is known before the part begins.
                    reader.Ask();
                    return reader;
                }
                catch { reader.Dispose(); throw; }
            });
        }

        public PictureReader Take(CancellationToken cancel)
        {
            work.WaitAsync(cancel).GetAwaiter().GetResult();
            return work.Result;
        }

        /// <summary>Meanwhile the graphics chip turned out to get such videos wrong.</summary>
        public bool Wrong => work.IsCompletedSuccessfully && work.Result.Wrong;

        /// <summary>Nobody needs it any more.</summary>
        public void Drop()
        {
            stop.Cancel();
            work.ContinueWith(w => { if (w.IsCompletedSuccessfully) w.Result.Dispose(); else _ = w.Exception; }, TaskScheduler.Default);
        }
    }
}
