using System.Diagnostics;

namespace SimpleVideoEditor.Sound;

/// <summary>
/// Which moment of what is playing can be heard at any time, so that its pictures can be shown just then. It runs as
/// evenly as the PC's own clock. A sound device has one too, which is never quite as fast, so this one always leans
/// towards it a little, too little for anybody to see. All moments are in ticks of Stopwatch.
/// </summary>
internal sealed class SoundClock
{
    private const double Patience = 0.5;    // seconds to wait for the first sound
    private const double Glide = 0.5;       // seconds in which most of a small difference goes away
    private const double Far = 0.1;         // seconds from which on a difference isn't small any more
    private const double Absence = 2;       // seconds after which the PC must have been asleep

    private readonly Lock gate = new();
    private double from, end, rate = 1;
    private bool running, waiting;
    // It showed a time at a moment, and has run evenly since then, a bit faster or slower at first.
    private double time, lean;
    private long ticks;
    // The latest anybody has asked about, and the answer. The next one is never before it.
    private double told;
    private long asked;
    private long used;

    public bool Running { get { lock (gate) return running; } }

    /// <param name="end">It doesn't go on after that.</param>
    /// <param name="rate">How many seconds it runs in one.</param>
    /// <param name="wait">There will be sound, so it stands still until the first can be heard.</param>
    public void Start(double from, double end, double rate, bool wait, long now)
    {
        lock (gate)
        {
            (this.from, this.end, this.rate) = (from, end, rate);
            (time, lean, ticks) = (from, 0, now);
            (told, asked, used) = (from, now, now);
            (running, waiting) = (true, wait);
        }
    }

    /// <summary>There won't be any sound after all.</summary>
    public void Go(long now)
    {
        lock (gate) if (running && waiting) (time, lean, ticks, waiting) = (Read(now), 0, now, false);
    }

    /// <summary>It stands still from now on.</summary>
    public void Stop(long now)
    {
        lock (gate) if (running) (time, running) = (At(now, now), false);
    }

    /// <summary>What can be heard at a moment, past or future.</summary>
    public double At(long moment, long now)
    {
        lock (gate)
        {
            if (!running) return time;
            Use(now);
            var value = Math.Max(Read(moment), told - Math.Max(0, Seconds(asked - moment)) * rate);
            if (moment >= asked) (told, asked) = (value, moment);
            return Math.Min(end, Math.Max(from, value));
        }
    }

    /// <summary>The sound device says what could be heard at a moment.</summary>
    public void Heard(double sound, long moment, long now)
    {
        lock (gate)
        {
            if (!running) return;
            Use(now);
            sound += Seconds(now - moment) * rate;
            var shown = Read(now);
            var off = (sound - shown) / rate;
            var first = waiting && Seconds(now - ticks) < Patience;
            (time, lean) = first || Math.Abs(off) > Far ? (sound, 0) : (shown, off / Glide);
            (ticks, waiting) = (now, false);
        }
    }

    private double Read(long moment)
    {
        var passed = Seconds(moment - ticks);
        return waiting ? from + Math.Max(0, passed - Patience) * rate : time + (passed + lean * Math.Clamp(passed, 0, 0.1)) * rate;
    }

    /// <summary>Whoever plays something uses the clock all the time. When nobody has, it goes on from where it was then.</summary>
    private void Use(long now)
    {
        if (Seconds(now - used) > Absence) ticks += now - used;
        used = now;
    }

    private static double Seconds(long ticks) => ticks / (double)Stopwatch.Frequency;
}
