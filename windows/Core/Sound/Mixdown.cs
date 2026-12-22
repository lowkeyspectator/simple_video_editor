namespace SimpleVideoEditor.Sound;

/// <summary>Decoded sound from one file.</summary>
public interface ISoundSource : IDisposable
{
    int Rate { get; }
    int Channels { get; }
    /// <summary>How many seconds it lasts, to the frame. Null when nobody knows, or not before somebody has read to its end.</summary>
    double? Length => null;
    /// <summary>Continues at or a little before a time in the file.</summary>
    void Seek(double time);
    /// <summary>The next interleaved sound and when it begins, in the file's time. Null at the end.</summary>
    (double At, ReadOnlyMemory<float> Samples)? Read();
}

/// <summary>
/// The sound of the finished video: every clip at its own speed and volume, fades and music, in 48 kHz stereo, and always
/// exactly as long as the picture. Clips without sound are silent.
/// </summary>
public static class Mixdown
{
    private const int Block = 4800;     // a tenth of a second
    private const int Fade = 192;       // 4 ms at each cut: too short to hear, long enough to avoid a click

    public static IEnumerable<ReadOnlyMemory<float>> Render(Reel reel, Func<string, ISoundSource?> open, CancellationToken cancel = default)
    {
        var silent = reel.Pieces.Where(p => !p.Source.HasSound).Select(p => p.Source.File).ToHashSet();
        return Render(reel.Arrangement, file => silent.Contains(file) ? null : open(file), cancel: cancel);
    }

    /// <summary>The same for what is being played: from any moment on, and at any speed.</summary>
    /// <param name="open">Finds the sound of a file. Null when it has none. Where two clips from one file overlap, each needs its own.</param>
    /// <param name="from">The first moment to be heard, in seconds.</param>
    /// <param name="rate">How fast to play all of it. The music goes along, and nothing changes its pitch.</param>
    public static IEnumerable<ReadOnlyMemory<float>> Render(Arrangement all, Func<string, ISoundSource?> open, double from = 0, double rate = 1, CancellationToken cancel = default) =>
        all.Plain ? Render(all.Parts, open, from, rate, cancel) : Limit.Apply(Blend(all, open, from, rate, cancel));

    /// <summary>Parts laid end to end.</summary>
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

    // MARK: Fades and music

    /// <summary>
    /// Adds up what can be heard at the same time: clips that give way to each other, each as loud as it is just then,
    /// and the music under all of them. That can be more than 1.
    /// </summary>
    private static IEnumerable<float[]> Blend(Arrangement all, Func<string, ISoundSource?> open, double from, double rate, CancellationToken cancel)
    {
        var total = Frames(all.Duration);
        var voices = new List<Voice>();
        // Recordings that nobody uses at the moment, but the next clip will.
        var idle = new List<(string File, ISoundSource Source)>();
        try
        {
            if (Music() is { } music) voices.Add(music);
            var next = 0;
            for (long at = 0; at < total; at += Block)
            {
                cancel.ThrowIfCancellationRequested();
                var block = new float[Math.Min(Block, total - at) * Resample.Channels];
                var end = at + block.Length / Resample.Channels;
                foreach (var voice in voices) voice.Add(block, at);
                foreach (var voice in voices.Where(v => v.Last <= end).ToList()) { voices.Remove(voice); End(voice, next); }
                // After the others, so that a clip can go on with the recording of the one before it.
                for (; next < all.Parts.Count && Frames(all.Start(next)) < end; next++)
                {
                    if (Begin(next) is not { } voice) continue;
                    voices.Add(voice);
                    voice.Add(block, at);
                    if (voice.Last <= end) { voices.Remove(voice); End(voice, next + 1); }
                }
                yield return block;
            }
        }
        finally
        {
            foreach (var voice in voices) { voice.Dispose(); voice.Source.Dispose(); }
            foreach (var (_, source) in idle) source.Dispose();
        }

        long Frames(double seconds) => (long)Math.Round((seconds - from) / rate * Resample.Rate);
        double Time(long frame) => from + frame / (double)Resample.Rate * rate;

        Voice? Begin(int part)
        {
            var (clip, start, end) = (all.Parts[part], all.Start(part), all.End(part));
            var heard = Math.Max(start, from);
            // Counted from the first moment of all, so rounding never adds up.
            long first = Frames(heard), last = Frames(end);
            if (last <= first || clip.Volume == 0) return null;
            var kept = idle.FindIndex(i => i.File == clip.File);
            var source = kept >= 0 ? idle[kept].Source : open(clip.File);
            if (kept >= 0) idle.RemoveAt(kept);
            if (source is null) return null;
            // A fade that begins or ends in silence can't click.
            int before = all.Level(part, heard) == 0 ? Fade : 0, after = all.Level(part, end) == 0 ? Fade : 0;
            return new(clip.File, source, Clip(source, clip.Start + (heard - start) * clip.Pace, clip.End, clip.Pace * rate), first, last, (sound, frame) =>
            {
                Shape(sound, before + frame - first, before + last - first + after, (float)clip.Volume);
                Follow(sound, frame, f => all.Level(part, Time(f)), 1);
            });
        }

        void End(Voice voice, int coming)
        {
            voice.Dispose();
            if (coming < all.Parts.Count && all.Parts[coming].File == voice.File) idle.Add((voice.File, voice.Source));
            else voice.Source.Dispose();
        }

        Voice? Music()
        {
            if (all.Song is not { Volume: > 0 } song) return null;
            // Otherwise nobody could tell that it's about the music.
            var problem = EditorException.NoMusic(song.Title);
            ISoundSource? source;
            try { source = open(song.File); }
            catch (Exception e) when (e is not OperationCanceledException) { throw problem; }
            if (source is null) return null;
            var loop = new Loop(source);
            return new(song.File, loop, Clip(loop, from, all.Duration, rate, full: true), 0, total, (sound, frame) =>
                Follow(sound, frame, f => all.MusicAt(Time(f)) * Math.Min(1, (f + 1.0) / Fade), song.Volume), problem);
        }
    }

    /// <summary>Makes some sound that begins at a frame as loud as it should be.</summary>
    private delegate void Shaper(Span<float> sound, long frame);

    /// <summary>Something that can be heard from one frame until another.</summary>
    /// <param name="problem">What to say when it can't be read.</param>
    private sealed class Voice(string file, ISoundSource source, IEnumerable<Memory<float>> sound, long first, long last, Shaper shape, Exception? problem = null) : IDisposable
    {
        private readonly IEnumerator<Memory<float>> blocks = sound.GetEnumerator();
        private Memory<float> rest;

        public string File => file;
        public ISoundSource Source => source;
        public long Last => last;

        /// <summary>Adds what belongs into a block that begins at a frame. A recording's sound can end before its picture does.</summary>
        public void Add(float[] block, long at)
        {
            var end = (int)Math.Min(block.Length / Resample.Channels, last - at);
            for (var i = (int)Math.Max(0, first - at); i < end;)
            {
                while (rest.IsEmpty)
                {
                    if (!More()) return;
                    rest = blocks.Current;
                }
                var some = rest.Span[..Math.Min(rest.Length, (end - i) * Resample.Channels)];
                shape(some, at + i);
                var to = block.AsSpan(i * Resample.Channels);
                for (var k = 0; k < some.Length; k++) to[k] += some[k];
                rest = rest[some.Length..];
                i += some.Length / Resample.Channels;
            }
        }

        private bool More()
        {
            try { return blocks.MoveNext(); }
            catch (Exception e) when (problem is not null && e is not OperationCanceledException) { throw problem; }
        }

        public void Dispose() => blocks.Dispose();
    }

    /// <summary>Makes sound as loud as it is at every frame.</summary>
    /// <param name="level">It goes up, stays at the most, and goes down again. So where it is at the most at both ends, it is in between.</param>
    private static void Follow(Span<float> sound, long frame, Func<long, double> level, double most)
    {
        var steady = level(frame) == most && level(frame + sound.Length / 2 - 1) == most;
        if (steady && most == 1) return;
        for (var i = 0; i < sound.Length / 2; i++)
        {
            var k = (float)(steady ? most : level(frame + i));
            sound[2 * i] *= k;
            sound[2 * i + 1] *= k;
        }
    }

    // MARK: Clips

    /// <summary>The sound of a range of a file, for as long as the file has any. A fresh block each time.</summary>
    /// <param name="full">Surround sound is as loud as the same in stereo, even if that is too much for it.</param>
    private static IEnumerable<Memory<float>> Clip(ISoundSource source, double start, double end, double pace, bool full = false)
    {
        var resample = new Resample(source.Rate, source.Channels, full: full);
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
