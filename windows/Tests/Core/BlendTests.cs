using SimpleVideoEditor.Sound;

namespace SimpleVideoEditor.Tests;

/// <summary>Fades and music in the finished sound, compared with what the arrangement says about every moment.</summary>
public class BlendTests
{
    /// <summary>A recording made up on the spot, in packets of 1024 frames.</summary>
    /// <param name="sound">For a time in seconds and a channel.</param>
    /// <param name="from">What comes before 0 is what a decoder needs to get going.</param>
    /// <param name="round">Tells the times of its packets only in thousandths of a second, as some decoders do.</param>
    private sealed class Made(Func<double, int, double> sound, int rate = 48000, int channels = 2, double from = 0, double to = 100, double? length = null, bool round = false) : ISoundSource
    {
        private readonly long first = (long)Math.Round(from * rate), last = (long)Math.Round(to * rate);
        private long next = (long)Math.Round(from * rate);
        private bool ended;
        public int Rate => rate;
        public int Channels => channels;
        /// <summary>When it doesn't say, somebody has to read to its end first.</summary>
        public double? Length => length is null && ended ? last / (double)rate : length;
        public bool Disposed { get; private set; }

        public void Seek(double time) => next = first + Math.Max(0, ((long)(time * rate) - first) / 1024 - 1) * 1024;

        public (double At, ReadOnlyMemory<float> Samples)? Read()
        {
            Assert.False(Disposed);
            var frames = (int)Math.Min(1024, last - next);
            if (frames <= 0) { ended = true; return null; }
            var data = new float[frames * channels];
            for (var i = 0; i < data.Length; i++) data[i] = (float)sound((next + i / channels) / (double)rate, i % channels);
            var at = next / (double)rate;
            next += frames;
            return (round ? Math.Round(at, 3) : at, data);
        }

        public void Dispose() => Disposed = true;
    }

    private static readonly Dictionary<string, Func<double, int, double>> sounds = new()
    {
        // Every sample tells its own time, on one side only.
        ["left"] = (t, side) => side == 0 ? t / 100 : 0,
        ["right"] = (t, side) => side == 1 ? t / 100 : 0,
        ["steady left"] = (_, side) => side == 0 ? 0.3 : 0,
        ["steady right"] = (_, side) => side == 1 ? 0.4 : 0,
        ["song"] = (t, _) => t / 100,
        ["steady song"] = (_, side) => side == 0 ? 0.2 : 0.1,
        ["low"] = (t, _) => 0.5 * Math.Sin(2 * Math.PI * 400 * t),
    };

    private const double SongLength = 2.5;

    private static ISoundSource? Open(string file) => file switch
    {
        "song" or "steady song" => new Made(sounds[file], to: SongLength),
        "low" => new Made(sounds[file], 44100, 1),
        "late" => new Made(sounds["low"], from: 5, to: 7),
        "silent" => null,
        _ => new Made(sounds[file]),
    };

    private static float[] Play(Arrangement all, double from = 0, double rate = 1, Func<string, ISoundSource?>? open = null) =>
        Join(Mixdown.Render(all, open ?? Open, from, rate), (all.Duration - from) / rate);

    private static float[] Join(IEnumerable<ReadOnlyMemory<float>> blocks, double duration)
    {
        var all = new List<float>();
        foreach (var block in blocks) all.AddRange(block.Span);
        // Always exactly as long as the pictures.
        Assert.Equal((int)Math.Round(duration * 48000) * 2, all.Count);
        return [.. all];
    }

    /// <summary>What should be heard at a moment: each part that is on, from the right place and as loud as it is then, and the song.</summary>
    private static double Wanted(Arrangement all, double time, int side)
    {
        double sum = 0;
        for (var i = 0; i < all.Parts.Count; i++)
            if (time >= all.Start(i) && time < all.End(i)) sum += sounds[all.Parts[i].File](all.TimeIn(i, time), side) * all.Parts[i].Volume * all.Level(i, time);
        return all.Song is { } song ? sum + sounds[song.File](time % SongLength, side) * all.MusicAt(time) : sum;
    }

    /// <summary>Where sound begins or ends without a fade.</summary>
    private static List<double> Edges(Arrangement all, double from = 0) =>
        [from, all.Duration, .. Enumerable.Range(1, all.Parts.Count - 1).Where(_ => all.Fade == Fade.None).Select(all.Start)];

    /// <param name="slack">How far a sample may be off.</param>
    /// <param name="near">Nothing is compared so close to some moments.</param>
    private static void Compare(float[] sound, Arrangement all, double from, double rate, double slack, List<double> moments, double near)
    {
        for (var i = 0; i < sound.Length / 2; i++)
        {
            var time = from + i / 48000.0 * rate;
            if (moments.Exists(m => Math.Abs(time - m) <= near)) continue;
            for (var side = 0; side < 2; side++)
                if (Math.Abs(sound[2 * i + side] - Wanted(all, time, side)) is var off && !(off <= slack))
                    Assert.Fail($"at {time:0.00000} s, on side {side}, it is {sound[2 * i + side]:0.000000} instead of {Wanted(all, time, side):0.000000}");
        }
    }

    [Theory]
    [InlineData(Fade.Crossfade, false, 0)]
    [InlineData(Fade.Crossfade, true, 0)]
    [InlineData(Fade.Black, false, 0)]
    [InlineData(Fade.Black, true, 0)]
    [InlineData(Fade.None, true, 0)]
    // In the middle of a fade, in the dark, shortly before the song begins again, and while the music fades out.
    [InlineData(Fade.Crossfade, true, 1.85)]
    [InlineData(Fade.Black, true, 1.9)]
    [InlineData(Fade.Black, true, 2)]
    [InlineData(Fade.Crossfade, true, 2.499)]
    [InlineData(Fade.Crossfade, false, 5.9)]
    [InlineData(Fade.None, true, 6.4)]
    public void EverySampleIsWhatTheArrangementSays(Fade fade, bool music, double from)
    {
        // The second is so short that its fades are, too.
        Part[] parts = [new("left", 10, 12), new("right", 20, 20.9, 1, 0.5), new("left", 40, 42), new("right", 60, 62.4, 1, 0.8)];
        var all = new Arrangement(parts, fade, music ? new("song", "Song", 0.5) : null);
        Assert.False(all.Plain);
        // Where nothing fades, sound still takes 4 ms to come and go. And a song that breaks off takes 5 ms to begin again.
        var skipped = Edges(all, from);
        if (music) skipped.AddRange([2.5, 5, 7.5]);
        Compare(Play(all, from), all, from, 1, 0.000002, skipped, 0.0051);
    }

    [Theory]
    [InlineData(Fade.Crossfade, 0, 1)]
    [InlineData(Fade.Crossfade, 0, 2)]
    [InlineData(Fade.Crossfade, 4.1, 2)]
    [InlineData(Fade.Crossfade, 1.8, 0.5)]
    [InlineData(Fade.Black, 0, 1.25)]
    [InlineData(Fade.Black, 1.7, 2)]
    [InlineData(Fade.None, 3, 1.5)]
    public void IsAsLoudAsItShouldBeAtAnySpeed(Fade fade, double from, double rate)
    {
        // Slow motion and the opposite of it, next to fades.
        Part[] parts = [new("steady left", 10, 12), new("steady right", 20, 21, 0.5, 0.5), new("steady left", 40, 44, 2), new("steady right", 60, 62)];
        var all = new Arrangement(parts, fade, new("steady song", "Song", 0.5));
        Compare(Play(all, from, rate), all, from, rate, 0.00002, Edges(all, from), 0.0041 * rate);
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(1.3, 1)]
    [InlineData(4.2, 2)]
    [InlineData(0, 0.5)]
    public void NothingChangesWithoutFadesAndMusic(double from, double rate)
    {
        Part[] parts = [new("low", 10.03, 12.03), new("low", 20, 21, 0.5, 0.5), new("silent", 0, 1), new("late", 4, 9), new("low", 1, 2, 2), new("low", 5, 6, 1, 0), new("left", 90, 99)];
        var sound = Join(Mixdown.Render(parts, Open, from, rate), (parts.Sum(p => p.Duration) - from) / rate);
        Assert.Equal(sound, Play(new(parts), from, rate));
        // Mixed in the other way, too, to the last bit: there is a song, but nobody hears it.
        var all = new Arrangement(parts, Fade.None, new("song", "Song", 0));
        Assert.False(all.Plain);
        Assert.Equal(sound, Play(all, from, rate));
    }

    [Fact]
    public void TheFinishedVideoSoundsLikeItsArrangement()
    {
        var shots = new[] { ("left", 10.0, 12.0, 1.0), ("silent", 3.0, 5.0, 1.0), ("right", 60.0, 62.0, 0.5) }.Select(c => new Shot { Path = c.Item1, Title = c.Item1, Start = c.Item2, End = c.Item3, SourceDuration = 100, Volume = c.Item4 }).ToList();
        var files = shots.Select(s => s.Path).ToDictionary(f => f, f => new MediaInfo { File = f, Frames = new(30, 100), Duration = 100, Width = 1920, Height = 1080, HasSound = f != "silent", Bytes = 1000 });
        var reel = new Reel(shots, shots.ToDictionary(s => s.Id, s => new Footage(s.Path, 0)), files, new(Fade.Crossfade, new() { File = "music-1.mp3", Title = "Song", Volume = 0.5 }), "steady song");
        Assert.Equal(5, reel.Duration, 6);
        // Nobody asks for the sound of a file that has none.
        var sound = Join(Mixdown.Render(reel, f => f == "silent" ? throw new InvalidOperationException() : Open(f)), 5);
        Assert.Equal(Play(reel.Arrangement), sound);
        // Alone in the middle of the silent clip, the song is half as loud as it was recorded.
        Assert.Equal(0.1f, sound[2 * 120000], 5);
    }

    // MARK: Music

    /// <summary>Only a song, under a clip without sound.</summary>
    private static float[] Hum(ISoundSource? song, double duration = 9, double from = 0, double rate = 1) =>
        Play(new([new("silent", 0, duration)], Fade.None, new("song", "Song", 1)), from, rate, f => f == "song" ? song : null);

    private static double Wave(double pitch, double time) => 0.4 * Math.Sin(2 * Math.PI * pitch * time);

    /// <param name="slack">Turning it into 48 kHz isn't perfect.</param>
    [Theory]
    [InlineData(48000, 2, 0.0001)]
    [InlineData(44100, 2, 0.003)]
    [InlineData(44100, 1, 0.003)]
    [InlineData(22050, 1, 0.003)]
    [InlineData(96000, 2, 0.003)]
    public void ASongGoesOnIntoItsOwnBeginning(int rate, int channels, double slack)
    {
        // Two and a half seconds hold 1100 whole waves. What comes before and after them isn't part of the song.
        double Song(double time, int side) => time is >= 0 and < SongLength ? Wave(440, time) : 0.9;
        Made Whole() => new(Song, rate, channels, from: -1105.0 / rate, to: SongLength + 700.0 / rate, length: SongLength);
        foreach (var (song, from) in new[]
        {
            (new Made(Song, rate, channels, to: SongLength), 0.0),
            (new Made(Song, rate, channels, to: SongLength, length: SongLength), 0.0),
            (new Made(Song, rate, channels, to: SongLength, round: true), 0.0),
            (new Made(Song, rate, channels, to: SongLength), 1.2), (new Made(Song, rate, channels, to: SongLength), 6.3),
            (Whole(), 0.0), (Whole(), 1.2), (Whole(), 2.48), (Whole(), 5.0), (Whole(), 6.3),
        })
        {
            var sound = Hum(song, from: from);
            // Not in the first 4 ms, and in the last two seconds it fades out.
            for (var i = 200; i < 48000 * (7 - from) - 10; i++) Assert.InRange(sound[2 * i] - Wave(440, from + i / 48000.0), -slack, slack);
            Assert.True(song.Disposed);
        }
    }

    [Fact]
    public void ASongThatBreaksOffBeginsAgainWithoutAClick()
    {
        const int length = 59232;
        var sound = Hum(new Made((time, _) => Wave(220.3, time), to: length / 48000.0));
        Assert.InRange(Steepest(sound), 0, 0.4 * 2 * Math.PI * 220.3 / 48000 + 0.003);
        // And after a few milliseconds it is just the song again.
        for (var i = 200; i < 48000 * 7; i++)
            if (i % length >= 240) Assert.InRange(sound[2 * i] - Wave(220.3, i % length / 48000.0), -0.0001, 0.0001);
    }

    [Fact]
    public void ASongThatEndsInSilenceStaysInTime()
    {
        // It says how long it is, but its sound breaks off before that.
        const int length = 120000, heard = 110448;
        var sound = Hum(new Made((time, _) => Wave(440, time), to: heard / 48000.0, length: length / 48000.0));
        Assert.InRange(Steepest(sound), 0, 0.4 * 2 * Math.PI * 440 / 48000 + 0.003);
        for (var i = 200; i < 48000 * 7; i++)
        {
            var frame = i % length;
            if (frame is < heard or >= heard + 240) Assert.InRange(sound[2 * i] - (frame < heard ? Wave(440, frame / 48000.0) : 0), -0.0001, 0.0001);
        }
    }

    private static double Steepest(float[] sound) => Enumerable.Range(1, sound.Length / 2 - 1).Max(i => Math.Abs(sound[2 * i] - sound[2 * i - 2]));

    [Theory]
    [InlineData(0.5, 0)]
    [InlineData(1.5, 1.1)]
    [InlineData(2, 3.7)]
    public void TheMusicGoesAlongAtAnySpeedWithTheSamePitch(double rate, double from)
    {
        // It gets louder every half a second, so its level tells the time.
        static double Loud(double time) => 0.1 + 0.1 * Math.Floor(time % SongLength * 2);
        var sound = Hum(new Made((time, _) => Loud(time) * Math.Sin(2 * Math.PI * 440 * time), to: SongLength), from: from, rate: rate);
        for (var time = Math.Ceiling(from * 2) / 2; time < 6.9; time += 0.5)
        {
            var (tone, noise) = SoundTests.Listen(sound.AsSpan((int)((time + 0.1 - from) / rate * 48000) * 2, 9600), 440);
            Assert.InRange(tone, Loud(time) * 0.94, Loud(time) * 1.02);
            Assert.InRange(noise, 0, Loud(time) * 0.1);
        }
    }

    [Fact]
    public void ASongInSurroundIsAsLoudAsOnAMac()
    {
        // Front left and right, centre, bass, and two behind.
        double[] levels = [0.1, 0.2, 0.1, 0.5, 0.1, 0];
        var sound = Hum(new Made((_, channel) => levels[channel], channels: 6, to: SongLength));
        Assert.Equal(0.1 + 0.2 * Math.Sqrt(0.5), sound[2 * 48000], 4);
        Assert.Equal(0.2 + 0.1 * Math.Sqrt(0.5), sound[2 * 48000 + 1], 4);
    }

    [Fact]
    public void ClipsAreHeardWithoutTheSong()
    {
        Part[] parts = [new("left", 10, 12), new("right", 20, 22)];
        var all = new Arrangement(parts, Fade.Crossfade, new("song", "My song", 0.5));
        var clips = Play(new(parts, Fade.Crossfade));
        // There is none, or there is nothing in it.
        Assert.Equal(clips, Play(all, open: f => f == "song" ? null : Open(f)));
        Assert.Equal(clips, Play(all, open: f => f == "song" ? new Made(sounds["song"], to: 0) : Open(f)));
        Assert.Equal(clips, Play(all, open: f => f == "song" ? new Made(sounds["song"], to: 0, length: 3) : Open(f)));
        // An export has to say what is wrong, whether the song can't be opened or breaks off.
        foreach (var good in new[] { 0, 1.7 })
        {
            var bad = new Made((time, _) => time < good ? 0.1 : throw new IOException("0xC00D36C4"));
            var problem = Assert.Throws<EditorException>(() => Play(all, open: f => f != "song" ? Open(f) : good == 0 ? throw new IOException("0xC00D36C4") : bad));
            Assert.Contains("My song", problem.Message);
        }
    }

    // MARK: Peaks

    [Fact]
    public void PeaksAreTurnedDownAndNothingElse()
    {
        // The clip and the song are both loud from the second second to the third.
        static double Clip(double time) => (time is >= 2 and < 3 ? 0.9 : 0.4) * Math.Sin(2 * Math.PI * 400 * time);
        static double Song(double time) => (time is >= 2 and < 3 ? 0.9 : 0.5) * Math.Sin(2 * Math.PI * 1000 * time);
        var all = new Arrangement([new("clip", 0, 10)], Fade.None, new("song", "Song", 1));
        var sound = Play(all, open: f => f == "clip" ? new Made((time, _) => Clip(time)) : new Made((time, _) => Song(time), to: 20));
        double most = 0, least = 2;
        for (var i = 200; i < 48000 * 7; i++)
        {
            var (time, wanted, found) = (i / 48000.0, Clip(i / 48000.0) + Song(i / 48000.0), (double)sound[2 * i]);
            if (time is < 1.96 or > 3.04) { Assert.InRange(found - wanted, -0.000001, 0.000001); continue; }
            most = Math.Max(most, Math.Abs(found));
            // The same wave, only lower: by as much in the middle of the loud second as its highest peaks need.
            if (time is < 2.1 or > 2.9 || Math.Abs(wanted) < 0.1) continue;
            Assert.InRange(found / wanted, 0.5, 0.6);
            least = Math.Min(least, found / wanted);
        }
        Assert.InRange(most, 0.99, 1);
        Assert.InRange(least, 1 / 1.8, 1);
    }

    [Theory]
    [InlineData(10)]
    [InlineData(1000)]
    [InlineData(4800)]
    [InlineData(20000)]
    public void LimitsSoundInBlocksOfAnyLength(int most)
    {
        var random = new Random(most);
        var sound = Enumerable.Range(0, 2 * 48000).Select(_ => (float)(random.NextDouble() * 1.8 - 0.9)).ToArray();
        // At the very beginning, two next to each other, alone, and at the very end.
        int[] peaks = [0, 9000, 9001, 30000, 47999];
        foreach (var p in peaks) sound[2 * p + p % 2] = (p % 2 == 0 ? 1 : -1) * (1.01f + random.NextSingle());
        var blocks = new List<float[]>();
        for (int at = 0, n; at < sound.Length; at += n) blocks.Add(sound[at..(at + (n = Math.Min(random.Next(1, most + 1) * 2, sound.Length - at)))]);
        var limited = Limit.Apply(blocks).SelectMany(b => b.ToArray()).ToArray();
        Assert.Equal(sound.Length, limited.Length);
        for (var i = 0; i < sound.Length; i++)
        {
            Assert.InRange(limited[i], -1, 1);
            var away = peaks.Min(p => Math.Abs(p - i / 2));
            if (away > 1920) Assert.Equal(sound[i], limited[i]);
            else Assert.InRange(limited[i] / sound[i], 0.4, 1);
        }
        // Right at a peak that stands alone, it is as loud as it can be.
        Assert.Equal(1f, limited[60000], 5);
    }

    // MARK: Files

    [Fact]
    public void KeepsAsFewFilesOpenAsPossible()
    {
        var opened = new List<(string File, Made Sound)>();
        ISoundSource? Watch(string file)
        {
            opened.Add((file, new Made(sounds[file == "music" ? "song" : file])));
            return opened[^1].Sound;
        }
        // Twelve clips from two files, one after the other. In a fade, two are heard at the same time.
        Part[] parts = [.. Enumerable.Range(0, 12).Select(i => new Part(i % 4 == 3 ? "right" : "left", 5 * i, 5 * i + 2))];
        Play(new(parts, Fade.Crossfade, new("music", "Song", 0.5)), open: Watch);
        Assert.Single(opened, o => o.File == "music");
        // Opening them takes time, so the next clip goes on with what is open already.
        Assert.InRange(opened.Count, 4, 8);
        Assert.All(opened, o => Assert.True(o.Sound.Disposed));
        opened.Clear();
        Play(new([.. parts.Where(p => p.File == "left")], Fade.Crossfade), open: Watch);
        Assert.Equal(2, opened.Count);
        opened.Clear();
        Play(new([.. parts.Where(p => p.File == "left")], Fade.Black), open: Watch);
        Assert.Single(opened);
        opened.Clear();
        // And all of them are let go when somebody stops in the middle of a fade.
        foreach (var _ in Mixdown.Render(new Arrangement(parts, Fade.Crossfade, new("music", "Song", 0.5)), Watch, 1.6)) break;
        Assert.Equal(3, opened.Count);
        Assert.All(opened, o => Assert.True(o.Sound.Disposed));
        opened.Clear();
        var cancel = new CancellationTokenSource();
        Assert.Throws<OperationCanceledException>(() =>
        {
            foreach (var _ in Mixdown.Render(new Arrangement(parts, Fade.Crossfade, new("music", "Song", 0.5)), Watch, cancel: cancel.Token)) cancel.Cancel();
        });
        Assert.All(opened, o => Assert.True(o.Sound.Disposed));
    }

    [Fact]
    public void ManyShortClipsFitIntoAMoment()
    {
        // Thirty milliseconds each, so that several begin and end in one block.
        Part[] parts = [.. Enumerable.Range(0, 50).Select(i => new Part(i % 2 == 0 ? "left" : "right", i, i + 0.03))];
        var all = new Arrangement(parts, Fade.Crossfade, new("steady song", "Song", 0.5));
        Compare(Play(all), all, 0, 1, 0.00001, Edges(all), 0.0041);
    }
}
