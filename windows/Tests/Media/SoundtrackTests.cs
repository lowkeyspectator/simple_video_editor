using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using SimpleVideoEditor.Sound;
using Windows.Win32;
using Windows.Win32.Media.Audio;
using Windows.Win32.System.Com;

namespace SimpleVideoEditor.Media.Tests;

/// <summary>
/// The player's sound and clock, in real time. The machines at GitHub have no sound device, so a made-up one takes its
/// place, and nobody hears anything. It says so in the names of the checks.
/// </summary>
internal static class SoundtrackTests
{
    public static async Task All()
    {
        await Check.Run("Stand-in for a sound device: sound is played exactly as it is mixed", PlaysTheMix);
        await Check.Run("Stand-in for a sound device: several clips at several speeds", () => PlaysClips(1.5, 1));
        await Check.Run("Stand-in for a sound device: sped up and slowed down again", () => PlaysClips(0.5, 7.6));
        await Check.Run("Stand-in for a sound device: crossfades under music", () => PlaysArrangement(Fade.Crossfade, "song.mp3", 0, 1));
        await Check.Run("Stand-in for a sound device: fades through black under music, twice as fast", () => PlaysArrangement(Fade.Black, "song.m4a", 1.3, 2));
        await Check.Run("Stand-in for a sound device: crossfades under music, half as fast", () => PlaysArrangement(Fade.Crossfade, "song.flac", 4.1, 0.5));
        await Check.Run("Stand-in for a sound device: jumps into the middle of fades", JumpsIntoFades);
        await Check.Run("Stand-in for a sound device: another speed in the middle of a fade", ChangesSpeed);
        await Check.Run("Stand-in for a sound device: music that is gone or breaks off", PlaysWithoutTheSong);
        await Check.Run("Stand-in for a sound device: one that is too fast", () => Follows(1.004));
        await Check.Run("Stand-in for a sound device: one that is too slow", () => Follows(0.996));
        await Check.Run("Stand-in for a sound device: pausing and playing on, again and again", Pauses);
        await Check.Run("Stand-in for a sound device: no click when it pauses, jumps or is muted", NeverClicks);
        await Check.Run("Stand-in for a sound device: volume while playing", ChangesVolume);
        await Check.Run("Stand-in for a sound device: unplugged, and another one chosen", Moves);
        await Check.Run("Stand-in for a sound device: one that takes long to start", StartsLate);
        await Check.Run("Stand-in for a sound device: one that takes a lot in one go", TakesALot);
        await Check.Run("Stand-in for a sound device: after a short hang", Hangs);
        await Check.Run("Stand-in for a sound device: a broken recording", BreaksOff);
        await Check.Run("Stand-in for a sound device: a slow disk", WaitsForDisk);
        await Check.Run("Stand-in for Windows' own sound objects: playing, moving to another device, and none", CallsWindows);
        await Check.Run("Stand-in for Windows' own sound objects: devices that only take their own format", FitsTheDevice);
        await Check.Run("Stand-in for Windows' own sound objects: unplugged at any single call", DiesAnywhere);
        await Check.Run("Playing without sound, and without a sound device", PlaysSilently);
        await Check.Run("Files are let go after playing", LetsGo);
        await Check.Run("Nothing runs on when the app closes", EndsWithTheApp);
        await Check.Run("Clock on this machine as it is", PlaysHere);
        await Check.Run("Sound on a real device", UsesTheDevice);
    }

    private static Soundtrack Track(params FakeSpeaker?[] speakers)
    {
        var next = 0;
        return new(() => next < speakers.Length ? speakers[next++] : null, Listen, Sing);
    }

    /// <summary>The app's own code that talks to Windows, but the objects that answer it are made up.</summary>
    private static unsafe Soundtrack On(FakeWindows windows) =>
        new(() => Speaker.Open(new Com<IMMDeviceEnumerator>((IMMDeviceEnumerator*)windows.Hand(windows, typeof(IDevices).GUID))), Listen, Sing);

    // MARK: Recordings

    private static ISoundSource Listen(MediaInfo video) => video.File switch
    {
        "ruler" => new Made(t => (float)(t / 100)),
        "hum" => new Made(t => 0.4f * MathF.Sin((float)(2 * Math.PI * 220 * t % (2 * Math.PI)))),
        // Every fiftieth of a second takes a moment to read, so at first there is hardly anything to play.
        "lazy" => new Made(t => { if ((long)Math.Round(t * 48000) % 960 == 0) Thread.Sleep(3); return 0.4f * MathF.Sin((float)(2 * Math.PI * 220 * t % (2 * Math.PI))); }),
        "broken" => new Made(t => t < 0.5 ? (float)(t / 100) : throw new IOException("The disk is broken.")),
        "slow" => new Made(t => { if (t is >= 1 and < 1.00001) Thread.Sleep(1700); return (float)(t / 100); }),
        _ => new SoundReader(video.Playable, video.SoundLead),
    };

    private static ISoundSource Sing(string file) => file switch
    {
        "gone" => throw new FileNotFoundException("Nobody knows where it is.", file),
        "broken" => new Made(t => t < 0.5 ? 0.1f : throw new IOException("The disk is broken.")),
        _ => Songs.Open(file),
    };

    private static MediaInfo Recording(string name) => new() { File = name, Frames = new(30, 90), Duration = 90, Width = 2, Height = 2, HasSound = true };

    /// <summary>A recording made up on the spot. In the one called ruler every sample tells its own time.</summary>
    private sealed class Made(Func<double, float> sound) : ISoundSource
    {
        private long at;
        public int Rate => 48000;
        public int Channels => 1;
        public void Seek(double time) => at = Math.Max(0, (long)(time * 50) - 1) * 960;
        public (double At, ReadOnlyMemory<float> Samples)? Read()
        {
            var data = new float[960];
            var start = at;
            for (var i = 0; i < data.Length; i++) data[i] = sound((start + i) / 48000.0);
            at += data.Length;
            return (start / 48000.0, data);
        }
        public void Dispose() { }
    }

    // MARK: Checks

    private static void PlaysTheMix()
    {
        var film = Films.Open(Films.At("x264.mp4"));
        Part[] parts = [new(film.File, 0, film.Duration)];
        var speaker = new FakeSpeaker();
        using var track = Track(speaker);
        var delays = new List<double>();
        foreach (var (from, seconds) in new[] { (0.0, 2.2), (2.345, 1.2), (6.5, 1.0), (film.Duration - 1, 1.3) })
        {
            var asked = Stopwatch.GetTimestamp();
            track.Play(parts, _ => film, from, 1);
            Thread.Sleep(TimeSpan.FromSeconds(seconds));
            track.Stop();
            Until(() => speaker.Runs.Length > 0 && speaker.Runs[^1].Ended, "it goes on after Stop");
            var run = speaker.Runs[^1];
            delays.Add(Seconds(run.Began - asked) - speaker.Delay);
            // The same in one go, with a reader of its own.
            var mixed = new List<float>();
            foreach (var block in Mixdown.Render(parts, _ => Listen(film), from)) { mixed.AddRange(block.Span); if (mixed.Count >= run.Taken * 2) break; }
            // Stopping in the middle, the very end dies away.
            var compared = from + seconds > film.Duration ? run.Taken : run.Taken - 960;
            var wrong = Enumerable.Range(0, Math.Min(mixed.Count, compared * 2)).Where(i => Math.Abs(mixed[i] - run.Sound[i]) > 0.002).ToList();
            Check.That(wrong.Count == 0, $"from {from}: {wrong.Count} samples are wrong, the first after {wrong.FirstOrDefault() / 96000.0:0.000} s");
            Check.That(run.Taken >= Math.Min(seconds - 0.3, film.Duration - from) * 48000 - 1, $"from {from}: only {run.Taken / 48000.0:0.00} s were played");
            speaker.Smooth(delays.Count);
        }
        Check.Note($"from Play to the first sound: {string.Join(", ", delays.Select(d => $"{d * 1000:0}"))} ms, without the device's own delay");
        Check.That(delays.All(d => d < 0.2), "that takes too long");
    }

    private static void PlaysClips(double rate, double from)
    {
        MediaInfo a = Films.Open(Films.At("x264.mp4")), b = Films.Open(Films.At("mono44.mp4"));
        // Four, three and two seconds long.
        Part[] parts = [new(a.File, 1.2, 3.2, 0.5), new(b.File, 2.5, 5.5, 1, 0.5), new(a.File, 5.3, 9.3, 2)];
        var end = parts.Sum(p => p.Duration);
        var speaker = new FakeSpeaker();
        using var track = Track(speaker);
        track.Play(parts, f => f == a.File ? a : b, from, rate);
        var watch = new Watch(track, speaker, time => from + time * rate);
        watch.For((end - from) / rate + 0.4);
        Check.Near(track.At(Stopwatch.GetTimestamp()), end, 0, "the end");
        Check.That(track.Running, "it isn't running at the end");
        track.Stop();
        Until(() => speaker.Runs[^1].Ended, "it goes on after Stop");
        var run = speaker.Runs[^1];
        Check.Near(run.Taken / 48000.0, (end - from) / rate, 0.0001, "length");
        speaker.Smooth(1);
        // Every beep in its place: as it was recorded where nothing changes its speed, and nearly so elsewhere.
        var wanted = new List<(double At, double Level, double Slack)>();
        double begin = 0;
        foreach (var part in parts)
        {
            var film = part.File == a.File ? a : b;
            foreach (var beep in Films.BeepsOf(film))
                if (beep >= part.Start && beep < part.End && begin + (beep - part.Start) / part.Pace is var t && t >= from)
                    wanted.Add(((t - from) / rate, part.Volume * Films.Loud(film), part.Pace * rate == 1 ? 0.003 : 0.035));
            begin += part.Duration;
        }
        var heard = Seen.Listen([(0.0, run.Sound.ToArray())], 48000, 2);
        Check.That(heard.Count == wanted.Count, $"{heard.Count} beeps instead of {wanted.Count}: {string.Join(" ", heard.Select(h => $"{h.At:0.000}"))} instead of {string.Join(" ", wanted.Select(w => $"{w.At:0.000}"))}");
        foreach (var (h, w) in heard.Zip(wanted))
        {
            Check.Near(h.At, w.At, w.Slack, "beep");
            Check.Near(h.Level, w.Level, w.Level * 0.25, "level");
            Check.Near(h.Pitch, 1000, 30, "pitch");
        }
        Check.Note($"beeps are off by {string.Join(" ", heard.Zip(wanted).Select(p => $"{(p.First.At - p.Second.At) * 1000:0.0}"))} ms; pitch {string.Join(" ", heard.Select(h => $"{h.Pitch:0}"))}");
        watch.Judge(0.003);
    }

    // MARK: Music and fades

    private static (MediaInfo Film, Arrangement All) Arrange(Fade fade, string song)
    {
        var film = Films.Open(Films.At("x264.mp4"));
        return (film, new(SongTests.Clips(film.File), fade, new(Path.Combine(Films.At("songs"), song), "Tune", 0.5)));
    }

    /// <summary>What came out of the device is what is mixed in one go, with readers of its own.</summary>
    /// <param name="frames">How many of them to compare.</param>
    private static void Same(FakeSpeaker.Run run, Arrangement all, MediaInfo film, double from, double rate, int frames)
    {
        var mixed = new List<float>();
        foreach (var block in Mixdown.Render(all, f => f == film.File ? Listen(film) : Sing(f), from, rate)) { mixed.AddRange(block.Span); if (mixed.Count >= frames * 2) break; }
        var wrong = Enumerable.Range(0, Math.Min(mixed.Count, frames * 2)).Where(i => Math.Abs(mixed[i] - run.Sound[i]) > 0.002).ToList();
        Check.That(mixed.Count >= frames * 2 && wrong.Count == 0, $"from {from:0.00}: {wrong.Count} samples of {frames * 2} are wrong, the first after {wrong.FirstOrDefault() / 96000.0:0.000} s");
    }

    private static void PlaysArrangement(Fade fade, string song, double from, double rate)
    {
        var (film, all) = Arrange(fade, song);
        var speaker = new FakeSpeaker();
        using var track = Track(speaker);
        track.Play(all, _ => film, from, rate);
        var watch = new Watch(track, speaker, time => from + time * rate);
        watch.For((all.Duration - from) / rate + 0.4);
        Check.Near(track.At(Stopwatch.GetTimestamp()), all.Duration, 0, "the end");
        track.Stop();
        Until(() => speaker.Runs[^1].Ended, "it goes on after Stop");
        var run = speaker.Runs[^1];
        Check.Near(run.Taken / 48000.0, (all.Duration - from) / rate, 0.0001, "length");
        speaker.Smooth(1);
        Same(run, all, film, from, rate, run.Taken);
        SongTests.Judge(run.Sound, all, film, from, rate);
        watch.Judge(0.003);
    }

    private static void JumpsIntoFades()
    {
        foreach (var song in new[] { "song.mp3", "song.m4a" })
        {
            var (film, all) = Arrange(Fade.Crossfade, song);
            var speaker = new FakeSpeaker();
            using var track = Track(speaker);
            var delays = new List<double>();
            // In the first fade, in the second one, back into the first, where the song begins again, and while it fades out.
            foreach (var from in new[] { 2.2, 4.2, 2.05, 4.9, 7.1 })
            {
                var asked = Stopwatch.GetTimestamp();
                track.Play(all, _ => film, from, 1);
                var watch = new Watch(track, speaker, time => from + time);
                watch.For(0.7);
                track.Stop();
                Until(() => speaker.Runs.Length > 0 && speaker.Runs[^1].Ended, "it goes on after Stop");
                var run = speaker.Runs[^1];
                delays.Add(Seconds(run.Began - asked) - speaker.Delay);
                // Stopping in the middle, the very end dies away.
                Same(run, all, film, from, 1, run.Taken - 960);
                Check.That(run.Taken > 48000 * 0.35, $"from {from}: only {run.Taken / 48000.0:0.00} s were played");
                Check.That(watch.Back == 0, "the clock goes back");
            }
            speaker.Smooth(delays.Count);
            Check.Note($"{song}: from Play to the first sound {string.Join(", ", delays.Select(d => $"{d * 1000:0}"))} ms, without the device's own delay");
            Check.That(delays.Max() < 0.6 && delays.Order().ElementAt(2) < 0.2, "that takes too long");
        }
    }

    /// <summary>The player starts anew from where its clock is.</summary>
    private static void ChangesSpeed()
    {
        var (film, all) = Arrange(Fade.Crossfade, "song.mp3");
        var speaker = new FakeSpeaker();
        using var track = Track(speaker);
        double from = 1.6, rate = 1;
        track.Play(all, _ => film, from, rate);
        foreach (var next in new[] { 2, 0.5, 1 })
        {
            var (start, speed) = (from, rate);
            var watch = new Watch(track, speaker, time => start + time * speed);
            watch.For(0.6);
            Check.That(watch.Back == 0, "the clock goes back");
            (from, rate) = (track.At(Stopwatch.GetTimestamp()), next);
            Check.That(from > start + 0.3 * speed, $"the clock is only at {from:0.00}");
            var before = speaker.Runs.Length;
            track.Play(all, _ => film, from, rate);
            Until(() => speaker.Runs.Length > before && speaker.Runs[before - 1].Ended, "nothing is heard at the new speed");
            var run = speaker.Runs[before - 1];
            Same(run, all, film, start, speed, run.Taken - 960);
        }
        track.Stop();
    }

    private static void PlaysWithoutTheSong()
    {
        foreach (var song in new[] { "gone", "broken" })
        {
            var speaker = new FakeSpeaker();
            using var track = Track(speaker);
            track.Play(new Arrangement([new("ruler", 0, 90)], Fade.None, new(song, "Tune", 1)), Recording, 0, 1);
            var watch = new Watch(track, speaker, time => time);
            watch.For(1.5);
            track.Stop();
            Until(() => speaker.Runs[^1].Ended, "it goes on after Stop");
            var run = speaker.Runs[^1];
            // Every sample of the clip tells its own time.
            Check.Near(run.Sound[2 * 12000] * 100, song == "broken" ? 10.25 : 0.25, 0.001, $"{song}: after a quarter of a second");
            Check.Near(run.Sound[2 * 48000] * 100, 1, 0.001, $"{song}: after a second");
            speaker.Smooth(1);
            Check.That(watch.Back == 0, "the clock goes back");
        }
    }

    private static void Follows(double speed)
    {
        var speaker = new FakeSpeaker { Speed = speed, Jitter = 0.002 };
        using var track = Track(speaker);
        track.Play([new("ruler", 0, 90)], Recording, 3, 1);
        var watch = new Watch(track, speaker, _ => null);
        watch.For(5);
        watch.Judge(0.004);
    }

    private static void Pauses()
    {
        var film = Films.Open(Films.At("x264.mp4"));
        Part[] parts = [new(film.File, 0, film.Duration)];
        var speaker = new FakeSpeaker();
        using var track = Track(speaker);
        var random = new Random(3);
        List<double> starts = [], stops = [];
        for (var i = 0; i < 15; i++)
        {
            var from = 0.5 + random.NextDouble() * 8;
            var before = speaker.Runs.Length;
            track.Play(parts, _ => film, from, 1);
            var began = Stopwatch.GetTimestamp();
            // Now and then there is something else to play before the first sound.
            if (i % 5 == 4) { Thread.Sleep(random.Next(15)); track.Play(parts, _ => film, from = 1, 1); }
            // It stands still until the first sound.
            while (true)
            {
                var now = Stopwatch.GetTimestamp();
                var time = track.At(now);
                var runs = speaker.Runs;
                if (time > from) { Check.That(runs.Length > before && now >= runs[^1].Began && runs[^1].Began > 0, $"the clock begins {Seconds(now - began) * 1000:0} ms after Play, before the sound"); break; }
                if (Seconds(now - began) > 1) { Check.That(false, "the clock doesn't begin"); break; }
            }
            starts.Add(Seconds(Stopwatch.GetTimestamp() - began));
            Thread.Sleep(random.Next(20, 200));
            var asked = Stopwatch.GetTimestamp();
            track.Stop();
            var stopped = track.At(Stopwatch.GetTimestamp());
            Check.That(!track.Running, "it is running after Stop");
            Until(() => speaker.Runs[^1].Ended, "it goes on after Stop");
            stops.Add(Seconds(speaker.Runs[^1].End - asked));
            Check.Near(track.At(Stopwatch.GetTimestamp()), stopped, 0, "time after Stop");
        }
        Check.Note($"from Play to the clock running {starts.Average() * 1000:0} ms on average and {starts.Max() * 1000:0} at most, of which the device takes {speaker.Delay * 1000:0}; from Stop to silence {stops.Average() * 1000:0.0} and {stops.Max() * 1000:0.0} ms");
        Check.That(stops.Average() < 0.08, "stopping takes too long");
    }

    private static void NeverClicks()
    {
        var speaker = new FakeSpeaker();
        using var track = Track(speaker);
        var random = new Random(4);
        for (var i = 0; i < 12; i++)
        {
            track.Volume = 1;
            track.Play([new("hum", 0, 90)], Recording, random.NextDouble() * 80, 1);
            Thread.Sleep(random.Next(100, 220));
            // One after the other: a pause, a jump, and nothing to be heard any more.
            if (i % 3 == 0) track.Stop();
            if (i % 3 != 2) continue;
            track.Volume = 0;
            Thread.Sleep(120);
        }
        track.Volume = 1;
        // And just before the end, when nothing more is mixed.
        for (var i = 0; i < 8; i++)
        {
            track.Play([new("hum", 0, 2)], Recording, 1.9, 1);
            Thread.Sleep(50 + 10 * i);
            track.Stop();
            Thread.Sleep(80);
        }
        Until(() => speaker.Runs[^1].Ended, "it goes on after Stop");
        double steepest = 0, left = 0;
        foreach (var run in speaker.Runs)
        {
            // With the silence before and after it.
            float[] heard = [0, .. Enumerable.Range(0, run.Taken).Select(k => run.Sound[2 * k]), 0];
            for (var k = 1; k < heard.Length; k++) steepest = Math.Max(steepest, Math.Abs(heard[k] - heard[k - 1]));
            left = Math.Max(left, Math.Abs(heard[^2]));
        }
        Check.Note($"{speaker.Runs.Length} starts, the steepest step is {steepest:0.0000} (the sound itself has {0.4 * 2 * Math.PI * 220 / 48000:0.0000}), and it ends at {left:0.0000}");
        Check.That(speaker.Runs.Length >= 12, "it didn't start as often as it should");
        Check.That(steepest < 0.4 * 2 * Math.PI * 220 / 48000 + 0.003 && left < 0.001, "that clicks");
    }

    private static void ChangesVolume()
    {
        var speaker = new FakeSpeaker();
        using var track = Track(speaker);
        track.Volume = 0.5;
        track.Play([new("hum", 0, 90, 1, 0.8)], Recording, 1, 1);
        var changes = new List<(long When, double To)>();
        foreach (var to in new[] { 1, 0.25, 2, 0, 1 })
        {
            Thread.Sleep(400);
            changes.Add((Stopwatch.GetTimestamp(), to));
            track.Volume = to;
        }
        Thread.Sleep(400);
        track.Stop();
        Until(() => speaker.Runs[^1].Ended, "it goes on after Stop");
        var run = speaker.Runs[^1];
        double Loud(int frame) => Enumerable.Range(frame, 220).Max(i => Math.Abs(run.Sound[2 * i]));      // one wave
        Check.Near(Loud(4800), 0.4 * 0.8 * 0.5, 0.003, "loudness at first");
        var volume = 0.5;
        foreach (var (when, to) in changes)
        {
            var frame = (int)run.At(when);
            var after = Enumerable.Range(0, 100).First(i => Math.Abs(Loud(frame + i * 96) - 0.4 * 0.8 * to) < 0.004) * 0.002;
            Check.That(after < 0.12, $"from {volume} to {to} takes {after * 1000:0} ms");
            Check.Note($"from {volume} to {to} is heard {after * 1000:0} ms later");
            volume = to;
        }
        var jump = Enumerable.Range(1, run.Taken - 1).Max(i => Math.Abs(run.Sound[2 * i] - run.Sound[2 * i - 2]));
        // The steepest a wave of this kind gets by itself, and a little for the change.
        Check.That(jump < 0.64 * 2 * Math.PI * 220 / 48000 + 0.003, $"there is a click of {jump:0.000}");
    }

    private static void PlaysSilently()
    {
        var film = Films.Open(Films.At("silent.mp4"));
        var asked = 0;
        using (var track = new Soundtrack(() => { asked++; return null; }, Listen, Sing))
        {
            track.Play([new(film.File, 0, film.Duration)], _ => film, 1, 2);
            Even("without sound", track, 1, 2, 0.001);
            Check.That(asked == 0, "it looked for a sound device");
            track.Play([new("hum", 0, 90, 1, 0)], Recording, 1, 1);
            Even("with the volume at zero", track, 1, 1, 0.001);
            Check.That(asked == 0, "it looked for a sound device");
            track.Play([new("hum", 0, 90)], Recording, 4, 0.5);
            Even("without a sound device", track, 4, 0.5, 0.05);
            Check.That(asked is > 0 and < 4, $"it looked {asked} times for a sound device");
        }
        // One is plugged in after a while.
        var speaker = new FakeSpeaker();
        asked = 0;
        using (var track = new Soundtrack(() => ++asked < 5 ? null : speaker, Listen, Sing))
        {
            track.Play([new("ruler", 0, 90)], Recording, 0, 1);
            Even("until there is a sound device", track, 0, 1, 0.05);
            var watch = new Watch(track, speaker, _ => null);
            watch.For(3.5);
            Check.That(speaker.Runs.Length == 1, "nothing is played on the new sound device");
            watch.Judge(0.004);
        }

        static void Even(string what, Soundtrack track, double from, double rate, double patience)
        {
            var began = Stopwatch.GetTimestamp();
            while (track.At(Stopwatch.GetTimestamp()) == from && Seconds(Stopwatch.GetTimestamp() - began) < 1) { }
            var start = Stopwatch.GetTimestamp();
            var first = track.At(start);
            Check.That(Seconds(start - began) <= patience, $"{what} the clock waits {Seconds(start - began) * 1000:0} ms");
            double worst = 0;
            while (Seconds(Stopwatch.GetTimestamp() - start) < 0.5)
            {
                var now = Stopwatch.GetTimestamp();
                worst = Math.Max(worst, Math.Abs(track.At(now) - first - Seconds(now - start) * rate));
                Thread.Sleep(1);
            }
            Check.That(worst < 0.00001, $"{what} the clock is off by {worst * 1000:0.000} ms");
        }
    }

    private static void Moves()
    {
        FakeSpeaker a = new(), b = new() { Speed = 1.001 }, c = new();
        using var track = Track(a, b, c);
        track.Play([new("ruler", 0, 90)], Recording, 0, 1);
        var watch = new Watch(track, a, _ => null);
        watch.For(1.2);
        var pulled = Stopwatch.GetTimestamp();
        a.Broken = true;
        watch.On(b).For(1.5);
        Check.That(a.Disposed && b.Runs.Length == 1, "the sound didn't move when the device was unplugged");
        var silent = Seconds(b.FirstSound - pulled);
        var chosen = Stopwatch.GetTimestamp();
        b.Outdated = true;
        watch.On(c).For(2);
        Check.That(b.Disposed && c.Runs.Length == 1, "the sound didn't move to the device that was chosen");
        var moved = Seconds(c.FirstSound - chosen);
        Check.Note($"silent for {silent * 1000:0} ms when a device is unplugged; {moved * 1000:0} ms until another one is noticed and used");
        Check.That(silent < 0.25 && moved < 1.4, "that takes too long");
        watch.Judge(0.004);
        // The pictures never notice.
        Check.That(watch.Slowest > 0.7 && watch.Fastest < 1.3, $"the clock runs between {watch.Slowest:0.00} and {watch.Fastest:0.00} times as fast as it should");
    }

    private static void StartsLate()
    {
        var speaker = new FakeSpeaker { Delay = 0.8 };
        using var track = Track(speaker);
        track.Play([new("ruler", 0, 90)], Recording, 5, 1);
        var began = Stopwatch.GetTimestamp();
        Thread.Sleep(400);
        Check.Near(track.At(Stopwatch.GetTimestamp()), 5, 0, "time after 0.4 s");
        Thread.Sleep(300);
        var now = Stopwatch.GetTimestamp();
        Check.Near(track.At(now), 5 + Seconds(now - began) - 0.5, 0.01, "time after 0.7 s");
        // The pictures began without the sound, so they wait for it now.
        Thread.Sleep(700);
        var watch = new Watch(track, speaker, _ => null);
        watch.For(1);
        watch.Judge(0.004);
    }

    private static void TakesALot()
    {
        // As some do that have no cable: 30 ms each time. That is more than what is mixed first.
        var speaker = new FakeSpeaker { Period = 1440 };
        using var track = Track(speaker);
        track.Play([new("lazy", 0, 90)], Recording, 1, 1);
        Thread.Sleep(900);
        track.Stop();
        Until(() => speaker.Runs is [.., { Ended: true }], "it goes on after Stop");
        speaker.Smooth(1);
    }

    private static void Hangs()
    {
        var speaker = new FakeSpeaker();
        using var track = Track(speaker);
        track.Play([new("ruler", 0, 90)], Recording, 0, 1);
        var watch = new Watch(track, speaker, _ => null);
        watch.For(1);
        speaker.Hang = 0.3;
        watch.For(2.5);
        Check.That(speaker.Runs.Length == 2, $"it started {speaker.Runs.Length} times");
        watch.Judge(0.004);
        Check.That(watch.Slowest > 0.7 && watch.Fastest < 1.3, $"the clock runs between {watch.Slowest:0.00} and {watch.Fastest:0.00} times as fast as it should");
    }

    private static void BreaksOff()
    {
        var speaker = new FakeSpeaker();
        using var track = Track(speaker);
        // The first is silent after half a second, and the second comes in its place all the same.
        track.Play([new("broken", 0, 1), new("ruler", 7, 9)], Recording, 0, 1);
        var watch = new Watch(track, speaker, _ => null, value => value > 5 ? value - 6 : value);
        watch.For(2.5);
        track.Stop();
        Until(() => speaker.Runs[^1].Ended, "it goes on after Stop");
        var run = speaker.Runs[^1];
        Check.That(run.Sound.Skip(96000 * 6 / 10).Take(96000 * 3 / 10).All(v => v == 0), "the broken part isn't silent");
        Check.Near(run.Sound[2 * 72000] * 100, 7.5, 0.0001, "the next part");
        watch.Judge(0.003);
    }

    private static void WaitsForDisk()
    {
        var speaker = new FakeSpeaker();
        using var track = Track(speaker);
        track.Play([new("slow", 0, 90)], Recording, 0, 1);
        var watch = new Watch(track, speaker, _ => null);
        watch.For(3.5);
        track.Stop();
        Until(() => speaker.Runs[^1].Ended, "it goes on after Stop");
        // The device may stop in the meantime and start again. What counts is when sound came out of it.
        var heard = speaker.Runs.SelectMany(run => run.Periods.Where(p => run.Sound.Skip(2 * p.First).Take(2 * p.Count).Any(v => v != 0))).Select(p => p.When).ToList();
        var silent = heard.Zip(heard.Skip(1), (one, next) => Seconds(next - one)).Max();
        Check.Note($"silent for {silent:0.00} s, {speaker.Runs.Length} starts");
        Check.That(silent is > 0.5 and < 1, "that isn't what a disk that stops for 1.7 s should do");
        watch.Judge(0.003);
        Check.That(watch.Slowest > 0.9 && watch.Fastest < 1.1, $"the clock runs between {watch.Slowest:0.00} and {watch.Fastest:0.00} times as fast as it should");
    }

    private static void EndsWithTheApp()
    {
        List<double> took = [];
        for (var i = 0; i < 6; i++)
        {
            var speaker = new FakeSpeaker();
            var used = false;
            var track = new Soundtrack(() => { used = true; return speaker; }, Listen, Sing);
            // Before anything was played, and then in the middle of it.
            if (i > 0) track.Play([new("hum", 0, 90)], Recording, 3, 1);
            Thread.Sleep(40 * i);
            var began = Stopwatch.GetTimestamp();
            track.Dispose();
            took.Add(Seconds(Stopwatch.GetTimestamp() - began));
            Check.That(speaker.Disposed || !used, "the device is still in use");
            speaker.Dispose();
        }
        Check.Note($"closed after {string.Join(", ", took.Select(t => $"{t * 1000:0}"))} ms");
        // It waits for its two threads, two seconds for each. So both have ended when that is quick.
        Check.That(took.Max() < 1, "something still runs");
    }

    private static void LetsGo()
    {
        Frees("x264.mp4", file => new([new(file, 0, 5)]));
        foreach (var name in new[] { "song.mp3", "song.m4a", "song.wav" }) Frees(Path.Combine("songs", name), file => new([new("hum", 0, 5)], Fade.None, new(file, "Tune", 1)));
    }

    private static void Frees(string name, Func<string, Arrangement> arrange)
    {
        var file = Path.Combine(Path.GetTempPath(), $"sve-{Guid.NewGuid():N}{Path.GetExtension(name)}");
        File.Copy(Films.At(name), file);
        try
        {
            var all = arrange(file);
            var film = all.Song is null ? Films.Open(file) : Recording("hum");
            using var track = Track(new FakeSpeaker());
            track.Play(all, _ => film, 0, 1);
            Thread.Sleep(300);
            Check.That(!Free(file), "the file isn't open while it plays, so this tells nothing");
            track.Close();
            var began = Stopwatch.GetTimestamp();
            Until(() => Free(file), "the file stays open after Close");
            Check.Note($"{name} is free {Seconds(Stopwatch.GetTimestamp() - began) * 1000:0} ms after Close");
            track.Play(all, _ => film, 0, 1);
            Thread.Sleep(300);
            track.Stop();
            Until(() => Free(file), "the file stays open after Stop", 5);
        }
        finally { try { File.Delete(file); } catch (IOException) { } }

        static bool Free(string file)
        {
            try { using var open = File.Open(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None); return true; }
            catch (IOException) { return false; }
        }
    }

    /// <summary>
    /// The code that talks to Windows, as it ships, but the objects that answer are made up here. They do what
    /// Microsoft's documentation says, and refuse what it forbids.
    /// </summary>
    private static void CallsWindows()
    {
        FakeSpeaker a = new(), b = new() { Speed = 1.0005 }, c = new();
        var windows = new FakeWindows { Chosen = a };
        using (var track = On(windows))
        {
            track.Play([new("ruler", 0, 90)], Recording, 3, 1);
            var watch = new Watch(track, a, _ => null);
            watch.For(1.5);
            track.Stop();
            Until(() => a.Runs is [{ Ended: true }], "it goes on after Stop");
            track.Play([new("ruler", 0, 90)], Recording, 3, 1);
            // Somebody chooses another device, and later pulls it out.
            watch = new Watch(track, a, _ => null);
            watch.For(0.3);
            windows.Chosen = b;
            watch.On(b).For(2.5);
            Check.That(a.Runs.Length == 2 && b.Runs.Length == 1, "the sound didn't move to the device that was chosen");
            windows.Chosen = null;
            b.Broken = true;
            watch.For(0.6);
            Check.That(b.Runs is [{ Ended: true }], "it still plays on the device that was pulled out");
            windows.Chosen = c;
            watch.On(c).For(2);
            Check.That(c.Runs.Length == 1, "the sound didn't come back");
            watch.Judge(0.003);
            Check.That(watch.Slowest > 0.85 && watch.Fastest < 1.15, $"the clock runs between {watch.Slowest:0.00} and {watch.Fastest:0.00} times as fast as it should");
            // Another app has it all to itself: AUDCLNT_E_DEVICE_IN_USE.
            windows.Chosen = new() { Refuses = unchecked((int)0x8889000A) };
            var before = track.At(Stopwatch.GetTimestamp());
            watch.For(1.5);
            Check.Near(track.At(Stopwatch.GetTimestamp()) - before, 1.5, 0.03, "what the clock has run without a device");
        }
        Check.That(windows.Wrong.Count == 0, "it doesn't follow the documentation: " + string.Join(", ", windows.Wrong.Distinct()));
        Check.Near(windows.Kept(), 0, 0, "how many references to Windows' objects it still holds in the end");
        Check.That(a.Runs.Concat(b.Runs).Concat(c.Runs).All(r => r.Ended), "a device still plays");
        foreach (var speaker in new[] { a, b, c }) speaker.Dispose();
    }

    /// <summary>
    /// Should Windows ever refuse to turn our sound into what a device needs, the app does that itself. Every sample here
    /// tells its own time, whatever the device makes of it.
    /// </summary>
    private static void FitsTheDevice()
    {
        foreach (var (rate, channels, bytes, real) in new[] { (48000, 2, 4, true), (44100, 2, 4, true), (96000, 6, 4, true), (192000, 8, 4, true), (44100, 1, 2, false), (48000, 2, 3, false), (88200, 4, 4, false) })
        {
            // It holds as little as Windows usually gives when it may decide.
            var speaker = new FakeSpeaker { Rate = rate, Period = rate / 100, Room = rate * 22 / 1000, Own = (channels, bytes, real) };
            var windows = new FakeWindows { Chosen = speaker };
            var off = double.NaN;
            using (var track = On(windows))
            {
                track.Play([new("ruler", 0, 90)], Recording, 3, 1);
                Thread.Sleep(600);
                lock (speaker.Gate)
                    if (speaker.Runs is [.., var playing] && Stopwatch.GetTimestamp() is var now) off = track.At(now) - 3 - playing.At(now) / rate;
                track.Stop();
                Until(() => speaker.Runs is [.., { Ended: true }], "it goes on after Stop");
            }
            var what = $"{rate} Hz, {channels} channels, {bytes} bytes of {(real ? "floating point" : "whole")} numbers";
            Check.That(windows.Wrong.Count == 0, $"{what}: it doesn't follow the documentation: " + string.Join(", ", windows.Wrong.Distinct()));
            Check.Near(windows.Kept(), 0, 0, $"{what}: how many references to Windows' objects it still holds");
            Check.That(speaker.Runs.Length > 0, $"{what}: nothing is played");
            if (speaker.Runs.Length == 0) continue;
            speaker.Smooth(1);
            var run = speaker.Runs[0];
            // Not while it fades in or out.
            var wrong = Enumerable.Range(rate / 20, Math.Max(1, run.Taken - rate / 10)).Max(i => Math.Abs(run.Sound[2 * i] * 100.0 - 3 - i / (double)rate));
            Check.Note($"{what}: every sample within {wrong * 1000:0.00} ms of its place, the clock {off * 1000:0.0} ms off");
            // With 16 bits a sample can't tell its time any better than that.
            Check.That(wrong < (bytes == 2 ? 0.004 : 0.0005), $"{what}: the sound is wrong");
            Check.That(Math.Abs(off) < 0.01, $"{what}: the clock is wrong");
            speaker.Dispose();
        }
    }

    /// <summary>
    /// Every call can be the first one that fails because the device is gone. Each time the sound has to move to the next
    /// device, at the right place, and nothing of the old one may be kept.
    /// </summary>
    private static void DiesAnywhere()
    {
        const int playing = 40, stopping = 10;
        var problems = new ConcurrentQueue<string>();
        var offs = new ConcurrentQueue<double>();
        foreach (var some in Enumerable.Range(0, playing + stopping).Chunk(10))
        {
            var threads = some.Select(i => new Thread(() =>
            {
                try { Once(i); }
                catch (Exception e) { problems.Enqueue($"{i}: {e.Message}"); }
            })).ToList();
            foreach (var thread in threads) thread.Start();
            foreach (var thread in threads) thread.Join();
        }
        foreach (var problem in problems) Check.That(false, problem);
        Check.Note($"unplugged at {playing} calls while it was opened and played, and at {stopping} after Stop; on the next device the clock is off by {offs.DefaultIfEmpty().Max() * 1000:0.0} ms at most");

        void Once(int i)
        {
            var stops = i >= playing;
            var what = stops ? $"unplugged {i - playing} calls after Stop" : $"unplugged after {i} calls";
            // Half of them want their own format, because that takes other calls.
            FakeSpeaker a = i % 2 == 0 ? new() : new() { Own = (6, 4, true) }, b = new();
            var windows = new FakeWindows { Chosen = a, Spare = b, Trouble = i % 7 == 6 ? 2 : 0 };
            Part[] parts = [new("ruler", 0, 90)];
            using (var track = On(windows))
            {
                if (!stops) a.Lasts = i;
                track.Play(parts, Recording, 3, 1);
                if (stops)
                {
                    if (!SpinWait.SpinUntil(() => a.Runs is [{ Taken: > 2400 }], 3000)) problems.Enqueue($"{what}: it never began");
                    a.Lasts = i - playing;
                    track.Stop();
                    Thread.Sleep(80);
                    track.Play(parts, Recording, 3, 1);
                }
                if (!SpinWait.SpinUntil(() => b.Runs is [.., { Taken: > 9600 }], 3000)) problems.Enqueue($"{what}: no sound on the next device");
                else lock (b.Gate)
                {
                    var (now, run) = (Stopwatch.GetTimestamp(), b.Runs[^1]);
                    var off = Math.Abs(track.At(now) - run.Sound[2 * (int)run.At(now)] * 100.0);
                    offs.Enqueue(off);
                    if (off > 0.02) problems.Enqueue($"{what}: the clock is off by {off * 1000:0.0} ms");
                }
            }
            if (windows.Wrong.Count > 0) problems.Enqueue($"{what}: it doesn't follow the documentation: {string.Join(", ", windows.Wrong.Distinct())}");
            if (windows.Kept() is not 0 and var kept) problems.Enqueue($"{what}: it still holds {kept} references to Windows' objects");
            a.Dispose();
            b.Dispose();
        }
    }

    /// <summary>With nothing made up, just as the app does it.</summary>
    private static void PlaysHere()
    {
        var film = Films.Open(Films.At("x264.mp4"));
        using (var ready = Speaker.Prepare()) Check.Note(ready.First ? "Windows runs the thread that plays sound before others" : "Windows doesn't run the thread that plays sound before others here");
        using var track = new Soundtrack();
        for (var i = 0; i < 3; i++)
        {
            var began = Stopwatch.GetTimestamp();
            track.Play([new(film.File, 0, film.Duration)], _ => film, i, 1);
            while (track.At(Stopwatch.GetTimestamp()) == i && Seconds(Stopwatch.GetTimestamp() - began) < 1) Thread.Sleep(1);
            var (start, first) = (Stopwatch.GetTimestamp(), 0.0);
            first = track.At(start);
            Thread.Sleep(900);
            var now = Stopwatch.GetTimestamp();
            Check.Near(track.At(now) - first, Seconds(now - start), 0.03, "what the clock has run");
            Check.Note($"the clock runs {Seconds(start - began) * 1000:0} ms after Play");
            track.Stop();
        }
    }

    private static void UsesTheDevice()
    {
        const string unproven = """
            Nobody has heard this app yet. Only a PC with a sound device can prove
                  that Windows takes our format or, when it refuses that, the device's own one,
                  that it asks for sound every hundredth of a second and its clock tells what is heard,
                  that the sound is clean and as loud as it should be,
                  how long it takes to open a real device and to start it, and
                  that a real one fails like the stand-ins when somebody pulls it out.
            """;
        Check.Note(Devices());
        ISpeaker? device;
        var asked = Stopwatch.GetTimestamp();
        try { device = Speaker.Open(); }
        catch (Exception e) { throw new NotHere($"Windows can't play sound here: {e.Message} (0x{e.HResult:X8}). {unproven}"); }
        if (device is null) throw new NotHere($"This machine has no sound device. {unproven}");
        using var speaker = device;
        Check.Note($"opened in {Seconds(Stopwatch.GetTimestamp() - asked) * 1000:0} ms{(((Speaker)speaker).Fits ? ", but only in its own format" : "")}; it can hold {speaker.Room} frames and takes {speaker.Period} in one go");
        Check.That(!speaker.Outdated, "it is outdated at once");
        for (var turn = 0; turn < 2; turn++)
        {
            var hum = Enumerable.Range(0, 480 * 8).SelectMany(i => Enumerable.Repeat(0.1f * MathF.Sin(2 * MathF.PI * i / 109), 2)).ToArray();
            long given = 0, began = 0;
            double first = 0, last = 0;
            var (places, wakes) = (new List<(double Place, long When)>(), 0);
            while (given < 48000 * 3)
            {
                var room = Math.Min(480 * 8, speaker.Room) - speaker.Waiting;
                if (room > 0) { speaker.Give(hum.AsSpan(0, room * 2)); given += room; }
                if (began == 0) { began = Stopwatch.GetTimestamp(); speaker.Start(); }
                if (speaker.Hungry.WaitOne(100)) wakes++;
                var (place, when) = speaker.Heard;
                if (place > 0 && first == 0) first = Seconds(Stopwatch.GetTimestamp() - began);
                Check.That(place >= last, "its position goes back");
                last = place;
                if (place > 0.2) places.Add((place, when));
            }
            Check.That(places.Count > 100, "it doesn't say how far it is");
            if (places.Count == 0) return;
            var ((from, start), (to, end)) = (places[0], places[^1]);
            var speed = (to - from) / Seconds(end - start);
            var off = places.Max(p => Math.Abs(p.Place - from - Seconds(p.When - start) * speed));
            asked = Stopwatch.GetTimestamp();
            speaker.Stop();
            Check.Note($"first heard after {first * 1000:0} ms, runs at {speed:0.00000} of the PC's clock and is up to {off * 1000:0.0} ms uneven, asks for more {wakes / Seconds(end - start):0} times a second, stops in {Seconds(Stopwatch.GetTimestamp() - asked) * 1000:0} ms");
            Check.Near(speed, 1, 0.01, "speed");
            Check.Near(speaker.Heard.Seconds, 0, 0, "its position after Stop");
            Check.Near(speaker.Waiting, 0, 0, "what it still has after Stop");
        }
    }

    // MARK: Help

    /// <summary>What Windows itself says about sound devices here, whether they can be used or not.</summary>
    private static unsafe string Devices()
    {
        var services = new[] { "AudioEndpointBuilder", "Audiosrv" }.Select(name =>
        {
            using var ask = Process.Start(new ProcessStartInfo("sc.exe", ["query", name]) { RedirectStandardOutput = true })!;
            return $"{name} {(ask.StandardOutput.ReadToEnd().Contains("RUNNING") ? "runs" : "doesn't run")}";
        }).ToList();
        Guid type = new("BCDE0395-E52F-467C-8E3D-C4579291692E"), side = typeof(IDevices).GUID;
        void* made;
        PInvoke.CoCreateInstance(&type, null, CLSCTX.CLSCTX_ALL, &side, &made).ThrowOnFailure();
        var wrappers = new StrategyBasedComWrappers();
        // For playing and recording, in all four states.
        Marshal.ThrowExceptionForHR(((IDevices)wrappers.GetOrCreateObjectForComInstance((nint)made, CreateObjectFlags.None)).EnumAudioEndpoints(2, 15, out var list));
        var devices = (IDeviceList)wrappers.GetOrCreateObjectForComInstance(list, CreateObjectFlags.None);
        Marshal.ThrowExceptionForHR(devices.GetCount(out var count));
        var states = new List<string>();
        for (uint i = 0; i < count; i++)
        {
            Marshal.ThrowExceptionForHR(devices.Item(i, out var one));
            Marshal.ThrowExceptionForHR(((IDevice)wrappers.GetOrCreateObjectForComInstance(one, CreateObjectFlags.None)).GetState(out var state));
            states.Add(state switch { 1 => "active", 2 => "switched off", 4 => "not there", 8 => "unplugged", _ => $"state {state}" });
        }
        return $"{string.Join(", ", services)}. Windows lists {count} sound devices, whatever state they are in{(count > 0 ? ": " + string.Join(", ", states) : "")}";
    }

    private static double Seconds(long ticks) => ticks / (double)Stopwatch.Frequency;

    private static void Until(Func<bool> done, string otherwise, double seconds = 1)
    {
        var began = Stopwatch.GetTimestamp();
        while (!done())
        {
            if (Seconds(Stopwatch.GetTimestamp() - began) > seconds) { Check.That(false, otherwise); return; }
            Thread.Sleep(1);
        }
    }

    /// <summary>
    /// Compares the clock with what really comes out of the device at the same moment, hundreds of times a second.
    /// </summary>
    /// <param name="when">Which time of the programme belongs to a time since the start. Null when the sound itself tells, as a ruler does.</param>
    /// <param name="read">Which time of the programme a time read from the ruler belongs to.</param>
    private sealed class Watch(Soundtrack track, FakeSpeaker speaker, Func<double, double?> when, Func<double, double>? read = null)
    {
        // How long the device had been playing, too, because after a start the clock needs a moment to come round.
        private readonly List<(double Time, double Off, double Since)> off = [];
        private readonly long began = Stopwatch.GetTimestamp();
        private double before = double.NaN;
        private long asked;
        private double back;
        /// <summary>How far the clock ever went back.</summary>
        public double Back => back;
        public double Slowest { get; private set; } = 1;
        public double Fastest { get; private set; } = 1;

        public Watch On(FakeSpeaker other) { speaker = other; return this; }

        public void For(double seconds)
        {
            var until = Stopwatch.GetTimestamp() + (long)(seconds * Stopwatch.Frequency);
            // Over a tenth of a second, so that rounding doesn't matter.
            Queue<(long Ticks, double Time)> last = [];
            var first = track.At(Stopwatch.GetTimestamp());
            while (Stopwatch.GetTimestamp() is var now && now < until)
            {
                var time = track.At(now);
                if (now > asked && time < before) back = Math.Max(back, before - time);
                (before, asked) = (time, now);
                double frame = 0, value = 0, since = 0;
                var (plays, steady) = (false, false);
                lock (speaker.Gate)
                    if (speaker.Runs.LastOrDefault() is { Ended: false, Began: > 0 } run && now > run.Began)
                    {
                        (frame, since) = (run.At(now), Seconds(now - run.Began));
                        plays = frame < run.Taken - 1;
                        value = plays ? run.Sound[2 * (int)frame] * 100.0 : 0;
                        // Neither while it fades in, nor in silence, nor across a cut.
                        steady = plays && frame > 600 && value > 0 && Math.Abs(run.Sound[2 * (int)frame - 600] * 100.0 + 300 / 48000.0 - value) < 0.0001;
                    }
                if (plays && (when(frame / 48000) ?? (steady ? (double?)(read?.Invoke(value) ?? value) : null)) is { } truth) off.Add((Seconds(now - began), time - truth, since));
                // It may wait for the first sound, but not after that.
                if (time > first) last.Enqueue((now, time));
                while (last.Count > 0 && Seconds(now - last.Peek().Ticks) > 0.1) last.Dequeue();
                if (last.Count > 0 && Seconds(now - last.Peek().Ticks) is var passed && passed > 0.09)
                {
                    Slowest = Math.Min(Slowest, (time - last.Peek().Time) / passed);
                    Fastest = Math.Max(Fastest, (time - last.Peek().Time) / passed);
                }
                Thread.SpinWait(2000);
            }
        }

        /// <param name="slack">How far the clock may be off once it has had a second to come round.</param>
        public void Judge(double slack)
        {
            var settled = off.Where(o => o.Since > 1).Select(o => Math.Abs(o.Off)).Order().ToList();
            Check.That(settled.Count > 100, "nothing was compared");
            if (settled.Count == 0) return;
            var worst = off.MaxBy(o => Math.Abs(o.Off));
            Check.Note($"clock and sound compared {off.Count} times: off by {settled[settled.Count / 2] * 1000:0.00} ms in the middle and {settled[settled.Count * 99 / 100] * 1000:0.00} ms in 99 of 100 once settled, {worst.Off * 1000:0.0} ms at worst ({worst.Since:0.00} s after a start)");
            Check.That(settled[settled.Count * 99 / 100] < slack, "the clock is too far off");
            Check.That(back == 0, $"the clock goes back by {back * 1000:0.000} ms");
        }
    }
}
