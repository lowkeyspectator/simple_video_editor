using System.Diagnostics;

namespace SimpleVideoEditor.Media;

/// <summary>
/// Plays one video, or several parts one after another as if they were one, with fades between them and music under all
/// of them. The sound is the clock, and a thread of its own finds, paints and shows the picture for each moment. The
/// window only says what it wants, and never waits.
/// </summary>
public sealed class Player : IPlayer, IDisposable
{
    public event Action? Changed;
    public event Action<Exception>? Failed;
    /// <summary>For the element that shows the pictures: another IDXGISwapChain1. Raised on the window's thread.</summary>
    public event Action<nint>? Screen;

    /// <summary>After closing, the last picture stays this long, in case another video opens right away. In milliseconds.</summary>
    private const int Linger = 300;
    /// <summary>A PC that is too slow for a video shows fewer pictures, but at least one this often, also while it looks for one. In seconds.</summary>
    private const double Rarely = 0.1;
    /// <summary>A fade goes on this often even if none of its pictures changes, as in slow motion. With most screens that is every other refresh. In seconds.</summary>
    private const double Often = 0.03;

    private readonly IMedia media;
    private readonly Func<bool, Gpu> make;
    private readonly SynchronizationContext? window = SynchronizationContext.Current;
    private readonly Soundtrack sound = new();
    private readonly Thread thread;

    // What the window wants, and what it may know. Only touched while holding the lock, which nobody holds for long.
    private readonly object gate = new();
    private Programme? open;                    // null as long as it isn't ready, too
    private TaskCompletionSource? waiting;      // for the exact picture at the time below
    private bool opening;                       // it is the first one of what is being opened
    private bool playing, single, closed;
    private double from, rate = 1, volume = 1;  // from: where playing begins, or where it is paused
    private (int Width, int Height, double Scale) size;
    private int order;                          // goes up with everything that changes what should be seen and heard
    private CancellationTokenSource effort = new();     // what the thread is doing for the last order
    private int heard = -1;                     // the order that the sound follows, if it plays
    private bool alarm;                         // the graphics chip was caught showing wrong pictures
    private double shown, latest;               // the time of the picture on screen, and the last one that was told
    private nint chain;

    // What only the thread uses.
    private Gpu? gpu;
    private Stage? stage;
    private Programme? current;
    private Projector? projector;
    private Awake? awake;
    private readonly Beat beat = new();
    private double moment;                      // of the programme, that the next refresh will show
    private bool hurry;                         // the next picture is due already
    private bool stale;                         // the picture on screen has to be found and painted again
    private int settled = -1;                   // the order that pauses, once what is on screen was looked at
    private bool plain, software;               // without the graphics chip: only decoding, or everything
    private bool drawing;                       // as opposed to reading, in case something goes wrong
    private int tries, broken = -1;             // how often it went wrong lately, and the order that was given up
    private long failed, left, painted, ticked; // when it last went wrong, was closed, showed a picture, and the screen refreshed
    private long came;                          // the refresh that brought the current picture, or 0 if nobody knows

    /// <summary>Has to be made on the window's thread.</summary>
    public Player(IMedia media) : this(media, software => new Gpu(software)) { }

    internal Player(IMedia media, Func<bool, Gpu> make)
    {
        (this.media, this.make) = (media, make);
        thread = new(Work) { IsBackground = true, Name = "Player" };
        thread.Start();
    }

    /// <summary>For tests: called with everything that goes to the screen, right before it does.</summary>
    internal Action<Stage>? Presenting;
    /// <summary>For tests: go on as if the graphics chip had been reset.</summary>
    internal volatile bool Reset;
    internal Soundtrack Sound => sound;

    // MARK: What the window says

    /// <summary>The newest one, or 0.</summary>
    public nint SwapChain { get { lock (gate) return chain; } }
    public bool Playing { get { lock (gate) return playing; } }

    public double Time
    {
        get
        {
            lock (gate)
            {
                if (!playing || heard != order || open is null) return from;
                // Never back, even if the clock was corrected a little.
                return latest = Math.Max(latest, Math.Min(sound.At(Stopwatch.GetTimestamp()), open.Length));
            }
        }
    }

    /// <summary>The size of that element in real pixels, and how many of them make one of XAML's.</summary>
    public void Fit(int width, int height, double scale)
    {
        // It has none while it is hidden.
        if (width <= 0 || height <= 0 || !(scale > 0)) return;
        lock (gate)
        {
            size = (Math.Min(width, 16384), Math.Min(height, 16384), scale);
            Monitor.PulseAll(gate);
        }
    }

    public Task OpenAsync(IReadOnlyList<Part> parts, double at, CancellationToken cancel) => OpenAsync(new Arrangement(parts), at, cancel);

    public Task OpenAsync(Arrangement arrangement, double at, CancellationToken cancel)
    {
        Close();
        if (cancel.IsCancellationRequested) return Task.FromCanceled(cancel);
        var arrived = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (gate)
        {
            if (closed) return Task.CompletedTask;
            (waiting, opening) = (arrived, true);
            // One part changes its volume while it plays. Several keep what they say, and so does one with music.
            single = arrangement is { Parts.Count: 1, Song: null };
            volume = single ? arrangement.Parts[0].Volume : 1;
            Go(at);
        }
        return Open(single ? new([arrangement.Parts[0] with { Volume = 1 }]) : arrangement, arrived, cancel);
    }

    private async Task Open(Arrangement arrangement, TaskCompletionSource arrived, CancellationToken cancel)
    {
        try
        {
            var files = new Dictionary<string, MediaInfo>();
            foreach (var part in arrangement.Parts) if (!files.ContainsKey(part.File)) files[part.File] = await media.OpenAsync(part.File, cancel).ConfigureAwait(false);
            lock (gate)
                if (waiting == arrived)
                {
                    open = new(arrangement, files);
                    Go(from);
                }
            // If something else was opened meanwhile, this was cancelled.
            await arrived.Task.WaitAsync(cancel).ConfigureAwait(false);
        }
        catch (Exception)
        {
            bool stopped;
            lock (gate) stopped = waiting == arrived && Leave();
            if (stopped) Tell(() => Changed?.Invoke());
            throw;
        }
    }

    public void Close()
    {
        bool stopped;
        lock (gate) stopped = Leave();
        if (stopped) Changed?.Invoke();
    }

    /// <summary>Back to nothing. Says whether something was playing.</summary>
    private bool Leave(Exception? why = null)
    {
        var stopped = playing;
        if (why is null) waiting?.TrySetCanceled();
        else waiting?.TrySetException(why);
        (open, waiting, opening, playing) = (null, null, false, false);
        Go(0);
        return stopped;
    }

    /// <summary>Everything that changes what should be seen or heard comes through here.</summary>
    /// <param name="interrupt">Whatever the thread is looking for, nobody needs it any more.</param>
    private void Go(double time, bool interrupt = true)
    {
        from = latest = double.IsFinite(time) ? Math.Clamp(time, 0, open?.Length ?? double.MaxValue) : 0;
        order++;
        if (interrupt) effort.Cancel();
        Monitor.PulseAll(gate);
    }

    public void Play(double rate)
    {
        bool began;
        lock (gate)
        {
            if (open is null && waiting is null || playing && this.rate == rate) return;
            began = !playing;
            var now = Time;
            (playing, this.rate) = (true, rate);
            Go(now, interrupt: false);
        }
        if (began) Changed?.Invoke();
    }

    public void Pause()
    {
        lock (gate)
        {
            if (!playing) return;
            playing = false;
            // Exactly the picture on screen, unless another one is on its way.
            Go(waiting is null ? shown : from, interrupt: false);
        }
        Changed?.Invoke();
    }

    public Task SeekAsync(double time)
    {
        lock (gate)
        {
            if (open is null && waiting is null) return Task.CompletedTask;
            // Whoever waits for an older one gets the newest, too.
            waiting ??= new(TaskCreationOptions.RunContinuationsAsynchronously);
            Go(time);
            return waiting.Task;
        }
    }

    public void SetVolume(double volume)
    {
        lock (gate)
        {
            if (!single) return;
            this.volume = volume;
            if (heard == order) sound.Volume = volume;
        }
    }

    public void Dispose()
    {
        lock (gate)
        {
            if (closed) return;
            Leave();
            closed = true;
        }
        thread.Join(3000);
    }

    /// <summary>Says something on the window's thread.</summary>
    private void Tell(Action what)
    {
        if (window is null) what();
        else window.Post(_ => what(), null);
    }

    // MARK: What the thread does

    private readonly record struct Order(int Number, Programme? Open, TaskCompletionSource? Waiting, bool Playing, double From, double Rate, (int Width, int Height, double Scale) Size, CancellationToken Cancel);

    private void Work()
    {
        while (true)
        {
            Order now;
            lock (gate)
            {
                if (closed) break;
                alarm = false;
                if (effort.IsCancellationRequested) effort = new();
                now = new(order, open, waiting, playing, from, rate, size, effort.Token);
            }
            // Only getting ready can take place in the background. As soon as something is open, somebody watches.
            if (now.Open is not null && thread.Priority == ThreadPriority.Normal) thread.Priority = ThreadPriority.AboveNormal;
            var rest = 0;
            try { rest = Do(now); }
            catch (OperationCanceledException) { }      // something newer is wanted
            catch (Exception e) { rest = Cope(e, now); }
            if (rest != 0) lock (gate) if (order == now.Number && size == now.Size && !alarm && !closed) Monitor.Wait(gate, rest);
        }
        Silence();
        Forget();
        sound.Dispose();
    }

    /// <summary>One step. Says for how long there is nothing more to do, in milliseconds, or Timeout.Infinite.</summary>
    private int Do(Order now)
    {
        if (current != now.Open) Change(now.Open);
        if (now.Number == broken && gpu is null) return Timeout.Infinite;
        drawing = true;
        // Made before anybody needs it, so that the first video opens as quickly as the others.
        gpu ??= make(software);
        if (Reset || gpu.Lost) throw new InvalidOperationException("The graphics chip was reset.");
        stage ??= new(gpu) { Presenting = s => Presenting?.Invoke(s) };
        if (stage.Size != now.Size)
        {
            // What couldn't be painted without a size has to be painted now.
            stale |= stage.Slides.Count == 0 && current is not null;
            stage.Fit(now.Size);
            if (stage.Chain != SwapChain)
            {
                lock (gate) chain = stage.Chain;
                Tell(() =>
                {
                    var newest = SwapChain;
                    if (newest != 0) Screen?.Invoke(newest);
                });
            }
        }
        if (current is null)
        {
            if (stage.Slides.Count == 0) return stage.Warm() ? 0 : Timeout.Infinite;
            var rest = Linger - (int)Stopwatch.GetElapsedTime(left).TotalMilliseconds;
            if (rest > 0) return rest;
            stage.Clear();
            return Timeout.Infinite;
        }
        drawing = false;
        if (now.Waiting is not null || !now.Playing) Silence();
        if (now.Number == broken) return Timeout.Infinite;
        if (projector is { Wrong: true })
        {
            // The same picture again, but without the graphics chip. The sound goes on meanwhile.
            projector.Dispose();
            projector = null;
            stale = true;
        }
        projector ??= new(gpu, current, plain);
        if (now.Waiting is not null || stale) { Find(now); return 0; }
        projector.Verify(Warn);
        if (now.Playing) { Tick(now); return 0; }
        // Ready for the next step. Once in a while it looks whether the graphics chip is still there.
        projector.Prepare(now.From, 1, now.Cancel);
        // A slow PC shows a late picture rather than none, and in a fade that isn't the one for this moment. The right ones
        // are looked for once, and again as soon as a part is there that was still being opened.
        if (settled != now.Number && projector.Late(stage.Slides, now.From) || projector.Slides.Count > stage.Slides.Count)
        {
            projector.Find(now.From, now.Cancel);
            if (!Slide.Same(projector.Slides, stage.Slides)) Show();
        }
        settled = now.Number;
        return projector.Lacks(now.From) ? 20 : stage.Warm() ? 0 : 2000;
    }

    /// <summary>For another thread, which found out that the graphics chip shows wrong pictures. This one may be resting.</summary>
    private void Warn()
    {
        lock (gate)
        {
            alarm = true;
            Monitor.PulseAll(gate);
        }
    }

    /// <summary>Something else is open now, or nothing.</summary>
    private void Change(Programme? show)
    {
        Silence();
        sound.Close();
        projector?.Dispose();
        projector = null;
        current = show;
        stale = false;
        left = Stopwatch.GetTimestamp();
        if (show is null) return;
        // What the graphics chip couldn't manage was the last video. This one gets its own chance.
        if (software) Forget();
        (plain, software, tries) = (false, false, 0);
    }

    /// <summary>Shows the exact picture, however long it takes to find.</summary>
    private void Find(Order now)
    {
        var begun = Stopwatch.GetTimestamp();
        // When everything had to be made again while it played, the sound went on. The pictures are a little ahead of it.
        var place = now.Waiting is null && heard == now.Number ? Math.Max(moment, sound.At(begun)) : now.From;
        IReadOnlyList<Slide>? passed = null;
        projector!.Find(place, now.Cancel, now.Waiting is null ? null : Pass);
        lock (gate)
        {
            if (order != now.Number) return;
            shown = Math.Max(projector.Time, from);
        }
        // The last one on the way there is the right one itself, so it can be on the screen already.
        if (passed is null || !passed.SequenceEqual(projector.Slides) || stage!.Time != projector.Time) Show();
        stale = false;
        lock (gate)
        {
            // If something newer is wanted by now, whoever waits gets that.
            if (order != now.Number) return;
            (waiting, opening) = (null, false);
        }
        now.Waiting?.TrySetResult();

        // Some videos can only be entered every few seconds, and it takes a while to decode everything from there on. So
        // that something happens, a picture on the way is shown now and then if it is nearer than the one on the screen.
        void Pass()
        {
            if (Stopwatch.GetElapsedTime(Math.Max(begun, painted)).TotalSeconds < Rarely) return;
            if (stage!.Slides.Count > 0 && Math.Abs(projector!.Time - place) >= Math.Abs(stage.Time - place)) return;
            Show();
            passed = stage.Slides;
        }
    }

    /// <summary>With every refresh of the screen: shows the picture whose time has come, and decodes the one after it.</summary>
    private void Tick(Order now)
    {
        if (heard != now.Number)
        {
            lock (gate) sound.Volume = volume;
            sound.Play(now.Open!.Arrangement, now.Open.Video, now.From, now.Rate);
            awake ??= new("Playing a video", screen: true);
            beat.Look();
            (moment, hurry, came) = (now.From, false, 0);
            lock (gate) (heard, sound.Volume) = (now.Number, volume);
        }
        var time = hurry ? Stopwatch.GetTimestamp() : beat.Wait();
        // Windows needs that long to get a picture to the screen.
        Advance(sound.At(time + beat.Length * 3 / 2), time, now.Rate);
        double length = beat.Length, place = hurry ? moment : projector!.Even(moment, length / Stopwatch.Frequency * now.Rate, (time - came) / length);
        projector!.Follow(place, now.Cancel);
        // The same list is the usual case, and it has to stay a single comparison. A new list of the same pictures is not a new moment.
        var slides = projector.Slides;
        var fresh = slides != stage!.Slides && !Slide.Same(slides, stage.Slides);
        // Going on with the next one is the quickest way to catch up. But something has to move on the screen.
        if ((fresh || Fading(place) && place - stage.Time > Often * now.Rate) && projector.Due(place) && (!projector.Behind(place) || Stopwatch.GetElapsedTime(painted, time).TotalSeconds > Rarely))
        {
            // Pausing goes back to this picture's time. Whether it still gets to the screen is decided here, once and for all.
            lock (gate)
            {
                if (order != now.Number) return;
                shown = Math.Max(projector.Time, from);
            }
            Show();
            if (fresh) came = hurry ? 0 : time;
        }
        if (sound.At(Stopwatch.GetTimestamp()) >= now.Open!.Length - 0.001) { End(now); return; }
        projector.Prepare(moment, now.Rate, now.Cancel);
        hurry = projector.Behind(place);
    }

    /// <summary>The clock and the refreshes both tremble a little. Following them slowly keeps the pictures in an even rhythm.</summary>
    private void Advance(double clock, long time, double rate)
    {
        var refreshes = Math.Clamp(Math.Round((time - ticked) / (double)beat.Length), 1, 4);
        var step = beat.Length / (double)Stopwatch.Frequency * rate;
        var next = moment + refreshes * step;
        moment = !hurry && Math.Abs(clock - next) < step / 2 ? next + (clock - next) / 10 : Math.Max(moment, clock);
        ticked = time;
    }

    /// <summary>The same pictures look different by now than on the screen. The last time is when nothing fades any more.</summary>
    private bool Fading(double time) => current!.Fades(time) || current.Fades(stage!.Time);

    /// <summary>Pauses on the last picture.</summary>
    private void End(Order now)
    {
        projector!.Find(now.Open!.Length, now.Cancel);
        lock (gate)
        {
            if (order != now.Number) return;
            playing = false;
            Go(now.Open.Length, interrupt: false);
            shown = from;
        }
        try { if (projector.Slides != stage!.Slides || Fading(now.Open.Length)) Show(); }
        finally { Tell(() => Changed?.Invoke()); }
    }

    private void Show()
    {
        drawing = true;
        stage!.Paint(current!, projector!.Slides, projector.Time);
        stage.Present();
        drawing = false;
        painted = Stopwatch.GetTimestamp();
        // Whatever went wrong is over.
        if (tries > 0 && Stopwatch.GetElapsedTime(failed, painted).TotalSeconds > 30) tries = 0;
    }

    private void Silence()
    {
        if (heard < 0) return;
        sound.Stop();
        awake?.Dispose();
        awake = null;
        lock (gate) heard = -1;
    }

    // MARK: When something goes wrong

    /// <summary>
    /// The graphics chip's driver may have been updated or given up, or the chip can't manage this video. So everything
    /// is made again, then the processor decodes, and at last Windows draws without the chip as well.
    /// </summary>
    private int Cope(Exception problem, Order now)
    {
        var graphics = drawing || Reset || gpu is null or { Lost: true };
        (drawing, Reset, failed) = (false, false, Stopwatch.GetTimestamp());
        tries++;
        var file = projector?.File;
        projector?.Dispose();
        projector = null;
        if (graphics) Forget();
        // Without a video there is no hurry. The next one brings another try.
        if (now.Open is null) return Timeout.Infinite;
        file ??= now.Open.Parts[now.Open.PartAt(now.From)].File;
        var gone = !File.Exists(file);
        if (!gone && tries < (graphics ? 4 : 2))
        {
            plain |= !graphics || tries > 1;
            software |= graphics && tries > 2;
            stale = true;
            return 0;
        }

        Silence();
        var name = new ClipName(file).Title;
        var why = gone ? EditorException.Missing([name]) : problem as EditorException ?? new EditorException(EditorException.NoVideo(name).Message, problem);
        bool stopped, first;
        lock (gate)
        {
            if (order != now.Number) return 0;
            (first, stopped) = (opening, playing);
            if (first) Leave(why);      // tells whoever opens it
            else
            {
                // It stays open, because another place may work.
                Go(waiting is null && playing ? shown : from, interrupt: false);
                waiting?.TrySetException(why);
                (waiting, playing, broken) = (null, false, order);
            }
        }
        if (stopped) Tell(() => Changed?.Invoke());
        if (!first) Tell(() => Failed?.Invoke(why));
        return 0;
    }

    /// <summary>Lets go of everything that draws. It is made again when it is needed.</summary>
    private void Forget()
    {
        projector?.Dispose();
        projector = null;
        // Somebody on the window's thread may be about to show the old one.
        var old = stage?.Detach();
        lock (gate) chain = 0;
        stage?.Dispose();
        gpu?.Dispose();
        (stage, gpu) = (null, null);
        if (old is not null) Tell(old.Dispose);
    }
}
