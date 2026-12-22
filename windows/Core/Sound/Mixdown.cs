namespace SimpleVideoEditor.Sound;

/// <summary>Decoded sound from one file.</summary>
public interface ISoundSource : IDisposable
{
    int Rate { get; }
    int Channels { get; }
    /// <summary>Continues at or a little before a time in the file.</summary>
    void Seek(double time);
    /// <summary>The next interleaved sound and when it begins, in the file's time. Null at the end.</summary>
    (double At, ReadOnlyMemory<float> Samples)? Read();
}

/// <summary>
/// The sound of the finished video: every clip at its own speed and volume, in 48 kHz stereo, and always exactly as
/// long as the picture. Clips without sound are silent.
/// </summary>
public static class Mixdown
{
    private const int Block = 4800;     // a tenth of a second
    private const int Fade = 192;       // 4 ms at each cut: too short to hear, long enough to avoid a click

    public static IEnumerable<ReadOnlyMemory<float>> Render(Reel reel, Func<string, ISoundSource?> open, CancellationToken cancel = default)
    {
        var silent = reel.Pieces.Where(p => !p.Source.HasSound).Select(p => p.Source.File).ToHashSet();
        return Render([.. reel.Pieces.Select(p => p.Part)], file => silent.Contains(file) ? null : open(file), cancel: cancel);
    }

    /// <summary>The same for parts that are being played: from any moment on, and at any speed.</summary>
    /// <param name="open">Finds the sound of a file. Null when it has none.</param>
    /// <param name="from">The first moment to be heard, in seconds of all parts laid end to end.</param>
    /// <param name="rate">How fast to play them, on top of their own pace.</param>
    public static IEnumerable<ReadOnlyMemory<float>> Render(IReadOnlyList<Part> parts, Func<string, ISoundSource?> open, double from = 0, double rate = 1, CancellationToken cancel = default)
    {
        ISoundSource? source = null;
        string? file = null;
        try
        {
            double end = 0;
            foreach (var part in parts)
            {
                var begin = end;
                end += part.Duration;
                var first = Math.Max(begin, from);
                // Counted from the first moment of all, so rounding never adds up.
                var frames = Frames(end) - Frames(first);
                if (frames <= 0) continue;
                if (part.File != file)
                {
                    source?.Dispose();
                    source = null;
                    file = part.File;
                    source = open(file);
                }
                long done = 0;
                foreach (var block in source is null || part.Volume == 0 ? [] : Clip(source, part.Start + (first - begin) * part.Pace, part.End, part.Pace * rate))
                {
                    cancel.ThrowIfCancellationRequested();
                    var n = (int)Math.Min(block.Length / 2, frames - done);
                    if (n == 0) break;
                    Shape(block.Span[..(n * 2)], done, frames, (float)part.Volume);
                    yield return block[..(n * 2)];
                    done += n;
                }
                // The recording's sound can end before its picture does.
                while (done < frames)
                {
                    cancel.ThrowIfCancellationRequested();
                    var n = (int)Math.Min(Block, frames - done);
                    yield return new float[n * 2];
                    done += n;
                }
            }
        }
        finally { source?.Dispose(); }

        long Frames(double seconds) => (long)Math.Round((seconds - from) / rate * Resample.Rate);
    }

    /// <summary>The sound of a range of a file, for as long as the file has any. A fresh block each time.</summary>
    private static IEnumerable<Memory<float>> Clip(ISoundSource source, double start, double end, double pace)
    {
        var resample = new Resample(source.Rate, source.Channels);
        var stretch = Math.Abs(pace - 1) < 1e-9 ? null : new Stretch(pace, Resample.Channels);
        var buffer = new float[Block * 2];
        source.Seek(start);
        // Where the next sound should begin, in source frames.
        var place = (long)Math.Round(start * source.Rate);
        // A little past the end, for the filters to work with.
        while (source.Read() is var (at, samples) && at < end + 0.2)
        {
            var gap = (long)Math.Round(at * source.Rate) - place;
            // Decoders report times rounded to their own clock; that isn't a real gap.
            if (Math.Abs(gap) <= source.Rate / 500) gap = 0;
            if (gap < 0) samples = samples[((int)Math.Min(-gap, samples.Length / source.Channels) * source.Channels)..];
            for (int n; gap > 0; gap -= n)
            {
                n = (int)Math.Min(gap, Block);
                Push(new float[n * source.Channels]);
                foreach (var block in Pull()) yield return block;
            }
            Push(samples.Span);
            foreach (var block in Pull()) yield return block;
        }
        resample.Finish();
        foreach (var block in Pull(last: true)) yield return block;

        void Push(ReadOnlySpan<float> samples)
        {
            resample.Push(samples);
            place += samples.Length / source.Channels;
        }

        IEnumerable<Memory<float>> Pull(bool last = false)
        {
            for (int n; (n = resample.Pull(buffer)) > 0;)
            {
                if (stretch is null) yield return buffer.AsMemory(0, n * 2).ToArray();
                else stretch.Push(buffer.AsSpan(0, n * 2));
            }
            if (stretch is null) yield break;
            if (last) stretch.Finish();
            for (int n; (n = stretch.Pull(buffer)) > 0;) yield return buffer.AsMemory(0, n * 2).ToArray();
        }
    }

    private static void Shape(Span<float> block, long from, long length, float level)
    {
        for (var i = 0; i < block.Length / 2; i++)
        {
            var edge = Math.Min(from + i, length - 1 - from - i);
            var k = edge < Fade ? level * (edge + 1) / Fade : level;
            block[2 * i] = Math.Clamp(block[2 * i] * k, -1, 1);
            block[2 * i + 1] = Math.Clamp(block[2 * i + 1] * k, -1, 1);
        }
    }
}
