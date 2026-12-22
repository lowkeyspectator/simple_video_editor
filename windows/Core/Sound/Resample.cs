namespace SimpleVideoEditor.Sound;

/// <summary>Turns sound of any sample rate and number of channels into stereo, at 48 kHz unless told otherwise.</summary>
public sealed class Resample
{
    public const int Rate = 48000, Channels = 2;
    private const int Taps = 48, Phases = 512;

    private readonly int channels;
    private readonly double step;           // source frames for each finished one
    private readonly float[]? filter;       // null when the rate is right already
    private readonly (float Left, float Right)[] mix;
    private float[] input = [];             // stereo, at the source's rate
    private int filled;                     // frames
    private double at;                      // where the next finished frame lies in it

    /// <param name="to">The rate it is turned into.</param>
    /// <param name="full">The front of surround sound keeps its level, so the sum can get beyond 1.</param>
    public Resample(int rate, int channels, int to = Rate, bool full = false)
    {
        this.channels = channels;
        step = rate / (double)to;
        mix = Mix(channels, full);
        if (rate == to) return;
        // A low-pass just under the lower of the two rates, stored at 512 positions between samples.
        var cut = Math.Min(1, 1 / step) * 0.94;
        filter = new float[(Phases + 1) * Taps];
        for (var p = 0; p <= Phases; p++)
        {
            double sum = 0;
            for (var t = 0; t < Taps; t++)
            {
                var x = t - Taps / 2 + 1 - p / (double)Phases;
                var w = 0.42 + 0.5 * Math.Cos(Math.PI * x / (Taps / 2)) + 0.08 * Math.Cos(2 * Math.PI * x / (Taps / 2));
                var v = Math.Abs(x) >= Taps / 2 ? 0 : (x == 0 ? cut : Math.Sin(Math.PI * x * cut) / (Math.PI * x)) * w;
                filter[p * Taps + t] = (float)v;
                sum += v;
            }
            for (var t = 0; t < Taps; t++) filter[p * Taps + t] /= (float)sum;
        }
        // Silence before the start, so the first sample sits in the middle of the filter.
        input = new float[Taps * Channels * 64];
        filled = Taps / 2 - 1;
        at = filled;
    }

    /// <summary>How much of each channel goes to either side. Unless it should stay at full level, surround is folded down without clipping.</summary>
    private static (float, float)[] Mix(int channels, bool full)
    {
        const float c = 0.7071f;
        (float Left, float Right)[] mix = channels switch
        {
            1 => [(1, 1)],
            2 => [(1, 0), (0, 1)],
            3 => [(1, 0), (0, 1), (c, c)],
            4 => [(1, 0), (0, 1), (c, 0), (0, c)],
            5 => [(1, 0), (0, 1), (c, c), (c, 0), (0, c)],
            // Front left and right, centre, bass (left out, as televisions do), then the pairs behind.
            _ => [(1, 0), (0, 1), (c, c), (0, 0), .. Enumerable.Range(4, channels - 4).Select(i => i % 2 == 0 ? (c, 0f) : (0f, c))],
        };
        var most = Math.Max(mix.Sum(m => m.Left), mix.Sum(m => m.Right));
        return most <= 1 || full ? mix : [.. mix.Select(m => (m.Left / most, m.Right / most))];
    }

    /// <summary>Takes interleaved sound at the source's rate.</summary>
    public void Push(ReadOnlySpan<float> samples)
    {
        var frames = samples.Length / channels;
        // Let go of what has been used.
        var used = filter is null ? (int)at : Math.Max(0, (int)at - Taps / 2);
        if (used > 0 && (filled + frames) * Channels > input.Length)
        {
            Array.Copy(input, used * Channels, input, 0, (filled - used) * Channels);
            filled -= used;
            at -= used;
        }
        if ((filled + frames) * Channels > input.Length) Array.Resize(ref input, Math.Max(input.Length * 2, (filled + frames) * Channels));
        for (var i = 0; i < frames; i++)
        {
            float left = 0, right = 0;
            for (var c = 0; c < channels; c++)
            {
                var v = samples[i * channels + c];
                left += v * mix[c].Left;
                right += v * mix[c].Right;
            }
            input[(filled + i) * 2] = left;
            input[(filled + i) * 2 + 1] = right;
        }
        filled += frames;
    }

    /// <summary>Call after the last sound, so its end comes out too.</summary>
    public void Finish()
    {
        if (filter is not null) Push(new float[Taps / 2 * channels]);
    }

    /// <summary>Copies out finished stereo sound and returns how many frames that was.</summary>
    public int Pull(Span<float> target)
    {
        var room = target.Length / Channels;
        if (filter is null)
        {
            var n = Math.Min(room, filled - (int)at);
            input.AsSpan((int)at * Channels, n * Channels).CopyTo(target);
            at += n;
            return n;
        }
        var done = 0;
        for (; done < room; done++, at += step)
        {
            var whole = (int)at;
            if (whole + Taps / 2 >= filled) break;
            var place = (at - whole) * Phases;
            var phase = (int)place;
            var between = (float)(place - phase);
            ReadOnlySpan<float> a = filter.AsSpan(phase * Taps, Taps), b = filter.AsSpan((phase + 1) * Taps, Taps);
            var source = input.AsSpan((whole - Taps / 2 + 1) * Channels, Taps * Channels);
            float left = 0, right = 0;
            for (var t = 0; t < Taps; t++)
            {
                var k = a[t] + (b[t] - a[t]) * between;
                left += source[2 * t] * k;
                right += source[2 * t + 1] * k;
            }
            target[2 * done] = left;
            target[2 * done + 1] = right;
        }
        return done;
    }
}
