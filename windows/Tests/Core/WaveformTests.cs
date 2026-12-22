using SimpleVideoEditor.Sound;

namespace SimpleVideoEditor.Tests;

public class WaveformTests
{
    /// <summary>Made-up sound, in packets like a decoder's.</summary>
    private sealed class Source(double begins, double seconds, int rate, int channels, Func<double, float> loud) : ISoundSource
    {
        private long next;
        public int Rate => rate;
        public int Channels => channels;
        public void Seek(double time) => next = Math.Max(0, (long)((time - begins) * rate / 1024) - 1) * 1024;
        public (double At, ReadOnlyMemory<float> Samples)? Read()
        {
            var count = (int)Math.Min(1024, (long)Math.Round(seconds * rate) - next);
            if (count <= 0) return null;
            var at = begins + next / (double)rate;
            var packet = new float[count * channels];
            // Only in the last channel, and below zero. Neither may be overlooked.
            for (var i = 0; i < count; i++) packet[(i + 1) * channels - 1] = -loud(begins + (next + i) / (double)rate);
            next += count;
            return (at, packet);
        }
        public void Dispose() { }
    }

    [Theory, InlineData(48000, 2), InlineData(44100, 1), InlineData(22050, 6)]
    public void FindsTheLoudestSampleOfEveryMoment(int rate, int channels)
    {
        // A click that lasts for one sample, and a loud second.
        float Loud(double t) => Math.Abs(t - 9.5) < 0.5 / rate ? 0.9f : t is >= 17 and < 18 ? 0.5f : 0.01f;
        var blocks = Levels.Read(new Source(0, 60, rate, channels, Loud), 1, 2);
        Assert.Equal([Levels.Count, Levels.Count], blocks.Select(b => b.Length));
        var all = blocks.SelectMany(b => b).ToList();       // from 8 to 24 seconds
        Assert.Equal([600], Enumerable.Range(0, all.Count).Where(i => all[i] > 0.8f));
        Assert.Equal(Enumerable.Range(3600, 400), Enumerable.Range(0, all.Count).Where(i => all[i] is > 0.4f and < 0.6f));
        Assert.All(all, level => Assert.True(level >= 0.01f));
    }

    [Fact]
    public void SoundThatBeginsLateStaysInItsPlace()
    {
        var levels = Levels.Read(new Source(2.5, 3, 48000, 2, _ => 0.3f), 0, 1)[0];
        Assert.Equal(Enumerable.Range(1000, 1200), Enumerable.Range(0, levels.Length).Where(i => levels[i] > 0));
    }

    [Fact]
    public void ReadsWhatIsInViewFirstAndNothingTwice() => Ui.Run(async () =>
    {
        var media = new FakeMedia { Loudness = _ => 0.5f };
        var wave = new Waveform(media);
        var drawn = 0;
        wave.Changed += () => drawn++;
        wave.Show("a", 100, 30);
        await Ui.Until(() => drawn == 4);
        Assert.Equal([("a", 12, 5), ("a", 10, 2), ("a", 17, 2)], media.Heard);
        wave.Show("a", 101, 30);        // all of it is known
        for (var span = 31; span <= 60; span++) wave.Show("a", 90, span);       // zooming out
        await Ui.Until(() => drawn == 6);
        Assert.Equal([("a", 7, 3), ("a", 19, 4)], media.Heard.Skip(3));

        wave.Show("b", 0, 8);
        Assert.False(wave.Any);
        await Ui.Until(() => wave.Any);
        Assert.Equal([("b", 0, 2)], media.Heard.Skip(5));
        // Nothing to draw for a video without sound.
        media.Loudness = null;
        wave.Show("c", 0, 8);
        await Task.Delay(50);
        Assert.False(wave.Any);
        Assert.Empty(wave.Bars(0, 8, 100));
        wave.Show(null, 0, 0);
    });

    [Fact]
    public void ALongStretchAppearsBitByBit() => Ui.Run(async () =>
    {
        var media = new FakeMedia { Loudness = _ => 0.5f };
        var wave = new Waveform(media);
        wave.Show("a", 0, 3 * 3600);        // a whole match in the strip isn't worth it
        await Task.Delay(50);
        Assert.Empty(media.Heard);
        wave.Show("a", 0, 600);
        await Ui.Until(() => wave.Bars(0, 600, 1200).Count() >= 235);
        Assert.Equal(("a", 0, 15), media.Heard[0]);
        Assert.All(media.Heard, h => Assert.InRange(h.Blocks, 1, 15));
        wave.Show("a", 0, 3 * 3600);
        Assert.False(wave.Any);
    });

    [Fact]
    public void LongVideosDoNotFillTheMemory() => Ui.Run(async () =>
    {
        var media = new FakeMedia { Loudness = _ => 0.5f };
        var wave = new Waveform(media);
        for (var at = 0; at < 3 * 3600; at += 400)
        {
            wave.Show("a", at, 120);
            await Ui.Until(() => wave.Bars(at, 120, 1000).Count() >= 187);
        }
        // Where it began is forgotten, and read again.
        Assert.Empty(wave.Bars(0, 120, 1000));
        wave.Show("a", 0, 120);
        await Ui.Until(() => wave.Bars(0, 120, 1000).Count() >= 187);
    });

    [Fact]
    public void BarsMoveWithThePictures() => Ui.Run(async () =>
    {
        var wave = new Waveform(new FakeMedia { Loudness = block => block / 100f });
        wave.Show("a", 100, 30);
        await Ui.Until(() => wave.Bars(85, 60, 1200).Count() > 370);
        var bars = wave.Bars(100, 30, 1200).ToList();
        Assert.InRange(bars.Count, 375, 377);
        Assert.InRange(bars[0].X, -3.2, 0);
        Assert.InRange(bars[^1].X, 1190, 1200);
        Assert.All(bars, b => Assert.Equal(2.2, b.Width, 6));
        Assert.Equal(Math.Sqrt(0.12), bars[0].Height, 5);
        Assert.Equal(Math.Sqrt(0.16), bars[^1].Height, 5);
        // A second later, the same bars stand forty pixels further to the left.
        var later = wave.Bars(101, 30, 1200).ToList();
        Assert.All(later.Take(300), b => Assert.Contains(bars, a => Math.Abs(a.X - 40 - b.X) < 0.001 && a.Height == b.Height));
        // Close up, each level has a bar.
        Assert.InRange(wave.Bars(100, 1, 1200).Count(), 400, 401);
    });
}
