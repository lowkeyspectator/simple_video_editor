namespace SimpleVideoEditor.Media;

/// <summary>What is open: parts of videos laid out in time, each at its own pace, and how one gives way to the next.</summary>
/// <param name="all">The same without the videos.</param>
/// <param name="files">What is known about every file in it.</param>
internal sealed class Programme(Arrangement all, IReadOnlyDictionary<string, MediaInfo> files)
{
    public Arrangement Arrangement => all;
    public IReadOnlyList<Part> Parts => all.Parts;
    public double Length => all.Duration;

    public MediaInfo Video(string file) => files[file];
    public MediaInfo Video(int part) => files[Parts[part].File];
    public double Start(int part) => all.Start(part);

    /// <summary>The part that is on screen at a time. Where two are, the one that comes.</summary>
    public int PartAt(double time) => all.PartAt(time);

    /// <summary>The one before this part is still on, too.</summary>
    public bool Overlaps(int part, double time) => all.Fade == Fade.Crossfade && part > 0 && time < all.End(part - 1) - 1e-6;

    /// <summary>Something comes or goes at this moment, so even the same picture looks different a little later.</summary>
    public bool Fades(double time) => all.Level(PartAt(time), time) < 1;

    /// <summary>The same moment in the part's own file. A picture that begins where the part ends doesn't belong to it any more.</summary>
    public double SourceAt(int part, double time)
    {
        var p = Parts[part];
        var last = p.End - Math.Min(0.4 / Video(part).Frames.Rate, 0.004);
        return Math.Max(p.Start, Math.Min(last, p.Start + (time - Start(part)) * p.Pace));
    }

    /// <summary>When a moment of the part's file is on screen. The picture it begins with may have begun before it.</summary>
    public double TimeAt(int part, double source) => Start(part) + Math.Max(0, source - Parts[part].Start) / Parts[part].Pace;
}

/// <summary>A picture that is on, for the stage.</summary>
/// <param name="Part">Which part it belongs to, counted from 0.</param>
/// <param name="Turn">Clockwise, in degrees, to make it upright.</param>
internal sealed record Slide(int Part, MediaInfo Video, Decoded Picture, int Turn)
{
    /// <summary>Whether these show the same pictures, including when the list was built again. The time can be read after a picture was let go.</summary>
    public static bool Same(IReadOnlyList<Slide> one, IReadOnlyList<Slide> other) =>
        ReferenceEquals(one, other) || (one.Count == other.Count && one.Zip(other).All(s => s.First.Part == s.Second.Part && s.First.Picture.Time == s.Second.Picture.Time));
}

/// <summary>
/// Finds the pictures for every moment of what is open: one, or two while a part gives way to the next. That one is
/// opened before it is needed, even if it comes from the same file, so that it follows without a pause.
/// </summary>
/// <param name="plain">Leave the decoding to the processor.</param>
internal sealed class Projector(Gpu gpu, Programme show, bool plain) : IDisposable
{
    /// <summary>How long before it begins the next part is opened, in seconds.</summary>
    private const double Soon = 3;
    /// <summary>Further behind than this, jumping is the only way to catch up. In seconds.</summary>
    private const double Lost = 2;

    private readonly List<Track> tracks = [];       // the parts that are on, in their order
    private readonly List<Opening> coming = [];     // those that are needed soon
    private IReadOnlyList<Slide>? slides;
    private Track? alone;                           // on the way to other pictures, only this one is worth a look
    private double time;                            // what was asked for last
    private int wanted;

    /// <summary>What is on: one picture, or first the one that goes and then the one that comes. Another list as soon as one of them is another one.</summary>
    public IReadOnlyList<Slide> Slides => slides ??= [.. tracks.Where(t => alone is null || t == alone).Select(t => new Slide(t.Part, t.Video, t.Picture!, t.Reader.Turn))];
    /// <summary>The one it is reading, or trying to.</summary>
    public string File => show.Parts[wanted].File;

    /// <summary>
    /// Since when it looks like this, in the time of what is open. That is when the picture appeared, unless something
    /// fades, or did so after that.
    /// </summary>
    public double Time
    {
        get
        {
            var track = alone ?? tracks[^1];
            var begun = show.TimeAt(track.Part, track.Picture!.Time);
            return alone is null && (show.Fades(time) || show.Fades(begun)) ? time : begun;
        }
    }

    /// <summary>The graphics chip shows wrong pictures of this. A new projector will do without it.</summary>
    public bool Wrong => tracks.Exists(t => t.Reader.Wrong);

    /// <summary>To be called once a picture is on the screen, because then there is time to find out whether it was right.</summary>
    /// <param name="wrong">Called on another thread if it wasn't.</param>
    public void Verify(Action wrong)
    {
        foreach (var track in tracks)
        {
            if (track.Asked) continue;
            track.Asked = true;
            track.Reader.Ask()?.ContinueWith(_ => { if (track.Reader.Wrong || gpu.Judge is { Draws: false }) wrong(); }, TaskScheduler.Default);
        }
    }

    /// <summary>Gets the exact pictures for a time, however long that takes.</summary>
    /// <param name="passing">Called for every picture on the way there. It is the current one meanwhile, and alone.</param>
    public void Find(double time, CancellationToken cancel, Action? passing = null)
    {
        this.time = time;
        if (Needed(time) is var on && !Are(on)) Enter(on, time, cancel);
        // Two are looked for side by side. On the way there, the one that can be seen better is the one to look at.
        Track main = tracks[^1];
        Track? other = tracks.Count > 1 ? tracks[0] : null;
        if (other is not null && show.Arrangement.Level(main.Part, time) < 0.5) (main, other) = (other, main);
        var search = other is null ? null : Task.Run(() => other.Reader.At(show.SourceAt(other.Part, time), 0, cancel));
        try
        {
            wanted = main.Part;
            Take(main, main.Reader.At(show.SourceAt(main.Part, time), 0, cancel, passing is null ? null : Pass));
            if (other is null) return;
            wanted = other.Part;
            Take(other, search!.GetAwaiter().GetResult());
        }
        finally
        {
            // Whatever happened, nobody may touch that reader before it is done.
            search?.ContinueWith(s => _ = s.Exception, TaskScheduler.Default).Wait();
            if (alone is not null) (alone, slides) = (null, null);
        }

        void Pass(Decoded picture)
        {
            // What was cut off before the part must not be seen.
            if (picture.Time < show.Parts[main.Part].Start) return;
            (main.Picture, main.Ended, alone, slides) = (picture, false, main, null);
            passing?.Invoke();
        }
    }

    /// <summary>Moves on to the following pictures if their time has come. They were decoded before, so this takes no time.</summary>
    public void Follow(double time, CancellationToken cancel)
    {
        this.time = time;
        if (Possible(time) is var on && !Are(on))
        {
            for (var part = on.First; part <= on.Last; part++)
                if (Current(part) is null && Coming(part) is null) { Find(time, cancel); return; }
            Enter(on, time, cancel);
        }
        foreach (var track in tracks)
        {
            wanted = track.Part;
            var source = show.SourceAt(track.Part, time);
            Take(track, Behind(track, time) && source - track.Reader.Now!.Time > Lost ? track.Reader.At(source, Lost / 2, cancel) : track.Reader.Follow(source));
        }
    }

    private void Take(Track track, Decoded? found)
    {
        if (found == track.Picture && found is not null) return;
        track.Picture = found ?? throw EditorException.NoVideo(new ClipName(track.Video.File).Title);
        track.Ended = false;
        slides = null;
    }

    /// <summary>
    /// Many screens refresh a whole number of times for every picture, so each should be up equally long. But when the next
    /// one is due right at a refresh, the clocks only have to tremble a little, and it comes with the one before or after.
    /// So the refresh that keeps the rhythm counts as the right one, even if it is slightly early or late.
    /// </summary>
    /// <param name="step">From one refresh to the next, in the time of what is open.</param>
    /// <param name="up">How many refreshes ago the current picture came.</param>
    /// <returns>The time to follow, which is hardly another one.</returns>
    public double Even(double time, double step, double up)
    {
        if (tracks is not [{ Reader.Next: { } next } track] || next.Time > show.Parts[track.Part].End - 0.004) return time;
        double refreshes = (next.Time - track.Picture!.Time) / show.Parts[track.Part].Pace / step, whole = Math.Round(refreshes);
        var due = show.TimeAt(track.Part, track.Reader.Due);
        if (whole < 1 || Math.Abs(refreshes - whole) > 0.1 || Math.Abs(due - time) > 0.2 * step) return time;
        if (up > whole - 0.5) return Math.Max(time, due + 0.0001);
        // Where every refresh brings a picture, one that waits would only be left out at the next.
        return whole > 1 ? Math.Min(time, due - 0.0001) : time;
    }

    /// <summary>The time of these pictures has come. Right after a pause they can be one ahead.</summary>
    public bool Due(double time) => tracks.TrueForAll(t => t.Picture!.Time <= show.SourceAt(t.Part, time) + 0.002);

    /// <summary>A part that should be on is still being opened.</summary>
    public bool Lacks(double time) => !Are(Needed(time));

    /// <summary>The picture after one of them is due as well.</summary>
    public bool Behind(double time) => tracks.Exists(t => Behind(t, time));

    private bool Behind(Track track, double time)
    {
        // Until the next one is decoded, the video's index says when it comes.
        return !track.Ended && (track.Reader.Next?.Time ?? After(track.Video, track.Reader.Now!.Time)) <= show.SourceAt(track.Part, time);
    }

    /// <summary>One of these pictures is over at that moment, as far as the videos' indexes tell.</summary>
    public bool Late(IReadOnlyList<Slide> pictures, double time) => pictures.Any(s => After(s.Video, s.Picture.Time) <= show.SourceAt(s.Part, time));

    private static double After(MediaInfo video, double time)
    {
        var next = video.Frames.Index(time) + 1;
        return next < video.Frames.Count ? video.Frames.At(next) : double.MaxValue;
    }

    /// <summary>Decodes the following pictures, and gets the next part ready if it comes soon.</summary>
    /// <param name="rate">How fast all of it plays.</param>
    public void Prepare(double time, double rate, CancellationToken cancel)
    {
        // Paused right before a part came or went, when what follows was already here.
        if (!Are(Possible(time))) Find(time, cancel);
        foreach (var track in tracks) track.Ended = !track.Reader.Ahead();
        var next = tracks[^1].Part + 1;
        Forget(o => o.Part != next || o.Wrong);
        if (coming.Count == 0 && next < show.Parts.Count && time > show.Start(next) - Soon * rate) coming.Add(new(next, show.Parts[next].Start, show, gpu, plain));
    }

    // MARK: Which parts are on

    private Track? Current(int part) => tracks.Find(t => t.Part == part);
    private Opening? Coming(int part) => coming.Find(o => o.Part == part);
    /// <summary>These are the current ones, and no others.</summary>
    private bool Are((int First, int Last) on) => tracks.Count == on.Last - on.First + 1 && tracks[0].Part == on.First;

    /// <summary>The first and the last part that are on at a moment.</summary>
    private (int First, int Last) Needed(double time)
    {
        var part = show.PartAt(time);
        return (show.Overlaps(part, time) ? part - 1 : part, part);
    }

    /// <summary>The same while playing. As long as the one that comes isn't open, the one that goes stays alone. Otherwise it would have to stand still.</summary>
    private (int First, int Last) Possible(double time)
    {
        var (first, last) = Needed(time);
        return first < last && Current(first) is not null && Coming(last) is { Ready: false } ? (first, first) : (first, last);
    }

    /// <summary>Makes these parts the current ones. Their pictures have to be found after that.</summary>
    /// <param name="time">For those that aren't open yet: where they are needed.</param>
    private void Enter((int First, int Last) on, double time, CancellationToken cancel)
    {
        slides = null;
        for (var part = on.First; part <= on.Last; part++)
        {
            if (Current(part) is not null || Coming(part) is not null) continue;
            // In the same video, jumping there is quicker than opening it again.
            if (tracks.Find(t => Idle(t.Part) && show.Parts[t.Part].File == show.Parts[part].File) is { } idle) { idle.Part = part; continue; }
            Forget(o => Idle(o.Part));
            coming.Add(new(part, show.SourceAt(part, time), show, gpu, plain));
        }
        // If something newer is wanted meanwhile, they go on opening, because that may well be in the same parts. For the
        // same reason the old ones stay until the new ones are there, but not more and more of them.
        while (tracks.Count > 2 && tracks.Find(t => Idle(t.Part)) is { } extra) Drop(extra);
        for (var part = on.First; part <= on.Last; part++)
        {
            if (Current(part) is not null) continue;
            wanted = part;
            var opening = Coming(part)!;
            tracks.Add(new(part, show.Video(part), opening.Take(cancel)));
            coming.Remove(opening);
        }
        while (tracks.Find(t => Idle(t.Part)) is { } old) Drop(old);
        tracks.Sort((a, b) => a.Part - b.Part);

        bool Idle(int part) => part < on.First || part > on.Last;
    }

    /// <summary>Lets go of parts that aren't needed so soon after all.</summary>
    private void Forget(Predicate<Opening> which)
    {
        foreach (var opening in coming) if (which(opening)) opening.Drop();
        coming.RemoveAll(which);
    }

    /// <summary>Closing a video takes a moment, which nobody has to wait for.</summary>
    private void Drop(Track track)
    {
        tracks.Remove(track);
        Task.Run(track.Reader.Dispose);
    }

    public void Dispose()
    {
        Forget(_ => true);
        while (tracks.Count > 0) Drop(tracks[^1]);
        slides = null;
    }

    /// <summary>A part that is on.</summary>
    private sealed class Track(int part, MediaInfo video, PictureReader reader)
    {
        /// <summary>It can go on with another part of the same video.</summary>
        public int Part { get; set; } = part;
        public MediaInfo Video => video;
        public PictureReader Reader => reader;
        public Decoded? Picture { get; set; }
        public bool Ended { get; set; }
        /// <summary>Somebody is finding out whether its pictures are right, or knows already.</summary>
        public bool Asked { get; set; }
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

        /// <summary>Nobody has to wait for it any more.</summary>
        public bool Ready => work.IsCompleted;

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
