using SimpleVideoEditor.Sound;

namespace SimpleVideoEditor.Media;

/// <summary>Listens to a whole video for its loud moments.</summary>
internal static class Listener
{
    /// <summary>How many levels each part of a video has that is listened to in one go: a minute of them.</summary>
    private const int Part = 240;

    public static List<double> Moments(MediaInfo video, CancellationToken cancel) => Loudness.Peaks(Levels(video, cancel), Loudness.Step);

    /// <summary>How loud each quarter of a second is.</summary>
    internal static IReadOnlyList<float> Levels(MediaInfo video, CancellationToken cancel)
    {
        using var sound = Sounds.Open(video);
        if (sound is not AacReader || Sounds.PacketsOf(video.Playable) is not { } packets) return Listen(sound, 0, int.MaxValue, cancel);
        // Several minutes at once, each on a core of its own.
        var levels = new float[(int)(packets.At(packets.Count) * sound.Rate / Loudness.Samples(sound.Rate))];
        Array.Fill(levels, Loudness.Silence);
        var turn = new Lock();
        var last = -1;
        var workers = Enumerable.Range(0, Math.Min(Math.Min(Environment.ProcessorCount, 8), (levels.Length + Part - 1) / Part)).Select(_ => Task.Factory.StartNew(() =>
        {
            // Playing and everything on screen comes first.
            Thread.CurrentThread.Priority = ThreadPriority.BelowNormal;
            using var own = new AacReader(video.Playable, packets);
            while (Interlocked.Increment(ref last) * Part is var from && from < levels.Length)
            {
                var to = Math.Min(levels.Length, from + Part);
                own.Seek(Start(from, own.Rate), Start(to, own.Rate), turn);
                foreach (var (i, level) in Listen(own, from, to, cancel).Take(to - from).Index()) levels[from + i] = level;
            }
        }, cancel, TaskCreationOptions.LongRunning, TaskScheduler.Default)).ToArray();
        Task.WhenAll(workers).GetAwaiter().GetResult();
        return levels;

        static double Start(int level, int rate) => (double)level * Loudness.Samples(rate) / rate;
    }

    /// <param name="sound">Continues at or a little before the first one.</param>
    /// <param name="from">The first level that is wanted, counted from the beginning of the video.</param>
    /// <param name="to">The first one that isn't wanted any more. A few of them may come along.</param>
    internal static IReadOnlyList<float> Listen(ISoundSource sound, int from, int to, CancellationToken cancel)
    {
        var loudness = new Loudness(sound.Rate, sound.Channels);
        var quiet = new float[sound.Rate / 10 * sound.Channels];
        // Samples of each channel, counted from the beginning of the video.
        long begin = (long)from * Loudness.Samples(sound.Rate), heard = begin;
        while (loudness.Levels.Count < to - from && sound.Read() is var (at, samples))
        {
            cancel.ThrowIfCancellationRequested();
            var place = (long)Math.Round(at * sound.Rate);
            // What comes before the beginning doesn't belong to the video, and what comes before this part belongs to another one.
            samples = samples[((int)Math.Clamp(begin - place, 0, samples.Length / sound.Channels) * sound.Channels)..];
            // Sound can begin late or have holes. What comes after must not move forward because of them. Some files round their times a little.
            while (place - heard > sound.Rate / 500 && loudness.Levels.Count < to - from)
            {
                var missing = (int)Math.Min(place - heard, quiet.Length / sound.Channels);
                loudness.Add(quiet.AsSpan(0, missing * sound.Channels));
                heard += missing;
            }
            loudness.Add(samples.Span);
            heard += samples.Length / sound.Channels;
        }
        return loudness.Levels;
    }
}
