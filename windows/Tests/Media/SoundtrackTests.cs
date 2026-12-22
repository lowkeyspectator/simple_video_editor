using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using SimpleVideoEditor.Sound;

namespace SimpleVideoEditor.Media.Tests;

/// <summary>The player's sound and clock, in real time, on a sound device that only exists here.</summary>
internal static class SoundtrackTests
{
    public static async Task All()
    {
        await Check.Run("What Windows has for sound here", Explore);
        await Check.Run("Sound is played exactly as it is mixed", PlaysTheMix);
        await Check.Run("Sound of several clips at several speeds", () => PlaysClips(1.5, 1));
        await Check.Run("Sound that is sped up and slowed down again", () => PlaysClips(0.5, 7.6));
        await Check.Run("Clock of a sound device that is too fast", () => Follows(1.004));
        await Check.Run("Clock of a sound device that is too slow", () => Follows(0.996));
        await Check.Run("Pausing and playing on, again and again", Pauses);
        await Check.Run("Volume while playing", ChangesVolume);
        await Check.Run("Playing without sound", PlaysSilently);
        await Check.Run("Sound moves to another device", Moves);
        await Check.Run("Sound device that takes long to start", StartsLate);
        await Check.Run("Sound after a short hang", Hangs);
        await Check.Run("Sound of a broken recording", BreaksOff);
        await Check.Run("Sound from a slow disk", WaitsForDisk);
        await Check.Run("Files are let go after playing", LetsGo);
    }

    private static Soundtrack Track(params FakeSpeaker?[] speakers)
    {
        var next = 0;
        return new(() => next < speakers.Length ? speakers[next++] : null, Listen);
    }

    // MARK: Recordings

    private static ISoundSource Listen(MediaInfo video) => video.File switch
    {
        "ruler" => new Made(t => (float)(t / 100)),
        "hum" => new Made(t => 0.4f * MathF.Sin((float)(2 * Math.PI * 220 * t % (2 * Math.PI)))),
        "broken" => new Made(t => t < 0.5 ? (float)(t / 100) : throw new IOException("The disk is broken.")),
        "slow" => new Made(t => { if (t is >= 1 and < 1.00001) Thread.Sleep(1700); return (float)(t / 100); }),
        _ => new SoundReader(video.Playable, video.SoundLead),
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
            var wrong = Enumerable.Range(0, Math.Min(mixed.Count, run.Taken * 2)).Where(i => Math.Abs(mixed[i] - run.Sound[i]) > 0.002).ToList();
            Check.That(wrong.Count == 0, $"from {from}: {wrong.Count} samples are wrong, the first after {wrong.FirstOrDefault() / 96000.0:0.000} s");
            Check.That(run.Taken >= Math.Min(seconds - 0.3, film.Duration - from) * 48000 - 1, $"from {from}: only {run.Taken / 48000.0:0.00} s were played");
            Check.That(run.Gaps == 0, $"from {from}: {run.Gaps} gaps");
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
        Check.That(speaker.Runs.Length == 1 && run.Gaps == 0, $"{run.Gaps} gaps, {speaker.Runs.Length} starts");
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
        Check.That(stops.Max() < 0.05, "stopping takes too long");
    }

    private static void ChangesVolume()
    {
        var speaker = new FakeSpeaker();
        using var track = Track(speaker);
        track.Volume = 0.5;
        track.Play([new("hum", 0, 90, 1, 0.8)], Recording, 1, 1);
        var changes = new List<(long When, double To)>();
        foreach (var to in new[] { 1, 0.25, 2 })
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
            Check.That(after < 0.15, $"from {volume} to {to} takes {after * 1000:0} ms");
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
        using (var track = new Soundtrack(() => { asked++; return null; }, Listen))
        {
            track.Play([new(film.File, 0, film.Duration)], _ => film, 1, 2);
            Even("without sound", track, 1, 2, 0.001);
            Check.That(asked == 0, "it looked for a sound device");
            track.Play([new("hum", 0, 90, 1, 0)], Recording, 1, 1);
            Even("with the volume at zero", track, 1, 1, 0.001);
            Check.That(asked == 0, "it looked for a sound device");
            track.Play([new("hum", 0, 90)], Recording, 4, 0.5);
            Even("without a sound device", track, 4, 0.5, 0.05);
            Check.That(asked == 1, $"it looked {asked} times for a sound device");
        }
        // One is plugged in after a while.
        var speaker = new FakeSpeaker();
        asked = 0;
        using (var track = new Soundtrack(() => ++asked < 3 ? null : speaker, Listen))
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
        var run = speaker.Runs[^1];
        var silent = Enumerable.Range(4800, run.Taken - 4800).Count(i => run.Sound[2 * i] == 0) / 48000.0;
        Check.Note($"silent for {silent:0.00} s");
        Check.That(speaker.Runs.Length == 1 && run.Gaps == 0, $"{run.Gaps} gaps, {speaker.Runs.Length} starts");
        Check.That(silent is > 0.1 and < 1.2, "that isn't what a disk that stops for 1.7 s should do");
        watch.Judge(0.003);
        Check.That(watch.Slowest > 0.9 && watch.Fastest < 1.1, $"the clock runs between {watch.Slowest:0.00} and {watch.Fastest:0.00} times as fast as it should");
    }

    private static void LetsGo()
    {
        var file = Path.Combine(Path.GetTempPath(), $"sve-{Guid.NewGuid():N}.mp4");
        File.Copy(Films.At("x264.mp4"), file);
        try
        {
            var film = Films.Open(file);
            using var track = Track(new FakeSpeaker());
            Part[] parts = [new(film.File, 0, film.Duration)];
            track.Play(parts, _ => film, 0, 1);
            Thread.Sleep(300);
            Check.That(!Free(file), "the file isn't open while it plays, so this tells nothing");
            track.Close();
            var began = Stopwatch.GetTimestamp();
            Until(() => Free(file), "the file stays open after Close");
            Check.Note($"free {Seconds(Stopwatch.GetTimestamp() - began) * 1000:0} ms after Close");
            track.Play(parts, _ => film, 0, 1);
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

    // MARK: Help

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
        public double Slowest { get; private set; } = 1;
        public double Fastest { get; private set; } = 1;

        public Watch On(FakeSpeaker other) { speaker = other; return this; }

        public void For(double seconds)
        {
            var until = Stopwatch.GetTimestamp() + (long)(seconds * Stopwatch.Frequency);
            // Over a tenth of a second, so that rounding doesn't matter.
            Queue<(long Ticks, double Time)> last = [];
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
                last.Enqueue((now, time));
                while (Seconds(now - last.Peek().Ticks) > 0.1) last.Dequeue();
                if (off.Count > 200 && Seconds(now - last.Peek().Ticks) is var passed && passed > 0.09)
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

    // MARK: This machine

    private static void Explore()
    {
        const BindingFlags all = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;
        var types = typeof(Soundtrack).Assembly.GetTypes();
        foreach (var name in new[] { "IMMDeviceEnumerator", "IMMDevice", "IMMDeviceCollection", "IAudioClient", "IAudioRenderClient", "IAudioClock", "IAudioStreamVolume", "WAVEFORMATEXTENSIBLE", "WAVEFORMATEX", "EDataFlow", "ERole", "AUDCLNT_SHAREMODE", "MMDeviceEnumerator" })
            foreach (var type in types.Where(t => t.Name == name))
            {
                Check.Note($"{type.FullName} {type.Attributes & TypeAttributes.LayoutMask} {type.StructLayoutAttribute?.Pack}");
                foreach (var m in type.GetMembers(all).Where(m => m is FieldInfo or MethodInfo { IsPrivate: false } && m.Name is not ("QueryInterface" or "AddRef" or "Release"))) Check.Note($"    {m}");
            }
        foreach (var m in types.Single(t => t.FullName == "Windows.Win32.PInvoke").GetMembers(all).Where(m => m.Name.StartsWith("AUDCLNT") || m.Name.StartsWith("Av") || m.Name.StartsWith("CoCreate") || m.Name.StartsWith("MFAudioFormat"))) Check.Note($"PInvoke: {m}");
        Shell("""
            Get-Service Audiosrv, AudioEndpointBuilder | Format-Table Name, Status, StartType -AutoSize
            Set-Service AudioEndpointBuilder -StartupType Manual; Set-Service Audiosrv -StartupType Manual
            Start-Service AudioEndpointBuilder; Start-Service Audiosrv
            Get-Service Audiosrv, AudioEndpointBuilder | Format-Table Name, Status, StartType -AutoSize
            foreach ($kind in 'Render', 'Capture') {
                Get-ChildItem "HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\MMDevices\Audio\$kind" -ErrorAction Ignore | ForEach-Object {
                    $names = (Get-ItemProperty "$($_.PSPath)\Properties" -ErrorAction Ignore).PSObject.Properties | Where-Object { $_.Value -is [string] } | ForEach-Object Value
                    "$kind $($_.PSChildName) state $($_.GetValue('DeviceState')): $($names -join ' | ')"
                }
            }
            Get-PnpDevice -ErrorAction Ignore | Where-Object { $_.Class -in 'MEDIA', 'AudioEndpoint', 'AudioProcessingObject' -or $_.FriendlyName -match 'audio|sound' } | Format-Table Class, Status, FriendlyName, InstanceId -AutoSize
            Select-String -Path C:\Windows\INF\*.inf -Pattern '^\s*Class\s*=\s*"?MEDIA' | ForEach-Object Filename | Sort-Object -Unique | Join-String -Separator ' '
            """);

        static void Shell(string script)
        {
            using var run = Process.Start(new ProcessStartInfo("pwsh", ["-NoProfile", "-Command", script]) { RedirectStandardOutput = true, RedirectStandardError = true })!;
            var errors = run.StandardError.ReadToEndAsync();
            foreach (var line in (run.StandardOutput.ReadToEnd() + errors.Result).Split('\n')) if (line.Trim() != "") Check.Note(line.TrimEnd());
        }
    }
}

/// <summary>Stands in for a sound device. It plays in real time and remembers everything.</summary>
internal sealed class FakeSpeaker : ISpeaker
{
    private const int Period = 480, Room = 9600;

    /// <summary>How fast its own clock is.</summary>
    public double Speed { get; init; } = 1;
    /// <summary>Seconds from the start to the first sound.</summary>
    public double Delay { get; init; } = 0.02;
    /// <summary>How far its reports can be off, in seconds.</summary>
    public double Jitter { get; init; }
    /// <summary>Everything fails, as it does after a device was unplugged.</summary>
    public volatile bool Broken;
    public bool Outdated { get; set; }
    public bool Disposed { get; private set; }
    /// <summary>Holds up its next caller for so many seconds, as a computer does that has too much to do.</summary>
    public double Hang { set => Volatile.Write(ref hang, value); }

    /// <summary>What it played from one start to the next stop.</summary>
    public sealed class Run
    {
        public List<float> Sound { get; } = [];
        /// <summary>When which frames came out.</summary>
        public List<(long When, int First, int Count)> Periods { get; } = [];
        public int Taken { get; set; }
        /// <summary>How often it had nothing to play although more was to come.</summary>
        public int Gaps { get; set; }
        /// <summary>When its first frame comes out. Zero until that is known.</summary>
        public long Began { get; set; }
        public volatile bool Ended;
        public long End { get; set; }

        /// <summary>The frame that comes out at a moment.</summary>
        public double At(long moment)
        {
            for (var i = Periods.Count - 1; i >= 0; i--)
                if (Periods[i].When <= moment) return Periods[i].First + Math.Min(Periods[i].Count, (moment - Periods[i].When) * 48000.0 / Stopwatch.Frequency);
            return 0;
        }
    }

    /// <summary>One for every start. Whoever looks into one that hasn't ended holds the lock.</summary>
    public volatile Run[] Runs = [];
    public Lock Gate { get; } = new();

    /// <summary>When the first sound that isn't silence came out of it.</summary>
    public long FirstSound
    {
        get
        {
            lock (Gate)
            {
                if (Runs.Length == 0) return long.MaxValue;
                var frame = Math.Max(0, Runs[0].Sound.FindIndex(v => v != 0)) / 2;
                return Runs[0].Began + (long)(frame / 48000.0 / Speed * Stopwatch.Frequency);
            }
        }
    }

    private readonly AutoResetEvent hungry = new(false);
    private readonly Random random = new(5);
    private Run run = new();
    private bool started;
    private double next, hang;

    public FakeSpeaker() => new Thread(() =>
    {
        while (!Disposed)
        {
            Thread.Sleep(5);
            lock (Gate) if (Pass(Stopwatch.GetTimestamp())) hungry.Set();
        }
    }) { IsBackground = true, Priority = ThreadPriority.Highest }.Start();

    /// <summary>Plays everything that was due until now.</summary>
    private bool Pass(long now)
    {
        var some = false;
        for (; started && next <= now; next += Period / 48000.0 / Speed * Stopwatch.Frequency)
        {
            var n = Math.Min(Period, run.Sound.Count / 2 - run.Taken);
            run.Periods.Add(((long)next + (long)(Delay * Stopwatch.Frequency), run.Taken, n));
            if (run.Began == 0) run.Began = run.Periods[0].When;
            run.Taken += n;
            some = true;
        }
        return some;
    }

    private T Do<T>(Func<long, T> what)
    {
        if (Interlocked.Exchange(ref hang, 0) is > 0 and var pause) Thread.Sleep(TimeSpan.FromSeconds(pause));
        if (Broken) throw new COMException("The device was unplugged.", unchecked((int)0x88890004));
        lock (Gate)
        {
            var now = Stopwatch.GetTimestamp();
            Pass(now);
            return what(now);
        }
    }

    public WaitHandle Hungry => hungry;
    public int Waiting => Do(_ => run.Sound.Count / 2 - run.Taken);

    public void Give(ReadOnlySpan<float> sound)
    {
        var copy = sound.ToArray();
        Do(_ =>
        {
            if (run.Sound.Count / 2 - run.Taken + copy.Length / 2 > Room) throw new COMException("Too much.", unchecked((int)0x88890006));
            if (run.Periods.Count > 0 && run.Periods[^1].Count < Period) run.Gaps++;
            run.Sound.AddRange(copy);
            return 0;
        });
    }

    public void Start() => Do(now =>
    {
        if (started) throw new COMException("Started twice.", unchecked((int)0x88890005));
        Runs = [.. Runs, run];
        (started, next) = (true, now);
        return 0;
    });

    public void Stop() => Do(now =>
    {
        if (started) (run.End, run.Ended) = (now, true);
        (started, run) = (false, new());
        return 0;
    });

    public (double Seconds, long Moment) Heard => Do(now =>
    {
        var frame = started ? run.At(now) : 0;
        return (frame > 0 ? frame / 48000 + (random.NextDouble() * 2 - 1) * Jitter : 0, now);
    });

    /// <summary>Like a real one, it may be let go after it broke.</summary>
    public void Dispose()
    {
        lock (Gate)
        {
            if (started) (run.End, run.Ended) = (Stopwatch.GetTimestamp(), true);
            (started, Disposed) = (false, true);
        }
    }
}
