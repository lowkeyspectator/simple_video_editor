namespace SimpleVideoEditor;

public abstract record ExportStage
{
    public sealed record Options(ExportChoice Choice) : ExportStage;
    public sealed record Running(string File) : ExportStage;
    public sealed record Done(string File, long Bytes) : ExportStage;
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
        var t = Now;
        Select(Selection is { } s && s.Start < t - 0.1 ? s.Start : t - Quick, t);
        KeepEdgesInView();
    }

    /// <summary>Not used while dragging, so zooming in on one edge stays possible.</summary>
    private void KeepEdgesInView()
    {
        if (Selection is { } s && s.Length > Math.Min(Span, Duration)) FitStrip();
    }

    /// <summary>One click: keeps the last few seconds and lets the video carry on.</summary>
    public void Grab()
    {
        if (!CanGrab) return;
        var end = Now;
        Add(Fit(end - Quick, end));
    }

    /// <summary>Inside the video, and on whole frames.</summary>
    private Selection Fit(double from, double to)
    {
        double Frame(double t) => Open?.Frames.Snap(t) ?? t;
        var start = Math.Min(Math.Max(0, Frame(from)), Math.Max(0, Duration - 0.1));
        return new(start, Math.Max(start + 0.1, Math.Min(Frame(to), Duration)));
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
            var trimmed = shot with { Start = range.Start + offset, End = Math.Min(range.End + offset, shot.SourceDuration) };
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
        // Compared with the moment itself, not with the start of its clip, so pressing again moves on.
        var here = Selection is { } s ? s.Start + Quick * 0.65 : Head.Time;
        double? next = direction > 0 ? list.Where(m => m > here + 1).Select(m => (double?)m).FirstOrDefault() : list.Where(m => m < here - 1).Select(m => (double?)m).LastOrDefault();
        if (next is not { } moment) { Say(direction > 0 ? "No more loud moments after this" : "No loud moments before this"); return; }
        // Most of the clip leads up to the noise: the cheer comes after the thing worth seeing.
        Selection = null;
        Select(moment - Quick * 0.65, moment + Quick * 0.35);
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
            Start = range.Start, End = range.End, SourceDuration = video.Duration, SourceSize = video.Bytes,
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
        if (bad.Count == 1) Fail(bad[0]);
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

    /// <summary>Points clips whose video was moved or renamed at the file it is now.</summary>
    public async Task RelinkAsync(Guid id, string file)
    {
        if (Find(id) is not { } lost) return;
        try
        {
            var video = await media.OpenAsync(file);
            if (Math.Abs(video.Duration - lost.SourceDuration) > 0.5)
                throw new EditorException($"That video is {Clock.Text(video.Duration)} long, but this clip came from one of {Clock.Text(lost.SourceDuration)}, so it can't be the same one.");
            bool Same(Shot s) => s.Path == lost.Path && s.SourceSize == lost.SourceSize;
            Change([.. Shots.Select(s => Same(s) ? s with { Path = file, SourceSize = video.Bytes, SourceDuration = video.Duration, End = Math.Min(s.End, video.Duration) } : s)]);
            Say("Footage found", undoes: true);
        }
        catch (Exception e) { Fail(e); }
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
        catch (Exception e) { Fail(e); }
        finally { preparing = false; }
    }

    public static string SuggestedName => $"Highlights {DateTime.Now:yyyy-MM-dd}.mp4";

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
        Export = new ExportStage.Running(destination);
        try
        {
            await media.ExportAsync(reel, choice.Settings, destination, new Progress<double>(p => { if (!cancel.IsCancellationRequested) Progress = Math.Max(Progress, p); }), cancel);
            Export = new ExportStage.Done(destination, Store.Size(destination) ?? 0);
        }
        catch (Exception e)
        {
            Export = null;
            if (!cancel.IsCancellationRequested) Problem = new($"The export didn't finish. {e.Message}", (e as MissingCodecException)?.Store);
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
