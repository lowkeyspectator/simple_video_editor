namespace SimpleVideoEditor.Sound;

/// <summary>
/// Sounds that are added up can get louder than a file or a sound device can hold. Cutting off the tops would crackle, so
/// what is around them is turned down instead: evenly more for 40 ms until a peak, and evenly less for as long after it.
/// All else stays exactly as it is.
/// </summary>
internal sealed class Limit
{
    private const int Behind = Resample.Rate / 25;      // frames that are held back, to see what is coming
    private const long Whole = 1L << 40;                // counted in whole numbers, because adding and taking away has to leave nothing in the end

    private readonly float[] held = new float[Behind * Resample.Channels];
    // How much has to be taken away at the highest peaks of the last 40 ms, each lower than the one before it.
    private readonly LinkedList<(long Frame, long Less)> peaks = [];
    private readonly long[] less = new long[Behind + 1];
    private long sum;                                   // of those
    private long frame;                                 // the next one to come in

    /// <summary>The same stereo sound, but never beyond 1.</summary>
    public static IEnumerable<ReadOnlyMemory<float>> Apply(IEnumerable<float[]> blocks)
    {
        var limit = new Limit();
        foreach (var block in blocks)
            if (limit.Pass(block) is { Length: > 0 } ready) yield return ready;
        // Silence pushes out what is still held back.
        if (limit.Pass(new float[Behind * Resample.Channels]) is { Length: > 0 } rest) yield return rest;
    }

    /// <summary>Takes some sound, and gives as much of what came earlier.</summary>
    private float[] Pass(float[] sound)
    {
        var frames = sound.Length / Resample.Channels;
        var ready = new float[Math.Clamp(frame + frames - Behind, 0, frames) * Resample.Channels];
        var done = 0;
        for (var i = 0; i < sound.Length; i += 2, frame++)
        {
            var peak = Math.Max(Math.Abs(sound[i]), Math.Abs(sound[i + 1]));
            if (peak > 1)
            {
                var needed = (long)Math.Ceiling((1 - 1.0 / peak) * Whole);
                while (peaks.Last is { } last && last.Value.Less <= needed) peaks.RemoveLast();
                peaks.AddLast((frame, needed));
            }
            if (peaks.First is { } first && first.Value.Frame < frame - Behind) peaks.RemoveFirst();
            // The most that any frame of the last 40 ms needs, and then the average of that over the next 40 ms.
            var most = peaks.First?.Value.Less ?? 0;
            var place = (int)(frame % less.Length);
            sum += most - less[place];
            less[place] = most;
            var slot = (int)(frame % Behind) * 2;
            if (frame >= Behind)
            {
                var level = sum == 0 ? 1 : (float)(1 - sum / (double)less.Length / Whole);
                ready[done++] = Turn(held[slot], level);
                ready[done++] = Turn(held[slot + 1], level);
            }
            (held[slot], held[slot + 1]) = (sound[i], sound[i + 1]);
        }
        return ready;

        static float Turn(float value, float level) => level == 1 ? value : Math.Clamp(value * level, -1, 1);
    }
}
