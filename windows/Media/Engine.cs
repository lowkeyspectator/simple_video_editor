namespace SimpleVideoEditor.Media;

/// <summary>A still picture from a video.</summary>
/// <param name="Time">In the video's own time.</param>
/// <param name="Width">The longest side it may have.</param>
/// <param name="Tolerance">How far from that time it may be. Zero is exact, and slower.</param>
/// <param name="Modified">When the file last changed, so an old picture isn't shown for a new file.</param>
public readonly record struct PictureRequest(string File, double Time, int Width, double Tolerance = 1, DateTime Modified = default);

/// <summary>A decoded picture, upright: blue, green, red and alpha, row after row without gaps.</summary>
public sealed record Picture(int Width, int Height, byte[] Pixels);

/// <summary>Reads and writes video files with Media Foundation.</summary>
public sealed class Engine : IMedia, IDisposable
{
    /// <summary>Something went wrong that nobody has to be told about, but that is worth writing down. Comes from any thread.</summary>
    public static event Action<Exception>? Noticed;
    internal static void Notice(Exception what) => Noticed?.Invoke(what);

    private readonly Opener opener;
    private readonly Gpus gpus = new();
    private readonly Stills stills;
    private readonly Shelf shelf = new(48_000_000);
    private readonly Dictionary<string, (long Bytes, DateTime Modified, Task<MediaInfo> Info, long Used)> known = [];
    private readonly CancellationTokenSource closing = new();

    /// <param name="cache">For copies of videos that Windows can't follow. Leave it out for the usual place.</param>
    public Engine(string? cache = null)
    {
        opener = new(cache ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "simple_video_editor", "Cache"));
        stills = new(gpus);
        Task.Run(opener.Clean);
    }

    private readonly Lazy<bool> smaller = new(() => Mf.Has(Windows.Win32.PInvoke.MFT_CATEGORY_VIDEO_ENCODER, Windows.Win32.PInvoke.MFVideoFormat_HEVC, input: false));
    public bool MakesSmaller => smaller.Value;
    public bool Finishes => true;

    public Task<MediaInfo> OpenAsync(string file, CancellationToken cancel = default) => Task.Run(() => Find(file), cancel).WaitAsync(cancel);

    /// <summary>Files are looked at once, and again after they have changed.</summary>
    private Task<MediaInfo> Find(string file)
    {
        var now = new FileInfo(file);
        // Reading anything in it would download all of it, without a word about it.
        if (Away(now)) throw EditorException.Away(new ClipName(file).Title);
        var (bytes, modified) = now.Exists ? (now.Length, now.LastWriteTimeUtc) : default;
        lock (known)
        {
            var info = known.TryGetValue(file, out var k) && k.Bytes == bytes && k.Modified == modified && !k.Info.IsFaulted && !k.Info.IsCanceled ? k.Info
                : Task.Run(() => opener.Open(file, gpus, closing.Token));
            known[file] = (bytes, modified, info, Environment.TickCount64);
            // The index of a long video takes a few megabytes.
            if (known.Count > 64) known.Remove(known.MinBy(x => x.Value.Used).Key);
            return info;
        }
    }

    // Downloaded, although Windows still says that they are only in the cloud. Some systems never tell the difference.
    private readonly HashSet<(string File, long Bytes, DateTime Modified)> here = [];
    private static (string, long, DateTime) Version(FileInfo file) => (file.FullName, file.Length, file.LastWriteTimeUtc);

    public bool Away(FileInfo file)
    {
        if (Cloud.Away(file)) lock (here) return !here.Contains(Version(file));
        // What Windows says about this one is true, so it counts again if the file is taken off the disk later.
        if (file.Exists) lock (here) here.Remove(Version(file));
        return false;
    }

    public Task FetchAsync(string file, IProgress<double>? progress = null, CancellationToken cancel = default) => Task.Factory.StartNew(() =>
    {
        using var awake = new Awake("Downloading a video");
        Cloud.Fetch(file, progress, cancel);
        // Windows may need a moment to notice.
        for (var left = 40; left > 0 && Cloud.Away(new(file)); left--) Thread.Sleep(25);
        if (new FileInfo(file) is var now && Cloud.Away(now)) lock (here) here.Add(Version(now));
    }, cancel, TaskCreationOptions.LongRunning, TaskScheduler.Default).WaitAsync(cancel);

    /// <summary>How many seconds a video in the library lasts. Null when it can't be played, and for a video in the cloud when Windows doesn't know. It is never downloaded for this.</summary>
    public async Task<double?> LengthAsync(string file, CancellationToken cancel = default)
    {
        if (await Known(file, f => Shell.Length(f), cancel).ConfigureAwait(false) is (true, var length)) return length;
        try { return (await OpenAsync(file, cancel).ConfigureAwait(false)).Duration; }
        catch (EditorException) { return null; }
    }

    // The cloud's own program may have to fetch what Windows shows, and that can take a while.
    private readonly SemaphoreSlim asking = new(4);

    /// <summary>What Windows itself knows about a video that is only in the cloud.</summary>
    private async Task<(bool Away, T? Answer)> Known<T>(string file, Func<string, T?> ask, CancellationToken cancel)
    {
        if (!await Task.Run(() => Away(new(file)), cancel).ConfigureAwait(false)) return default;
        await asking.WaitAsync(cancel).ConfigureAwait(false);
        var answer = Task.Run(() => { try { return ask(file); } finally { asking.Release(); } }, CancellationToken.None);
        return (true, await answer.WaitAsync(cancel).ConfigureAwait(false));
    }

    public Task<IReadOnlyList<double>> MomentsAsync(string file, CancellationToken cancel = default) => Task.Run<IReadOnlyList<double>>(async () =>
    {
        var video = await OpenAsync(file, cancel);
        return video.HasSound ? Listener.Moments(video, cancel) : [];
    }, cancel);

    public Task<float[][]?> LevelsAsync(string file, int first, int blocks, CancellationToken cancel = default) => Task.Run<float[][]?>(async () =>
    {
        var video = await OpenAsync(file, cancel);
        if (!video.HasSound) return null;
        using var sound = Sounds.Open(video);
        return Levels.Read(sound, first, blocks, cancel);
    }, cancel);

    public Task<double?> SongAsync(string file, CancellationToken cancel = default) => Task.Run(() => Songs.Length(file), cancel).WaitAsync(cancel);

    private volatile Chip chip;
    /// <summary>What the graphics chip does for the export that runs now. That changes when a driver lets us down and another chip or the processor takes over. May be read from any thread.</summary>
    public Chip Chip => chip;

    public Task<string> ExportAsync(Reel reel, ExportSettings settings, string destination, IProgress<double>? progress = null, CancellationToken cancel = default) => Task.Factory.StartNew(() =>
    {
        var files = reel.Pieces.Select(p => p.Source).DistinctBy(s => s.File).ToDictionary(s => s.File);
        using var patches = new Scraps();
        try
        {
            var remaker = new Remaker(f => files[f], patches.Folder) { Uses = Uses };
            return new Exporter(reel, settings, remaker.Make, progress, cancel) { Uses = Uses }.Run(destination);
        }
        finally { chip = Chip.Unused; }

        void Uses(Chip now) => chip = now;
    }, cancel, TaskCreationOptions.LongRunning, TaskScheduler.Default);

    /// <summary>Null when the picture can't be read. A video that is only in the cloud isn't downloaded for it: it gets the picture that Windows shows, whatever moment that is from, or none.</summary>
    public async Task<Picture?> PictureAsync(PictureRequest request, CancellationToken cancel = default)
    {
        if (shelf.Find(request) is { } kept) return kept;
        if (await Known(request.File, f => Shell.Picture(f, request.Width), cancel).ConfigureAwait(false) is (true, var shown)) return shown;
        try
        {
            var video = await OpenAsync(request.File, cancel).ConfigureAwait(false);
            var picture = await stills.Get(video, request, cancel).ConfigureAwait(false);
            if (picture is not null) shelf.Keep(request, picture);
            return picture;
        }
        catch (EditorException) { return null; }
    }

    public void Dispose()
    {
        closing.Cancel();
        stills.Dispose();
    }
}

/// <summary>A folder for files that are only needed for a moment.</summary>
internal sealed class Scraps : IDisposable
{
    public string Folder { get; } = Path.Combine(Path.GetTempPath(), "simple_video_editor-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        // Encoders can need a moment to let go of their files.
        for (var left = 10; left > 0 && Directory.Exists(Folder); left--)
        {
            try { Directory.Delete(Folder, recursive: true); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Thread.Sleep(100); }
        }
    }
}
