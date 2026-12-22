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
    public bool MakesSmaller => false;
    public Task<MediaInfo> OpenAsync(string file, CancellationToken cancel = default) => throw new NotImplementedException();
    public Task<IReadOnlyList<double>> MomentsAsync(string file, CancellationToken cancel = default) => throw new NotImplementedException();
    public Task ExportAsync(Reel reel, ExportSettings settings, string destination, IProgress<double>? progress = null, CancellationToken cancel = default) => throw new NotImplementedException();
    /// <summary>Null when the picture can't be read.</summary>
    public Task<Picture?> PictureAsync(PictureRequest request, CancellationToken cancel = default) => throw new NotImplementedException();
    public void Dispose() { }
}
