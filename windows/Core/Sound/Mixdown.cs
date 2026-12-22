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
        ISoundSource? source = null;
        string? file = null;
        try
        {
            for (var i = 0; i < reel.Pieces.Count; i++)
            {
                var piece = reel.Pieces[i];
                var end = i + 1 < reel.Pieces.Count ? reel.Pieces[i + 1].At : reel.Duration;
                // Counted from the start of the video, so rounding never adds up.
                var frames = Frames(end) - Frames(piece.At);
                if (piece.Source.File != file)
                {
                    source?.Dispose();
                    source = null;
                    file = piece.Source.File;
                    source = piece.Source.HasSound ? open(file) : null;
                }
                long done = 0;
                foreach (var block in source is null || piece.Shot.Loudness == 0 ? [] : Clip(source, piece))
                {
                    cancel.ThrowIfCancellationRequested();
                    var n = (int)Math.Min(block.Length / 2, frames - done);
                    if (n == 0) break;
                    Shape(block.Span[..(n * 2)], done, frames, (float)piece.Shot.Loudness);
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

        static long Frames(double seconds) => (long)Math.Round(seconds * Resample.Rate);
    }

    /// <summary>One clip's sound from its start, for as long as the file has any. A fresh block each time.</summary>
    private static IEnumerable<Memory<float>> Clip(ISoundSource source, Piece piece)
    {
        var resample = new Resample(source.Rate, source.Channels);
        var stretch = piece.Shot.Pace == 1 ? null : new Stretch(piece.Shot.Pace, Resample.Channels);
        var buffer = new float[Block * 2];
        source.Seek(piece.Start);
        // Where the next sound should begin, in source frames.
        var place = (long)Math.Round(piece.Start * source.Rate);
        // A little past the end, for the filters to work with.
        var stop = piece.End + 0.2;
        var open = true;
        while (open)
        {
            if (source.Read() is { } next && next.At < stop)
            {
                var samples = next.Samples;
                var gap = (long)Math.Round(next.At * source.Rate) - place;
                // Decoders report times rounded to their own clock; that isn't a real gap.
                if (Math.Abs(gap) <= source.Rate / 500) gap = 0;
                if (gap < 0)
                {
                    var skip = Math.Min(-gap, samples.Length / source.Channels);
                    samples = samples[(int)(skip * source.Channels)..];
                    if (samples.IsEmpty) continue;
                }
                for (; gap > 0; gap -= Math.Min(gap, Block)) Push(new float[Math.Min(gap, Block) * source.Channels], (int)Math.Min(gap, Block));
                Push(samples.Span, samples.Length / source.Channels);
            }
            else
            {
                resample.Finish();
                open = false;
            }
            for (int n; (n = resample.Pull(buffer)) > 0;)
            {
                if (stretch is null) yield return buffer.AsMemory(0, n * 2).ToArray();
                else stretch.Push(buffer.AsSpan(0, n * 2));
            }
            if (stretch is null) continue;
            if (!open) stretch.Finish();
            for (int n; (n = stretch.Pull(buffer)) > 0;) yield return buffer.AsMemory(0, n * 2).ToArray();
        }

        void Push(ReadOnlySpan<float> samples, int frames)
        {
            resample.Push(samples);
            place += frames;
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
