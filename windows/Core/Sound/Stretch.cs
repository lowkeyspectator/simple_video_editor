using System.Numerics;
using System.Runtime.InteropServices;

namespace SimpleVideoEditor.Sound;

/// <summary>
/// Plays sound faster or slower without changing its pitch. Short overlapping pieces are taken from the original at
/// the new pace, and each one is moved a few milliseconds to where it best continues the piece before it (WSOLA).
/// </summary>
public sealed class Stretch
{
    private const int Piece = 2048, Hop = Piece / 2;    // 43 ms at 48 kHz, half overlapped
    private const int Farthest = 640;                   // how far a piece may move, either way
    private const int Coarse = 4;                       // the first search looks at every fourth sample

    private readonly double pace;
    private readonly int channels;
    private readonly int reach;
    private readonly float[] window = new float[Piece];
    // The original that is still needed, and its mono mix for matching.
    private float[] input = [];
    private float[] mono = [];
    private int filled;             // frames
    private long dropped;           // frames already let go
    private readonly float[] tail;  // second half of the last piece, waiting for the next one
    private double next;            // where the next piece would start if nothing moved
    private long previous = -1;     // where the last piece really came from
    private readonly List<float> output = [];
    private int taken;
    private readonly double[] power = new double[2 * Farthest + Hop + 1];

    public Stretch(double pace, int channels)
    {
        this.pace = pace;
        this.channels = channels;
        tail = new float[Hop * channels];
        // Slow motion makes every step to the side longer, and sound has to stay with its picture.
        reach = (int)Math.Clamp(Farthest * pace, Farthest / 2, Farthest);
        // Pieces play at normal speed, so only one moment of each can be exactly on time. That is its middle.
        next = Hop * (pace - 1);
        // Two of these, half a piece apart, always add up to one.
        for (var i = 0; i < Piece; i++) window[i] = 0.5f - 0.5f * MathF.Cos(2 * MathF.PI * (i + 0.5f) / Piece);
    }

    /// <summary>Frames ready to be read.</summary>
    public int Ready => (output.Count - taken) / channels;

    /// <summary>Takes interleaved sound.</summary>
    public void Push(ReadOnlySpan<float> samples)
    {
        var frames = samples.Length / channels;
        if ((filled + frames) * channels > input.Length)
        {
            Array.Resize(ref input, Math.Max(input.Length * 2, (filled + frames) * channels));
            Array.Resize(ref mono, input.Length / channels);
        }
        samples[..(frames * channels)].CopyTo(input.AsSpan(filled * channels));
        for (var i = 0; i < frames; i++)
        {
            var sum = 0f;
            for (var c = 0; c < channels; c++) sum += samples[i * channels + c];
            mono[filled + i] = sum;
        }
        filled += frames;
        Work();
    }

    /// <summary>Call after the last sound, so its end comes out too.</summary>
    public void Finish() => Push(new float[(2 * Piece + 2 * Farthest) * channels]);

    /// <summary>Copies out what is ready and returns how many frames that was.</summary>
    public int Pull(Span<float> target)
    {
        var frames = Math.Min(Ready, target.Length / channels);
        CollectionsMarshal.AsSpan(output).Slice(taken, frames * channels).CopyTo(target);
        taken += frames * channels;
        if (taken > 1 << 16) { output.RemoveRange(0, taken); taken = 0; }
        return frames;
    }

    private void Work()
    {
        while (true)
        {
            // The beginning is never skipped.
            var ideal = previous < 0 ? 0 : Math.Max(0, (long)Math.Round(next));
            // Everything the search and the piece itself could touch has to be there.
            if (ideal + reach + Coarse + Piece > dropped + filled || previous + Hop + Hop > dropped + filled) break;
            var at = previous < 0 ? ideal : Match(ideal, previous + Hop);
            Emit((int)(at - dropped));
            previous = at;
            next += Hop * pace;
            Drop(Math.Min((long)Math.Round(next) - reach, previous + Hop));
        }
    }

    /// <summary>Finds the start, near the ideal one, whose sound is most like what naturally came next.</summary>
    private long Match(long ideal, long natural)
    {
        var from = Math.Max(ideal - reach, dropped);
        var loudest = pace > 1 ? Listen(from, (int)(ideal + reach - from)) : 0;
        // Staying put wins a tie, so silence doesn't wander.
        var best = ideal;
        var score = Score(ideal, Coarse);
        for (var at = from; at <= ideal + reach; at += Coarse)
            if (Score(at, Coarse) is var s && s > score) (best, score) = (at, s);
        var middle = best;
        score = Score(middle, 1);
        for (var at = Math.Max(from, middle - Coarse + 1); at < Math.Min(middle + Coarse, ideal + reach + 1); at++)
            if (Score(at, 1) is var s && s > score) (best, score) = (at, s);
        return best;

        double Score(long at, int step)
        {
            double fit = Likeness(mono.AsSpan((int)(natural - dropped), Hop), mono.AsSpan((int)(at - dropped), Hop), step);
            return loudest == 0 ? fit : fit + 0.25 * Middle((int)(at - from)) / loudest;
        }
    }

    /// <summary>
    /// Sped-up sound can't keep all of the original. Of two places that fit about equally well, the one with the
    /// loudest part in its middle wins, so a short sound such as a bat hitting a ball isn't lost between two pieces.
    /// </summary>
    private double Listen(long from, int places)
    {
        var sound = mono.AsSpan((int)(from - dropped) + Hop / 2, places + Hop);
        for (var i = 0; i < sound.Length; i++) power[i + 1] = power[i] + sound[i] * (double)sound[i];
        double most = 0;
        for (var i = 0; i <= places; i++) most = Math.Max(most, Middle(i));
        return most;
    }

    /// <summary>The power in the middle half of the piece that starts i frames into the search.</summary>
    private double Middle(int i) => power[i + Hop] - power[i];

    /// <summary>1 for the same sound at any volume, 0 for sounds that have nothing in common.</summary>
    private static float Likeness(ReadOnlySpan<float> a, ReadOnlySpan<float> b, int step)
    {
        float dot = 0, own = 1e-9f, other = 1e-9f;
        if (step == 1)
        {
            var va = MemoryMarshal.Cast<float, Vector<float>>(a);
            var vb = MemoryMarshal.Cast<float, Vector<float>>(b);
            Vector<float> d = default, p = default, q = default;
            for (var i = 0; i < va.Length; i++) { d += va[i] * vb[i]; p += va[i] * va[i]; q += vb[i] * vb[i]; }
            dot = Vector.Sum(d);
            own += Vector.Sum(p);
            other += Vector.Sum(q);
        }
        else for (var i = 0; i < a.Length; i += step) { dot += a[i] * b[i]; own += a[i] * a[i]; other += b[i] * b[i]; }
        return dot / (MathF.Sqrt(own) * MathF.Sqrt(other));
    }

    private void Emit(int at)
    {
        var start = output.Count;
        CollectionsMarshal.SetCount(output, start + Hop * channels);
        var ready = CollectionsMarshal.AsSpan(output)[start..];
        var first = previous < 0;
        for (var i = 0; i < Hop; i++)
            for (var c = 0; c < channels; c++)
            {
                var k = i * channels + c;
                // Nothing comes before the first piece, so it starts at full level.
                ready[k] = first ? input[at * channels + k] : tail[k] + input[at * channels + k] * window[i];
                tail[k] = input[(at + Hop) * channels + k] * window[Hop + i];
            }
    }

    private void Drop(long until)
    {
        var frames = (int)Math.Min(until - dropped, filled);
        if (frames < Piece * 4) return;     // moving memory rarely is cheaper than moving it often
        Array.Copy(input, frames * channels, input, 0, (filled - frames) * channels);
        Array.Copy(mono, frames, mono, 0, filled - frames);
        filled -= frames;
        dropped += frames;
    }
}
