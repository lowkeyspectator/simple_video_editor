#if DRIVE
namespace SimpleVideoEditor.Views;

/// <summary>The engine, but with music and fades switched on. The tour uses their controls before the player can do its part. Not in the finished app.</summary>
internal sealed class Finishing(IMedia engine) : IMedia
{
    public bool Finishes => true;
    public bool MakesSmaller => engine.MakesSmaller;
    public Task<MediaInfo> OpenAsync(string file, CancellationToken cancel) => engine.OpenAsync(file, cancel);
    public Task<IReadOnlyList<double>> MomentsAsync(string file, CancellationToken cancel) => engine.MomentsAsync(file, cancel);
    public Task<float[][]?> LevelsAsync(string file, int first, int blocks, CancellationToken cancel) => engine.LevelsAsync(file, first, blocks, cancel);
    public Task<string> ExportAsync(Reel reel, ExportSettings settings, string destination, IProgress<double>? progress, CancellationToken cancel) => engine.ExportAsync(reel, settings, destination, progress, cancel);
    public Task<double?> SongAsync(string file, CancellationToken cancel) => engine.SongAsync(file, cancel);
}
#endif
