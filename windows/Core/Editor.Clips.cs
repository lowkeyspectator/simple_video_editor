namespace SimpleVideoEditor;

public abstract record ExportStage
{
    public sealed record Options(ExportChoice Choice) : ExportStage;
    /// <param name="Footage">The files it reads, each once.</param>
    public sealed record Running(string File, IReadOnlyList<string> Footage) : ExportStage;
    /// <param name="Note">Why it has another name than the one that was chosen. Null when it doesn't.</param>
    public sealed record Done(string File, long Bytes, string? Note = null) : ExportStage;
}

// Choosing clips, changing them, and turning them into one video.
public sealed partial class Editor
{
    // MARK: Choosing a clip

    /// <summary>The range between the yellow handles.</summary>
    public Selection? Selection
    {
        get;
        set
        {
            if (field == value) return;
            field = value;
            Changed();
            Dragged?.Invoke();
        }
    }

    /// <summary>The selection moved, also while a handle is still being dragged. Kept apart so a drag redraws only the strip.</summary>
    public event Action? Dragged;
    private Selection? drag;
    /// <summary>The selection as it is being dragged.</summary>
    public Selection? Draft => drag ?? Selection;

    /// <summary>How much one click keeps. What counts as a moment depends on the footage, so it can be changed.</summary>
    public double Quick { get; set { if (Set(ref field, value)) settings.Change(p => p with { Quick = value }); } }

    private bool CanMark => Duration > 0 && Showing.Screen is Screen.Video or Screen.Clip;
    public bool CanGrab => CanMark && IsLibraryVideo && Selection is null && Head.Time >= 1;

    public void MarkStart()
    {
        if (!CanMark) return;
        var t = Now;
        Select(t, Selection is { } s && s.End > t + 0.1 ? s.End : t + Quick);
        KeepEdgesInView();
    }

    public void MarkEnd()
    {
        if (!CanMark) return;
        var t = NowOrEnd;
        Select(Selection is { } s && s.Start < t - 0.1 ? s.Start : t - Quick, t);
        KeepEdgesInView();
    }

    /// <summary>Where to end a clip that should end here. On the last picture that is the end of the video, or the picture would be missing.</summary>
    private double NowOrEnd => Now >= Last - 0.0005 ? Duration : Now;

    /// <summary>Not used while dragging, so zooming in on one edge stays possible.</summary>
    private void KeepEdgesInView()
    {
        if (Selection is { } s && s.Length > Math.Min(Span, Duration)) FitStrip();
    }

    /// <summary>One click: keeps the last few seconds and lets the video carry on.</summary>
    public void Grab()
    {
        if (!CanGrab) return;
        var end = NowOrEnd;
        Add(Fit(end - Quick, end));
    }

    /// <summary>Inside the video, and on whole frames. An edge that didn't move stays exactly where it was, even between two frames.</summary>
    private Selection Fit(double from, double to)
    {
        double Edge(double t, double? now) => now is { } same && Math.Abs(t - same) < 0.0005 ? same : Open?.Frames.Snap(t) ?? t;
        var start = Math.Clamp(Edge(from, Selection?.Start), 0, Math.Max(0, Duration - 0.1));
        return new(start, Math.Min(Math.Max(Edge(to, Selection?.End), start + 0.1), Duration));
    }

    /// <summary>While a handle is being dragged: shown at once, saved when it is let go.</summary>
    public void Preview(double from, double to)
    {
        if (!CanMark) return;
        drag = Fit(from, to);
        Dragged?.Invoke();
    }

    /// <summary>Puts the handles back where they were before the drag.</summary>
    public void CancelPreview()
    {
        drag = null;
        Dragged?.Invoke();
    }

    /// <summary>Sets the range. For a clip already in the highlights, this changes the clip.</summary>
    public void Select(double from, double to)
    {
        if (!CanMark) return;
        drag = null;
        var range = Fit(from, to);
        var fresh = Selection is null;
        if (Editing is { } shot)
        {
            // Only what moved is changed: the footage on screen can be a copy that ends a hair before the clip does.
            var trimmed = shot with
            {
                Start = range.Start == Selection?.Start ? shot.Start : range.Start + offset,
                End = range.End == Selection?.End ? shot.End : Math.Min(range.End + offset, shot.SourceDuration),
            };
            if (trimmed != shot)
            {
                Change([.. Shots.Select(s => s.Id == shot.Id ? trimmed : s)]);
                if (trimmed.Copy?.Covers(trimmed) != true) Protect(shot.Id);
            }
        }
        if (Selection == range) Dragged?.Invoke(); else Selection = range;
        if (fresh) FitStrip();
    }

    // MARK: Loud moments

    public IReadOnlyList<double> Moments { get; private set => Set(ref field, value); } = [];
    public bool FindingMoments { get; private set => Set(ref field, value); }
    private readonly Dictionary<string, IReadOnlyList<double>> found = [];
    private CancellationTokenSource? moments;
    // The one that was chosen last, and the range chosen for it.
    private (string File, double Time, Selection Range)? moment;

    /// <summary>
    /// Where to look on from: the last moment itself for as long as the playhead is around it, so pressing again moves
    /// on, also after its clip was trimmed or added. Otherwise the playhead.
    /// </summary>
    private double Here(string file)
    {
        if (moment is not { } last || last.File != file) return Now;
        var (from, to) = last.Range;
        if (Selection is { } s && s.Start <= last.Time && last.Time <= s.End) (from, to) = (Math.Min(from, s.Start), Math.Max(to, s.End));
        return Now >= from - 1 && Now <= to + 1 ? last.Time : Now;
    }

    /// <summary>Selects the next loud moment, or the one before, and plays it. The first time, it listens to the whole video.</summary>
    public async void Moment(int direction)
    {
        if (Showing is not { Screen: Screen.Video, File: { } file } || Duration <= 0 || FindingMoments) return;
        if (!found.TryGetValue(file, out var list))
        {
            FindingMoments = true;
            var cancel = (moments = new()).Token;
            try { found[file] = list = await media.MomentsAsync(file, cancel); }
            catch (Exception e)
            {
                if (cancel.IsCancellationRequested) return;
                FindingMoments = false;
                Fail(e);
                return;
            }
            if (cancel.IsCancellationRequested) return;
            FindingMoments = false;
            Moments = list;
        }
        if (list.Count == 0) { Say("No loud moments stand out in this video"); return; }
        var here = Here(file);
        double? next = direction > 0 ? list.Where(m => m > here + 1).Select(m => (double?)m).FirstOrDefault() : list.Where(m => m < here - 1).Select(m => (double?)m).LastOrDefault();
        if (next is not { } time) { Say(direction > 0 ? "No more loud moments after this" : "No loud moments before this"); return; }
        // Most of the clip leads up to the noise: the cheer comes after the thing worth seeing.
        Selection = null;
        Select(time - Quick * 0.65, time + Quick * 0.35);
        moment = (file, time, Selection!.Value);
        PlaySelection();
    }

    // MARK: Changing the highlights

    public void AddSelection()
    {
        if (Selection is { } s) Add(s);
    }

    private void Add(Selection range)
    {
        if (!IsLibraryVideo || Open is not { } video) return;
        var shot = new Shot
        {
            Path = video.File, Title = new ClipName(video.File).Title,
            // Its size now, not when it was opened: a recording can still be growing.
            Start = range.Start, End = range.End, SourceDuration = video.Duration, SourceSize = Store.Size(video.File) ?? video.Bytes,
        };
        Change([.. Shots, shot]);
        Protect(shot.Id);
        Selection = null;
        Say($"Clip {Shots.Count} added", 3, added: shot.Id);
    }

    /// <summary>Adds whole videos. Pieces of the same video go in the order they were played.</summary>
    public async Task AddWholeAsync(IEnumerable<string> files, int? at = null)
    {
        var list = ClipName.InOrder(files.Where(IsVideo));
        if (list.Count == 0) return;
        var fresh = new List<Shot>();
        var bad = new List<Exception>();
        Exception? missed = null;
        try { await FetchAsync(list); }
        catch (Exception e)
        {
            // Those that are here are added all the same. Nobody has to be told about a download that they stopped.
            if (e is not OperationCanceledException) missed = e;
            var away = (await Task.Run(() => Away(list))).Select(f => f.FullName).ToHashSet(StringComparer.OrdinalIgnoreCase);
            list.RemoveAll(f => away.Contains(Path.GetFullPath(f)));
        }
        foreach (var file in list)
        {
            try
            {
                var video = await media.OpenAsync(file);
                fresh.Add(new() { Path = file, Title = new ClipName(file).Title, Start = 0, End = video.Duration, SourceDuration = video.Duration, SourceSize = video.Bytes });
            }
            catch (Exception e) { bad.Add(e); }
        }
        if (fresh.Count > 0)
        {
            var place = Math.Clamp(at ?? Shots.Count, 0, Shots.Count);
            Change([.. Shots.Take(place), .. fresh, .. Shots.Skip(place)]);
            foreach (var s in fresh) Protect(s.Id);
            Say(fresh.Count == 1 ? $"Added “{fresh[0].Title}”" : $"Added {fresh.Count} clips", undoes: true);
        }
        if (missed is not null) Fail(missed);
        else if (bad.Count == 1) Fail(bad[0]);
        else if (bad.Count > 1) Problem = new($"{bad.Count} of the videos can't be played on this PC. {bad[0].Message}", bad.OfType<MissingCodecException>().FirstOrDefault()?.Store);
    }

    public void Remove(Guid id)
    {
        if (IndexOf(id) < 0) return;
        var open = Showing == Showing.Trim(id);
        Change([.. Shots.Where(s => s.Id != id)]);
        if (open) Close();
        Say("Clip removed", undoes: true);
    }

    public void Move(Guid id, int to)
    {
        var from = IndexOf(id);
        if (from < 0) return;
        var list = Shots.ToList();
        var shot = list[from];
        list.RemoveAt(from);
        to = Math.Clamp(to, 0, list.Count);
        if (to == from) return;
        list.Insert(to, shot);
        Change(list);
    }

    public void Duplicate(Guid id)
    {
        var i = IndexOf(id);
        if (i < 0) return;
        var twin = Shots[i] with { Id = Guid.NewGuid() };
        Change([.. Shots.Take(i + 1), twin, .. Shots.Skip(i + 1)]);
        if (twin.Copy is null) Protect(twin.Id);
    }

    public void SetPace(Guid id, double pace) => Adjust(id, s => s with { Speed = pace == 1 ? null : pace });
    public void SetLevel(Guid id, double level) => Adjust(id, s => s with { Volume = level == 1 ? null : level });

    private void Adjust(Guid id, Func<Shot, Shot> change)
    {
        if (Find(id) is not { } old) return;
        var next = change(old);
        if (next == old) return;
        Change([.. Shots.Select(s => s.Id == id ? next : s)]);
        if (Editing?.Id == id) Applied(next);
    }

    /// <summary>Cuts the clip in two at the playhead, for instance to drop something from its middle.</summary>
    public void Split()
    {
        if (Editing is not { } shot) return;
        var t = (Open?.Frames.Snap(Now) ?? Now) + offset;
        if (t <= shot.Start + 0.1 || t >= shot.End - 0.1) { Say("Move the playhead inside the clip first"); return; }
        Shot a = shot with { End = t }, b = shot with { Id = Guid.NewGuid(), Start = t };
        var i = IndexOf(shot.Id);
        Change([.. Shots.Take(i), a, b, .. Shots.Skip(i + 1)]);
        foreach (var s in (Shot[])[a, b]) if (s.Copy?.Covers(s) != true) Protect(s.Id);
        Selection = new(a.Start - offset, a.End - offset);
        Say("Split in two", undoes: true);
    }

    /// <summary>The clip whose chosen video is being opened and measured. Null when none is.</summary>
    public Guid? Checking { get; private set => Set(ref field, value); }

    /// <summary>Points clips whose video was moved or renamed at the file it is now.</summary>
    /// <param name="sure">Asks the person about a video that may be another one. Without it, the answer is yes.</param>
    public async Task RelinkAsync(Guid id, string file, Func<string, Task<bool>>? sure = null)
    {
        if (Checking is not null) return;
        if (Find(id) is not { } lost) return;
        bool Family(Shot s) => string.Equals(s.Path, lost.Path, StringComparison.OrdinalIgnoreCase) && s.SourceSize == lost.SourceSize;
        Checking = id;
        try
        {
            await FetchAsync([file]);
            var video = await media.OpenAsync(file);
            var apart = Math.Abs(video.Duration - lost.SourceDuration);
            if (apart > 1)
            {
                Different($"“{Path.GetFileName(file)}” is {Clock.Text(video.Duration)} long, but the missing video was {Clock.Text(lost.SourceDuration)}. It isn't the same video, so the clips would show the wrong moments.");
                return;
            }
            var family = Shots.Where(Family).ToList();
            var found = (await Task.Run(() => store.Locate(family))).Found;
            var same = video.Bytes == lost.SourceSize;
            if (!same && family.Exists(s => !found.ContainsKey(s.Id) && s.Start > video.Duration - 0.1))
            {
                Different($"“{Path.GetFileName(file)}” ends before one of the clips begins, so it can't be used.");
                return;
            }
            if (!same && await Doubt(video, apart, family.Where(s => found.ContainsKey(s.Id)).Select(s => found[s.Id].File)) is { } doubt && sure is not null && !await sure(doubt)) return;

            // The same file fits all of its clips. Another version is only for those that have nothing else, and they become
            // new clips: a safe copy belongs to a clip, and one of a video chosen by mistake must not turn up again after undo.
            var fresh = new Dictionary<Guid, Guid>();
            var list = Shots.Select(s =>
            {
                if (!Family(s)) return s;
                if (same) return s with { Path = file };
                if (found.ContainsKey(s.Id)) return s;
                return s with { Id = fresh[s.Id] = Guid.NewGuid(), Path = file, SourceSize = video.Bytes, SourceDuration = video.Duration, End = Math.Min(s.End, video.Duration), Copy = null };
            }).ToList();
            var count = list.Zip(Shots).Count(p => p.First != p.Second);
            if (count == 0)
            {
                // It is back where it was, for instance on a drive that was plugged in again.
                Locate();
                Say("Footage found");
                return;
            }
            Change(list);
            if (Showing.Screen == Screen.Clip && fresh.TryGetValue(Showing.Clip, out var now)) Show(Showing.Trim(now));
            Say(count == 1 ? "Footage found" : $"Footage found for {count} clips", undoes: true);
        }
        catch (OperationCanceledException) { }      // the person stopped the download
        catch (Exception e)
        {
            Problem = e is EditorException and not MissingCodecException ? new(e.Message, Title: "This video can't be used") : Problem.From(e);
        }
        finally { Checking = null; }

        void Different(string text) => Problem = new(text, Title: "This is a different video");
    }

    /// <summary>What speaks against a video being the one that was lost. Null when nothing does.</summary>
    /// <param name="copies">Copies of parts of the lost one, which tell how big its picture was.</param>
    private async Task<string?> Doubt(MediaInfo video, double apart, IEnumerable<string> copies)
    {
        var name = Path.GetFileName(video.File);
        if (apart > 0.1) return $"“{name}” is almost as long as the missing video, but not exactly. The clips may be slightly off.";
        foreach (var copy in copies)
            try
            {
                var old = await media.OpenAsync(copy);
                return (old.Width, old.Height) == (video.Width, video.Height) ? null
                    : $"“{name}” is as long as the missing video, but its picture is {video.Width} × {video.Height} instead of {old.Width} × {old.Height}. It may be another version, or a different video.";
            }
            catch (EditorException) { }
        return $"“{name}” is as long as the missing video, but it isn't the same file. It may be another version, or a different video.";
    }

    // MARK: Export

    /// <summary>Null when no export is open.</summary>
    public ExportStage? Export { get; private set => Set(ref field, value); }
    public double Progress { get; private set => Set(ref field, value); }
    public bool Exporting => Export is ExportStage.Running;

    private bool preparing;
    private Reel? plan;
    private CancellationTokenSource? exporting;

    /// <summary>Opens the export choices. The footage decides which of them make sense.</summary>
    public async Task StartExportAsync()
    {
        if (Shots.Count == 0 || Export is not null || preparing) return;
        preparing = true;
        try
        {
            Pause();
            plan = await PlanAsync(CancellationToken.None);
            Export = new ExportStage.Options(new(plan, media.MakesSmaller));
        }
        catch (OperationCanceledException) { }      // the person stopped a download
        catch (Exception e)
        {
            Fail(e);
            Locate();
        }
        finally { preparing = false; }
    }

    // The same for everyone: some countries' calendars count other years.
    public static string SuggestedName => string.Create(System.Globalization.CultureInfo.InvariantCulture, $"Highlights {DateTime.Now:yyyy-MM-dd}.mp4");

    public async Task ExportAsync(ExportChoice choice, string destination)
    {
        if (plan is not { } reel || Exporting) return;
        if (reel.Pieces.Any(p => Same(p.Source.File, destination) || Same(p.Shot.Path, destination)))
        {
            Problem = new($"“{Path.GetFileName(destination)}” is part of your highlights, so it can't be replaced. Choose another name.");
            return;
        }
        var cancel = (exporting = new()).Token;
        Progress = 0;
        var reads = reel.Pieces.Select(p => p.Source.File);
        if (reel.Arrangement.Song is { } song) reads = reads.Append(song.File);
        Export = new ExportStage.Running(destination, [.. reads.Distinct(StringComparer.OrdinalIgnoreCase)]);
        try
        {
            var file = await media.ExportAsync(reel, choice.Settings, destination, new Progress<double>(p =>
            {
                // It only goes back when all of it starts over, because a graphics chip gave up.
                if (!cancel.IsCancellationRequested) Progress = p == 0 ? 0 : Math.Max(Progress, p);
            }), cancel);
            Export = new ExportStage.Done(file, Store.Size(file) ?? 0, Same(file, destination) ? null : $"“{Path.GetFileName(destination)}” is open in another app, so the new video has another name.");
        }
        catch (Exception e)
        {
            Export = null;
            if (cancel.IsCancellationRequested) return;
            // A drive with some of the footage may have gone meanwhile.
            var gone = await Task.Run(() => reel.Pieces.Where(p => !File.Exists(p.Source.File)).Select(p => p.Shot.Title).ToList());
            Problem = new($"The export didn't finish. {(gone.Count > 0 ? EditorException.Missing(gone, clips: true).Message : Why(e))}", (e as MissingCodecException)?.Store);
            if (gone.Count > 0) Locate();
        }

        static bool Same(string a, string b) => string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase);
    }

    public void CancelExport() => exporting?.Cancel();

    /// <summary>Puts the export window away. An export that is still running goes on.</summary>
    public void CloseExport()
    {
        if (!Exporting) Export = null;
    }
}
