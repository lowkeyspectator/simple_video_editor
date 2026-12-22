using System.Diagnostics;
using System.Numerics;
using System.Runtime.InteropServices;
using SimpleVideoEditor.Sound;

namespace SimpleVideoEditor.Media.Tests;

/// <summary>Music files of every kind that Windows can play, and what becomes of them.</summary>
internal static class SongTests
{
    public static async Task All(Engine engine)
    {
        await Check.Run("Facts about songs", Facts);
        await Check.Run("Songs go on into their own beginning", GoRound);
        await Check.Run("Songs go on from any moment", GoOn);
        await Check.Run("Songs say how long they are", () => Last(engine));
        await Check.Run("Jumps far into a long song", JumpFar);
        await Check.Run("Exports crossfades under music", () => Export(engine, Fade.Crossfade, "x264.mp4", "song.mp3"));
        await Check.Run("Exports fades through black under music", () => Export(engine, Fade.Black, "x264.mp4", "apple.m4a"));
        await Check.Run("Exports music and nothing else to hear", () => Export(engine, Fade.None, "silent.mp4", "song.flac"));
        await Check.Run("Doesn't export when the music is gone", () => Gone(engine));
    }

    private static string Folder => Films.At("songs");
    private static IEnumerable<string> Files => Directory.EnumerateFiles(Folder).Order(StringComparer.Ordinal);

    // MARK: Files

    /// <summary>
    /// How many seconds late the tune is in the first round, and how long each round takes. Some files don't say what
    /// their encoder added, so that stays in there.
    /// </summary>
    private static (double Late, double Round) Of(string file) => Path.GetFileName(file) switch
    {
        "bare.mp3" => (577 / 44100.0, 221808 / 44100.0),
        "song.aac" => (1024 / 44100.0, 222208 / 44100.0),
        "song.wma" => (0, 219136 / 44100.0),
        _ => (0, Tune.Length),
    };

    private static void GoRound()
    {
        foreach (var file in Files)
        {
            var name = Path.GetFileName(file);
            var (late, round) = Of(file);
            using var song = new Loop(Songs.Open(file));
            song.Seek(0);
            var rate = song.Rate;
            var (first, line) = Read(song, 16.5);
            Check.Near(first, 0, 0, $"{name}: when it begins");
            var worst = 0.0;
            for (var i = 0; i < 15; i++)
            {
                var from = (int)(i * rate * 0.97);
                // The next chirp can be in the next round already.
                var off = Tune.Off(line, from, rate, from / (double)rate);
                var n = Math.Floor(from / (double)rate / round);
                var wrong = new[] { n, n + 1 }.Select(k => off - late - k * (round - Tune.Length)).MinBy(Math.Abs);
                if (Math.Abs(wrong) > Math.Abs(worst)) worst = wrong;
            }
            Check.That(Math.Abs(worst) < 0.0002, $"{name}: the tune is {worst * 1000:0.000} ms beside its place");
            // Every round is what the file holds, sample for sample. Only where a song breaks off, its first 5 ms are changed.
            using var plain = new SoundReader(file, 0);
            var all = Look(plain).Left;
            int skip = (int)SongEnds.Of(file, rate).Skip, frames = (int)Math.Round(round * rate);
            double most = 0, seams = 0;
            for (var i = 0; i < line.Count; i++)
            {
                var off = Math.Abs(line[i] - all[skip + i % frames]);
                if (i >= frames && i % frames < rate / 200) seams = Math.Max(seams, off); else most = Math.Max(most, off);
            }
            Check.Note($"{name}: up to {worst * 1000:0.000} ms beside its place in three rounds; no sample is more than {most:0.0000} off, and {seams:0.0000} where it begins again");
            Check.That(most < 0.003, $"{name}: it isn't what the file holds");
        }
    }

    private static void GoOn()
    {
        foreach (var file in Files)
        {
            var name = Path.GetFileName(file);
            using var song = Songs.Open(file);
            song.Seek(0);
            var rate = song.Rate;
            var (begin, whole) = Read(song);
            double worst = 0;
            // Back and forth, only a little and a lot.
            foreach (var to in new[] { 4.4, 3.1, 0.7, 4.7, 2.2, 0, 4.1, 4.2 })
            {
                song.Seek(to);
                var (at, some) = Read(song, 1.5);
                Check.That(at <= to + 0.5 / rate && at > to - 1.4, $"{name}: after a jump to {to} it goes on at {at:0.0000}");
                var place = (int)Math.Round((at - begin) * rate);
                for (var i = Math.Max(0, (int)((to - at) * rate)); i < some.Count && place + i < whole.Count; i++) worst = Math.Max(worst, Math.Abs(some[i] - whole[place + i]));
            }
            Check.Note($"{name}: after a jump, no sample is more than {worst:0.0000} off");
            Check.That(worst < 0.003, $"{name}: after a jump it sounds different");
        }
    }

    private static async Task Last(Engine engine)
    {
        var took = new List<string>();
        foreach (var file in Files)
        {
            var watch = Stopwatch.StartNew();
            var length = await engine.SongAsync(file);
            took.Add($"{Path.GetFileName(file)} {length:0.0000} s after {watch.ElapsedMilliseconds} ms");
            // Windows guesses, and is a second wrong, when a file changes its rate all the time without saying so.
            if (!file.EndsWith("bare.mp3", StringComparison.Ordinal)) Check.Near(length ?? 0, 5, 0.06, Path.GetFileName(file));
        }
        Check.Note(string.Join(", ", took));
        var folder = Directory.CreateTempSubdirectory("sve songs ").FullName;
        string words = Path.Combine(folder, "words.mp3"), empty = Path.Combine(folder, "empty.m4a"), cut = Path.Combine(folder, "cut.m4a"), begun = Path.Combine(folder, "begun.wav");
        File.WriteAllText(words, string.Concat(Enumerable.Repeat("This isn't music. ", 500)));
        File.WriteAllBytes(empty, []);
        File.WriteAllBytes(cut, File.ReadAllBytes(Path.Combine(Folder, "song.m4a"))[..3000]);
        File.WriteAllBytes(begun, Promise());
        foreach (var file in new[] { words, empty, cut, begun, Path.Combine(folder, "nowhere.mp3"), Films.At("silent.mp4") })
            Check.That(await engine.SongAsync(file) is null, $"{Path.GetFileName(file)} could be used as music");
        Directory.Delete(folder, true);

        // A WAV file that announces a second of sound, and then there is nothing.
        static byte[] Promise() => [.. "RIFF"u8, .. BitConverter.GetBytes(88236), .. "WAVEfmt "u8, 16, 0, 0, 0, 1, 0, 1, 0, .. BitConverter.GetBytes(44100), .. BitConverter.GetBytes(88200), 2, 0, 16, 0, .. "data"u8, .. BitConverter.GetBytes(88200)];
    }

    private static void JumpFar()
    {
        var file = Path.Combine(Path.GetTempPath(), $"sve-{Guid.NewGuid():N}.mp3");
        var once = File.ReadAllBytes(Path.Combine(Folder, "bare.mp3"));
        using (var many = File.Create(file)) for (var i = 0; i < 60; i++) many.Write(once);
        try
        {
            using var song = Songs.Open(file);
            foreach (var to in new[] { 290.0, 289, 291.5, 100, 180 })
            {
                var watch = Stopwatch.StartNew();
                song.Seek(to);
                var at = song.Read()?.At;
                Check.Note($"to {to} s in {watch.Elapsed.TotalMilliseconds:0} ms");
                Check.That(at <= to && at > to - 1.4, $"after a jump to {to} it goes on at {at}");
            }
        }
        finally { File.Delete(file); }
    }

    // MARK: Exports

    /// <summary>Three clips whose beeps are at different moments of the fades between them, and one in slow motion.</summary>
    public static Part[] Clips(string file) => [new(file, 3.7, 185 / 30.0), new(file, 295 / 30.0, 12.3), new(file, 7.6, 10.2, 1, 0.5), new(file, 12.2, 13.3, 0.5)];

    private static async Task<Reel> Plan(Engine engine, Fade fade, string film, string song)
    {
        var plain = await Exports.Plan(engine, [.. Clips(film).Select(p => new Exports.Clip(film, p.Start, p.End, p.Pace, p.Volume))]);
        var shots = plain.Pieces.Select(p => p.Shot).ToList();
        var files = plain.Pieces.Select(p => p.Source).DistinctBy(s => s.File).ToDictionary(s => s.File);
        return new(shots, shots.ToDictionary(s => s.Id, s => new Footage(s.Path, 0)), files, new(fade, new() { File = Path.GetFileName(song), Title = "Tune", Volume = 0.5 }), song);
    }

    private static async Task Export(Engine engine, Fade fade, string film, string name)
    {
        var reel = await Plan(engine, fade, film, Path.Combine(Folder, name));
        var source = reel.Pieces[0].Source;
        var file = Path.Combine(Path.GetTempPath(), $"sve-{Guid.NewGuid():N}.mp4");
        try
        {
            await engine.ExportAsync(reel, new() { Height = 480 }, file);
            var made = Films.Open(file);
            Check.Near(made.Duration, reel.Duration, 0.03, "length");
            var watch = Stopwatch.StartNew();
            var mixed = new List<float>();
            foreach (var block in Mixdown.Render(reel, f => f == source.File ? new SoundReader(source) : Songs.Open(f))) mixed.AddRange(block.Span);
            var took = watch.Elapsed.TotalSeconds;
            using var ears = new SoundReader(made);
            var heard = new float[mixed.Count];
            ears.Seek(0);
            while (ears.Read() is var (at, some))
                for (int i = 0, to = (int)Math.Round(at * 48000) * 2; i < some.Length; i++) if (to + i >= 0 && to + i < heard.Length) heard[to + i] = some.Span[i];
            // Compressing changes every sample a little, and the first 1024 more than that: it needs what comes before them.
            const int first = 1024 * 2, tenth = 4800 * 2;
            var off = Enumerable.Range(0, (mixed.Count - first) / tenth).Select(n => Compare(first + n * tenth, tenth)).ToList();
            var worst = off.MaxBy(o => o.Wrong / (o.All + 0.02));
            Check.Note($"{reel.Duration:0.00} s, mixed in {took:0.00} s. In the file, every tenth of a second is like that but for {off.Average(o => o.Wrong):0.0000} on average, and {worst.Wrong:0.0000} of {worst.All:0.0000} at worst, {worst.At:0.00} s after the beginning. Before that, the first 21 ms are {Compare(0, first).Wrong:0.0000} of {Compare(0, first).All:0.0000} off");
            Check.That(off.All(o => o.Wrong < 0.1 * o.All + 0.003), "the file sounds different from what was mixed");
            Judge(heard, reel.Arrangement, source, 0, 1);

            (double At, double Wrong, double All) Compare(int from, int count)
            {
                double wrong = 0, all = 0;
                for (var i = from; i < from + count; i++) { wrong += Math.Pow(heard[i] - mixed[i], 2); all += Math.Pow(mixed[i], 2); }
                return (from / 96000.0, Math.Sqrt(wrong / count), Math.Sqrt(all / count));
            }
        }
        finally { File.Delete(file); }
    }

    /// <summary>
    /// Listens to every beep and to the hum of the tune, and compares how loud they are with what the arrangement says
    /// about these moments.
    /// </summary>
    /// <param name="sound">Stereo at 48 kHz.</param>
    /// <param name="film">The one that all of its parts are from.</param>
    /// <param name="from">The moment that the sound begins with.</param>
    /// <param name="rate">How fast it is.</param>
    public static void Judge(IReadOnlyList<float> sound, Arrangement all, MediaInfo film, double from, double rate)
    {
        var beeps = new List<(double At, double Wanted, bool Fading)>();
        var busy = new List<(double From, double To)>();
        for (var i = 0; i < all.Parts.Count; i++)
        {
            var part = all.Parts[i];
            foreach (var beep in Films.BeepsOf(film).Where(b => b > part.Start - 0.05 && b < part.End))
            {
                // Each lasts a twentieth of a second, or more or less at another speed. Then it isn't quite the same any more.
                var begins = all.Start(i) + (beep - part.Start) / part.Pace;
                var middle = begins + 0.025 * rate;
                busy.Add((begins, begins + 0.05 / part.Pace));
                if (part.Pace * rate == 1 && beep > part.Start + 0.005 && beep + 0.05 < part.End && middle > from + 0.03 * rate)
                    beeps.Add((middle, Films.Loud(film) * part.Volume * all.Level(i, middle), all.Level(i, middle) < 1));
            }
        }
        var hums = new List<(double At, double Wanted)>();
        if (all.Song is not null)
            for (var at = 0.25; at < all.Duration - 0.06 * rate; at += 0.25)
                if (at % 1 != 0 && at > from + 0.06 * rate && !busy.Exists(b => b.From < at + 0.08 * rate && b.To > at - 0.08 * rate)) hums.Add((at, 0.3 * all.MusicAt(at)));
        var words = new List<string>();
        foreach (var (at, wanted, fading) in beeps)
        {
            var found = Loud((at - from) / rate, 0.04, 1000);
            if (fading) words.Add($"{at:0.00} s {found:0.000} ({wanted:0.000})");
            Check.Near(found, wanted, 0.012 + 0.07 * wanted, $"how loud the beep at {at:0.000} is");
        }
        if (all.Fade != Fade.None && rate == 1 && film.HasSound) Check.That(beeps.Count(b => b.Fading) > (from == 0 ? 2 : 0), "no beep fades");
        var most = (Off: 0.0, At: 0.0);
        foreach (var (at, wanted) in hums)
        {
            var found = Loud((at - from) / rate, 0.1, 440 + 110 * Math.Floor(at % Tune.Length));
            if (Math.Abs(found - wanted) > most.Off) most = (Math.Abs(found - wanted), at);
            Check.Near(found, wanted, 0.004 + 0.07 * wanted, $"how loud the music at {at:0.00} is");
        }
        Check.Note($"{beeps.Count} beeps, in fades: {string.Join(", ", words)}; {hums.Count} moments of music, at most {most.Off:0.0000} louder or quieter than they should be, at {most.At:0.00} s");

        // Of one pitch, on the left side, around a moment.
        double Loud(double middle, double seconds, double pitch)
        {
            int frames = (int)(seconds * 48000), first = (int)Math.Round((middle - seconds / 2) * 48000);
            double sin = 0, cos = 0, weights = 0;
            for (var i = 0; i < frames; i++)
            {
                var weight = 0.5 - 0.5 * Math.Cos(2 * Math.PI * (i + 0.5) / frames);
                var (y, x) = Math.SinCos(2 * Math.PI * pitch * i / 48000);
                if (2 * (first + i) is >= 0 and var place && place < sound.Count) { sin += sound[place] * weight * y; cos += sound[place] * weight * x; }
                weights += weight;
            }
            return 2 * Math.Sqrt(sin * sin + cos * cos) / weights;
        }
    }

    private static async Task Gone(Engine engine)
    {
        var folder = Directory.CreateTempSubdirectory("sve gone ").FullName;
        var file = Path.Combine(folder, "made.mp4");
        var watch = Stopwatch.StartNew();
        try { await engine.ExportAsync(await Plan(engine, Fade.Crossfade, "x264.mp4", Path.Combine(folder, "gone.mp3")), new() { Height = 480 }, file); Check.That(false, "went ahead"); }
        catch (EditorException e) { Check.Note($"after {watch.Elapsed.TotalSeconds:0.0} s: {e.Message}"); Check.That(e.Message.Contains("“Tune”"), "it doesn't say that it is the music"); }
        Check.That(Directory.GetFileSystemEntries(folder).Length == 0, "left something behind");
        Directory.Delete(folder, true);
    }

    // MARK: Facts

    /// <summary>What Windows makes of them, before we do anything about it.</summary>
    private static void Facts()
    {
        foreach (var file in Files)
        {
            var name = Path.GetFileName(file);
            try
            {
                var said = Said(file);
                var watch = Stopwatch.StartNew();
                using var song = new SoundReader(file, 0);
                var opened = watch.Elapsed.TotalMilliseconds;
                watch.Restart();
                var (first, line, holes) = Look(song);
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
                    var (at, some, _) = Look(song, 1.2);
                    jumps.Add($"{to}: {at:0.0000} {Tune.Off(some, 0, rate, at) * 1000:0.000}");
                }
                Check.Note($"   after a jump, the first sound's time in seconds, and how many ms before the tune that is: {string.Join(", ", jumps)}");
                song.Seek(4.8);
                var (last, rest, _) = Look(song);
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

    /// <summary>The left channel from where a song is, for so many seconds, and when that begins. Nothing may be missing in between.</summary>
    private static (double At, List<float> Left) Read(ISoundSource song, double seconds = 1000)
    {
        var (at, left, _) = Look(song, seconds, strict: true);
        return (at, left);
    }

    private static (double At, List<float> Left, string Holes) Look(ISoundSource song, double seconds = 1000, bool strict = false)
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
        if (strict) Check.That(Math.Abs(worst) * song.Rate < 0.01 + song.Rate / 500.0, $"times are up to {worst * 1000:0.000} ms beside their place");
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
