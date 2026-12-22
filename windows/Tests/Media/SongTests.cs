using System.Diagnostics;
using System.Numerics;
using System.Runtime.InteropServices;

namespace SimpleVideoEditor.Media.Tests;

/// <summary>Music files of every kind that Windows can play, and what becomes of them.</summary>
internal static class SongTests
{
    public static async Task All()
    {
        await Check.Run("Facts about songs", Facts);
    }

    private static string Folder => Films.At("songs");

    /// <summary>What Windows makes of them, before we do anything about it.</summary>
    private static void Facts()
    {
        foreach (var file in Directory.EnumerateFiles(Folder).Order(StringComparer.Ordinal))
        {
            var name = Path.GetFileName(file);
            try
            {
                var said = Said(file);
                var watch = Stopwatch.StartNew();
                using var song = new SoundReader(file, 0);
                var opened = watch.Elapsed.TotalMilliseconds;
                watch.Restart();
                var (first, line, holes) = Read(song);
                var read = watch.Elapsed.TotalMilliseconds;
                var rate = song.Rate;
                var end = line.Count - 1;
                while (end > 0 && Math.Abs(line[end]) < 0.01) end--;
                Check.Note($"{name}: {rate} Hz, {song.Channels} channels. Windows says it lasts {said:0.00000} s, and gives {line.Count} frames, which are {line.Count / (double)rate:0.00000} s, {holes}. The first is at {first:0.00000} s, the last that isn't silent is {end}. Opened in {opened:0} ms, read in {read:0} ms");
                // Where the tune is in it: always the same number when nothing is missing and nothing is there twice.
                Check.Note($"   begins {string.Join(", ", Enumerable.Range(0, 4).Select(i => (int)(i * rate * 0.97)).Select(i => $"{Tune.Off(line, i, rate, i / (double)rate) * rate:0.0}"))} frames before the tune does");
                var jumps = new List<string>();
                foreach (var to in new[] { 0, 0.5, 1.7, 2.3, 3.2, 3.77 })
                {
                    song.Seek(to);
                    var (at, some, _) = Read(song, 1.2);
                    jumps.Add($"{to}: {at:0.0000} {Tune.Off(some, 0, rate, at) * 1000:0.000}");
                }
                Check.Note($"   after a jump, the first sound's time in seconds, and how many ms before the tune that is: {string.Join(", ", jumps)}");
                song.Seek(4.8);
                var (last, rest, _) = Read(song);
                Check.Note($"   read on from 4.8 s, it ends at {last + rest.Count / (double)rate:0.00000} s");
            }
            catch (Exception e) { Check.Note($"{name}: {e.GetType().Name}, {e.Message} (0x{e.HResult:X8})"); }
        }
    }

    private static unsafe double? Said(string file)
    {
        using var reader = Mf.Open(file);
        return Mf.Duration(reader);
    }

    /// <summary>The left channel from where the reader is, for so many seconds, and when the first packet begins.</summary>
    private static (double At, List<float> Left, string Holes) Read(SoundReader song, double seconds = 1000)
    {
        double? first = null;
        double worst = 0;
        var left = new List<float>();
        while (left.Count < seconds * song.Rate && song.Read() is var (at, samples))
        {
            first ??= at;
            var off = at - first.Value - left.Count / (double)song.Rate;
            if (Math.Abs(off) > Math.Abs(worst)) worst = off;
            for (var i = 0; i < samples.Length; i += song.Channels) left.Add(samples.Span[i]);
        }
        return (first ?? double.NaN, left, $"with times up to {worst * 1000:0.000} ms beside their place");
    }
}

/// <summary>The music that Tests/videos/make.sh writes in many formats: five seconds that go on into their own beginning.</summary>
internal static class Tune
{
    public const double Length = 5;

    private static double Chirp(double s) => s is >= 0 and < 0.05 ? 0.4 * Math.Sin(2 * Math.PI * (1000 * s + 50000 * s * s)) : 0;
    private static double Pitch(int second) => 440 + 110 * second;

    /// <summary>The left side at a moment. The right one is half as loud.</summary>
    public static double At(double time)
    {
        var second = Math.Floor(time);
        return 0.3 * Math.Sin(2 * Math.PI * Pitch((int)(second % Length)) * (time - second)) + Chirp(time - second);
    }

    /// <summary>
    /// How much later than it should a sound is that was read from one of the files, in seconds: found by its chirps, so to
    /// a fraction of a frame.
    /// </summary>
    /// <param name="from">Which frame to begin at. It needs a little more than a second from there.</param>
    /// <param name="time">Which moment of the tune should be there.</param>
    public static double Off(List<float> left, int from, int rate, double time)
    {
        var chirp = Enumerable.Range(0, rate / 20).Select(i => (float)Chirp(i / (double)rate)).ToArray();
        var sound = CollectionsMarshal.AsSpan(left)[from..];
        var likeness = new double[Math.Max(0, Math.Min(rate + 2, sound.Length - chirp.Length))];
        if (likeness.Length < rate) return double.NaN;
        for (var i = 0; i < likeness.Length; i++) likeness[i] = Dot(sound.Slice(i, chirp.Length), chirp);
        var best = Array.IndexOf(likeness, likeness.Max());
        // Between two frames, from the three highest.
        double place = best;
        if (best > 0 && best < likeness.Length - 1)
            place += (likeness[best - 1] - likeness[best + 1]) / (2 * (likeness[best - 1] - 2 * likeness[best] + likeness[best + 1]));
        // Which second begins there: the hum tells, after the chirp or before it.
        var after = best + rate / 2 < sound.Length;
        var hum = after ? sound.Slice(best + rate / 10, rate * 3 / 10) : sound.Slice(best - rate * 4 / 10, rate * 3 / 10);
        var second = 0;
        double loudest = 0;
        for (var s = 0; s < Length; s++)
        {
            double sin = 0, cos = 0;
            for (var i = 0; i < hum.Length; i++)
            {
                var (y, x) = Math.SinCos(2 * Math.PI * Pitch(s) * i / rate);
                sin += hum[i] * y; cos += hum[i] * x;
            }
            if (sin * sin + cos * cos > loudest) (loudest, second) = (sin * sin + cos * cos, s);
        }
        if (!after) second++;
        // The chirp is there, and should be at that second.
        var off = time + place / rate - second;
        return off - Length * Math.Round(off / Length);
    }

    private static float Dot(ReadOnlySpan<float> a, ReadOnlySpan<float> b)
    {
        var va = MemoryMarshal.Cast<float, Vector<float>>(a);
        var vb = MemoryMarshal.Cast<float, Vector<float>>(b);
        Vector<float> sum = default;
        for (var i = 0; i < vb.Length; i++) sum += va[i] * vb[i];
        var dot = Vector.Sum(sum);
        for (var i = vb.Length * Vector<float>.Count; i < b.Length; i++) dot += a[i] * b[i];
        return dot;
    }
}
