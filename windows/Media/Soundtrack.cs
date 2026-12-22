using System.Diagnostics;

namespace SimpleVideoEditor.Media;

/// <summary>The sound of what is open, and the clock that its pictures follow. For now only the clock: nothing can be heard yet.</summary>
internal sealed class Soundtrack : IDisposable
{
    private readonly Lock gate = new();
    private double from, rate, end;
    private long began;

    public bool Running { get; private set; }
    /// <summary>Multiplies what the parts say, at once.</summary>
    public double Volume { get; set; } = 1;

    /// <summary>Returns at once. The clock stands at the first moment until it can be heard.</summary>
    /// <param name="from">In seconds of the programme, which is every part at its own pace.</param>
    public void Play(IReadOnlyList<Part> parts, Func<string, MediaInfo> find, double from, double rate)
    {
        lock (gate) (this.from, this.rate, end, began, Running) = (from, rate, parts.Sum(p => p.Duration), Stopwatch.GetTimestamp(), true);
    }

    public void Stop()
    {
        lock (gate) (from, Running) = (At(Stopwatch.GetTimestamp()), false);
    }

    /// <summary>What can be heard at a moment, past or future, in seconds of the programme.</summary>
    /// <param name="ticks">As Stopwatch counts them.</param>
    public double At(long ticks)
    {
        lock (gate) return Running ? Math.Min(end, from + Math.Max(0, Stopwatch.GetElapsedTime(began, ticks).TotalSeconds) * rate) : from;
    }

    public void Dispose() => Stop();
}
