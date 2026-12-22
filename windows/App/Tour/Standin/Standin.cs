using System.Runtime.InteropServices.WindowsRuntime;
using SimpleVideoEditor.Mp4;
using Windows.Graphics.Imaging;
using Windows.Media.Core;
using Windows.Media.Editing;
using Windows.Media.Playback;
using Windows.Storage;

namespace SimpleVideoEditor.Media;

public readonly record struct PictureRequest(string File, double Time, int Width, double Tolerance = 1, DateTime Modified = default);
public sealed record Picture(int Width, int Height, byte[] Pixels);

public sealed class Engine : IMedia, IDisposable
{
    private readonly SemaphoreSlim turn = new(2);
    public bool MakesSmaller => true;
    public Task<MediaInfo> OpenAsync(string file, CancellationToken cancel = default) => Task.Run(() => MediaInfo.From(Movie.Read(file)) ?? throw EditorException.NoVideo(Path.GetFileName(file)));
    public async Task<IReadOnlyList<double>> MomentsAsync(string file, CancellationToken cancel = default) { await Task.Delay(1500, cancel); return [18, 47, 80]; }

    public Task<float[][]?> LevelsAsync(string file, int first, int blocks, CancellationToken cancel = default) =>
        Task.FromResult<float[][]?>([.. Enumerable.Range(first, blocks).Select(b => Enumerable.Range(0, Levels.Count).Select(i => Loud(b * Levels.Seconds + i / (double)Levels.Rate)).ToArray())]);
    private static float Loud(double t) => (float)Math.Min(1, 0.03 + 0.09 * Math.Abs(Math.Sin(t * 11) * Math.Sin(t * 1.3)) + new[] { 18, 47, 80 }.Sum(c => 0.7 * Math.Exp(-Math.Pow(t - c - 1.2, 2) / 1.5) * (0.7 + 0.3 * Math.Sin(t * 37))));

    public async Task ExportAsync(Reel reel, ExportSettings settings, string destination, IProgress<double>? progress = null, CancellationToken cancel = default)
    {
        for (var i = 0; i <= 40; i++) { progress?.Report(i / 40.0); await Task.Delay(100, cancel); }
        File.Copy(reel.Pieces[0].Source.File, destination, true);
    }

    public async Task<Picture?> PictureAsync(PictureRequest r, CancellationToken cancel = default)
    {
        await turn.WaitAsync(cancel);
        try
        {
            var info = await OpenAsync(r.File, cancel);
            var composition = new MediaComposition();
            composition.Clips.Add(await MediaClip.CreateFromFileAsync(await StorageFile.GetFileFromPathAsync(r.File)));
            var height = info.Upright ? r.Width : r.Width * info.Height / info.Width;
            var stream = await composition.GetThumbnailAsync(TimeSpan.FromSeconds(r.Time), info.Upright ? r.Width * info.Width / info.Height : r.Width, height, VideoFramePrecision.NearestFrame);
            var decoder = await BitmapDecoder.CreateAsync(stream);
            var pixels = await decoder.GetPixelDataAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore, new(), ExifOrientationMode.IgnoreExifOrientation, ColorManagementMode.DoNotColorManage);
            return new((int)decoder.PixelWidth, (int)decoder.PixelHeight, pixels.DetachPixelData());
        }
        catch (Exception e) when (e is not OperationCanceledException) { return null; }
        finally { turn.Release(); }
    }

    public void Dispose() { }
}

public sealed class Player : IPlayer, IDisposable
{
    public MediaPlayer Native { get; } = new() { AutoPlay = false };
    private readonly SynchronizationContext ui = SynchronizationContext.Current!;
    private IReadOnlyList<Part> parts = [];
    private int part;
    private TaskCompletionSource? ready;
    public event Action? Changed;
    public event Action<Exception>? Failed;
    public bool Playing { get; private set; }

    public Player(IMedia media)
    {
        Native.PlaybackSession.PlaybackStateChanged += (s, _) => ui.Post(_ => { var now = s.PlaybackState == MediaPlaybackState.Playing; if (now != Playing) { Playing = now; Changed?.Invoke(); } }, null);
        Native.PlaybackSession.SeekCompleted += (_, _) => ui.Post(_ => ready?.TrySetResult(), null);
        Native.MediaOpened += (_, _) => ui.Post(_ => ready?.TrySetResult(), null);
        Native.MediaFailed += (_, e) => ui.Post(_ => { ready?.TrySetResult(); Failed?.Invoke(new EditorException(e.ErrorMessage)); }, null);
    }

    private double Before => parts.Take(part).Sum(p => p.Duration);
    public double Time => parts.Count == 0 ? 0 : Before + (Native.PlaybackSession.Position.TotalSeconds - parts[part].Start) / parts[part].Pace;

    public async Task OpenAsync(IReadOnlyList<Part> list, double at, CancellationToken cancel)
    {
        (parts, part) = (list, 0);
        ready = new();
        Native.Source = MediaSource.CreateFromUri(new(list[0].File));
        await ready.Task;
        await SeekAsync(at);
    }

    public void Close() { parts = []; Native.Source = null; }
    public void Play(double rate) { Native.Play(); Native.PlaybackSession.PlaybackRate = rate; }
    public void Pause() => Native.Pause();

    public async Task SeekAsync(double time)
    {
        if (parts.Count == 0) return;
        ready = new();
        Native.PlaybackSession.Position = TimeSpan.FromSeconds(parts[part].Start + (time - Before) * parts[part].Pace);
        await Task.WhenAny(ready.Task, Task.Delay(1000));
    }

    public void SetVolume(double volume) => Native.Volume = volume;
    public void Dispose() => Native.Dispose();
}
