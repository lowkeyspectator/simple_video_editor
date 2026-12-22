using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using SimpleVideoEditor.Mp4;

namespace SimpleVideoEditor;

/// <summary>The folder that holds the highlights list and the private copies of its footage.</summary>
public sealed partial class Store(string home)
{
    public string Home { get; } = home;
    public string Copies { get; } = Path.Combine(home, "Shots");
    private string List => Path.Combine(Home, "highlights.json");
    private string Backup => Path.Combine(Home, "highlights-backup.json");

    // MARK: The list

    /// <summary>The saved clips, and a message when they couldn't be read.</summary>
    public (List<Shot> Shots, string? Problem) Load()
    {
        if (!File.Exists(List)) return ([], null);
        byte[] data;
        try { data = Patiently(() => Bytes(List)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Nothing is wrong with the list itself, so it stays in its place for the next time.
            unread = true;
            return ([], $"Your highlights list can't be opened right now. {e.Message} Close the app and try again. Clips you add before that go into a new list, and the old one is kept.");
        }
        if (Read(data) is { } project)
        {
            (opened, kept) = (data, project.Other);
            return (project.Shots, null);
        }
        unread = true;
        string? aside = null;
        try { aside = SetAside(); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        var where = aside is null ? "" : $" It was kept as {aside}.";
        var older = Read(Backup);
        kept = older?.Other;
        if (older is not { Shots.Count: > 0 }) return ([], $"Your saved highlights list couldn't be read.{where} A new list was started.");
        return (older.Shots, $"Your highlights list was damaged.{where} These are the clips you had when you opened the app the last time.");
    }

    // The list as it was read. Without one, nobody knows which copies are still needed.
    private byte[]? opened;
    // Settings of the whole list that a newer version saved. Written back untouched.
    private Dictionary<string, JsonElement>? kept;
    // There is a list nobody has read. It must never be written over.
    private bool unread;

    private string SetAside()
    {
        var aside = Path.Combine(Home, $"highlights-unreadable-{DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}.json");
        File.Move(List, aside);
        unread = false;
        return Path.GetFileName(aside);
    }

    /// <summary>Backup and antivirus programs can hold a file for a moment.</summary>
    private static T Patiently<T>(Func<T> work)
    {
        for (var attempt = 1; ; attempt++)
        {
            try { return work(); }
            catch (Exception e) when (attempt < 6 && e is (IOException or UnauthorizedAccessException)) { Thread.Sleep(40 * attempt); }
        }
    }

    /// <summary>Everything in a file, even while another program has it open.</summary>
    private static byte[] Bytes(string path)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1);
        var data = new byte[file.Length];
        file.ReadExactly(data);
        return data;
    }

    private static Project? Read(string path)
    {
        try { return File.Exists(path) ? Read(Bytes(path)) : null; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>Null when it isn't a list. Whatever makes no sense in it, perhaps because it was changed by hand, is put right or left out.</summary>
    private static Project? Read(byte[] data)
    {
        Project project;
        // Some editors begin a file with three bytes that only say it is UTF-8.
        try { project = JsonSerializer.Deserialize(data.AsSpan(data.AsSpan().StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF]) ? 3 : 0), Json.Saved.Project) ?? new(); }
        catch (Exception e) when (e is JsonException or NotSupportedException) { return null; }
        var ids = new HashSet<Guid>();
        return project with { Shots = [.. (project.Shots ?? []).Select(Mended).OfType<Shot>().Select(s => ids.Add(s.Id) ? s : s with { Id = Guid.NewGuid() })] };

        static Shot? Mended(Shot? s)
        {
            if (s is null || string.IsNullOrEmpty(s.Path) || !double.IsFinite(s.Start) || !double.IsFinite(s.End) || s.End <= Math.Max(0, s.Start)) return null;
            return s with
            {
                Title = string.IsNullOrWhiteSpace(s.Title) ? new ClipName(s.Path).Title : s.Title,
                Start = Math.Max(0, s.Start),
                SourceDuration = double.IsFinite(s.SourceDuration) ? Math.Max(s.SourceDuration, s.End) : s.End,
                Copy = s.Copy is { File.Length: > 0 } c && c.File.AsSpan().IndexOfAny('/', '\\', ':') < 0 && double.IsFinite(c.Offset) && double.IsFinite(c.Duration) ? c : null,
                Speed = s.Speed is { } speed && double.IsFinite(speed) && speed > 0 ? speed : null,
                Volume = s.Volume is { } volume && double.IsFinite(volume) ? volume : null,
            };
        }
    }

    public void Save(IReadOnlyList<Shot> shots)
    {
        Directory.CreateDirectory(Home);
        Write(List, JsonSerializer.SerializeToUtf8Bytes(new Project { Shots = [.. shots], Other = kept }, Json.Saved.Project), () => { if (unread && File.Exists(List)) SetAside(); });
    }

    /// <summary>Written next to the old file and then swapped in, so a power cut can't leave half a file.</summary>
    /// <param name="ready">Called once the new file is complete, right before it takes the old one's place.</param>
    internal static void Write(string path, byte[] data, Action? ready = null) => Patiently(() =>
    {
        var fresh = path + ".new";
        using (var file = new FileStream(fresh, FileMode.Create, FileAccess.Write, FileShare.None, 1))
        {
            file.Write(data);
            file.Flush(flushToDisk: true);
        }
        ready?.Invoke();
        File.Move(fresh, path, overwrite: true);
        return true;
    });

    // MARK: Where the footage is

    public sealed record Places(Dictionary<Guid, Footage> Found, HashSet<Guid> Safe);

    /// <summary>The original file if it is still there and unchanged, otherwise the safe copy. Missing clips aren't in it.</summary>
    public Places Locate(IEnumerable<Shot> shots)
    {
        var sizes = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        var result = new Places([], []);
        foreach (var shot in shots)
        {
            if (!sizes.TryGetValue(shot.Path, out var size)) sizes[shot.Path] = size = Size(shot.Path) ?? -1;
            if (size >= 0 && size == shot.SourceSize) result.Found[shot.Id] = new(shot.Path, 0);
            if (shot.Copy is not { } copy || !copy.Covers(shot)) continue;
            var file = Path.Combine(Copies, copy.File);
            if (!File.Exists(file)) continue;
            result.Safe.Add(shot.Id);
            result.Found.TryAdd(shot.Id, new(file, copy.Offset));
        }
        return result;
    }

    /// <summary>
    /// The obvious repair for clips whose video isn't where it was: one with the same name and exactly the same size among
    /// the videos on screen. It is the same footage, so everything else about them stays. Null when there is none.
    /// </summary>
    public static List<Shot>? Mended(IReadOnlyList<Shot> shots, Places places, IEnumerable<string> videos)
    {
        ILookup<string, string>? named = null;
        var moved = new Dictionary<(string Path, long Size), string?>();
        List<Shot>? list = null;
        for (var i = 0; i < shots.Count; i++)
        {
            var shot = shots[i];
            if (places.Found.TryGetValue(shot.Id, out var place) && place.File == shot.Path) continue;
            if (!moved.TryGetValue((shot.Path, shot.SourceSize), out var now))
            {
                named ??= videos.ToLookup(v => Path.GetFileName(v), StringComparer.OrdinalIgnoreCase);
                moved[(shot.Path, shot.SourceSize)] = now = named[Path.GetFileName(shot.Path)].FirstOrDefault(v => v != shot.Path && Size(v) == shot.SourceSize);
            }
            if (now is not null) (list ??= [.. shots])[i] = shot with { Path = now };
        }
        return list;
    }

    public static long? Size(string path)
    {
        try { return new FileInfo(path) is { Exists: true } file ? file.Length : null; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return null; }
    }

    // MARK: Safe copies

    /// <summary>
    /// Keeps the footage a clip needs: the clip and a few spare seconds, copied without loss. When that would be most
    /// of the video anyway, or it can't be cut, the whole file. Null when the original has gone or changed.
    /// </summary>
    public SafeCopy? Protect(Shot shot, IProgress<double>? progress = null, CancellationToken cancel = default)
    {
        if (shot.Copy is { } have && have.Covers(shot) && File.Exists(Path.Combine(Copies, have.File))) return have;
        if (Size(shot.Path) is not { } size || size != shot.SourceSize) return shot.Copy;
        Directory.CreateDirectory(Copies);

        double from = Math.Max(0, shot.Start - 5), to = Math.Min(shot.SourceDuration, shot.End + 5);
        // A video that is damaged somewhere can't always be cut, but it can still be kept as it is.
        if (to - from < shot.SourceDuration * 0.9 && Movie.Knows(shot.Path))
            try { if (Cut() is { } part) return part; }
            catch (Exception e) when (e is not (OperationCanceledException or IOException or UnauthorizedAccessException)) { }

        var whole = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes($"{shot.Path}|{shot.SourceSize}")).AsSpan(0, 8)) + Path.GetExtension(shot.Path);
        Make(whole, size, fresh => CopyWhole(shot.Path, fresh, size, progress, cancel));
        return new(whole, 0, shot.SourceDuration);

        SafeCopy? Cut()
        {
            if (Movie.TryRead(shot.Path) is not { Video: not null } movie || Splicer.Obstacle(movie, movie, movie) is not null) return null;
            // Starting at a picture that stands on its own, the copy needs nothing hidden in front of it.
            from = Splicer.CleanStart(movie, from);
            var part = $"{shot.Id:D}-{(long)(from * 100)}-{(long)(to * 100)}.mp4";
            Make(part, (long)(size * Math.Min(1, (to - from) / Math.Max(1, movie.Duration))), fresh => Splicer.Join([new(shot.Path, from, to)], fresh, progress, cancel, read: _ => movie));
            return new(part, from, Movie.Read(Path.Combine(Copies, part)).Duration);
        }
    }

    /// <summary>Written under another name first, so a copy is either complete or not there at all.</summary>
    private void Make(string name, long size, Action<string> write)
    {
        var finished = Path.Combine(Copies, name);
        if (File.Exists(finished)) return;
        if (Free(Copies) is { } free && free < size + (512L << 20)) throw new EditorException("There isn't enough free disk space.");
        var fresh = Path.Combine(Copies, $".tmp-{Guid.NewGuid():N}{Path.GetExtension(name)}");
        try
        {
            write(fresh);
            File.Move(fresh, finished, overwrite: true);
        }
        finally { Delete(fresh); }
    }

    private static long? Free(string folder)
    {
        try { return new DriveInfo(Path.GetFullPath(folder)).AvailableFreeSpace; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { return null; }      // a network folder, for instance
    }

    private static void CopyWhole(string source, string target, long size, IProgress<double>? progress, CancellationToken cancel)
    {
        using var from = File.OpenHandle(source, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, FileOptions.SequentialScan);
        using var to = File.OpenHandle(target, FileMode.Create, FileAccess.Write, FileShare.None, FileOptions.None, size);
        var buffer = GC.AllocateUninitializedArray<byte>(4 << 20);
        for (long at = 0; ;)
        {
            cancel.ThrowIfCancellationRequested();
            var n = RandomAccess.Read(from, buffer, at);
            if (n == 0) { if (at != size) throw new EditorException($"“{Path.GetFileName(source)}” changed while it was being copied."); return; }
            RandomAccess.Write(to, buffer.AsSpan(0, n), at);
            at += n;
            progress?.Report(at / (double)size);
        }
    }

    private static void Delete(string path)
    {
        try { File.Delete(path); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    private const string Name = @"[0-9a-f]{16}\.\w+|[0-9A-Fa-f\-]{36}-\d+-\d+\.(mp4|mov)";
    [GeneratedRegex(@$"^({Name}|\.tmp-.+)$")] private static partial Regex Ours();
    [GeneratedRegex(Name)] private static partial Regex Mentioned();

    /// <summary>
    /// Keeps the list as it was when the app opened, in case something goes wrong later, and removes copies that neither
    /// it nor the one before it uses any more. Never touches files it didn't make, such as the music a Mac put there, and
    /// does nothing if there was no list.
    /// </summary>
    public void Tidy(IReadOnlyCollection<Shot> shots)
    {
        if (opened is null) return;
        try
        {
            var used = shots.Select(s => s.Copy?.File).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
            // An unreadable one means nobody can tell what is still needed, so everything stays.
            var sure = !File.Exists(Backup) || Read(Backup) is { } before && Add(before.Shots.Select(s => s.Copy?.File).OfType<string>());
            // Somebody may still want to rescue what is in a damaged list.
            foreach (var old in Directory.EnumerateFiles(Home, "highlights-unreadable-*.json")) Add(Mentioned().Matches(File.ReadAllText(old)).Select(m => m.Value));
            if (shots.Count > 0) Write(Backup, opened);
            if (!sure || !Directory.Exists(Copies)) return;
            foreach (var file in Directory.EnumerateFiles(Copies))
                if (Path.GetFileName(file) is var name && !used.Contains(name) && Ours().IsMatch(name)) Delete(file);

            bool Add(IEnumerable<string> names) { used.UnionWith(names); return true; }
        }
        // Another program has one of the files. There is always a next time.
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}

/// <summary>Remembers this computer's own choices, such as the video folder.</summary>
public sealed class Settings
{
    private readonly string file;
    public Preferences Current { get; private set; }

    public Settings(string file)
    {
        this.file = file;
        Current = Read(file);
    }

    private static Preferences Read(string file)
    {
        try { return File.Exists(file) ? JsonSerializer.Deserialize(File.ReadAllBytes(file), Json.Saved.Preferences) ?? new() : new(); }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException) { return new(); }
    }

    public void Change(Func<Preferences, Preferences> change)
    {
        var next = change(Current);
        if (next == Current) return;
        Current = next;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            // Not flushed, unlike the list: this happens while someone is working, and a disk can take its time.
            File.WriteAllBytes(file + ".new", JsonSerializer.SerializeToUtf8Bytes(next, Json.Saved.Preferences));
            File.Move(file + ".new", file, overwrite: true);
        }
        // Losing a preference isn't worth interrupting anyone for.
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
