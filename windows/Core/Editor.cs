namespace SimpleVideoEditor;

/// <summary>A video in the library.</summary>
public sealed record Video(string File, DateTime Modified)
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
        player.Changed += PlayerChanged;
        player.Failed += e => Fail(e);
        var saved = settings.Current;
        Jump = Array.IndexOf(Jumps, saved.Jump) >= 0 ? saved.Jump : 0.25;
        Quick = Array.IndexOf(QuickLengths, saved.Quick) >= 0 ? saved.Quick : 8;
        folder = saved.Folder ?? StartingFolder();
    }

    /// <summary>Opens the saved list and looks through the video folder.</summary>
    public void Start()
    {
        var (list, problem) = store.Load();
        if (problem is not null) Problem = new(problem);
        foreach (var s in list) if (s.Copy is { } copy) made[s.Id] = [copy];
        Shots = list;
        _ = Task.Run(() => store.Tidy(list));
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
        watcher?.Dispose();
        loading?.Cancel();
        exporting?.Cancel();
        player.Close();
    }

    // MARK: Messages

    public Problem? Problem { get; private set => Set(ref field, value); }

    /// <summary>The person has read about the problem. Leaves a screen that has nothing to show.</summary>
    public void Dismiss()
    {
        Problem = null;
        if (Duration > 0 || Showing.Screen == Screen.Library) return;
        if (IsLibraryVideo) GoHome(); else Close();
    }
    public Toast? Toast { get; private set => Set(ref field, value); }

    private void Fail(Exception e) => Problem = Problem.From(e);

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
            if (!Scanning) Refresh();
        }
    }

    /// <summary>Reads the folder in the background: a sleeping disk or a network folder shouldn't freeze the window.</summary>
    public async void Refresh()
    {
        var token = ++scan;
        var place = folder;
        var list = await Task.Run(() => Scan(place));
        if (token != scan) return;
        Scanning = false;
        Watch(place);
        if (list.SequenceEqual(Videos)) return;
        Videos = list;
        if (Shots.Count > 0) Locate();
    }

    private static List<Video> Scan(string folder)
    {
        try
        {
            var options = new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = FileAttributes.Hidden | FileAttributes.System };
            return [.. new DirectoryInfo(folder).EnumerateFiles("*", options).Where(f => IsVideo(f.Name) && f.Length > 0)
                .OrderByDescending(f => f.LastWriteTimeUtc).Select(f => new Video(f.FullName, f.LastWriteTimeUtc))];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or System.Security.SecurityException) { return []; }
    }

    /// <summary>New downloads and recordings appear by themselves, once nothing has been written for a moment.</summary>
    private void Watch(string folder)
    {
        if (watcher?.Path == folder) return;
        watcher?.Dispose();
        watcher = null;
        if (SynchronizationContext.Current is not { } ui) return;
        try
        {
            var next = new FileSystemWatcher(folder) { NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size };
            var quiet = new Timer(_ => ui.Post(_ => { if (watcher == next) Refresh(); }, null));
            void Touched(object sender, FileSystemEventArgs e) { if (IsVideo(e.Name ?? "")) quiet.Change(1500, Timeout.Infinite); }
            next.Created += Touched;
            next.Changed += Touched;
            next.Deleted += Touched;
            next.Renamed += Touched;
            next.Disposed += (_, _) => quiet.Dispose();
            next.EnableRaisingEvents = true;
            watcher = next;
        }
        catch (Exception e) when (e is IOException or ArgumentException or UnauthorizedAccessException) { }    // it still refreshes when the window is used again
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
    public double Total => Shots.Sum(s => s.Duration);

    /// <summary>Where each clip's footage is. Missing clips aren't in here.</summary>
    public IReadOnlyDictionary<Guid, Footage> Located { get; private set => Set(ref field, value); } = new Dictionary<Guid, Footage>();

    private int locating;
    /// <summary>The footage is being looked for, so a clip that isn't in Located may still turn up.</summary>
    public bool Looking { get; private set => Set(ref field, value); }

    private async void Locate()
    {
        var token = ++locating;
        var list = Shots;
        Looking = list.Count > 0;
        var places = await Task.Run(() => store.Locate(list));
        if (token != locating) return;
        if (places.Found.Count != Located.Count || places.Found.Any(p => !Located.TryGetValue(p.Key, out var old) || old != p.Value)) Located = places.Found;
        Looking = false;
        foreach (var s in list)
            if (!places.Safe.Contains(s.Id) && places.Found.ContainsKey(s.Id) && !securing.Contains(s.Id) && !refused.Contains(s.Id)) Protect(s.Id);
    }

    // Footage waiting to be copied, one at a time and in order.
    private readonly List<Guid> waiting = [];
    private readonly HashSet<Guid> securing = [];
    // Copying failed, for instance because the disk is full. Not tried again until the clip changes.
    private readonly HashSet<Guid> refused = [];
    private (Guid Id, CancellationTokenSource Cancel)? copying;
    private Task copies = Task.CompletedTask;
    // Every copy made so far, so undo can find them again.
    private readonly Dictionary<Guid, List<SafeCopy>> made = [];

    /// <summary>Footage is being copied, so the originals are still needed.</summary>
    public bool Securing => securing.Count > 0;
    public bool Unfinished => Looking || securing.Count > 0 || !saving.IsCompleted;

    /// <summary>Keeps our own copy of the footage, so the original can be deleted later.</summary>
    private void Protect(Guid id)
    {
        refused.Remove(id);
        waiting.Remove(id);
        waiting.Add(id);
        if (copying is { } now && now.Id == id) now.Cancel.Cancel();
        if (securing.Add(id)) Changed(nameof(Securing));
        if (copies.IsCompleted) copies = CopyAsync();
    }

    private async Task CopyAsync()
    {
        while (waiting.Count > 0)
        {
            // A clip that was only just made is often trimmed or undone right away.
            await Task.Delay(400);
            if (waiting.Count == 0) break;
            var id = waiting[0];
            waiting.RemoveAt(0);
            if (Find(id) is { } shot)
            {
                using var cancel = new CancellationTokenSource();
                copying = (id, cancel);
                try
                {
                    var copy = await Task.Run(() => store.Protect(shot, null, cancel.Token));
                    if (copy is not null && !waiting.Contains(id) && Find(id) is { } now && now.Copy != copy)
                    {
                        if (!made.TryGetValue(id, out var all)) made[id] = all = [];
                        all.Add(copy);
                        Shots = [.. Shots.Select(s => s.Id == id ? s with { Copy = copy } : s)];
                        Save();
                    }
                }
                catch (OperationCanceledException) { }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or EditorException or InvalidDataException)
                {
                    refused.Add(id);
                    Problem = new($"Couldn't keep a safe copy of “{shot.Title}”. Don't delete the original video. ({e.Message})");
                }
                copying = null;
            }
            if (!waiting.Contains(id)) securing.Remove(id);
            Changed(nameof(Securing));
        }
    }

    private IReadOnlyList<Shot>? unsaved;
    private Task saving = Task.CompletedTask;

    /// <summary>Written in the background, always the newest list last.</summary>
    private void Save()
    {
        unsaved = Shots;
        if (saving.IsCompleted) saving = WriteAsync();
    }

    private async Task WriteAsync()
    {
        while (unsaved is { } list)
        {
            unsaved = null;
            try { await Task.Run(() => store.Save(list)); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Problem = new($"Couldn't save your highlights list. {e.Message}"); }
        }
    }

    /// <summary>Waits for unfinished copies and saving. False when they are still not done by then.</summary>
    public async Task<bool> FinishAsync(TimeSpan patience)
    {
        var until = DateTime.UtcNow + patience;
        while (Unfinished && DateTime.UtcNow < until) await Task.Delay(50);
        return !Unfinished;
    }

    // MARK: Undo

    private readonly List<IReadOnlyList<Shot>> undo = [], redo = [];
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
        undo.Add(Shots);
        if (undo.Count > 100) undo.RemoveAt(0);
        redo.Clear();
        Replace(list);
        if (Showing.Screen == Screen.Reel) Show(Showing.Library);
    }

    private void Replace(IReadOnlyList<Shot> list)
    {
        Shots = list;
        if (copying is { } now && IndexOf(now.Id) < 0) now.Cancel.Cancel();
        Save();
        Changed(nameof(CanUndo));
        Changed(nameof(CanRedo));
        Changed(nameof(Editing));
    }

    public void Undo() => Restore(undo, redo);
    public void Redo() => Restore(redo, undo);

    private void Restore(List<IReadOnlyList<Shot>> from, List<IReadOnlyList<Shot>> to)
    {
        if (from.Count == 0) return;
        var list = from[^1];
        from.RemoveAt(from.Count - 1);
        to.Add(Shots);
        // The list may be from before its footage was copied.
        Replace([.. list.Select(s => s.Copy?.Covers(s) != true && made.TryGetValue(s.Id, out var all) && all.FindLast(c => c.Covers(s)) is { } copy ? s with { Copy = copy } : s)]);
        Toast = null;
        foreach (var s in Shots) if (s.Copy?.Covers(s) != true) Protect(s.Id);
        if (Showing.Screen == Screen.Reel) Show(Showing.Library);
        else if (Showing.Screen == Screen.Clip)
        {
            if (Editing is { } shot)
            {
                Selection = new(shot.Start - offset, shot.End - offset);
                Applied(shot);
            }
            else Show(Showing.Library);
        }
    }
}

public enum Order { Newest, Oldest, Name }
