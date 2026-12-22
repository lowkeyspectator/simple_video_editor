using System.Collections.Concurrent;

namespace SimpleVideoEditor.Tests;

/// <summary>Runs a test the way the app runs: on one thread, which turns to the next thing whenever the last one waits.</summary>
internal static class Ui
{
    public static void Run(Func<Task> test)
    {
        var before = SynchronizationContext.Current;
        using var queue = new BlockingCollection<(SendOrPostCallback Call, object? State)>();
        SynchronizationContext.SetSynchronizationContext(new Loop(queue));
        try
        {
            var task = test();
            task.ContinueWith(_ => queue.CompleteAdding(), TaskScheduler.Default);
            foreach (var (call, state) in queue.GetConsumingEnumerable()) call(state);
            task.GetAwaiter().GetResult();
        }
        finally { SynchronizationContext.SetSynchronizationContext(before); }
    }

    /// <summary>Waits until something is true, and fails when it takes too long.</summary>
    public static async Task Until(Func<bool> done, double seconds = 8, [System.Runtime.CompilerServices.CallerArgumentExpression(nameof(done))] string what = "")
    {
        var until = DateTime.UtcNow.AddSeconds(seconds);
        while (!done())
        {
            Assert.True(DateTime.UtcNow < until, $"Never happened: {what}");
            await Task.Delay(5);
        }
    }

    private sealed class Loop(BlockingCollection<(SendOrPostCallback, object?)> queue) : SynchronizationContext
    {
        // What a finished test left running has nobody waiting for it.
        public override void Post(SendOrPostCallback d, object? state) { try { queue.Add((d, state)); } catch (InvalidOperationException) { } }
        public override SynchronizationContext CreateCopy() => this;
    }
}

/// <summary>Stands in for Windows: knows made-up videos.</summary>
internal sealed class FakeMedia : IMedia
{
    public Dictionary<string, MediaInfo> Files { get; } = [];
    public IReadOnlyList<double> Loud { get; set; } = [];
    public bool MakesSmaller => true;
    /// <summary>Whether it says that it can do music and fades.</summary>
    public bool Finishes { get; set; }
    /// <summary>The songs it can play, and how many seconds they last.</summary>
    public Dictionary<string, double> Songs { get; } = [];
    public Task<double?> SongAsync(string file, CancellationToken cancel = default)
    {
        Assert.False(Away(new(file)), $"{file} was opened, but it is only in the cloud");
        return Task.FromResult<double?>(Songs.TryGetValue(file, out var length) ? length : null);
    }
    public (Reel Reel, ExportSettings Settings, string Destination)? Exported { get; private set; }
    public TaskCompletionSource? Hold { get; set; }
    public Exception? Trouble { get; set; }
    /// <summary>Where a finished video goes when the file to replace is in use.</summary>
    public string? Instead { get; set; }
    /// <summary>While set, opening this file waits.</summary>
    public (string File, TaskCompletionSource Until)? Slow { get; set; }

    /// <summary>Files that are only in the cloud. Nothing but a download may touch what is in them.</summary>
    public HashSet<string> Distant { get; } = [];
    public bool Away(FileInfo file) { lock (Distant) return Distant.Contains(file.FullName); }
    /// <summary>While set, downloads get stuck half-way until it is done.</summary>
    public TaskCompletionSource? Line { get; set; }
    /// <summary>What goes wrong with every download.</summary>
    public Exception? Offline { get; set; }
    public List<string> Fetched { get; } = [];

    public async Task FetchAsync(string file, IProgress<double>? progress = null, CancellationToken cancel = default)
    {
        await Task.Yield();
        Assert.True(Away(new(file)), $"{file} was to be downloaded, but it is here");
        progress?.Report(0.5);
        if (Line is { } line) await line.Task.WaitAsync(cancel);
        cancel.ThrowIfCancellationRequested();
        if (Offline is { } trouble) throw trouble;
        lock (Distant) Distant.Remove(file);
        Fetched.Add(file);
    }

    /// <summary>A file that really exists, so that finding and copying it can be tested, filled with nothing useful.</summary>
    public string Make(string folder, string name, double duration = 60, double rate = 30, int width = 1920, int height = 1080, bool sound = true)
    {
        Directory.CreateDirectory(folder);
        var file = Path.Combine(folder, name);
        File.WriteAllBytes(file, new byte[1000 + name.Length]);
        Files[file] = new() { File = file, Frames = new(rate, duration), Duration = duration, Width = width, Height = height, HasSound = sound, Bytes = 1000 + name.Length };
        return file;
    }

    public async Task<MediaInfo> OpenAsync(string file, CancellationToken cancel = default)
    {
        await Task.Yield();
        Assert.False(Away(new(file)), $"{file} was opened, but it is only in the cloud");
        if (Slow is { } slow && slow.File == file) await slow.Until.Task.WaitAsync(cancel);
        cancel.ThrowIfCancellationRequested();
        if (Files.TryGetValue(file, out var known)) return known;
        // A safe copy of one of them.
        if (Files.Values.FirstOrDefault(f => File.Exists(file) && f.Bytes == new FileInfo(file).Length) is { } original) return original with { File = file };
        throw EditorException.NoVideo(new ClipName(file).Title);
    }

    public Task<IReadOnlyList<double>> MomentsAsync(string file, CancellationToken cancel = default) => Task.FromResult(Loud);

    /// <summary>How loud each block of every video is. Null for videos without sound.</summary>
    public Func<int, float>? Loudness { get; set; }
    public List<(string File, int First, int Blocks)> Heard { get; } = [];

    public async Task<float[][]?> LevelsAsync(string file, int first, int blocks, CancellationToken cancel = default)
    {
        Heard.Add((file, first, blocks));
        await Task.Yield();
        cancel.ThrowIfCancellationRequested();
        return Loudness is { } loud ? [.. Enumerable.Range(first, blocks).Select(b => Enumerable.Repeat(loud(b), Levels.Count).ToArray())] : null;
    }

    public async Task<string> ExportAsync(Reel reel, ExportSettings settings, string destination, IProgress<double>? progress = null, CancellationToken cancel = default)
    {
        progress?.Report(0.5);
        if (Hold is { } hold) await hold.Task.WaitAsync(cancel);
        if (Trouble is { } trouble) throw trouble;
        var file = Instead ?? destination;
        File.WriteAllText(file, "a video");
        Exported = (reel, settings, destination);
        progress?.Report(1);
        return file;
    }
}

/// <summary>Stands in for the player. Time only moves when a test moves it.</summary>
internal sealed class FakePlayer : IPlayer
{
    public event Action? Changed;
    public event Action<Exception>? Failed;
    public IReadOnlyList<Part> Parts { get; private set; } = [];
    /// <summary>Null when the parts were opened without music and fades.</summary>
    public Arrangement? Arrangement { get; private set; }
    public bool Playing { get; private set; }
    public double Time { get; set; }
    public double Rate { get; private set; }
    public double Volume { get; private set; } = 1;
    public List<double> Seeks { get; } = [];
    /// <summary>While set, jumping waits for it, like a slow disk would.</summary>
    public TaskCompletionSource? Hold { get; set; }

    /// <summary>What goes wrong with everything that is opened.</summary>
    public Exception? Trouble { get; set; }

    public Task OpenAsync(IReadOnlyList<Part> parts, double at, CancellationToken cancel)
    {
        (Parts, Time, Arrangement) = (parts, at, null);
        return Trouble is { } trouble ? Task.FromException(trouble) : Task.CompletedTask;
    }
    public Task OpenAsync(Arrangement arrangement, double at, CancellationToken cancel)
    {
        var opening = OpenAsync(arrangement.Parts, at, cancel);
        Arrangement = arrangement;
        return opening;
    }
    public void Close() { Parts = []; if (Playing) Pause(); }
    public void Play(double rate) { Rate = rate; if (Playing) return; Playing = true; Changed?.Invoke(); }
    public void Pause() { if (!Playing) return; Playing = false; Changed?.Invoke(); }
    public async Task SeekAsync(double time) { Seeks.Add(time); if (Hold is { } hold) await hold.Task; Time = time; }
    public void SetVolume(double volume) => Volume = volume;
    public void Fail(Exception e) => Failed?.Invoke(e);
}

/// <summary>An editor in a folder of its own, with everything a test needs to drive it.</summary>
internal sealed class Bench : IDisposable
{
    public string Folder { get; } = Directory.CreateTempSubdirectory("simple_video_editor-").FullName;
    public string Home => Path.Combine(Folder, "home");
    public string Footage => Path.Combine(Folder, "footage");
    public string List => Path.Combine(Home, "highlights.json");
    public FakeMedia Media { get; } = new();
    public FakePlayer Player { get; private set; } = new();
    public Editor Editor { get; private set; }

    public Bench()
    {
        Directory.CreateDirectory(Footage);
        Settings().Change(p => p with { Folder = Footage });
        Editor = Make();
    }

    public Settings Settings() => new(Path.Combine(Folder, "preferences.json"));

    private Editor Make() => new(new Store(Home), Settings(), Media, Player = new()) { RetryAfter = 20 };

    /// <summary>Closes the app and opens it again.</summary>
    public async Task<Editor> Restart()
    {
        Assert.True(await Editor.FinishAsync(TimeSpan.FromSeconds(10)));
        Editor.Dispose();
        Editor = Make();
        Editor.Start();
        return Editor;
    }

    public void Dispose()
    {
        Editor.Dispose();
        try { Directory.Delete(Folder, true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
