using SimpleVideoEditor.Mp4;

namespace SimpleVideoEditor;

/// <summary>What the editor needs to know about a video file.</summary>
public sealed record MediaInfo
{
    public required string File { get; init; }
    public required FrameClock Frames { get; init; }
    public double Duration { get; init; }
    /// <summary>Size on screen, turned upright and with square pixels.</summary>
    public int Width { get; init; }
    public int Height { get; init; }
    public bool HasSound { get; init; }
    public long Bytes { get; init; }
    /// <summary>
    /// The file to hand to Windows. The same as File, except for videos whose timeline Windows can't follow: those get
    /// a private copy with the same pictures at the same times.
    /// </summary>
    public string Playable { get => field ?? File; init; }
    /// <summary>
    /// Added to a time in the video, these give Windows' own time for its picture and its sound. Some versions of
    /// Windows ignore the timeline stored in the file and count from the first picture in it.
    /// </summary>
    public double Lead { get; init; }
    public double SoundLead { get; init; }

    /// <summary>The file's index, for MP4 and MOV. Other kinds can be played and converted, but not copied piece by piece.</summary>
    public Movie? Movie { get; init; }

    public bool Upright => Height > Width;
    /// <summary>Bytes for a second of picture and sound together.</summary>
    public double Flow => Duration > 0 ? Bytes / Duration : 0;

    /// <summary>Everything that can be told from the index alone, without asking Windows.</summary>
    public static MediaInfo? From(Movie movie)
    {
        if (movie.Video is not { } video || movie.Duration <= 0) return null;
        var (width, height) = video.Shown;
        var (times, keys) = video.ShownTimes();
        return new()
        {
            File = movie.Path, Movie = movie, Bytes = movie.Bytes, Duration = movie.Duration,
            Width = width, Height = height, HasSound = movie.Sound is not null,
            Frames = new(times, movie.Duration, keys),
        };
    }
}

/// <summary>
/// Knows when every picture of a video appears, so cuts and steps land on whole frames even when a phone
/// recorded at an uneven rate.
/// </summary>
public sealed class FrameClock
{
    private readonly double[]? times;
    private readonly double[] keys;
    public double End { get; }
    /// <summary>Pictures a second, on average.</summary>
    public double Rate { get; }

    /// <param name="times">When each picture appears, in order.</param>
    /// <param name="keys">Those of them that can be shown without decoding others first.</param>
    public FrameClock(double[] times, double end, double[]? keys = null)
    {
        this.times = times.Length > 0 ? times : null;
        this.keys = keys ?? [];
        End = end;
        Rate = times.Length > 1 && times[^1] > times[0] ? (times.Length - 1) / (times[^1] - times[0]) : 30;
    }

    /// <summary>For files whose frame times aren't known: evenly spaced.</summary>
    public FrameClock(double rate, double end)
    {
        keys = [];
        End = end;
        Rate = double.IsFinite(rate) && rate > 0 ? rate : 30;
    }

    public int Count => times?.Length ?? Math.Max(1, (int)Math.Ceiling(End * Rate - 0.01));

    /// <summary>When picture i appears.</summary>
    public double At(int i)
    {
        i = Math.Clamp(i, 0, Count - 1);
        return times is null ? i / Rate : times[i];
    }

    /// <summary>The picture on screen at a time. Times a hair early still count, so rounding never shows the one before.</summary>
    public int Index(double time)
    {
        time += Math.Min(0.25 / Rate, 0.002);
        if (times is null) return Math.Clamp((int)Math.Floor(time * Rate), 0, Count - 1);
        var i = Array.BinarySearch(times, time);
        return Math.Max(0, i >= 0 ? i : ~i - 1);
    }

    /// <summary>The nearest moment a picture begins, or the very end.</summary>
    public double Snap(double time)
    {
        if (time <= 0) return 0;
        var i = Index(time);
        double before = At(i), after = i + 1 < Count ? At(i + 1) : End;
        // The first picture can appear a little late; the video still starts at zero.
        if (i == 0 && time < before) return time < before / 2 ? 0 : before;
        return time - before <= after - time ? before : after;
    }

    public double Step(double time, int frames) => At(Index(time) + frames);

    /// <summary>The last time that still shows a picture.</summary>
    public double Last => At(Count - 1);

    /// <summary>A picture that decodes at once, if there is one close enough. Makes dragging along hours of video smooth.</summary>
    public double? Key(double time, double slack)
    {
        if (keys.Length == 0) return null;
        var i = Array.BinarySearch(keys, time);
        if (i >= 0) return time;
        i = ~i;
        double? best = null;
        if (i < keys.Length && keys[i] - time <= slack) best = keys[i];
        if (i > 0 && time - keys[i - 1] <= slack && (best is null || time - keys[i - 1] < best - time)) best = keys[i - 1];
        return best;
    }
}

/// <summary>A range of a file as it should be played: its speed and volume included.</summary>
public readonly record struct Part(string File, double Start, double End, double Pace = 1, double Volume = 1)
{
    public double Duration => (End - Start) / Pace;
}

/// <summary>Reads and writes video files. Windows does the work; tests stand in for it.</summary>
public interface IMedia
{
    /// <summary>Throws an <see cref="EditorException"/> when the file can't be played here.</summary>
    Task<MediaInfo> OpenAsync(string file, CancellationToken cancel = default);

    /// <summary>Loud moments in the sound, in seconds.</summary>
    Task<IReadOnlyList<double>> MomentsAsync(string file, CancellationToken cancel = default);

    /// <summary>Writes the finished video. The file at the destination is only replaced once the new one is complete and checked.</summary>
    Task ExportAsync(Reel reel, ExportSettings settings, string destination, IProgress<double>? progress = null, CancellationToken cancel = default);

    /// <summary>Whether this PC can make HEVC video, which is smaller.</summary>
    bool MakesSmaller { get; }
}

/// <summary>Shows one video, or several ranges one after another as if they were one.</summary>
public interface IPlayer
{
    /// <summary>Playing began or stopped, whoever caused it.</summary>
    event Action? Changed;
    /// <summary>The video couldn't be played after all. The message is ready to show.</summary>
    event Action<Exception>? Failed;

    bool Playing { get; }
    /// <summary>Seconds into what is open, as the person sees them: after each part's own speed.</summary>
    double Time { get; }

    /// <summary>Opens and shows the picture at a time. Play and Pause may be called before it is ready; the last one counts.</summary>
    Task OpenAsync(IReadOnlyList<Part> parts, double at, CancellationToken cancel);
    void Close();
    void Play(double rate);
    void Pause();
    /// <summary>Finishes when the picture is on screen.</summary>
    Task SeekAsync(double time);
    /// <summary>Changes the volume of the one part that is open.</summary>
    void SetVolume(double volume);
}
