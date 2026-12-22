namespace SimpleVideoEditor.Media;

/// <summary>
/// Something that plays 48 kHz stereo sound. Only one thread uses it, and everything may throw once the device is gone.
/// </summary>
internal interface ISpeaker : IDisposable
{
    /// <summary>Set whenever it has played a little and has room for more.</summary>
    WaitHandle Hungry { get; }
    /// <summary>Frames it has been given and hasn't begun to play yet.</summary>
    int Waiting { get; }
    /// <summary>It has room for a fifth of a second.</summary>
    void Give(ReadOnlySpan<float> sound);
    void Start();
    /// <summary>Silent at once. It forgets what it still has, and counts from zero again.</summary>
    void Stop();
    /// <summary>How many seconds of its sound could be heard at a moment just now, in ticks of Stopwatch.</summary>
    (double Seconds, long Moment) Heard { get; }
    /// <summary>Windows plays sound on another device by now.</summary>
    bool Outdated { get; }
}

/// <summary>The device that Windows plays sound on. Still to come: for now there is none.</summary>
internal static class Speaker
{
    public static ISpeaker? Open() => null;
    public static IDisposable? Hurry() => null;
}
