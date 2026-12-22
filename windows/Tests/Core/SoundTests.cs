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
    private static (double Tone, double Noise) Listen(ReadOnlySpan<float> stereo, double pitch)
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
        var all = new List<float>();
        foreach (var block in Mixdown.Render(reel, f => f switch { "low" => new Recording(400, 44100, 1, 0, 100), "high" => new Recording(1000, 48000, 2, 0, 100), "late" => new Recording(1000, 48000, 2, 5, 7), _ => null }))
            all.AddRange(block.Span);
        Assert.Equal((int)Math.Round(reel.Duration * 48000) * 2, all.Count);
        return [.. all];
    }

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
}
