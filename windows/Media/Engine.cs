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

    public bool MakesSmaller => false;

    public Task<MediaInfo> OpenAsync(string file, CancellationToken cancel = default) => Task.Run(() => Find(file), cancel).WaitAsync(cancel);

    /// <summary>Files are looked at once, and again after they have changed.</summary>
    private Task<MediaInfo> Find(string file)
    {
        var (bytes, modified) = new FileInfo(file) is { Exists: true } now ? (now.Length, now.LastWriteTimeUtc) : default;
        lock (known)
        {
            var info = known.TryGetValue(file, out var k) && k.Bytes == bytes && k.Modified == modified && !k.Info.IsFaulted && !k.Info.IsCanceled ? k.Info
                : Task.Run(() => opener.Open(file, gpus.Fast, closing.Token));
            known[file] = (bytes, modified, info, Environment.TickCount64);
            // The index of a long video takes a few megabytes.
            if (known.Count > 64) known.Remove(known.MinBy(x => x.Value.Used).Key);
            return info;
        }
    }

    public Task<IReadOnlyList<double>> MomentsAsync(string file, CancellationToken cancel = default) => Task.Run<IReadOnlyList<double>>(async () =>
    {
        var video = await OpenAsync(file, cancel);
        return video.HasSound ? Listener.Moments(video, cancel) : [];
    }, cancel);

    public Task ExportAsync(Reel reel, ExportSettings settings, string destination, IProgress<double>? progress = null, CancellationToken cancel = default) => throw new NotImplementedException();

    /// <summary>Null when the picture can't be read.</summary>
    public async Task<Picture?> PictureAsync(PictureRequest request, CancellationToken cancel = default)
    {
        if (shelf.Find(request) is { } kept) return kept;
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
