using SimpleVideoEditor.Mp4;

namespace SimpleVideoEditor;

/// <summary>A video in the library.</summary>
/// <param name="Away">It is only in the cloud, and has to be downloaded before it can be used.</param>
public sealed record Video(string File, DateTime Modified, bool Away = false)
{
    public ClipName Name { get; } = new(File);
}

public enum Screen { Library, Video, Clip, Reel }

/// <summary>What the window shows.</summary>
public readonly record struct Showing(Screen Screen, string? File = null, Guid Clip = default)
{
    public static Showing Library => default;
    public static Showing Video(string file) => new(Screen.Video, file);
    public static Showing Trim(Guid clip) => new(Screen.Clip, null, clip);
    public static Showing Reel => new(Screen.Reel);
}

/// <summary>A short message that goes away by itself.</summary>
/// <param name="Added">The clip it is about, when one was just added.</param>
/// <param name="Undoes">Offers to undo what it reports.</param>
public sealed record Toast(string Text, Guid? Added = null, bool Undoes = false);

/// <summary>Something that went wrong, in words the person can act on.</summary>
/// <param name="Store">The page of an add-on in the Microsoft Store that would solve it.</param>
public sealed record Problem(string Text, string? Store = null)
{
    public static Problem From(Exception e) => new(e is EditorException ? e.Message : $"{e.Message} ({e.GetType().Name})", (e as MissingCodecException)?.Store);
}

/// <summary>Changes many times a second, so it lives apart from the rest.</summary>
public sealed class Playhead : Observable
{
    public double Time { get; internal set => Set(ref field, value); }
    public bool Playing { get; internal set => Set(ref field, value); }
}

/// <summary>
/// Everything the app knows and does, without anything about how it looks. All of it runs on the interface's
/// thread; slow work is handed to other threads and awaited.
/// </summary>
public sealed partial class Editor : Observable, IDisposable
{
    public static readonly double[] Jumps = [0.1, 0.25, 0.5, 1, 2, 5, 10];
    public static readonly double[] QuickLengths = [3, 5, 8, 10, 15, 20, 30, 60];
    public static readonly double[] Rates = [0.25, 0.5, 0.75, 1, 1.25, 1.5, 2];
    public static readonly double[] Paces = [0.25, 0.5, 0.75, 1, 1.5, 2, 4];
    public static readonly double[] Levels = [0, 0.25, 0.5, 0.75, 1];
    private static readonly HashSet<string> kinds = new(StringComparer.OrdinalIgnoreCase)
        { ".mp4", ".mov", ".m4v", ".mkv", ".webm", ".avi", ".wmv", ".mts", ".m2ts", ".3gp" };

    /// <summary>Whether a file looks like a video, by its name.</summary>
    public static bool IsVideo(string path) => kinds.Contains(Path.GetExtension(path));
    public static IEnumerable<string> Kinds => kinds;

    private readonly Store store;
    private readonly Settings settings;
    private readonly IMedia media;
    private readonly IPlayer player;

    public Editor(Store store, Settings settings, IMedia media, IPlayer player)
    {
        (this.store, this.settings, this.media, this.player) = (store, settings, media, player);
        Waveform = new(media);
        store.Away = media.Away;
        player.Changed += PlayerChanged;
        player.Failed += e =>
        {
            // It stays on screen: another part of it may play, or it may work without a fade.
            Fail(Unplayable(e));
            Locate();       // so the list of clips shows what is missing
        };
        var saved = settings.Current;
        Jump = Array.IndexOf(Jumps, saved.Jump) >= 0 ? saved.Jump : 0.25;
        Quick = Array.IndexOf(QuickLengths, saved.Quick) >= 0 ? saved.Quick : 8;
        folder = saved.Folder ?? StartingFolder();
    }

    /// <summary>The open video's sound, for the trim strip.</summary>
    public Waveform Waveform { get; }

    private bool started, closed;
    private Task tidying = Task.CompletedTask;

    /// <summary>Opens the saved list and looks through the video folder.</summary>
    public void Start()
    {
        started = true;
        var (list, problem) = store.Load();
        if (problem is not null) Problem = new(problem);
        foreach (var s in list) if (s.Copy is { } copy) made[s.Id] = [copy];
        Take(store.Finish);
        // New copies wait for this, so that none of them is taken for one that nobody needs any more.
        tidying = Task.Run(() => store.Tidy(list, Finishes));
        Shots = list;
        if (problem is not null && list.Count > 0) Save();      // they come from the backup
        Refresh();
        if (list.Count == 0) _ = SuggestAsync();
    }

    private static string StartingFolder()
    {
        var user = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string downloads = Path.Combine(user, "Downloads"), youtube = Path.Combine(downloads, "YouTube");
        return Directory.Exists(youtube) ? youtube : Directory.Exists(downloads) ? downloads : Environment.GetFolderPath(Environment.SpecialFolder.MyVideos);
    }

    public void Dispose()
    {
        closed = true;
        watcher?.Dispose();
        loading?.Cancel();
        moments?.Cancel();
        fetching?.Cancel();
        exporting?.Cancel();
        waiting.Clear();
        copying?.Cancel.Cancel();
        player.Close();
    }

    // MARK: Messages

    public Problem? Problem { get; private set => Set(ref field, value); }

    // What is on screen couldn't be opened.
    private bool stuck;

    /// <summary>The person has read about the problem. Leaves a screen that has nothing to show.</summary>
    public void Dismiss()
    {
        Problem = null;
        if (stuck && Showing.Screen != Screen.Library) Leave();
    }
    public Toast? Toast { get; private set => Set(ref field, value); }

    private void Fail(Exception e) => Problem = Problem.From(e);

    /// <summary>For what was found, but can't be played. Words that say what to do about it, or what is missing, are kept.</summary>
    private EditorException Unplayable(Exception e) => e is EditorException { Plain: false, InnerException: null } told ? told : new(Showing.Screen switch
    {
        Screen.Reel => "Your highlights can't be played here. You can still try to export them.",
        Screen.Clip => "This clip can't be played here.",
        _ => "This video can't be played here.",
    }, e);

    /// <summary>Why a file couldn't be written, and what may help. Windows can guard folders such as Videos, and then says "no" or that the new file wasn't found.</summary>
    internal static string Why(Exception e)
    {
        for (var cause = e; cause is not null; cause = cause.InnerException)
            if (cause is UnauthorizedAccessException or FileNotFoundException || (uint)cause.HResult == 0x80070005)
                return $"{e.Message} If Windows Security guards your folders, allow simple_video_editor under “Controlled folder access”.";
        return e.Message;
    }

    private async void Say(string text, double seconds = 2.5, Guid? added = null, bool undoes = false)
    {
        var toast = new Toast(text, added, undoes);
        Toast = toast;
        await Task.Delay(TimeSpan.FromSeconds(seconds));
        if (ReferenceEquals(Toast, toast)) Toast = null;
    }

    // MARK: The library

    public IReadOnlyList<Video> Videos { get; private set => Set(ref field, value); } = [];
    /// <summary>The folder is being read for the first time.</summary>
    public bool Scanning { get; private set => Set(ref field, value); } = true;
    /// <summary>A highlights video made earlier, found while the list is still empty.</summary>
    public string? Suggested { get; private set => Set(ref field, value); }

    private FileSystemWatcher? watcher;
    private int scan;

    private string folder;
    public string Folder
    {
        get => folder;
        set
        {
            if (!Set(ref folder, value)) return;
            settings.Change(p => p with { Folder = value });
            if (started) Refresh();
        }
    }
    // The folder that Videos is about.
    private string? listed;

    /// <summary>Reads the folder in the background: a sleeping disk or a network folder shouldn't freeze the window.</summary>
    public async void Refresh()
    {
        var token = ++scan;
        var place = folder;
        var reading = Task.Run(() => Scan(place));
        // When another folder takes its time, the videos of the one before shouldn't pass for its own.
        if (place != listed && await Task.WhenAny(reading, Task.Delay(300)) != reading && token == scan) (Scanning, Videos) = (true, []);
        var list = await reading;
        if (token != scan) return;
        listed = place;
        // In this order, or a full folder would look empty for a moment.
        if (!list.SequenceEqual(Videos)) Videos = list;
        Scanning = false;
        Watch(place);
        // A drive may have come back, or gone.
        if (Shots.Count > 0) Locate();
    }

    private List<Video> Scan(string folder)
    {
        try
        {
            var options = new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = FileAttributes.Hidden | FileAttributes.System };
            return [.. new DirectoryInfo(folder).EnumerateFiles("*", options).Where(f => IsVideo(f.Name) && f.Length > 0)
                .OrderByDescending(f => f.LastWriteTimeUtc).Select(f => new Video(f.FullName, f.LastWriteTimeUtc, media.Away(f)))];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or System.Security.SecurityException) { return []; }
    }

    /// <summary>New downloads and recordings appear by themselves, once nothing has been written for a moment.</summary>
    private void Watch(string folder)
    {
        if (closed || watcher?.Path == folder) return;
        watcher?.Dispose();
        watcher = null;
        if (SynchronizationContext.Current is not { } ui) return;
        try
        {
            // The attributes tell when a video was downloaded from the cloud, or is only there again.
            var next = new FileSystemWatcher(folder) { NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.Attributes };
            var quiet = new Timer(_ => ui.Post(_ => { if (watcher == next) Refresh(); }, null));
            var over = false;
            void Touched(object sender, FileSystemEventArgs e)
            {
                if (IsVideo(e.Name ?? "") || e is RenamedEventArgs { OldName: { } old } && IsVideo(old))
                    lock (quiet) if (!over) quiet.Change(1500, Timeout.Infinite);
            }
            next.Created += Touched;
            next.Changed += Touched;
            next.Deleted += Touched;
            next.Renamed += Touched;
            next.Error += (_, _) => ui.Post(_ => { if (watcher == next) WatchAgain(); }, null);
            next.Disposed += (_, _) => { lock (quiet) { over = true; quiet.Dispose(); } };
            next.EnableRaisingEvents = true;
            watcher = next;
        }
        catch (Exception e) when (e is IOException or ArgumentException or UnauthorizedAccessException) { }    // it still refreshes when the window is used again
    }

    private int losses;
    /// <summary>The drive is gone, or more happened at once than Windows could tell. Some network folders can't be watched for long, so it waits longer each time.</summary>
    private async void WatchAgain()
    {
        watcher?.Dispose();
        watcher = null;
        await Task.Delay(TimeSpan.FromSeconds(Math.Min(600, 3 << Math.Min(losses++, 8))));
        if (watcher is null && !closed) Refresh();
    }

    private async Task SuggestAsync()
    {
        Suggested = await Task.Run(() =>
        {
            try
            {
                var options = new EnumerationOptions { IgnoreInaccessible = true, RecurseSubdirectories = true, MaxRecursionDepth = 4 };
                return new DirectoryInfo(Environment.GetFolderPath(Environment.SpecialFolder.MyVideos)).EnumerateFiles("*highlight*", options)
                    .Where(f => IsVideo(f.Name) && !f.FullName.StartsWith(store.Home, StringComparison.OrdinalIgnoreCase)).MaxBy(f => f.LastWriteTimeUtc)?.FullName;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { return null; }
        });
    }

    /// <summary>How many clips come from a video.</summary>
    public int Used(string file) => used.GetValueOrDefault(file);
    private Dictionary<string, int> used = [];

    /// <summary>The library in the order it should be listed.</summary>
    public IEnumerable<Video> Listed(string search, Order order, Video? besides = null)
    {
        var words = search.Trim();
        var list = words.Length == 0 ? Videos.Where(v => v != besides)
            : Videos.Where(v => System.Globalization.CultureInfo.CurrentCulture.CompareInfo.IndexOf(v.Name.Title, words,
                System.Globalization.CompareOptions.IgnoreCase | System.Globalization.CompareOptions.IgnoreNonSpace) >= 0);
        return order switch
        {
            Order.Oldest => list.Reverse(),
            Order.Name => list.OrderBy(v => v.Name.Title, byName),
            _ => list,
        };
    }

    // "Part 2" comes before "Part 10".
    private static readonly StringComparer byName = StringComparer.Create(System.Globalization.CultureInfo.CurrentCulture,
        System.Globalization.CompareOptions.IgnoreCase | System.Globalization.CompareOptions.NumericOrdering);

    // MARK: The clips, and keeping them safe

    public IReadOnlyList<Shot> Shots
    {
        get;
        private set
        {
            field = value;
            used = value.GroupBy(s => s.Path, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.Count(), StringComparer.OrdinalIgnoreCase);
            Changed();
            Changed(nameof(Total));
            Locate();
        }
    } = [];

    /// <summary>How long the highlights are.</summary>
    public double Total => Arrangement.Lay([.. Shots.Select(s => s.Duration)], Finish.Fade).End;

    /// <summary>Where each clip's footage is. Missing clips aren't in here.</summary>
    public IReadOnlyDictionary<Guid, Footage> Located { get; private set => Set(ref field, value); } = new Dictionary<Guid, Footage>();

    private int locating;
    // Looked for the last time, and not found.
    private HashSet<Guid> lost = [];
    /// <summary>Some footage is being looked for the first time, so a clip that isn't in Located may still turn up.</summary>
    public bool Looking { get; private set => Set(ref field, value); }

    private async void Locate()
    {
        var token = ++locating;
        var list = Shots;
        var videos = Videos;
        Looking = list.Any(s => !Located.ContainsKey(s.Id) && !lost.Contains(s.Id));
        var (places, mended) = await Task.Run(() =>
        {
            var found = store.Locate(list);
            return (found, Store.Mended(list, found, videos.Select(v => v.File)));
        });
        if (token != locating) return;
        if (mended is not null)
        {
            // A repair, not a change, so there is nothing to undo. Setting the list looks for everything again.
            Shots = mended;
            Save();
            return;
        }
        lost = [.. list.Select(s => s.Id).Where(id => !places.Found.ContainsKey(id))];
        if (places.Found.Count != Located.Count || places.Found.Any(p => !Located.TryGetValue(p.Key, out var old) || old != p.Value)) Located = places.Found;
        Looking = false;
        foreach (var s in list)
            if (!places.Safe.Contains(s.Id) && places.Found.ContainsKey(s.Id) && !places.Away.Contains(s.Id) && !securing.Contains(s.Id) && !refused.Contains(s.Id)) Protect(s.Id);
    }

    // Footage waiting to be copied, one at a time and in order, and since when.
    private readonly List<(Guid Id, long Since)> waiting = [];
    private readonly HashSet<Guid> securing = [];
    // Copying failed, for instance because the disk is full. Not tried again until the clip changes.
    private readonly HashSet<Guid> refused = [];
    private (Guid Id, CancellationTokenSource Cancel)? copying;
    private Task copies = Task.CompletedTask;
    // Every copy made so far, so undo can find them again.
    private readonly Dictionary<Guid, List<SafeCopy>> made = [];

    /// <summary>Footage is being copied, so the originals are still needed.</summary>
    public bool Securing => securing.Count > 0;
    /// <summary>The newest list isn't on the disk yet. It takes a moment, or it can't be written at all.</summary>
    public bool Unsaved => !saving.IsCompleted;
    public bool Unfinished => Looking || AddingMusic || Securing || Unsaved;

    /// <summary>Keeps our own copy of the footage, so the original can be deleted later.</summary>
    private void Protect(Guid id)
    {
        refused.Remove(id);
        waiting.RemoveAll(w => w.Id == id);
        waiting.Add((id, Environment.TickCount64));
        // Files that can't be cut are copied whole. That takes long, and goes on because it will do for any part of them.
        if (copying is { } now && now.Id == id && Find(id) is { } shot && Movie.Knows(shot.Path)) now.Cancel.Cancel();
        if (securing.Add(id)) Changed(nameof(Securing));
        if (copies.IsCompleted) copies = CopyAsync();
    }

    private async Task CopyAsync()
    {
        await tidying.ConfigureAwait(ConfigureAwaitOptions.ContinueOnCapturedContext | ConfigureAwaitOptions.SuppressThrowing);
        var failed = new List<(string Title, Exception Reason)>();
        while (waiting.Count > 0)
        {
            var (id, since) = waiting[0];
            // A clip that was only just made is often trimmed or undone right away.
            var rest = since + 400 - Environment.TickCount64;
            if (rest > 0) { await Task.Delay((int)rest); continue; }
            waiting.RemoveAt(0);
            if (Find(id) is { } shot)
            {
                using var cancel = new CancellationTokenSource();
                copying = (id, cancel);
                try
                {
                    var copy = await Task.Run(() => store.Protect(shot, null, cancel.Token));
                    if (copy is not null && !waiting.Exists(w => w.Id == id) && Find(id) is { } now && now.Copy != copy)
                    {
                        if (!made.TryGetValue(id, out var all)) made[id] = all = [];
                        all.Add(copy);
                        Shots = [.. Shots.Select(s => s.Id == id ? s with { Copy = copy } : s)];
                        Save();
                    }
                }
                catch (OperationCanceledException) { }
                catch (Exception e)
                {
                    refused.Add(id);
                    failed.Add((shot.Title, e));
                }
                copying = null;
            }
            if (!waiting.Exists(w => w.Id == id)) securing.Remove(id);
            Changed(nameof(Securing));
        }
        // Told once for all of them: a full disk stops every copy.
        if (failed.Count == 0) return;
        var names = failed.Select(f => $"“{f.Title}”").Distinct().ToList();
        var list = names.Count switch { 1 => names[0], 2 => $"{names[0]} and {names[1]}", _ => $"{names[0]}, {names[1]} and {names.Count - 2} more" };
        Problem = new(names.Count == 1
            ? $"Couldn't keep a safe copy of {list}. Don't delete the original video. ({Why(failed[0].Reason)})"
            : $"Couldn't keep safe copies of {list}. Don't delete the original videos. ({Why(failed[0].Reason)})");
    }

    /// <summary>All that is saved: the clips, and what is added to them as a whole.</summary>
    private sealed record Saved(IReadOnlyList<Shot> Shots, Finish Finish);

    private Saved? unsaved;
    private Task saving = Task.CompletedTask;

    /// <summary>Written in the background, always the newest list last.</summary>
    private void Save()
    {
        unsaved = new(Shots, finish);
        if (saving.IsCompleted) saving = WriteAsync();
    }

    private async Task WriteAsync()
    {
        for (var failures = 0; unsaved is { } list && !closed;)
        {
            try
            {
                await Task.Run(() => store.Save(list.Shots, list.Finish));
                if (ReferenceEquals(unsaved, list)) unsaved = null;
                if (failures >= Patience) Say("Your highlights list is saved again");
                failures = 0;
            }
            catch (Exception e)
            {
                // Something else may only have the file for a moment, so this isn't told at once.
                if (++failures == Patience) Problem = new($"Your highlights list can't be saved right now. {Why(e)} The app keeps trying.");
                await Task.Delay(RetryAfter);
            }
        }
    }

    /// <summary>How often saving may fail before anyone is told, and the milliseconds between two tries.</summary>
    private const int Patience = 3;
    internal int RetryAfter { get; init; } = 1500;

    /// <summary>Waits for unfinished copies and saving. False when they are still not done by then.</summary>
    public async Task<bool> FinishAsync(TimeSpan patience)
    {
        var until = DateTime.UtcNow + patience;
        while (Unfinished && DateTime.UtcNow < until) await Task.Delay(50);
        return !Unfinished;
    }

    // MARK: Undo

    private readonly List<Saved> undo = [], redo = [];
    public bool CanUndo => undo.Count > 0;
    public bool CanRedo => redo.Count > 0;

    private Shot? Find(Guid id) => Shots.FirstOrDefault(s => s.Id == id);
    private int IndexOf(Guid id)
    {
        for (var i = 0; i < Shots.Count; i++) if (Shots[i].Id == id) return i;
        return -1;
    }

    private void Change(IReadOnlyList<Shot> list)
    {
        Remember();
        Replace(new(list, finish));
        if (Showing.Screen == Screen.Reel) Replay(undo[^1]);
    }

    /// <summary>What is there now can be brought back.</summary>
    private void Remember()
    {
        undo.Add(new(Shots, finish));
        if (undo.Count > 100) undo.RemoveAt(0);
        redo.Clear();
    }

    private void Replace(Saved list)
    {
        Take(list.Finish);
        if (!ReferenceEquals(Shots, list.Shots)) Shots = list.Shots;
        if (copying is { } now && IndexOf(now.Id) < 0) now.Cancel.Cancel();
        Save();
        Changed(nameof(CanUndo));
        Changed(nameof(CanRedo));
        Changed(nameof(Editing));
    }

    public void Undo() => Restore(undo, redo);
    public void Redo() => Restore(redo, undo);

    private void Restore(List<Saved> from, List<Saved> to)
    {
        if (from.Count == 0) return;
        var last = from[^1];
        from.RemoveAt(from.Count - 1);
        to.Add(new(Shots, finish));
        // Copies made since then don't count. The clips are the same ones.
        var same = last.Shots.Select(s => s with { Copy = null }).SequenceEqual(Shots.Select(s => s with { Copy = null }));
        // The list may be from before its footage was copied.
        Replace(last with { Shots = [.. last.Shots.Select(s => s.Copy?.Covers(s) != true && made.TryGetValue(s.Id, out var all) && all.FindLast(c => c.Covers(s)) is { } copy ? s with { Copy = copy } : s)] });
        Toast = null;
        foreach (var s in Shots) if (s.Copy?.Covers(s) != true) Protect(s.Id);
        if (Showing.Screen == Screen.Reel) Replay(same ? null : to[^1]);
        else if (Showing.Screen == Screen.Clip)
        {
            if (Editing is not { } shot) Close();
            // The footage on screen may still be opening, or be a copy that doesn't reach that far.
            else if (shot.Start - offset < -0.03 || shot.End - offset > Duration + 0.06) Show(Showing);
            else
            {
                Selection = new(Math.Max(0, shot.Start - offset), Math.Min(Duration, shot.End - offset));
                Applied(shot);
            }
        }
    }
}

public enum Order { Newest, Oldest, Name }
