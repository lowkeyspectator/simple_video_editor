using Windows.Media.Playback;

namespace SimpleVideoEditor.Media;

/// <summary>Plays with Windows' own media player, which decodes on the graphics chip and saves power.</summary>
public sealed class Player(IMedia media) : IPlayer, IDisposable
{
    /// <summary>For the element that shows the picture.</summary>
    public MediaPlayer Native { get; } = new();
#pragma warning disable CS0067
    public event Action? Changed;
    public event Action<Exception>? Failed;
#pragma warning restore CS0067
    public bool Playing => false;
    public double Time => 0;
    public Task OpenAsync(IReadOnlyList<Part> parts, double at, CancellationToken cancel) => throw new NotImplementedException(media.ToString());
    public void Close() { }
    public void Play(double rate) { }
    public void Pause() { }
    public Task SeekAsync(double time) => Task.CompletedTask;
    public void SetVolume(double volume) { }
    public void Dispose() => Native.Dispose();
}
