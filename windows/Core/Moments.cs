namespace SimpleVideoEditor;

/// <summary>Finds where the sound rises well above what is normal around it: a cheer, a laugh, a shot.</summary>
public sealed class Loudness(int sampleRate, int channels)
{
    /// <summary>Seconds of sound behind each level.</summary>
    public const double Step = 0.25;
    /// <summary>The level of no sound at all, in dB.</summary>
    public const float Silence = -80;
    /// <summary>How many samples of each channel make one level.</summary>
    public static int Samples(int sampleRate) => Math.Max(1, (int)(sampleRate * Step));

    private readonly int window = Samples(sampleRate);
    private readonly List<float> levels = [];
    private double power;
    private int count;

    public IReadOnlyList<float> Levels => levels;

    /// <summary>Takes interleaved sound in the order it plays.</summary>
    public void Add(ReadOnlySpan<float> samples)
    {
        for (var i = 0; i + channels <= samples.Length; i += channels)
        {
            var mono = 0f;
            for (var c = 0; c < channels; c++) mono += samples[i + c];
            mono /= channels;
            power += mono * mono;
            if (++count < window) continue;
            levels.Add(10 * MathF.Log10((float)Math.Max(power / window, 1e-8)));
            power = 0;
            count = 0;
        }
    }

    public List<double> Moments() => Peaks(levels, Step);

    /// <summary>Louder than the surrounding minute and a half by at least 5 dB, spaced out, and only the best of them.</summary>
    public static List<double> Peaks(IReadOnlyList<float> levels, double step)
    {
        if (levels.Count <= 8) return [];
        var n = levels.Count;
        var smooth = new float[n];
        for (var i = 0; i < n; i++)
        {
            int from = Math.Max(0, i - 1), to = Math.Min(n - 1, i + 2);
            var sum = 0f;
            for (var k = from; k <= to; k++) sum += levels[k];
            smooth[i] = sum / (to - from + 1);
        }
        // The usual level, looked up once every five seconds of sound.
        int hop = Math.Max(1, (int)(5 / step)), reach = (int)(45 / step);
        var usual = new float[(n + hop - 1) / hop];
        for (var h = 0; h < usual.Length; h++)
        {
            int at = h * hop, from = Math.Max(0, at - reach), to = Math.Min(n - 1, at + reach);
            var near = smooth[from..(to + 1)];
            Array.Sort(near);
            usual[h] = near[near.Length / 2];
        }
        var most = Math.Max(3, Math.Min(60, (int)(n * step / 60 * 1.5)));
        var gap = (int)(12 / step);
        var chosen = new List<int>();
        foreach (var i in Enumerable.Range(0, n).Where(i => smooth[i] - usual[i / hop] >= 5)
                     .OrderByDescending(i => smooth[i] - usual[i / hop]))
        {
            if (chosen.Count == most) break;
            if (chosen.TrueForAll(c => Math.Abs(c - i) >= gap)) chosen.Add(i);
        }
        chosen.Sort();
        return chosen.ConvertAll(i => i * step);
    }
}
