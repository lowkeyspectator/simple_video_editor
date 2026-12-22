namespace SimpleVideoEditor.Sound;

/// <summary>A song that begins again at the very next frame whenever it is over. In its own time it never ends.</summary>
internal sealed class Loop(ISoundSource song) : ISoundSource
{
    // All of these are frames.
    private long round;                 // when it last began
    private long start;                 // what somebody asked for
    private long? place;                // when the next sound should begin. Nobody knows right after a jump
    private long? packet;               // when the song's own next one should, with what belongs before its beginning
    private bool fresh;                 // nothing has come since it began
    private bool over;                  // and nothing more will, before it begins again
    private float[] before = [];        // the last few milliseconds

    public int Rate => song.Rate;
    public int Channels => song.Channels;

    /// <summary>Some songs only tell once somebody has read to their end. Until then, it is still the first round.</summary>
    private long? Frames => song.Length is { } seconds ? (long)Math.Round(seconds * Rate) : null;
    private long End => Frames is { } length ? round + length : long.MaxValue;

    public void Seek(double time)
    {
        start = Math.Max(0, (long)Math.Round(time * Rate));
        (place, before) = (null, []);
        Begin(Frames is { } length && length > 0 ? start / length * length : 0, start);
    }

    /// <summary>Lets the song begin at one moment, and goes on from another.</summary>
    private void Begin(long at, long from)
    {
        (round, packet, fresh, over) = (at, null, from == at, false);
        song.Seek((from - at) / (double)Rate);
    }

    public (double At, ReadOnlyMemory<float> Samples)? Read()
    {
        while (true)
        {
            while (!over && song.Read() is var (time, samples))
            {
                var at = round + (long)Math.Round(time * Rate);
                // Decoders round times to their own clock. So close to the expected place, it isn't a real gap.
                if (packet is { } expected && Math.Abs(at - expected) <= Rate / 500) at = expected;
                packet = at + samples.Length / Channels;
                // They need some sound before the beginning to get going, and encoders fill up their last packet.
                long first = Math.Max(Math.Max(at, round), place ?? start), last = Math.Min(packet.Value, End);
                if (last > first) return Give(first, samples.Slice((int)(first - at) * Channels, (int)(last - first) * Channels));
                if (at >= End) break;
            }
            // A song without any sound would go on like this for ever.
            if (fresh || Frames is null or <= 0) return null;
            over = true;
            // Only now is it known which round it should have been.
            if (place is null && start >= End) { Seek(start / (double)Rate); continue; }
            // What is missing at its end is silent.
            var from = place ?? start;
            if (from < End) return Give(from, new float[Math.Min(End - from, Rate / 10) * Channels]);
            Begin(End, End);
        }
    }

    private (double, ReadOnlyMemory<float>) Give(long at, ReadOnlyMemory<float> samples)
    {
        if (before.Length > 0 && (over || at == round)) samples = Join(samples.ToArray());
        before = samples[^Math.Min(samples.Length, Rate / 200 * Channels)..].ToArray();
        (place, fresh) = (at + samples.Length / Channels, false);
        return (at / (double)Rate, samples);
    }

    /// <summary>
    /// Songs that break off would click where they begin again. So what is more there than the steps around it dies away
    /// within a few milliseconds. A song that goes on into its own beginning has nothing of that, and isn't touched.
    /// </summary>
    private float[] Join(float[] sound)
    {
        var some = Math.Min(sound.Length, Rate / 200 * Channels);
        for (var c = 0; c < Channels; c++)
        {
            var jump = sound[c] - before[before.Length - Channels + c];
            var usual = Math.Max(Steepest(before, c), Steepest(sound.AsSpan(0, some), c));
            jump -= Math.Clamp(jump, -usual, usual);
            for (var i = c; i < some && jump != 0; i += Channels) sound[i] -= jump * (0.5f + 0.5f * MathF.Cos(MathF.PI * i / some));
        }
        return sound;
    }

    private float Steepest(ReadOnlySpan<float> sound, int channel)
    {
        float most = 0;
        for (var i = channel + Channels; i < sound.Length; i += Channels) most = Math.Max(most, Math.Abs(sound[i] - sound[i - Channels]));
        return most;
    }

    public void Dispose() => song.Dispose();
}
