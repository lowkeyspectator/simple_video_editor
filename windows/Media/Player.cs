namespace SimpleVideoEditor.Media;

/// <summary>
/// Plays one video, or several parts one after another as if they were one. The sound is the clock, and a thread of
/// its own finds, paints and shows the picture for each moment. The window only says what it wants, and never waits.
/// </summary>
public sealed class Player : IPlayer, IDisposable
{
#pragma warning disable CS0067
    public event Action? Changed;
    public event Action<Exception>? Failed;
    /// <summary>For the element that shows the pictures: another IDXGISwapChain1. Raised on the window's thread.</summary>
    public event Action<nint>? Screen;
#pragma warning restore CS0067

    private readonly IMedia media;

    /// <summary>Has to be made on the window's thread.</summary>
    public Player(IMedia media) => this.media = media;

    /// <summary>The newest one, or 0.</summary>
    public nint SwapChain => 0;
    public bool Playing => false;
    public double Time => 0;

    /// <summary>The size of that element in real pixels, and how many of them make one of XAML's.</summary>
    public void Fit(int width, int height, double scale) { }

    public async Task OpenAsync(IReadOnlyList<Part> parts, double at, CancellationToken cancel)
    {
        foreach (var part in parts) await media.OpenAsync(part.File, cancel);
    }

    public void Close() { }
    public void Play(double rate) { }
    public void Pause() { }
    public Task SeekAsync(double time) => Task.CompletedTask;
    public void SetVolume(double volume) { }
    public void Dispose() { }
}
