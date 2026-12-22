using System.Diagnostics;
using SimpleVideoEditor.Sound;

namespace SimpleVideoEditor.Media;

/// <summary>
/// The sound of what is open, and the clock that its pictures follow. One thread mixes about a second ahead, and
/// another hands the sound to its device just before it is due. Playing never stops because of sound: whatever goes
/// wrong with it, the clock runs on.
/// </summary>
internal sealed class Soundtrack : IDisposable
{
    private const int Ahead = Resample.Rate;            // frames mixed in advance
    private const int Reach = Resample.Rate / 25;       // frames the device usually has in advance. A pause or a new volume is heard after them
    private const int Fade = Resample.Rate / 200;       // frames in which sound dies away

    private readonly Func<ISpeaker?> find;
    private readonly Func<MediaInfo, ISoundSource> listen;
    private readonly Func<string, ISoundSource> sing;
    private readonly SoundClock clock = new();
    private readonly object gate = new();
    private readonly AutoResetEvent wake = new(false);
    private readonly Thread mixer, feeder;
    private Mix? mix;           // what should be heard
    private int needed = Reach; // frames that have to be mixed before it can begin
    private bool leaving, closing;
    private double volume = 1;

    public Soundtrack() : this(Speaker.Open, video => new SoundReader(video.Playable, video.SoundLead), Songs.Open) { }

    /// <summary>Tests bring a device, recordings and songs of their own.</summary>
    /// <param name="find">Finds the device to play on. Null when there is none.</param>
    internal Soundtrack(Func<ISpeaker?> find, Func<MediaInfo, ISoundSource> listen, Func<string, ISoundSource> sing)
    {
        (this.find, this.listen, this.sing) = (find, listen, sing);
        mixer = new(Mixing) { Name = "Mixing sound", IsBackground = true, Priority = ThreadPriority.AboveNormal };
        feeder = new(Playing) { Name = "Playing sound", IsBackground = true, Priority = ThreadPriority.Highest };
        mixer.Start();
        feeder.Start();
    }

    /// <summary>From Play until Stop, also after the end.</summary>
    public bool Running => clock.Running;

    /// <summary>Multiplies what the parts say. Heard less than a tenth of a second later.</summary>
    public double Volume { get => Volatile.Read(ref volume); set => Volatile.Write(ref volume, value); }

    /// <summary>
    /// Returns at once. The clock stands at the first moment until it can be heard, or for half a second at most. It
    /// doesn't wait when there is nothing to hear.
    /// </summary>
    /// <param name="find">Called on another thread too.</param>
    /// <param name="from">In seconds of the programme, which is every part at its own pace, with music and fades.</param>
    /// <param name="rate">How fast to play all of it.</param>
    public void Play(Arrangement all, Func<string, MediaInfo> find, double from, double rate)
    {
        var heard = all.Song is { Volume: > 0 } || all.Parts.Any(p => p.Volume > 0 && find(p.File).HasSound);
        lock (gate)
        {
            mix = heard ? new(all, find, from, rate) : null;
            clock.Start(from, all.Duration, rate, heard, Stopwatch.GetTimestamp());
            Monitor.PulseAll(gate);
        }
        wake.Set();
    }

    /// <summary>The same for parts that are just laid end to end.</summary>
    public void Play(IReadOnlyList<Part> parts, Func<string, MediaInfo> find, double from, double rate) => Play(new Arrangement(parts), find, from, rate);

    /// <summary>Silent as soon as the sound has died away. The files stay open for a few seconds, so that playing on begins at once.</summary>
    public void Stop() => Stop(leave: false, close: false);

    /// <summary>Stops, and lets go of the files.</summary>
    public void Close() => Stop(leave: true, close: false);

    private void Stop(bool leave, bool close)
    {
        lock (gate)
        {
            clock.Stop(Stopwatch.GetTimestamp());
            mix = null;
            leaving |= leave;
            closing |= close;
            Monitor.PulseAll(gate);
        }
        wake.Set();
    }

    /// <summary>What can be heard at a moment, past or future, in seconds of the programme. Stands still after Stop.</summary>
    /// <param name="ticks">As Stopwatch counts them.</param>
    public double At(long ticks) => clock.At(ticks, Stopwatch.GetTimestamp());

    public void Dispose()
    {
        Stop(leave: true, close: true);
        // A disk that doesn't answer mustn't keep the app open.
        feeder.Join(2000);
        mixer.Join(2000);
    }

    /// <summary>Something to play, and what of it is mixed already.</summary>
    private sealed class Mix(Arrangement all, Func<string, MediaInfo> find, double from, double rate)
    {
        public readonly Arrangement All = all;
        public readonly Func<string, MediaInfo> Find = find;
        public readonly double From = from, Rate = rate;
        public readonly Queue<ReadOnlyMemory<float>> Blocks = [];
        public int Used;        // samples of the first block that are gone already
        public int Ready;       // frames
        public long Taken;      // frames that are gone, whether they were played or left out
        public bool Done;       // nothing more will come

        public double TimeOf(double frame) => From + frame / Resample.Rate * Rate;
        public long FrameAt(double time) => (long)Math.Round((time - From) / Rate * Resample.Rate);
    }

    // MARK: Mixing

    // Files that nobody reads at the moment, the one that was heard last at the end. What is known about a video names
    // it, and a song's own path does. Only the mixing thread uses them.
    private readonly List<(object Name, ISoundSource Sound)> files = [];

    private void Mixing()
    {
        Mix? last = null;
        while (Next(last, out var next))
        {
            if (next is null) { LetGo(); continue; }
            last = next;
            try
            {
                foreach (var block in Mixdown.Render(next.All, file => Open(next, file), next.From, next.Rate))
                    if (!Add(next, block)) break;
            }
            catch (Exception) { }       // the rest is silent
            lock (gate) next.Done = true;
            wake.Set();
        }
        LetGo();
    }

    /// <summary>Waits for something new to play. It is null when the files aren't needed any more. False at the very end.</summary>
    private bool Next(Mix? last, out Mix? next)
    {
        lock (gate)
        {
            next = null;
            while (!closing && !leaving && (mix is null || mix == last))
                if (!Monitor.Wait(gate, files.Count == 0 ? Timeout.Infinite : 3000)) return true;
            if (leaving) leaving = false;
            else next = mix;
            return !closing;
        }
    }

    /// <summary>False when something else should be played by now.</summary>
    private bool Add(Mix to, ReadOnlyMemory<float> block)
    {
        lock (gate)
        {
            // Filled up in one go now and then, so the processor can rest in between.
            if (to.Ready >= Ahead) while (to == mix && to.Ready > Ahead / 2) Monitor.Wait(gate);
            if (to != mix) return false;
            to.Blocks.Enqueue(block);
            var before = to.Ready;
            to.Ready += block.Length / Resample.Channels;
            if (before < needed && to.Ready >= needed) wake.Set();
            return true;
        }
    }

    /// <summary>The sound of a file, for one reader at a time. Null when it has none, or can't be read.</summary>
    private ISoundSource? Open(Mix wanted, string file)
    {
        try
        {
            object name = file == wanted.All.Song?.File ? file : wanted.Find(file);
            if (name is MediaInfo { HasSound: false }) return null;
            var i = files.FindIndex(f => ReferenceEquals(f.Name, name) || f.Name is string song && song == name as string);
            var sound = i >= 0 ? files[i].Sound : name is MediaInfo video ? listen(video) : sing(file);
            if (i >= 0) files.RemoveAt(i);
            return new Careful(sound, () => Volatile.Read(ref mix) == wanted, () => files.Add((name, sound)));
        }
        catch (Exception) { return null; }
        // One that is needed again takes its place first, so letting go of others comes after that.
        finally { while (files.Count > 3) { files[0].Sound.Dispose(); files.RemoveAt(0); } }
    }

    private void LetGo()
    {
        foreach (var (_, sound) in files) sound.Dispose();
        files.Clear();
    }

    /// <summary>A recording that can't get in the way: it is silent as soon as something is wrong with it, or nobody wants it any more.</summary>
    /// <param name="keep">Keeps it for the next time.</param>
    private sealed class Careful(ISoundSource sound, Func<bool> wanted, Action keep) : ISoundSource
    {
        private bool broken, done;
        public int Rate => sound.Rate;
        public int Channels => sound.Channels;
        public double? Length => sound.Length;

        public void Seek(double time)
        {
            try { sound.Seek(time); }
            catch (Exception) { broken = true; }
        }

        public (double At, ReadOnlyMemory<float> Samples)? Read()
        {
            if (broken || !wanted()) return null;
            try { return sound.Read(); }
            catch (Exception) { broken = true; return null; }
        }

        public void Dispose()
        {
            if (done) return;
            done = true;
            if (broken) sound.Dispose(); else keep();
        }
    }

    // MARK: Playing

    private void Playing()
    {
        using var ready = Speaker.Prepare();
        ISpeaker? speaker = null;
        Voice? voice = null;
        long look = 0, opened = 0;      // when to look for a device again, and when that last happened
        while (true)
        {
            Mix? wanted;
            bool ending;
            lock (gate) (wanted, ending) = (mix, closing);
            try
            {
                if (voice is not null && voice.Mix != wanted) { voice.End(); voice = null; }
                if (ending) break;
                if (wanted is null) { wake.WaitOne(); continue; }
                var now = Stopwatch.GetTimestamp();
                if (now >= look)
                {
                    // Another device was plugged in or chosen, or there was none so far.
                    look = now + Stopwatch.Frequency / (speaker is null ? 4 : 1);
                    if (speaker is { Outdated: true })
                    {
                        voice?.End();
                        voice = null;
                        speaker.Dispose();
                        speaker = null;
                    }
                    if (speaker is null)
                    {
                        opened = now;
                        speaker = find();
                    }
                    now = Stopwatch.GetTimestamp();
                }
                if (voice is null)
                {
                    // The clock waits for the first sound, but not for long. What should have been heard by now is left out.
                    var late = wanted.FrameAt(clock.At(now + Stopwatch.Frequency / 50, now)) - wanted.Taken;
                    if (late > 0) late -= Take(wanted, late);
                    bool enough, over;
                    lock (gate)
                    {
                        // Some devices take a lot at once, and would run dry with less than they should have in advance.
                        needed = speaker is null ? Reach : Voice.Reaches(speaker);
                        (enough, over) = (wanted.Done || wanted.Ready >= needed, wanted.Done && wanted.Ready == 0);
                    }
                    if (speaker is null || over)
                    {
                        lock (gate) if (mix == wanted) clock.Go(now);
                        wake.WaitOne(over ? Timeout.InfiniteTimeSpan : Stopwatch.GetElapsedTime(now, Math.Max(now, look)));
                        continue;
                    }
                    if (late > 0 || !enough) { wake.WaitOne(100); continue; }
                    voice = new(this, wanted, speaker, wanted.Taken + late);
                }
                if (!voice.Go()) { voice.End(); voice = null; }
            }
            catch (Exception)
            {
                // The device is gone. The clock runs on, and the sound joins it again on the next one.
                voice = null;
                speaker?.Dispose();
                speaker = null;
                look = opened + Stopwatch.Frequency / 4;
            }
        }
        speaker?.Dispose();
    }

    /// <summary>Takes up to so many frames. They are left out when there is no place to put them.</summary>
    private int Take(Mix source, long most, Span<float> to = default)
    {
        lock (gate)
        {
            var taken = 0;
            while (taken < most && source.Blocks.TryPeek(out var block))
            {
                var n = (int)Math.Min(most - taken, (block.Length - source.Used) / Resample.Channels);
                if (!to.IsEmpty) block.Span.Slice(source.Used, n * Resample.Channels).CopyTo(to[(taken * Resample.Channels)..]);
                taken += n;
                source.Used += n * Resample.Channels;
                if (source.Used < block.Length) continue;
                source.Blocks.Dequeue();
                source.Used = 0;
            }
            source.Ready -= taken;
            source.Taken += taken;
            if (source.Ready <= Ahead / 2) Monitor.PulseAll(gate);
            return taken;
        }
    }

    private bool Over(Mix one)
    {
        lock (gate) return one.Done && one.Ready == 0;
    }

    /// <summary>One mix being played on one device.</summary>
    /// <param name="shift">The frame of the mix that the device plays first.</param>
    private sealed class Voice(Soundtrack track, Mix mix, ISpeaker speaker, long shift)
    {
        private readonly WaitHandle[] news = [track.wake, speaker.Hungry];
        private readonly int reach = Reaches(speaker);
        private readonly float[] block = new float[Math.Max(Reach, Reaches(speaker)) * Resample.Channels];
        private float level = shift == 0 ? (float)track.Volume : 0;     // the mix fades in at its beginning, but not anywhere else
        private long given, taken;      // frames handed over, and how many of them the device has begun to play
        private long moved;             // when that last went up
        private bool started;

        public Mix Mix => mix;

        /// <summary>Frames that a device should have in advance. Some take more in one go than others, and some can hold less.</summary>
        public static int Reaches(ISpeaker speaker) => Math.Min(Math.Max(Reach, 3 * speaker.Period), speaker.Room);

        /// <summary>
        /// Hands over what the device should have by now, tells the clock how far it is, and waits until there is more to
        /// do. False when it is over, or when the device ran dry, because then nobody knows any more what it plays when.
        /// </summary>
        public bool Go()
        {
            var waiting = speaker.Waiting;
            var now = Stopwatch.GetTimestamp();
            if (!started || given - waiting > taken) (taken, moved) = (given - waiting, now);
            // The last sound of all takes a moment to come out.
            if (started && waiting == 0 && (!track.Over(mix) || now - moved > Stopwatch.Frequency / 5)) return false;
            if (now - moved > 2 * Stopwatch.Frequency) throw new TimeoutException("The sound device stands still.");
            Fill(waiting);
            if (!started) speaker.Start();
            started = true;
            Follow();
            WaitHandle.WaitAny(news, 20);
            return true;
        }

        /// <summary>Lets the sound die away in a few milliseconds, because breaking off would click, and stops the device.</summary>
        public void End()
        {
            if (started && speaker.Waiting > 0)
            {
                // When nothing more is mixed, what the device still has is the end of it. The silence is there to be cut off.
                var n = track.Take(mix, Fade, block);
                var last = block.AsSpan(0, 2 * Fade * Resample.Channels);
                last[(n * Resample.Channels)..].Clear();
                for (var i = 0; i < n * Resample.Channels; i++) last[i] = Math.Clamp(last[i] * level * (n - 1 - i / Resample.Channels) / n, -1, 1);
                if (Down(speaker.Room - 2 * Fade)) speaker.Give(last);
                Down(0);
            }
            speaker.Stop();
        }

        /// <summary>Waits until the device has only so many frames left. False when that takes too long.</summary>
        private bool Down(int left)
        {
            for (var begun = Stopwatch.GetTimestamp(); speaker.Waiting > left; speaker.Hungry.WaitOne(20))
                if (Stopwatch.GetElapsedTime(begun).TotalSeconds > 0.4) return false;
            return true;
        }

        private void Fill(int waiting)
        {
            for (int n; waiting < reach; waiting += n)
            {
                // When the mixing can't keep up, silence is played instead, and what comes too late is left out.
                var late = shift + given - mix.Taken;
                if (late > 0) late -= track.Take(mix, late);
                n = late == 0 ? track.Take(mix, reach - waiting, block) : 0;
                var sound = n > 0;
                if (!sound)
                {
                    if (late >= 0 && (mix.Done || !started || waiting > Math.Max(Resample.Rate / 100, speaker.Period))) return;
                    n = (int)Math.Min(reach - waiting, late < 0 ? -late : Resample.Rate / 100);
                    block.AsSpan(0, n * Resample.Channels).Clear();
                    level = 0;
                }
                else Shape(block.AsSpan(0, n * Resample.Channels));
                speaker.Give(block.AsSpan(0, n * Resample.Channels));
                given += n;
            }
        }

        /// <summary>Applies the volume. It takes a hundredth of a second to change, because a jump would click.</summary>
        private void Shape(Span<float> sound)
        {
            const float step = 100f / Resample.Rate;
            var wanted = (float)track.Volume;
            if (level == 1 && wanted == 1) return;
            for (var i = 0; i < sound.Length; i += Resample.Channels)
            {
                level = level < wanted ? Math.Min(level + step, wanted) : Math.Max(level - step, wanted);
                sound[i] = Math.Clamp(sound[i] * level, -1, 1);
                sound[i + 1] = Math.Clamp(sound[i + 1] * level, -1, 1);
            }
        }

        private void Follow()
        {
            var (seconds, moment) = speaker.Heard;
            var frame = seconds * Resample.Rate;
            // Nothing can be told from a device that hasn't begun yet, or has nothing left to play.
            if (frame <= 0 || frame >= given) return;
            lock (track.gate) if (track.mix == mix) track.clock.Heard(mix.TimeOf(shift + frame), moment, Stopwatch.GetTimestamp());
        }
    }
}
