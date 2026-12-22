using System.Diagnostics;
using SimpleVideoEditor.Sound;

namespace SimpleVideoEditor.Tests;

public class SoundTests
{
    private static float[] Tone(double pitch, int rate, double seconds, int channels, float level = 0.5f)
    {
        var data = new float[(int)(rate * seconds) * channels];
        for (var i = 0; i < data.Length; i++) data[i] = level * (float)Math.Sin(2 * Math.PI * pitch * (i / channels) / rate);
        return data;
    }

    private static float[] Convert(int rate, int channels, float[] sound)
    {
        var resample = new Resample(rate, channels);
        var result = new List<float>();
        var buffer = new float[2 * 1000];
        // In uneven pieces, as decoders deliver it.
        for (int at = 0, n = 0, i = 0; at < sound.Length; at += n, i++)
        {
            n = Math.Min(sound.Length - at, (200 + i * 377 % 2000) * channels);
            resample.Push(sound.AsSpan(at, n));
            Pull();
        }
        resample.Finish();
        Pull();
        return [.. result];

        void Pull() { for (int n; (n = resample.Pull(buffer)) > 0;) result.AddRange(buffer.AsSpan(0, n * 2)); }
    }

    /// <summary>Loudness of one pitch in the left channel, and of everything else.</summary>
    internal static (double Tone, double Noise) Listen(ReadOnlySpan<float> stereo, double pitch)
    {
        double sin = 0, cos = 0, power = 0;
        var n = stereo.Length / 2;
        for (var i = 0; i < n; i++)
        {
            var (s, c) = Math.SinCos(2 * Math.PI * pitch * i / 48000);
            sin += stereo[2 * i] * s; cos += stereo[2 * i] * c; power += stereo[2 * i] * stereo[2 * i];
        }
        var tone = 2 * Math.Sqrt(sin * sin + cos * cos) / n;
        return (tone, Math.Sqrt(Math.Max(0, 2 * power / n - tone * tone)));
    }

    [Theory]
    [InlineData(48000, 2, 4, true)]
    [InlineData(44100, 2, 4, true)]
    [InlineData(96000, 6, 4, true)]
    [InlineData(192000, 8, 4, true)]
    [InlineData(44100, 1, 2, false)]
    [InlineData(48000, 2, 3, false)]
    [InlineData(88200, 4, 4, false)]
    public void FitsSoundToADevice(int rate, int channels, int bytes, bool real)
    {
        var sound = Tone(1000, 48000, 2, 2);
        for (var i = 1; i < sound.Length; i += 2) sound[i] = 0.25f * (float)Math.Sin(2 * Math.PI * 300 * (i / 2) / 48000);
        var fitting = new Fitting(rate, channels, bytes, real);
        // It may have played something else before.
        fitting.Take(Tone(5000, 48000, 0.1, 2));
        fitting.Restart();
        var result = new List<byte>();
        for (int at = 0, n = 0, i = 0; at < sound.Length; at += n, i++)
        {
            n = Math.Min(sound.Length - at, (240 + i * 377 % 1700) * 2);
            var block = new byte[fitting.Take(sound.AsSpan(at, n)) * channels * bytes];
            block.AsSpan().Fill(0x55);
            fitting.Write(block);
            result.AddRange(block);
        }
        var data = result.ToArray();
        var frames = data.Length / channels / bytes;
        Assert.InRange(frames, 2 * rate - rate / 1000, 2 * rate);
        for (var i = rate / 100; i < frames - rate / 100; i++)
        {
            double left = 0.5 * Math.Sin(2 * Math.PI * 1000 * i / rate), right = 0.25 * Math.Sin(2 * Math.PI * 300 * i / rate);
            for (var c = 0; c < channels; c++)
            {
                var sample = data.AsSpan((i * channels + c) * bytes, bytes);
                var whole = 0;
                for (var b = 0; b < bytes; b++) whole |= sample[b] << 8 * (4 - bytes + b);
                var value = real ? BitConverter.ToSingle(sample) : whole / 2147483648.0;
                Assert.InRange(value - (channels == 1 ? (left + right) / 2 : c switch { 0 => left, 1 => right, _ => 0 }), -0.004, 0.004);
            }
        }
    }

    [Theory]
    [InlineData(44100, 1)]
    [InlineData(44100, 2)]
    [InlineData(32000, 2)]
    [InlineData(96000, 2)]
    [InlineData(48000, 2)]
    [InlineData(8000, 1)]
    public void ChangesTheRateWithoutChangingTheSound(int rate, int channels)
    {
        var result = Convert(rate, channels, Tone(1000, rate, 2, channels));
        Assert.InRange(result.Length / 2, 96000 - 60, 96000 + 60);
        // The same wave at the same moment, not just the same pitch.
        for (var i = 2000; i < 94000; i++) Assert.InRange(result[2 * i] - 0.5 * Math.Sin(2 * Math.PI * 1000 * i / 48000), -0.004, 0.004);
    }

    [Fact]
    public void LeavesOutWhatTheNewRateCantHold()
    {
        // Not where the tone sets in, which is a click of every pitch.
        var result = Convert(96000, 2, Tone(30000, 96000, 1, 2)).AsSpan(1000, 90000).ToArray();
        Assert.InRange(result.Max(Math.Abs), 0, 0.001);
    }

    [Fact]
    public void FoldsSurroundWithoutClipping()
    {
        var loud = new float[6 * 4800];
        Array.Fill(loud, 1);
        Assert.InRange(Convert(48000, 6, loud).Max(Math.Abs), 0.9, 1.00001);
    }

    [Theory]
    [InlineData(0.25)]
    [InlineData(0.5)]
    [InlineData(0.75)]
    [InlineData(1.5)]
    [InlineData(2)]
    [InlineData(4)]
    public void ChangesSpeedButNotPitch(double pace)
    {
        var result = Speed(pace, Tone(440, 48000, 8, 2));
        Assert.InRange(result.Length / 2 / 48000.0, 8 / pace, 8 / pace + 0.4);
        // A tenth of a second at a time, because the pitch may be off by a few hundredths of a percent.
        for (var at = 9600; at < 96000; at += 9600)
        {
            var (tone, noise) = Listen(result.AsSpan(at, 9600), 440);
            Assert.InRange(tone, 0.47, 0.51);
            Assert.InRange(noise, 0, 0.03);
        }
    }

    [Theory]
    [InlineData(0.5)]
    [InlineData(1.25)]
    [InlineData(1.5)]
    [InlineData(2)]
    public void KeepsSoundsAtTheirMoment(double pace)
    {
        // A short knock every second.
        var sound = new float[2 * 48000 * 8];
        for (var s = 0; s < 8; s++) for (var i = 0; i < 480; i++) sound[2 * (s * 48000 + 24000 + i)] = sound[2 * (s * 48000 + 24000 + i) + 1] = (float)(0.8 * Math.Exp(-i / 60.0) * Math.Sin(i * 0.3));
        // And a quiet crowd, which gives the search something to match.
        var random = new Random(1);
        for (var i = 0; i < sound.Length; i++) sound[i] += (random.NextSingle() - 0.5f) * 0.02f;
        var result = Speed(pace, sound);
        for (var s = 0; s < 8; s++)
        {
            var at = (s + 0.5) / pace;
            int from = (int)((at - 0.2 / pace) * 48000), to = (int)((at + 0.2 / pace) * 48000), peak = from;
            for (var i = from; i < to; i++) if (Math.Abs(result[2 * i]) > Math.Abs(result[2 * peak])) peak = i;
            Assert.True(Math.Abs(result[2 * peak]) > 0.2, $"the knock at {at:0.00} s is gone");
            Assert.InRange(peak / 48000.0 - at, -0.03, 0.03);
        }
    }

    private static float[] Speed(double pace, float[] sound)
    {
        var stretch = new Stretch(pace, 2);
        var result = new List<float>();
        var buffer = new float[2 * 3000];
        for (var at = 0; at < sound.Length; at += 9600)
        {
            stretch.Push(sound.AsSpan(at, Math.Min(9600, sound.Length - at)));
            Pull();
        }
        stretch.Finish();
        Pull();
        return [.. result];

        void Pull() { for (int n; (n = stretch.Pull(buffer)) > 0;) result.AddRange(buffer.AsSpan(0, n * 2)); }
    }

    /// <summary>A recording with a steady tone, delivered a tenth of a second at a time.</summary>
    private sealed class Recording(double pitch, int rate, int channels, double from, double to) : ISoundSource
    {
        private double at;
        public int Rate => rate;
        public int Channels => channels;
        // Decoders start a little early.
        public void Seek(double time) => at = Math.Max(from, Math.Floor(time * 10 - 1) / 10);
        public (double At, ReadOnlyMemory<float> Samples)? Read()
        {
            if (at >= to - 1e-9) return null;
            var start = (long)Math.Round(at * rate);
            var data = new float[rate / 10 * channels];
            for (var i = 0; i < data.Length; i++) data[i] = 0.5f * (float)Math.Sin(2 * Math.PI * pitch * (start + i / channels) / rate);
            var result = (at, new ReadOnlyMemory<float>(data));
            at = Math.Round(at + 0.1, 6);
            return result;
        }
        public void Dispose() { }
    }

    private static float[] Render(params (string File, double Start, double End, double Pace, double Volume)[] clips)
    {
        var shots = clips.Select(c => new Shot { Path = c.File, Title = c.File, Start = c.Start, End = c.End, SourceDuration = 100, Speed = c.Pace, Volume = c.Volume }).ToList();
        var files = clips.Select(c => c.File).Distinct().ToDictionary(f => f, f => new MediaInfo { File = f, Frames = new(30, 100), Duration = 100, Width = 1920, Height = 1080, HasSound = f != "silent", Bytes = 1000 });
        var reel = new Reel(shots, shots.ToDictionary(s => s.Id, s => new Footage(s.Path, 0)), files);
        return Join(Mixdown.Render(reel, Open), reel.Duration);
    }

    private static ISoundSource? Open(string file) => file switch
    {
        "low" => new Recording(400, 44100, 1, 0, 100),
        "high" => new Recording(1000, 48000, 2, 0, 100),
        "late" => new Recording(1000, 48000, 2, 5, 7),
        _ => null,
    };

    private static float[] Join(IEnumerable<ReadOnlyMemory<float>> blocks, double duration)
    {
        var all = new List<float>();
        foreach (var block in blocks) all.AddRange(block.Span);
        Assert.Equal((int)Math.Round(duration * 48000) * 2, all.Count);
        return [.. all];
    }

    /// <summary>What is heard when playing begins at a moment, at any speed.</summary>
    private static float[] Play(double from, double rate, params Part[] parts) =>
        Join(Mixdown.Render(parts, Open, from, rate), (parts.Sum(p => p.Duration) - from) / rate);

    [Fact]
    public void PlaysEveryClipAtItsSpeedAndVolume()
    {
        var sound = Render(("low", 10.03, 12.03, 1, 1), ("high", 20, 22, 0.5, 0.5), ("silent", 3, 4, 1, 1), ("high", 50, 52, 2, 1), ("low", 1, 2, 1, 0));
        ReadOnlySpan<float> Part(double from, double to) => sound.AsSpan((int)(from * 48000) * 2, (int)((to - from) * 48000) * 2);
        Assert.InRange(Listen(Part(0.1, 1.9), 400).Tone, 0.49, 0.51);
        Assert.InRange(Listen(Part(2.2, 5.8), 1000).Tone, 0.23, 0.26);
        Assert.All(Part(6, 7).ToArray(), v => Assert.Equal(0, v));
        Assert.InRange(Listen(Part(7.1, 7.9), 1000).Tone, 0.46, 0.51);
        Assert.All(Part(8, 9).ToArray(), v => Assert.Equal(0, v));
        // No clicks: each clip fades in and out within a few thousandths of a second.
        foreach (var cut in (double[])[2, 6, 7, 8]) Assert.InRange(Math.Abs(sound[(int)(cut * 48000) * 2 - 2]) + Math.Abs(sound[(int)(cut * 48000) * 2]), 0, 0.02);
    }

    [Fact]
    public void KeepsSoundInPlaceWhenTheRecordingStartsLateOrStopsEarly()
    {
        var sound = Render(("late", 4, 9, 1, 1));
        double Level(double from, double to) => Listen(sound.AsSpan((int)(from * 48000) * 2, (int)((to - from) * 48000) * 2), 1000).Tone;
        Assert.Equal(0, Level(0, 0.98), 3);
        Assert.InRange(Level(1.02, 2.98), 0.49, 0.51);
        Assert.Equal(0, Level(3.02, 5), 3);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(0.7)]
    [InlineData(2.9999)]
    [InlineData(3.2)]
    [InlineData(4.5)]
    [InlineData(8.9)]
    public void StartsAnywhere(double from)
    {
        // The last one begins while its recording is still silent.
        Part[] parts = [new("low", 10.03, 13.03), new("high", 20, 21, 1, 0.5), new("late", 4, 9)];
        var whole = Play(0, 1, parts);
        var rest = Play(from, 1, parts);
        // Without a click, and after that the same wave as when playing from the beginning, not just the same pitch.
        Assert.InRange(Math.Abs(rest[0]), 0, 0.01);
        var skipped = (int)Math.Round(from * 48000) * 2;
        for (var i = 400; i < rest.Length; i++) Assert.InRange(rest[i] - whole[skipped + i], -0.015f, 0.015f);
    }

    [Theory]
    [InlineData(0.5)]
    [InlineData(1.25)]
    [InlineData(2)]
    public void PlaysPartsAtTheirOwnPaceAndTheChosenOne(double rate)
    {
        // Two seconds each, and playing starts one second into the first.
        var sound = Play(1, rate, new("low", 10, 11, 0.5), new("high", 20, 22), new("low", 30, 34, 2, 0.5));
        void Hears(double from, double to, double pitch, double level)
        {
            for (var at = from; at < to - 0.001; at += 0.1)
            {
                var (tone, noise) = Listen(sound.AsSpan((int)(at * 48000) * 2, 9600), pitch);
                Assert.InRange(tone, level * 0.93, level * 1.02);
                Assert.InRange(noise, 0, level * 0.1);
            }
        }
        Hears(0.02, 0.92 / rate - 0.1, 400, 0.5);
        Hears(1.02 / rate + 0.02, 2.92 / rate - 0.1, 1000, 0.5);
        Hears(3.02 / rate + 0.02, 4.92 / rate - 0.1, 400, 0.25);
        // Half speed of something twice as fast is what was recorded, untouched.
        if (rate == 0.5)
            for (var i = 400; i < 95000; i++) Assert.InRange(sound[2 * (288000 + i)] - 0.25 * Math.Sin(2 * Math.PI * 400 * (30 + i / 48000.0)), -0.004, 0.004);
    }
}

public class SoundClockTests
{
    private static long Ticks(double seconds) => 1_000_000_000 + (long)(seconds * Stopwatch.Frequency);

    /// <summary>What it says at a moment about that moment.</summary>
    private static double Now(SoundClock clock, double seconds) => clock.At(Ticks(seconds), Ticks(seconds));

    [Fact]
    public void WaitsForTheFirstSound()
    {
        var clock = new SoundClock();
        clock.Start(5, 100, 2, wait: true, Ticks(0));
        Assert.Equal(5, clock.At(Ticks(0.4), Ticks(0.3)));
        // A hundredth of a second had been heard five thousandths ago.
        clock.Heard(5.02, Ticks(0.3), Ticks(0.305));
        Assert.Equal(5.03, Now(clock, 0.305), 4);
        Assert.Equal(5.42, clock.At(Ticks(0.5), Ticks(0.305)), 4);
        Assert.Equal(5, clock.At(Ticks(0.2), Ticks(0.305)));
        Assert.Equal(100, clock.At(Ticks(100), Ticks(0.305)));
    }

    [Fact]
    public void DoesntNeedSound()
    {
        var clock = new SoundClock();
        Assert.False(clock.Running);
        clock.Start(3, 10, 1, wait: false, Ticks(0));
        Assert.Equal(4, Now(clock, 1), 6);
        // Sound that never comes only holds it up for a moment, and not at all once that is known.
        clock.Start(3, 10, 1, wait: true, Ticks(0));
        Assert.Equal(4, Now(clock, 1.5), 6);
        clock.Start(3, 10, 1, wait: true, Ticks(0));
        clock.Go(Ticks(0.1));
        Assert.Equal(4, Now(clock, 1.1), 6);
        clock.Stop(Ticks(1.2));
        Assert.False(clock.Running);
        Assert.Equal(4.1, Now(clock, 5), 6);
    }

    [Theory]
    [InlineData(1.002, 1)]
    [InlineData(0.998, 2)]
    [InlineData(1.0001, 0.5)]
    public void FollowsTheSoundDevice(double speed, double rate)
    {
        var random = new Random(1);
        var clock = new SoundClock();
        clock.Start(0, 1000, rate, wait: true, Ticks(0));
        double before = 0;
        for (var i = 1; i < 3000; i++)
        {
            // It says how far it is every hundredth of a second, and is up to two thousandths off.
            var now = i * 0.01;
            var heard = Math.Max(0, now - 0.02) * speed;
            if (heard > 0) clock.Heard((heard + (random.NextDouble() - 0.5) * 0.004) * rate, Ticks(now), Ticks(now));
            var shown = clock.At(Ticks(now + 0.02), Ticks(now));
            if (i > 200)
            {
                Assert.InRange(shown / rate - now * speed, -0.002, 0.002);
                Assert.InRange((shown - before) / rate, 0.0098, 0.0102);
            }
            before = shown;
        }
    }

    [Fact]
    public void NeverGoesBack()
    {
        var clock = new SoundClock();
        clock.Start(0, 1000, 1, wait: true, Ticks(0));
        double before = 0, shown = 0;
        for (var i = 1; i < 400; i++)
        {
            // The device stumbles for a moment, and the pictures wait for it.
            double now = i * 0.01, heard = now < 1 ? now : now < 1.3 ? 1 : now - 0.3;
            clock.Heard(heard, Ticks(now), Ticks(now));
            shown = clock.At(Ticks(now + 0.02), Ticks(now));
            Assert.InRange(shown - before, 0, 0.03);
            before = shown;
        }
        Assert.Equal(3.99 - 0.3 + 0.02, shown, 3);
    }

    [Fact]
    public void GoesOnWhereItWasWhenThePCWakesUp()
    {
        var clock = new SoundClock();
        clock.Start(0, 1000, 1, wait: false, Ticks(0));
        for (var i = 0; i <= 100; i++) Now(clock, i * 0.01);
        Assert.Equal(1, Now(clock, 3600), 4);
        Assert.Equal(2, Now(clock, 3601), 4);
    }
}
