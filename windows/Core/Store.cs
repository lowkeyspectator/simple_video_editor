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

    /// <summary>The saved clips, and a message when the list was damaged and had to be set aside.</summary>
    public (List<Shot> Shots, string? Problem) Load()
    {
        if (!File.Exists(List)) return ([], null);
        try
        {
            var project = Patiently(() => Read(List));
            kept = project.Other;
            // The list as it was when the app opened, in case something goes wrong later.
            if (project.Shots.Count > 0) Patiently(() => { File.Copy(List, Backup, overwrite: true); return true; });
            return (project.Shots, null);
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            unread = true;
            try { return ([], $"Your saved highlights list couldn't be read. It was kept as {SetAside()} and a new list was started."); }
            catch (Exception x) when (x is IOException or UnauthorizedAccessException) { return ([], $"Your saved highlights list couldn't be read. {e.Message}"); }
        }
    }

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

    private static Project Read(string path)
    {
        var project = JsonSerializer.Deserialize(File.ReadAllBytes(path), Json.Saved.Project) ?? new();
        // Anything that isn't a clip would only cause trouble later.
        return project with { Shots = project.Shots.FindAll(s => s is not null && s.Path.Length > 0 && double.IsFinite(s.Start) && double.IsFinite(s.End) && s.End > s.Start) };
    }

    /// <summary>Written next to the old list and then swapped in, so a power cut can't leave half a list.</summary>
    public void Save(IReadOnlyList<Shot> shots)
    {
        Directory.CreateDirectory(Home);
        var data = JsonSerializer.SerializeToUtf8Bytes(new Project { Shots = [.. shots], Other = kept }, Json.Saved.Project);
        var fresh = List + ".new";
        using (var file = new FileStream(fresh, FileMode.Create, FileAccess.Write, FileShare.None, 4096))
        {
            file.Write(data);
            file.Flush(flushToDisk: true);
        }
        Patiently(() =>
        {
            if (unread && File.Exists(List)) SetAside();
            File.Move(fresh, List, overwrite: true);
            return true;
        });
    }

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

    public static long? Size(string path)
    {
        try { return new FileInfo(path) is { Exists: true } file ? file.Length : null; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return null; }
    }

    // MARK: Safe copies

    /// <summary>
    /// Keeps the footage a clip needs: the clip and a few spare seconds, copied without loss. When that would be most
    /// of the video anyway, or its file type can't be cut, the whole file. Null when the original has gone or changed.
    /// </summary>
    public SafeCopy? Protect(Shot shot, IProgress<double>? progress = null, CancellationToken cancel = default)
    {
        if (shot.Copy is { } have && have.Covers(shot) && File.Exists(Path.Combine(Copies, have.File))) return have;
        if (Size(shot.Path) is not { } size || size != shot.SourceSize) return shot.Copy;
        Directory.CreateDirectory(Copies);

        double from = Math.Max(0, shot.Start - 5), to = Math.Min(shot.SourceDuration, shot.End + 5);
        if (to - from < shot.SourceDuration * 0.9 && Movie.Knows(shot.Path) && Movie.TryRead(shot.Path) is { Video: { } video } movie
            && Splicer.Obstacle(movie, movie, movie) is null)
        {
            // Starting at a picture that stands on its own, the copy needs nothing hidden in front of it.
            from = Splicer.CleanStart(movie, from);
            var part = $"{shot.Id:D}-{(long)(from * 100)}-{(long)(to * 100)}.mp4";
            Make(part, (long)(size * Math.Min(1, (to - from) / Math.Max(1, video.Duration))), fresh => Splicer.Join([new(shot.Path, from, to)], fresh, progress, cancel));
            return new(part, from, Movie.Read(Path.Combine(Copies, part)).Duration);
        }

        var whole = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes($"{shot.Path}|{shot.SourceSize}")).AsSpan(0, 8)) + Path.GetExtension(shot.Path);
        Make(whole, size, fresh => CopyWhole(shot.Path, fresh, size, progress, cancel));
        return new(whole, 0, shot.SourceDuration);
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

    [GeneratedRegex(@"^([0-9a-f]{16}\.\w+|[0-9A-Fa-f\-]{36}-\d+-\d+\.(mp4|mov)|\.tmp-.+)$")] private static partial Regex Ours();

    /// <summary>Removes copies that neither the list nor its backup uses any more. Never touches files it didn't make.</summary>
    public void Tidy(IEnumerable<Shot> shots)
    {
        try
        {
            if (!Directory.Exists(Copies)) return;
            var used = shots.Select(s => s.Copy?.File).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (File.Exists(Backup)) used.UnionWith(Read(Backup).Shots.Select(s => s.Copy?.File).OfType<string>());
            foreach (var file in Directory.EnumerateFiles(Copies))
                if (Path.GetFileName(file) is var name && !used.Contains(name) && Ours().IsMatch(name)) Delete(file);
        }
        // An unreadable backup means nobody can tell what is still needed, so everything stays.
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException) { }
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
            File.WriteAllBytes(file, JsonSerializer.SerializeToUtf8Bytes(next, Json.Saved.Preferences));
        }
        // Losing a preference isn't worth interrupting anyone for.
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
