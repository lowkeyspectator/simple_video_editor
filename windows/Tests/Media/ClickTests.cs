using SimpleVideoEditor.Sound;

namespace SimpleVideoEditor.Media.Tests;

/// <summary>Exports of awkward sound, with and without music, compared with what was mixed. A spoiled packet would be a click.</summary>
internal static class ClickTests
{
    private const int Rate = SoundEncoder.Rate, Seconds = 14;

    public static async Task All(Engine engine)
    {
        int plainPackets = 0, plainSpoiled = 0, songPackets = 0, songSpoiled = 0;
        string?[] songs = [null, "drums", "strings", "loud"];
        foreach (var own in new[] { "crowd", "noise", "deep", "speech", "claps.mov", "claps.mp4" })
            foreach (var song in songs)
                await Check.Run($"No click: {own}{(song is null ? "" : $" under {song}")}", async () =>
                {
                    var (packets, spoiled) = await Listen(engine, own, song);
                    if (song is null) { plainPackets += packets; plainSpoiled += spoiled; }
                    else { songPackets += packets; songSpoiled += spoiled; }
                });
        if (plainPackets + songPackets > 0)
            Check.Note($"Spoiled by this Windows: {plainSpoiled} of {plainPackets} packets without music, {songSpoiled} of {songPackets} with music");
        if (folder.IsValueCreated) Directory.Delete(folder.Value, true);
    }

    // MARK: Exports

    // Made for the first check that needs it, like everything in it.
    private static readonly Lazy<string> folder = new(() => Directory.CreateTempSubdirectory("sve clicks ").FullName);

    /// <summary>One of the sounds as a file, which the app takes for music.</summary>
    private static string Sound(string name)
    {
        if (name == "speech") return File.Exists(Films.At("voices/speech.wav")) ? Films.At("voices/speech.wav") : throw new NotHere("The ffmpeg that made the test videos can't speak.");
        var file = Path.Combine(folder.Value, name + ".wav");
        if (!File.Exists(file)) Wave(file, name switch { "crowd" => Crowd(), "noise" => Noise(), "deep" => Deep(), "drums" => Drums(), "strings" => Strings(), _ => Loud() });
        return file;
    }

    /// <summary>A video that has this sound itself, made the way a person would: a silent clip with the sound as its music. Or one of the test videos.</summary>
    private static async Task<string> Video(Engine engine, string own)
    {
        if (own.Contains('.')) return Films.At(own);
        var file = Path.Combine(folder.Value, own + ".mp4");
        if (!File.Exists(file)) await engine.ExportAsync(await Bed(engine, Sound(own)), new() { Height = 480 }, file);
        return file;
    }

    private static async Task<Reel> Bed(Engine engine, string song)
    {
        var plain = await Exports.Plan(engine, [new("silent.mp4", 2, 14)]);
        return With(plain, song, Fade.None, 1);
    }

    private static async Task<Reel> Plan(Engine engine, string own, string? song)
    {
        var file = await Video(engine, own);
        var plain = await Exports.Plan(engine, [new(file, 1, 4.5), new(file, 5, 8.5), new(file, 8, 10.5)]);
        return song is null ? plain : With(plain, Sound(song), Fade.Crossfade, 0.6);
    }

    /// <summary>The same clips, with this music under them.</summary>
    private static Reel With(Reel plain, string song, Fade fade, double volume)
    {
        var shots = plain.Pieces.Select(p => p.Shot).ToList();
        var files = plain.Pieces.Select(p => p.Source).DistinctBy(s => s.File).ToDictionary(s => s.File);
        return new(shots, shots.ToDictionary(s => s.Id, s => new Footage(s.Path, 0)), files, new(fade, new() { File = Path.GetFileName(song), Title = "Song", Volume = volume }), song);
    }

    private static async Task<(int Packets, int Spoiled)> Listen(Engine engine, string own, string? song)
    {
        var reel = await Plan(engine, own, song);
        // The mix may hand out the same memory again for the next block.
        var blocks = new List<float[]>();
        foreach (var block in Mixdown.Render(reel, file => Source(reel, file))) blocks.Add(block.Span.ToArray());
        var mix = new float[blocks.Sum(b => b.Length)];
        var place = 0;
        foreach (var block in blocks)
        {
            block.CopyTo(mix, place);
            place += block.Length;
        }
        int packets, spoiled;
        using (var encoder = new SoundEncoder())
        {
            packets = encoder.Pack(blocks.Select(b => new ReadOnlyMemory<float>(b))).Count();
            spoiled = encoder.Mended;
            Check.That(!encoder.GaveUp, "the check of the packets gave up");
        }

        var file = Path.Combine(Path.GetTempPath(), $"sve-{Guid.NewGuid():N}.mp4");
        try
        {
            await engine.ExportAsync(reel, new() { Height = 480 }, file);
            var made = Films.Open(file);
            using var ears = Sounds.Open(made);
            var heard = new float[mix.Length];
            float loud = 0;
            long covered = 0;
            ears.Seek(0);
            Check.That(ears.Rate == Rate && ears.Channels == 2, $"the file is {ears.Rate} Hz with {ears.Channels} channels");
            if (ears.Rate == Rate && ears.Channels == 2)
                while (ears.Read() is var (at, some))
                {
                    foreach (var sample in some.Span) loud = Math.Max(loud, Math.Abs(sample));
                    var to = (int)Math.Round(at * Rate) * 2;
                    for (var i = 0; i < some.Length; i++)
                        if (to + i >= 0 && to + i < heard.Length) heard[to + i] = some.Span[i];
                    covered = Math.Max(covered, (long)to + some.Length);
                }
            var (clicks, where, middle, worst, worstAt) = Judge(mix, heard);
            Check.Note($"{mix.Length / 2.0 / Rate:0.00} s, spoiled by this Windows in {spoiled} places of {packets} packets, usually {middle:0.0} dB below the sound, {worst:0.0} dB at worst ({worstAt:0.00} s), loudest sample {loud:0.000}");
            Check.That(clicks == 0, clicks == 1 ? $"a click at {where}" : $"{clicks} clicks, the first: {where}");
            Check.That(covered >= mix.Length, $"the file has sound for {Math.Max(0, covered) / 2.0 / Rate:0.000} s and the mix is {mix.Length / 2.0 / Rate:0.000} s");
            Check.That(loud <= 3, $"a sample reached {loud:0.000}");
        }
        finally { File.Delete(file); }
        return (packets, spoiled);
    }

    /// <summary>The sound of a clip, or the music when the file isn't one of the clips.</summary>
    private static ISoundSource Source(Reel reel, string file)
    {
        foreach (var piece in reel.Pieces)
            if (piece.Source.File == file) return Sounds.Open(piece.Source);
        return Songs.Open(file);
    }

    /// <summary>From the second frame on. The first never has what came before it.</summary>
    private static (int Clicks, string Where, double Middle, double Worst, double WorstAt) Judge(float[] mix, float[] heard)
    {
        var frames = (mix.Length / 2 + SoundEncoder.Frame - 1) / SoundEncoder.Frame;
        var margins = new List<double>();
        var names = new List<string>();
        double worst = double.PositiveInfinity, worstAt = 0;
        var clicks = 0;
        for (var frame = 1; frame < frames; frame++)
        {
            double loudest = 0;
            for (var near = frame - 1; near <= frame + 1; near++)
                for (var channel = 0; channel < 2; channel++)
                    loudest = Math.Max(loudest, Rms(mix, near, channel, null));
            double diff = 0, over = 0;
            var click = false;
            for (var channel = 0; channel < 2; channel++)
            {
                var err = Rms(mix, frame, channel, heard);
                diff = Math.Max(diff, err);
                // A click is much louder than the sound around it, and it adds energy. Ordinary encoder noise does neither.
                var allowed = loudest / 2 + 0.001;
                var added = Energy(heard, frame, channel) > Energy(mix, frame, channel) * 1.2;
                if (err > allowed && added) { click = true; over = Math.Max(over, err / allowed); }
            }
            var db = Db(diff, loudest);
            var time = frame * (double)SoundEncoder.Frame / Rate;
            margins.Add(db);
            if (db < worst) (worst, worstAt) = (db, time);
            if (!click) continue;
            clicks++;
            if (names.Count < 4) names.Add($"{time:0.000} s, {over:0.0} times");
        }
        margins.Sort();
        var middle = margins.Count == 0 ? 0 : margins[margins.Count / 2];
        if (double.IsPositiveInfinity(worst)) worst = 0;
        return (clicks, string.Join(", ", names), middle, worst, worstAt);
    }

    private static double Rms(float[] data, int frame, int channel, float[]? other)
    {
        double sum = 0;
        for (var n = 0; n < SoundEncoder.Frame; n++)
        {
            var want = At(data, frame, n, channel);
            var diff = other is null ? want : At(other, frame, n, channel) - want;
            sum += diff * diff;
        }
        return Math.Sqrt(sum / SoundEncoder.Frame);
    }

    private static double Energy(float[] data, int frame, int channel)
    {
        double sum = 0;
        for (var n = 0; n < SoundEncoder.Frame; n++)
        {
            var value = At(data, frame, n, channel);
            sum += value * value;
        }
        return sum / SoundEncoder.Frame;
    }

    private static float At(float[] data, int frame, int n, int channel)
    {
        var i = (frame * SoundEncoder.Frame + n) * 2 + channel;
        return (uint)i < (uint)data.Length ? data[i] : 0;
    }

    /// <summary>How far the error is below the sound, in the same way the encoder's own check says it. Half a 16-bit step counts as perfect.</summary>
    private static double Db(double diff, double loudest)
    {
        const double step = 1.0 / 32767;
        if (diff <= 0.5 * step) return 120;
        return 20 * Math.Log10(Math.Max(loudest, step) / diff);
    }

    // MARK: Sounds

    private static float[] Crowd()
    {
        var data = Silent();
        var random = new Random(1);
        double left = 0, right = 0;
        var n = data.Length / 2;
        for (var i = 0; i < n; i++)
        {
            // From 0.05 up to 0.5 and back, once every 3 seconds.
            var swell = 0.275 - 0.225 * Math.Cos(2 * Math.PI * i / (3.0 * Rate));
            left += 0.35 * (random.NextDouble() * 2 - 1 - left);
            right += 0.35 * (random.NextDouble() * 2 - 1 - right);
            data[i * 2] = (float)(left * swell);
            data[i * 2 + 1] = (float)(right * swell);
        }
        for (var t = 0.0; t < Seconds;)
        {
            t += -Math.Log(Math.Max(1e-9, random.NextDouble())) / 15;
            if (t >= Seconds) break;
            var amp = 0.2 + 0.7 * random.NextDouble();
            Hit(data, (int)(t * Rate), 0.003, (i, _, env) =>
            {
                data[i * 2] += (float)((random.NextDouble() * 2 - 1) * amp * env);
                data[i * 2 + 1] += (float)((random.NextDouble() * 2 - 1) * amp * env);
            });
        }
        return Cut(data);
    }

    /// <summary>Loud, then quiet, for each half of a second.</summary>
    private static float[] Noise()
    {
        var data = Silent();
        var random = new Random(2);
        var n = data.Length / 2;
        for (var i = 0; i < n; i++)
        {
            var amp = i / (Rate / 2) % 2 == 1 ? 0.02 : 0.5;
            data[i * 2] = (float)((random.NextDouble() * 2 - 1) * amp);
            data[i * 2 + 1] = (float)((random.NextDouble() * 2 - 1) * amp);
        }
        return data;
    }

    private static float[] Deep()
    {
        var data = Silent();
        var random = new Random(3);
        var n = data.Length / 2;
        for (var i = 0; i < n; i++)
        {
            var t = i / (double)Rate;
            var tone = (float)(0.6 * Math.Sin(2 * Math.PI * 30 * t) + 0.25 * Math.Sin(2 * Math.PI * 24 * t));
            data[i * 2] = data[i * 2 + 1] = tone;
        }
        Hits(data, 0, 0.7, 0.002, (i, _, env) =>
        {
            data[i * 2] += (float)((random.NextDouble() * 2 - 1) * 0.8 * env);
            data[i * 2 + 1] += (float)((random.NextDouble() * 2 - 1) * 0.8 * env);
        });
        return Cut(data);
    }

    private static float[] Drums()
    {
        var data = Silent();
        var random = new Random(4);
        LowDrum(data);
        // The second of each pair of beats.
        Hits(data, 0.5, 1, 0.04, (i, _, env) =>
        {
            data[i * 2] += (float)((random.NextDouble() * 2 - 1) * 0.5 * env);
            data[i * 2 + 1] += (float)((random.NextDouble() * 2 - 1) * 0.5 * env);
        });
        double last = 0;
        Hits(data, 0, 0.125, 0.008, (i, k, env) =>
        {
            if (k == 0) last = 0;
            var x = random.NextDouble() * 2 - 1;
            var hat = (float)((x - last) * 0.25 * env);
            last = x;
            data[i * 2] += hat;
            data[i * 2 + 1] += hat;
        });
        return Cut(data);
    }

    private static float[] Strings()
    {
        var data = Silent();
        double[] notes = [196, 247, 294, 392, 330, 262];
        var n = data.Length / 2;
        for (var hit = 0; ; hit++)
        {
            var at = (int)Math.Round(hit * 0.4 * Rate);
            if (at >= n) break;
            var note = notes[hit % notes.Length];
            for (var k = 1; k <= 8; k++)
            {
                var amp = 0.35 / k;
                var tau = 0.9 / k * Rate;
                for (var s = 0; at + s < n && s < tau * 12; s++)
                {
                    var wave = amp * Math.Exp(-s / tau) * Math.Sin(2 * Math.PI * note * k * s / Rate);
                    data[(at + s) * 2] += (float)wave;
                    data[(at + s) * 2 + 1] += (float)(wave * 0.85);
                }
            }
        }
        return Cut(data);
    }

    private static float[] Loud()
    {
        var data = Silent();
        var n = data.Length / 2;
        for (var i = 0; i < n; i++)
        {
            var square = 0.4f * (Square(55, i) + Square(220, i));
            data[i * 2] = data[i * 2 + 1] = square;
        }
        LowDrum(data);
        return Cut(data);
    }

    private static int Square(double freq, int i) => Math.Sin(2 * Math.PI * freq * i / Rate) >= 0 ? 1 : -1;

    /// <summary>A tone that falls from 120 Hz to 45 Hz in the first tenth of a second. The phase keeps going, so it doesn't jump.</summary>
    private static void LowDrum(float[] data, double level = 0.9) => Hits(data, 0, 0.5, 0.08, (i, k, env) =>
    {
        var t = k / (double)Rate;
        var cycles = t < 0.1 ? 120 * t - 375 * t * t : 8.25 + 45 * (t - 0.1);
        var drum = (float)(level * env * Math.Sin(2 * Math.PI * cycles));
        data[i * 2] += drum;
        data[i * 2 + 1] += drum;
    });

    /// <summary>The same hit again and again, from a start time, every few seconds.</summary>
    private static void Hits(float[] data, double from, double every, double fade, Action<int, int, double> add)
    {
        var n = data.Length / 2;
        for (var hit = 0; ; hit++)
        {
            var at = (int)Math.Round((from + hit * every) * Rate);
            if (at >= n) return;
            Hit(data, at, fade, add);
        }
    }

    /// <summary>One hit. It is a factor of e quieter after the fade, and gone soon after that.</summary>
    private static void Hit(float[] data, int at, double fade, Action<int, int, double> add)
    {
        var n = data.Length / 2;
        var tau = fade * Rate;
        for (var k = 0; at + k < n && k < tau * 12; k++) add(at + k, k, Math.Exp(-k / tau));
    }

    private static float[] Silent() => new float[Seconds * Rate * 2];

    private static float[] Cut(float[] data)
    {
        for (var i = 0; i < data.Length; i++) data[i] = Math.Clamp(data[i], -1, 1);
        return data;
    }

    /// <summary>44 bytes in front, then 16-bit samples, so the app can play it as music.</summary>
    private static void Wave(string file, float[] sound)
    {
        using var writer = new BinaryWriter(File.Create(file));
        var data = sound.Length * 2;
        writer.Write("RIFF"u8);
        writer.Write(36 + data);
        writer.Write("WAVE"u8);
        writer.Write("fmt "u8);
        writer.Write(16);
        writer.Write((short)1);
        writer.Write((short)2);
        writer.Write(Rate);
        writer.Write(Rate * 4);
        writer.Write((short)4);
        writer.Write((short)16);
        writer.Write("data"u8);
        writer.Write(data);
        foreach (var sample in sound) writer.Write((short)MathF.Round(Math.Clamp(sample, -1, 1) * 32767));
    }
}
