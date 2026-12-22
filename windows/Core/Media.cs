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
    /// <summary>The kind of sound in the file that this PC can't play, such as Dolby Digital. Null when it can, or when there is none.</summary>
    public string? Unheard { get; init; }
    /// <summary>Its colours are brighter and richer than usual. Only Original keeps them; every other export makes them ordinary.</summary>
    public bool Hdr { get; init; }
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
    /// <summary>Its pictures are read with another index in front of the file, and <see cref="Lead"/> belongs to that.</summary>
    public bool Reindexed { get; init; }
    /// <summary>Until when the file is sure to have sound. 0 when its index doesn't tell.</summary>
    public double SoundEnd => Movie?.Sound is { } sound && (sound.Timeline.Length == 1 || Playable != File) ? sound.Duration : 0;

    /// <summary>
    /// What the file's index says, for MP4 and MOV. Other kinds can be played and converted, but not copied piece by
    /// piece. Without most of the samples, because these are kept for many videos at once.
    /// </summary>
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
            File = movie.Path, Movie = movie.Light(keys), Bytes = movie.Bytes, Duration = movie.Duration,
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
    // Null when the pictures are evenly spaced. Three hours of video have more than half a million of them.
    private readonly double[]? times;
    private readonly double first;
    private readonly double[] keys = [];
    public double End { get; }
    /// <summary>Pictures a second, on average.</summary>
    public double Rate { get; }
    /// <summary>Pictures a second, but for the ones a recorder dropped or held.</summary>
    public double Usual { get; }
    public int Count { get; }

    /// <param name="times">When each picture appears, in order.</param>
    /// <param name="keys">Those of them that can be shown without decoding others first.</param>
    public FrameClock(double[] times, double end, double[]? keys = null) : this(times.Length > 1 && times[^1] > times[0] ? (times.Length - 1) / (times[^1] - times[0]) : 30, end)
    {
        this.keys = keys ?? [];
        if (times.Length == 0) return;
        Count = times.Length;
        first = times[0];
        for (var i = 0; i < times.Length; i++)
            if (Math.Abs(times[i] - first - i / Rate) > 1e-5) { this.times = times; Usual = Often(times) ?? Rate; break; }
    }

    /// <summary>For files whose frame times aren't known: evenly spaced.</summary>
    public FrameClock(double rate, double end)
    {
        End = end;
        Usual = Rate = double.IsFinite(rate) && rate > 0 ? rate : 30;
        Count = Math.Max(1, (int)Math.Ceiling(End * Rate - 0.01));
    }

    /// <summary>The rate that most pictures keep to, when it is one that recorders use.</summary>
    private static double? Often(double[] times)
    {
        var gaps = new double[Math.Min(times.Length - 1, 20_000)];
        for (var i = 0; i < gaps.Length; i++) gaps[i] = times[i + 1] - times[i];
        if (gaps.Length == 0) return null;
        Array.Sort(gaps);
        // Some files round every time to a thousandth of a second, so one distance alone doesn't tell.
        var middle = gaps[gaps.Length / 2];
        var near = gaps.Where(g => Math.Abs(g - middle) < Math.Max(0.0011, middle * 0.05)).ToList();
        if (near.Count < gaps.Length * 0.6) return null;
        double rate = near.Count / near.Sum();
        double[] common = [24000 / 1001.0, 24, 25, 30000 / 1001.0, 30, 48, 50, 60000 / 1001.0, 60, 90, 100, 120000 / 1001.0, 120, 144, 165, 240];
        var best = common.MinBy(c => Math.Abs(c - rate));
        return Math.Abs(best - rate) < best * 0.004 ? best : null;
    }

    /// <summary>When picture i appears.</summary>
    public double At(int i)
    {
        i = Math.Clamp(i, 0, Count - 1);
        return times is null ? first + i / Rate : times[i];
    }

    /// <summary>The picture on screen at a time. Times a hair early still count, so rounding never shows the one before.</summary>
    public int Index(double time)
    {
        time += Math.Min(0.25 / Rate, 0.002);
        if (times is null) return Math.Clamp((int)Math.Floor((time - first) * Rate), 0, Count - 1);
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
    /// <summary>Throws an <see cref="EditorException"/> when the file can't be played here, or is still in the cloud.</summary>
    Task<MediaInfo> OpenAsync(string file, CancellationToken cancel = default);

    /// <summary>Whether a file, or a part of it, is only in the cloud: OneDrive and others show such files in a folder, and download them when somebody reads them.</summary>
    bool Away(FileInfo file) => false;

    /// <summary>Downloads such a file, and comes back when all of it is here.</summary>
    /// <param name="progress">From 0 to 1. Some clouds don't say anything until the end.</param>
    Task FetchAsync(string file, IProgress<double>? progress = null, CancellationToken cancel = default) => Task.CompletedTask;

    /// <summary>Loud moments in the sound, in seconds.</summary>
    Task<IReadOnlyList<double>> MomentsAsync(string file, CancellationToken cancel = default);

    /// <summary>How loud some blocks of a video are, as <see cref="Levels.Read"/> gives it. Null when it has no sound.</summary>
    Task<float[][]?> LevelsAsync(string file, int first, int blocks, CancellationToken cancel = default) => Task.FromResult<float[][]?>(null);

    /// <summary>Writes the finished video. The file at the destination is only replaced once the new one is complete and checked.</summary>
    /// <returns>Where it is. When another app has the old file open, that is a new one next to it.</returns>
    Task<string> ExportAsync(Reel reel, ExportSettings settings, string destination, IProgress<double>? progress = null, CancellationToken cancel = default);

    /// <summary>Whether this PC can make HEVC video, which is smaller.</summary>
    bool MakesSmaller { get; }

    /// <summary>Whether the player and the export can do music and fades. While they can't, <see cref="Reel.Arrangement"/> never has any.</summary>
    bool Finishes => false;

    /// <summary>How many seconds a sound file lasts. Null when it can't be played here.</summary>
    Task<double?> SongAsync(string file, CancellationToken cancel = default) => Task.FromResult<double?>(null);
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
    /// <summary>The same with music and fades, which it only gets when <see cref="IMedia.Finishes"/> says so.</summary>
    Task OpenAsync(Arrangement arrangement, double at, CancellationToken cancel) => OpenAsync(arrangement.Parts, at, cancel);
    void Close();
    void Play(double rate);
    void Pause();
    /// <summary>Finishes when the picture is on screen.</summary>
    Task SeekAsync(double time);
    /// <summary>Changes the volume of the one part that is open.</summary>
    void SetVolume(double volume);
}
