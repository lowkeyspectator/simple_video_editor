namespace SimpleVideoEditor;

// What is on screen, and moving through it.
public sealed partial class Editor
{
    public Playhead Head { get; } = new();
    public Showing Showing { get; private set => Set(ref field, value); }
    /// <summary>The open video. Null for the highlights, and until the video is ready.</summary>
    public MediaInfo? Open { get; private set => Set(ref field, value); }
    /// <summary>Zero until the video is ready.</summary>
    public double Duration { get; private set => Set(ref field, value); }
    /// <summary>The first picture is on screen, so whatever stood in for it can go.</summary>
    public bool Ready { get; private set => Set(ref field, value); }
    /// <summary>Where each clip begins while the highlights play.</summary>
    public IReadOnlyList<double> ReelStarts { get; private set => Set(ref field, value); } = [];
    /// <summary>The clip on screen while the highlights play.</summary>
    public int? PlayingShot { get; private set => Set(ref field, value); }
    public bool IsLibraryVideo => Showing.Screen == Screen.Video;
    /// <summary>The clip being trimmed.</summary>
    public Shot? Editing => Showing.Screen == Screen.Clip ? Find(Showing.Clip) : null;

    // Clip time is file time plus this: a safe copy starts part-way through the original.
    private double offset;
    private double pictures = 30;       // a second, in the highlights
    private CancellationTokenSource? loading;
    // Where to come back to after looking at a clip.
    private (string File, double Time, Selection? Selection)? before;

    public void Show(Showing what, double? at = null, bool play = false) => _ = ShowAsync(what, at, play);

    public async Task ShowAsync(Showing what, double? at = null, bool play = false, bool returning = false)
    {
        loading?.Cancel();
        var cancel = (loading = new()).Token;
        if (Toast?.Added is not null) Toast = null;     // it points at the list on the screen being left
        if (Showing.Screen == Screen.Video && Duration > 0) before = (Showing.File!, Head.Time, Selection);
        if (what.Screen == Screen.Library) before = null;       // nothing that is opened there leads back to an earlier video
        if (what.Screen == Screen.Reel) reelPlace = (at ?? 0, play);
        stuck = false;
        stopAt = null;
        target = null;
        seeking = false;
        drag = null;
        moments?.Cancel();
        FindingMoments = false;
        Ready = false;
        (Open, Duration, offset, ReelStarts) = (null, 0, 0, []);
        // Highlights that are laid out again keep their mark in the list of clips.
        if (what != Showing) PlayingShot = null;
        player.Close();     // not before that, or the place where it stops would count
        Selection = null;
        Span = 30;
        Head.Time = 0;
        Showing = what;
        Moments = what is { Screen: Screen.Video, File: { } name } && found.TryGetValue(name, out var known) ? known : [];
        Changed(nameof(Editing));
        Changed(nameof(IsLibraryVideo));

        try
        {
            switch (what.Screen)
            {
                case Screen.Library: return;
                case Screen.Video:
                    await FetchAsync([what.File!], cancel);
                    var video = await media.OpenAsync(what.File!, cancel);
                    if (cancel.IsCancellationRequested) return;
                    (Open, Duration) = (video, video.Duration);
                    Selection = returning ? before?.Selection : video.Duration <= 60 ? new(0, video.Duration) : null;
                    FitStrip();
                    Explain(video, video.File);
                    await Begin(new([new(video.File, 0, video.Duration)]), at ?? 0);
                    break;
                case Screen.Clip:
                    if (Find(what.Clip) is not { } shot) { Close(); return; }
                    var place = await Task.Run(() => store.Locate([shot]).Found.TryGetValue(shot.Id, out var footage) ? footage : throw EditorException.Missing([shot.Title], clips: true), cancel);
                    await FetchAsync([place.File], cancel);
                    var source = await media.OpenAsync(place.File, cancel);
                    if (cancel.IsCancellationRequested) return;
                    shot = Find(what.Clip) ?? shot;     // it may have been changed meanwhile
                    offset = place.Offset;
                    (Open, Duration) = (source, source.Duration);
                    Selection = new(Math.Max(0, shot.Start - offset), Math.Min(source.Duration, shot.End - offset));
                    FitStrip();
                    Explain(source, shot.Path);
                    await Begin(new([new(source.File, 0, source.Duration, 1, shot.Loudness)]), at ?? shot.Start - offset);
                    break;
                case Screen.Reel:
                    var reel = await PlanAsync(cancel);
                    if (cancel.IsCancellationRequested) return;
                    pictures = reel.Rate;
                    ReelStarts = [.. reel.Starts];
                    Duration = reel.Duration;
                    await Begin(reel.Arrangement, at ?? 0);
                    break;
            }
        }
        catch (OperationCanceledException)
        {
            // Nothing else was opened, so the person stopped a download.
            if (!cancel.IsCancellationRequested && !closed) Leave();
        }
        catch (Exception e)
        {
            if (cancel.IsCancellationRequested) return;
            if (what.Screen == Screen.Reel) Close(); else stuck = true;
            Fail(e);
            if (what.Screen != Screen.Video) Locate();      // so the list of clips shows what is missing
        }

        async Task Begin(Arrangement parts, double time)
        {
            Head.Time = Math.Clamp(time, 0, Duration);
            FindPlaying(Head.Time);
            seeking = true;
            var opening = parts.Plain ? player.OpenAsync(parts.Parts, Head.Time, cancel) : player.OpenAsync(parts, Head.Time, cancel);
            if (play) player.Play(Speed);
            try { await opening; }
            catch (Exception e) when (e is not OperationCanceledException) { throw Unplayable(e); }
            if (cancel.IsCancellationRequested) return;
            Ready = true;
            seeking = false;
            Chase();
        }
    }

    // Videos whose silence was explained already.
    private readonly HashSet<string> explained = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Says once why a video that has sound plays without it.</summary>
    /// <param name="original">The video itself, when a copy of it is open.</param>
    private void Explain(MediaInfo video, string original)
    {
        if (video.Unheard is { } kind && explained.Add(original)) Say($"No sound: this PC can't play {kind}", 7);
    }

    /// <summary>Lays the clips end to end. Every file is looked at once, however many clips use it.</summary>
    private async Task<Reel> PlanAsync(CancellationToken cancel)
    {
        var (list, extra) = (Shots, Finish);
        var (places, music) = await Task.Run(() => (store.Locate(list).Found, extra.Music is { } m ? store.Find(m) ?? throw EditorException.NoMusic(m.Title) : null), cancel);
        var names = places.Values.Select(p => p.File).Distinct().ToList();
        await FetchAsync(names, cancel);
        var files = new Dictionary<string, MediaInfo>();
        foreach (var group in names.Chunk(4))
            foreach (var info in await Task.WhenAll(group.Select(f => media.OpenAsync(f, cancel)))) files[info.File] = info;
        return new(list, places, files, extra, music);
    }

    /// <summary>Leaves a clip or the highlights for the same moment in the video, with any unfinished selection.</summary>
    public void Close()
    {
        if (before is { } b) _ = ShowAsync(Showing.Video(b.File), b.Time, returning: true);
        else Show(Showing.Library);
    }

    public void GoHome() => Show(Showing.Library);

    /// <summary>Goes back to where the person came from.</summary>
    private void Leave()
    {
        if (IsLibraryVideo) GoHome(); else Close();
    }

    // MARK: Playing

    /// <summary>The chosen playback speed. The open clip's own comes on top.</summary>
    public double Rate { get; private set => Set(ref field, value); } = 1;
    /// <summary>How fast the playhead moves.</summary>
    public double Speed => Rate * (Editing?.Pace ?? 1);
    private double? stopAt;

    private void PlayerChanged()
    {
        if (Head.Playing == player.Playing) return;
        Head.Playing = player.Playing;
        if (!Head.Playing) Tick();
    }

    /// <summary>How many seconds it takes until playing gets to this moment, or has to stop before it.</summary>
    public double Until(double time) => Math.Max(0, (Math.Min(time, stopAt ?? time) - Now) / Speed);

    /// <summary>Called now and then while something plays: as often as the screen has to show where, and right when it has to stop.</summary>
    public void Tick()
    {
        if (seeking || Duration <= 0) return;
        var t = player.Time;
        if (!double.IsFinite(t)) return;
        Head.Time = Math.Clamp(t, 0, Duration);
        FindPlaying(t);
        if (stopAt is { } stop && t >= stop - 0.0001)
        {
            stopAt = null;
            player.Pause();
            Seek(stop);
        }
    }

    private void FindPlaying(double time)
    {
        if (ReelStarts.Count > 0) PlayingShot = ClipAt(ReelStarts, time);
    }

    /// <summary>The clip that is on at a moment, or about to be.</summary>
    /// <param name="starts">When each of them begins.</param>
    private static int ClipAt(IReadOnlyList<double> starts, double time)
    {
        var i = 0;
        while (i + 1 < starts.Count && starts[i + 1] <= time + 0.01) i++;
        return i;
    }

    // The screen's samples lag behind the video. Edits use the time being shown, or the
    // requested frame while an exact seek is still on its way.
    private double Now => Head.Playing && !seeking && player.Time is var t && double.IsFinite(t) ? Math.Clamp(t, 0, Duration) : Head.Time;

    public void TogglePlay()
    {
        if (Duration <= 0) return;
        if (Head.Playing) Pause();
        else
        {
            // At the end, and on a last picture that is over in a moment, there is nothing left to play.
            if (Head.Time >= Math.Min(Duration - 0.05, Math.Max(Last, Duration - 0.25) - 0.0005)) Seek(0);
            player.Play(Speed);
        }
    }

    public void Pause()
    {
        stopAt = null;
        player.Pause();
    }

    /// <summary>The clip on screen got another speed or volume.</summary>
    private void Applied(Shot shot)
    {
        player.SetVolume(shot.Loudness);
        if (Head.Playing) player.Play(Speed);
    }

    public void SetRate(double rate)
    {
        if (Rate == rate) return;
        Rate = rate;
        if (Head.Playing) player.Play(Speed);
    }

    public void ChangeRate(int by)
    {
        var i = Array.IndexOf(Rates, Rate) + by;
        if (i >= 0 && i < Rates.Length) SetRate(Rates[i]);
    }

    /// <summary>Plays from just before the last clip, to check how the newest one joins on.</summary>
    public void PlayEnding()
    {
        if (Shots.Count > 0) Show(Showing.Reel, Math.Max(0, Total - Shots[^1].Duration - 3), play: true);
    }

    public void PlaySelection()
    {
        if (Selection is not { } s) return;
        Seek(s.Start);
        stopAt = s.End;
        player.Play(Speed);
    }

    // MARK: Moving

    private double? target;
    private bool seeking;
    /// <summary>When the last picture appears.</summary>
    private double Last => Open?.Frames.Last ?? Math.Max(0, Duration - 1 / pictures);

    /// <summary>
    /// Exact to the frame. With slack, a nearby frame that appears at once will do. While dragging, only the latest
    /// position is chased, so the picture keeps up.
    /// </summary>
    public void Seek(double time, double slack = 0)
    {
        if (Duration <= 0) return;
        time = Math.Clamp(time, 0, Last);
        Head.Time = time;
        FindPlaying(time);
        target = slack > 0 && Open?.Frames.Key(time, slack) is { } key ? key : time;
        Chase();
    }

    private async void Chase()
    {
        if (seeking || target is not { } time) return;
        target = null;
        seeking = true;
        var open = loading;
        try { await player.SeekAsync(time); }
        catch (Exception) { }               // the picture stays where it was; a real failure is reported by the player
        if (open != loading) return;        // something else was opened meanwhile
        seeking = false;
        Chase();
    }

    /// <summary>Dragging along the video: close enough while moving, exact when let go.</summary>
    public void Scrub(double time, double slack)
    {
        stopAt = null;
        Seek(time, slack);
    }

    public void Skip(double seconds)
    {
        stopAt = null;
        Seek(Now + seconds);
    }

    /// <summary>How far the arrow keys and side buttons move, in seconds.</summary>
    public double Jump { get; set { if (Set(ref field, value)) settings.Change(p => p with { Jump = value }); } }

    public void Nudge(int direction)
    {
        if (Jump < 1 && Head.Playing) player.Pause();       // small moves are for finding an exact moment
        Skip(direction * Jump);
    }

    public void Step(int frames)
    {
        if (Duration <= 0) return;
        var now = Now;
        Pause();
        Seek(Open?.Frames.Step(now, frames) ?? (Math.Round(now * pictures) + frames) / pictures);
    }

    // MARK: The trim strip

    /// <summary>Seconds of video the trim strip shows.</summary>
    public double Span { get; private set => Set(ref field, value); } = 30;

    public void Zoom(double span) => Span = Math.Clamp(span, 1, Math.Max(1, Math.Min(120, Duration)));
    public void ZoomIn() => Zoom(Math.Min(Span, Duration) / 2);
    public void ZoomOut() => Zoom(Math.Min(Span, Duration) * 2);

    /// <summary>A close-up that leaves some room around the clip.</summary>
    private void FitStrip()
    {
        if (Selection is { Length: var d }) Span = Math.Max(10, Math.Min(d * 1.8, Math.Max(30, d * 1.2)));
    }
}
