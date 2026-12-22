using System.Diagnostics;
using System.Runtime.InteropServices;
using SimpleVideoEditor.Sound;
using Windows.Win32.Foundation;
using Windows.Win32.Media.MediaFoundation;

namespace SimpleVideoEditor.Media.Tests;

/// <summary>The sound we hand in comes back out of the packets, including the ones Windows spoils.</summary>
internal static class SoundEncoderTests
{
    public static async Task All()
    {
        await Check.Run("Sound stays clean: music", () => Hear("music", Music()));
        await Check.Run("Sound stays clean: clapping", () => Hear("clapping", Clapping()));
        await Check.Run("Sound stays clean: hum", () => Hear("hum", Hum()));
        await Check.Run("Sound stays clean: voice", () => Hear("voice", Voice()));
        await Check.Run("Sound stays clean: noise", () => Hear("noise", Noise()));
        await Check.Run("Sound stays clean: square", () => Hear("square", Square()));
        await Check.Run("Sound stays clean: clicks", () => Hear("clicks", Clicks()));
        await Check.Run("Mends spoiled packets", Mends);
        await Check.Run("Packs on when the check can't", GoesOn);
        await Check.Run("Packet count follows the length", Counts);
    }

    private static void Hear(string name, float[] data)
    {
        using var encoder = new SoundEncoder();
        var watch = Stopwatch.StartNew();
        var packets = encoder.Pack([data.AsMemory()]).ToList();
        var seconds = watch.Elapsed.TotalSeconds;
        var (bad, loud, middle, worst) = Measure(data, packets);
        Check.Note($"{name}: spoiled by this Windows in {encoder.Mended} places of {packets.Count} packets, usually {middle:0.0} dB below the sound, {worst:0.0} dB at worst, packed in {seconds:0.00} s");
        Check.That(packets.Count == Frames(data.Length / 2), $"{packets.Count} packets from {data.Length / 2} samples");
        Check.That(!encoder.GaveUp, "the check gave up");
        Check.That(!bad, $"{name} is spoiled");
        // Noise as loud as it can be comes out a little louder here and there. A spoiled packet is louder by far.
        Check.That(loud <= 3, $"{name}: a sample reached {loud:0.00}");
    }

    private static void Mends()
    {
        var data = Tone(6);
        byte[][] plain;
        using (var encoder = new SoundEncoder()) plain = [.. encoder.Pack([data.AsMemory()])];
        var noise = new short[SoundEncoder.Frame * 4];
        var random = new Random(1);
        for (var i = 0; i < noise.Length; i++) noise[i] = (short)random.Next(-32768, 32768);
        var bad = new HashSet<int> { 0, 10, 11, plain.Length / 2, plain.Length - 2, plain.Length - 1 };
        // Newer versions of Windows make them in another way, and don't spoil any.
        if (bad.Any(index => AacPacket.Make(noise, plain[index]) is null)) throw new NotHere($"This Windows makes packets of another kind ({Convert.ToHexString(plain[10].AsSpan(0, 3))}), which can't be made here.");
        using var spoiled = new SoundEncoder
        {
            Spoil = (index, packet) => bad.Contains(index) ? AacPacket.Make(noise, packet)! : packet,
        };
        var packets = spoiled.Pack([data.AsMemory()]).ToList();
        var (wrong, loud, _, _) = Measure(data, packets);
        Check.That(!spoiled.GaveUp, "the check gave up");
        Check.That(packets.Count == plain.Length && !wrong && loud <= 2, "a mended frame is still wrong");
        for (var i = 0; i < Math.Min(packets.Count, plain.Length); i++)
        {
            if (bad.Any(index => Math.Abs(index - i) <= 1)) continue;
            Check.That(packets[i].AsSpan().SequenceEqual(plain[i]), $"packet {i} changed");
        }
    }

    /// <summary>Whatever the decoder makes of a packet, nobody may lose an export over it.</summary>
    private static void GoesOn()
    {
        var data = Tone(6);
        byte[][] plain;
        using (var encoder = new SoundEncoder()) plain = [.. encoder.Pack([data.AsMemory()])];
        var junk = new byte[300];
        new Random(3).NextBytes(junk);
        foreach (var (what, spoil) in new (string, Func<byte[], byte[]>)[] { ("nothing", _ => []), ("junk", _ => junk), ("half a packet", packet => packet[..(packet.Length / 2)]), ("a mistake", _ => null!) })
        {
            // One alone, and more in a row than the check keeps waiting.
            static bool Bad(int index) => index is 40 or (>= 100 and < 120);
            using var encoder = new SoundEncoder { Spoil = (index, packet) => Bad(index) ? spoil(packet) : packet };
            var packets = encoder.Pack([data.AsMemory()]).ToList();
            Check.Note($"{what}: {(encoder.GaveUp ? "the check gave up" : "the check went on")}, {encoder.Mended} places replaced");
            Check.That(packets.Count == plain.Length, $"{what}: {packets.Count} packets instead of {plain.Length}");
            if (what == "a mistake") Check.That(encoder.GaveUp, "the check went on after a mistake of its own");
            for (var i = 0; i < Math.Min(packets.Count, plain.Length); i++)
                if (!Bad(i - 1) && !Bad(i) && !Bad(i + 1)) Check.That(packets[i].AsSpan().SequenceEqual(plain[i]), $"{what}: packet {i} changed");
        }
    }

    private static void Counts()
    {
        foreach (var n in new[] { 1, 1023, 1024, 1025, 4800, 100000 })
        {
            var data = new float[n * 2];
            for (var i = 0; i < n; i++) data[i * 2] = data[i * 2 + 1] = 0.2f * MathF.Sin(2 * MathF.PI * 440 * i / SoundEncoder.Rate);
            using var encoder = new SoundEncoder();
            var count = encoder.Pack([data.AsMemory()]).Count();
            Check.That(count == Frames(n), $"{n} samples became {count} packets");
        }
    }

    private static unsafe (bool Bad, float Loud, double Middle, double Worst) Measure(float[] data, List<byte[]> packets)
    {
        var reference = new short[data.Length];
        for (var i = 0; i < data.Length; i++) reference[i] = (short)MathF.Round(Math.Clamp(data[i], -1f, 1f) * 32767f);
        var decoded = new float[packets.Count][];
        using (var transform = new Transform(AacReader.Decoder, 1 << 17))
        {
            using (var kind = AacReader.Kind(SoundEncoder.Rate, 2, [0x11, 0x90]))
                transform.Ptr->SetInputType(0, kind, 0);
            using (transform.Floats()) { }
            transform.Tell(MFT_MESSAGE_TYPE.MFT_MESSAGE_NOTIFY_BEGIN_STREAMING);
            transform.Tell(MFT_MESSAGE_TYPE.MFT_MESSAGE_NOTIFY_START_OF_STREAM);
            for (var i = 0; i < packets.Count; i++)
            {
                var result = transform.ProcessInput(packets[i], (long)i * SoundEncoder.Frame * 10_000_000L / SoundEncoder.Rate, (long)SoundEncoder.Frame * 10_000_000L / SoundEncoder.Rate);
                if (result.Failed) { Check.That(false, "a packet was refused"); break; }
                Pull(transform, decoded);
            }
            transform.Tell(MFT_MESSAGE_TYPE.MFT_MESSAGE_NOTIFY_END_OF_STREAM);
            transform.Tell(MFT_MESSAGE_TYPE.MFT_MESSAGE_COMMAND_DRAIN);
            Pull(transform, decoded);
        }
        float loud = 0;
        var bad = false;
        var margins = new List<double>();
        for (var frame = 0; frame < decoded.Length; frame++)
        {
            if (decoded[frame] is not { } pcm) { Check.That(false, $"frame {frame} never came out"); bad = true; continue; }
            foreach (var sample in pcm) loud = Math.Max(loud, Math.Abs(sample));
            var (spoiled, db) = Judge(frame, pcm, reference);
            bad |= spoiled;
            margins.Add(db);
        }
        margins.Sort();
        var middle = margins.Count == 0 ? 0 : margins[margins.Count / 2];
        var worst = margins.Count == 0 ? 0 : margins[0];
        return (bad, loud, middle, worst);
    }

    private static void Pull(Transform transform, float[][] decoded)
    {
        for (var spins = 0; spins < 64;)
        {
            var result = transform.ProcessOutput(out var ticks, out var bytes);
            if (result == HRESULT.MF_E_TRANSFORM_NEED_MORE_INPUT) return;
            if (result == HRESULT.MF_E_TRANSFORM_STREAM_CHANGE) { using (transform.Floats()) { } continue; }
            if (result.Failed) { Check.That(false, "the decoder stopped"); return; }
            if (bytes != SoundEncoder.Frame * 2 * 4) { spins++; continue; }
            var frame = (int)Math.Round(ticks / 1e7 * SoundEncoder.Rate / SoundEncoder.Frame, MidpointRounding.AwayFromZero);
            if ((uint)frame >= (uint)decoded.Length || decoded[frame] is not null) { spins++; continue; }
            spins = 0;
            var pcm = new float[SoundEncoder.Frame * 2];
            MemoryMarshal.Cast<byte, float>(transform.Output[..bytes]).CopyTo(pcm);
            decoded[frame] = pcm;
        }
    }

    private static (bool Spoiled, double Db) Judge(int frame, float[] pcm, short[] reference)
    {
        double loudest = 0, diff = 0;
        var spoiled = false;
        for (var near = frame - 1; near <= frame + 1; near++)
            for (var channel = 0; channel < 2; channel++)
                loudest = Math.Max(loudest, Rms(reference, near, channel, null));
        for (var channel = 0; channel < 2; channel++)
        {
            var err = Rms(reference, frame, channel, pcm);
            diff = Math.Max(diff, err);
            var added = Energy(reference, frame, channel, pcm) > Energy(reference, frame, channel, null) * 1.2;
            if (err > loudest / 2 + 30 && added) spoiled = true;
        }
        var db = diff <= 0.5 ? 120 : 20 * Math.Log10(Math.Max(loudest, 1) / diff);
        return (spoiled, db);
    }

    private static double Rms(short[] reference, int frame, int channel, float[]? decoded)
    {
        double sum = 0;
        for (var n = 0; n < SoundEncoder.Frame; n++)
        {
            var want = Sample(reference, frame, n, channel);
            var diff = decoded is null ? want : decoded[n * 2 + channel] * 32767.0 - want;
            sum += diff * diff;
        }
        return Math.Sqrt(sum / SoundEncoder.Frame);
    }

    private static double Energy(short[] reference, int frame, int channel, float[]? decoded)
    {
        double sum = 0;
        for (var n = 0; n < SoundEncoder.Frame; n++)
        {
            var value = decoded is null ? Sample(reference, frame, n, channel) : decoded[n * 2 + channel] * 32767.0;
            sum += value * value;
        }
        return sum / SoundEncoder.Frame;
    }

    private static short Sample(short[] reference, int frame, int n, int channel)
    {
        var i = (frame * SoundEncoder.Frame + n) * 2 + channel;
        return (uint)i < (uint)reference.Length ? reference[i] : (short)0;
    }

    private static int Frames(int samples) => (samples + SoundEncoder.Frame - 1) / SoundEncoder.Frame;

    private static float[] Tone(double seconds)
    {
        var n = (int)(seconds * SoundEncoder.Rate);
        var data = new float[n * 2];
        for (var i = 0; i < n; i++)
        {
            data[i * 2] = 0.4f * MathF.Sin(2 * MathF.PI * 440 * i / SoundEncoder.Rate);
            data[i * 2 + 1] = 0.3f * MathF.Sin(2 * MathF.PI * 554 * i / SoundEncoder.Rate);
        }
        return data;
    }

    private static float[] Music()
    {
        var n = 30 * SoundEncoder.Rate;
        var data = new float[n * 2];
        var random = new Random(1);
        var noise = new Random(7);
        for (var next = 0.15; next < 30;)
        {
            var at = (int)(next * SoundEncoder.Rate);
            var low = random.NextDouble() < 0.4;
            var amp = 0.45 + 0.55 * random.NextDouble();
            var decay = low ? 500 : 2400;
            for (var k = 0; k < decay * 8 && at + k < n; k++)
            {
                var env = amp * Math.Exp(-k / (double)decay);
                if (low)
                {
                    var thump = (float)(Math.Sin(2 * Math.PI * 50 * k / SoundEncoder.Rate) * env);
                    data[(at + k) * 2] += thump;
                    data[(at + k) * 2 + 1] += thump;
                }
                else
                {
                    data[(at + k) * 2] += (float)((noise.NextDouble() * 2 - 1) * env);
                    data[(at + k) * 2 + 1] += (float)((noise.NextDouble() * 2 - 1) * env * 0.8);
                }
            }
            next += 0.12 + -Math.Log(Math.Max(1e-6, random.NextDouble())) * 0.35;
        }
        for (var i = 0; i < n; i++)
        {
            var chord = 0.14 * Math.Sin(2 * Math.PI * 196 * i / SoundEncoder.Rate) + 0.1 * Math.Sin(2 * Math.PI * 247 * i / SoundEncoder.Rate) + 0.1 * Math.Sin(2 * Math.PI * 294 * i / SoundEncoder.Rate);
            data[i * 2] = Math.Clamp(data[i * 2] + (float)chord, -1, 1);
            data[i * 2 + 1] = Math.Clamp(data[i * 2 + 1] + (float)(chord * 0.9), -1, 1);
        }
        return data;
    }

    /// <summary>Many hands, close and loud: a short burst of noise every six thousandths of a second. This is what Windows 10 spoils most.</summary>
    private static float[] Clapping()
    {
        var n = 30 * SoundEncoder.Rate;
        var data = new float[n * 2];
        var random = new Random(2);
        for (var i = 0; i < n; i++)
        {
            if (i % 280 >= 18) continue;
            data[i * 2] = (float)(random.NextDouble() * 2 - 1);
            data[i * 2 + 1] = (float)(random.NextDouble() * 2 - 1);
        }
        return data;
    }

    private static float[] Hum()
    {
        var n = 30 * SoundEncoder.Rate;
        var data = new float[n * 2];
        for (var i = 0; i < n; i++)
        {
            var hum = 0.55f * MathF.Sin(2 * MathF.PI * 30 * i / SoundEncoder.Rate);
            var click = i % 33600 == 0 ? 1f : 0f;
            data[i * 2] = Math.Clamp(hum + click, -1, 1);
            data[i * 2 + 1] = hum;
        }
        return data;
    }

    private static float[] Voice()
    {
        var n = 30 * SoundEncoder.Rate;
        var data = new float[n * 2];
        for (var i = 0; i < n; i++)
        {
            if (i / (SoundEncoder.Rate / 5) % 2 == 1) continue;
            var buzz = i % 400 < 36 ? 0.5f : -0.12f;
            data[i * 2] = buzz;
            data[i * 2 + 1] = buzz * 0.75f;
        }
        return data;
    }

    private static float[] Noise()
    {
        var data = new float[30 * SoundEncoder.Rate * 2];
        var random = new Random(4);
        for (var i = 0; i < data.Length; i++) data[i] = (float)(random.NextDouble() * 2 - 1);
        return data;
    }

    private static float[] Square()
    {
        var n = 30 * SoundEncoder.Rate;
        var data = new float[n * 2];
        for (var i = 0; i < n; i++) data[i * 2] = data[i * 2 + 1] = (i & 1) == 0 ? 1f : -1f;
        return data;
    }

    private static float[] Clicks()
    {
        var data = new float[30 * SoundEncoder.Rate * 2];
        for (var i = SoundEncoder.Rate; i < data.Length / 2; i += SoundEncoder.Rate * 3)
        {
            data[i * 2] = 1;
            data[i * 2 + 1] = -1;
        }
        return data;
    }
}
