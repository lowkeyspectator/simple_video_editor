using System.Runtime.InteropServices;
using SimpleVideoEditor.Sound;

namespace SimpleVideoEditor.Tests;

/// <summary>Packets made here, decoded by another program, against the sound they were made from.</summary>
public class AacPacketTests
{
    private const int Rate = 48000, Frame = 1024;
    private static readonly int[] Windows = [0, 0, 1, 2, 2, 3];

    [Fact]
    public void MatchesTheSound()
    {
        var frames = Rate * 2;
        var raw = new short[frames * 2];
        var random = new Random(1);
        for (var i = 0; i < frames; i++)
        {
            short left, right;
            if (i < Rate)
            {
                left = Sample(0.45 * Math.Sin(2 * Math.PI * 440 * i / Rate) + 0.2 * Math.Sin(2 * Math.PI * 660 * i / Rate));
                right = Sample(0.35 * Math.Sin(2 * Math.PI * 554 * i / Rate) + 0.15 * Math.Sin(2 * Math.PI * 880 * i / Rate));
            }
            else
            {
                var on = (i - Rate) / 2400 % 2 == 0;
                left = on ? (short)random.Next(-32768, 32768) : (short)0;
                right = on ? (short)random.Next(-32768, 32768) : (short)0;
            }
            raw[i * 2] = left;
            raw[i * 2 + 1] = right;
        }
        var count = (frames + Frame - 1) / Frame;
        var file = new List<byte>();
        for (var i = 0; i < count; i++)
        {
            var packet = AacPacket.Make(Slice(raw, i), Header(i & 15, Windows[i % Windows.Length]));
            Assert.NotNull(packet);
            file.AddRange(Adts(packet!));
        }
        var path = Path.Combine(Path.GetTempPath(), $"sve-aac-{Guid.NewGuid():N}.aac");
        try
        {
            File.WriteAllBytes(path, file.ToArray());
            var bytes = Samples.Run("ffmpeg", "-v", "error", "-nostdin", "-i", path, "-f", "s16le", "-ac", "2", "-ar", "48000", "-");
            Assert.True(bytes.Length >= count * Frame * 4, $"ffmpeg gave {bytes.Length / 4} samples");
            var decoded = MemoryMarshal.Cast<byte, short>(bytes);
            // The first frame has no packet before it, so it is only half right.
            for (var frame = 1; frame < count; frame++)
            {
                double loudest = 0, diff = 0;
                for (var near = frame - 1; near <= frame + 1; near++)
                    for (var channel = 0; channel < 2; channel++)
                        loudest = Math.Max(loudest, Rms(raw, near, channel, decoded, false));
                for (var channel = 0; channel < 2; channel++)
                    diff = Math.Max(diff, Rms(raw, frame, channel, decoded, true));
                var margin = (frame + 1) * Frame <= Rate ? 35 : 12;
                // Silence has nothing to stay below, and a count or two is only rounding.
                if (loudest <= 2 && diff <= 2) continue;
                Assert.True(diff * Math.Pow(10, margin / 20.0) <= loudest, $"frame {frame} is {diff:0.0} against {loudest:0.0}, wanted {margin} dB");
            }
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void StaysWithinAThousandBytes()
    {
        var noise = new short[Frame * 4];
        var square = new short[Frame * 4];
        var random = new Random(1);
        for (var i = 0; i < noise.Length; i++)
        {
            noise[i] = (short)random.Next(-32768, 32768);
            square[i] = (short)((i / 2 & 1) == 0 ? 32767 : -32767);
        }
        foreach (var window in new[] { 0, 1, 2, 3 })
        {
            var like = Header(3, window);
            foreach (var sound in new[] { noise, square, new short[Frame * 4] })
            {
                var packet = AacPacket.Make(sound, like);
                Assert.NotNull(packet);
                Assert.InRange(packet!.Length, 1, 1000);
            }
        }
    }

    [Fact]
    public void RefusesAnotherKind()
    {
        var sound = new short[Frame * 4];
        Assert.Null(AacPacket.Make(sound, []));
        Assert.Null(AacPacket.Make(sound, [0x21]));
        Assert.Null(AacPacket.Make(sound, [0x01, 0x00]));
        Assert.Null(AacPacket.Make(sound, [0x41, 0x00]));
        Assert.Null(AacPacket.Make(sound, [0x20, 0x00]));
        Assert.Null(AacPacket.Make(sound, [0x21, 0x10]));
    }

    private static short Sample(double value) => (short)Math.Clamp((int)Math.Round(value * 32767), -32768, 32767);

    private static byte[] Header(int number, int window) => [(byte)(0x21 | (number << 1)), (byte)(window << 5)];

    private static short[] Slice(short[] raw, int frame)
    {
        var sound = new short[Frame * 4];
        var from = frame * Frame * 2;
        var n = Math.Min(sound.Length, Math.Max(0, raw.Length - from));
        if (n > 0) raw.AsSpan(from, n).CopyTo(sound);
        return sound;
    }

    private static byte[] Adts(byte[] packet)
    {
        var length = packet.Length + 7;
        var header = new byte[] { 0xFF, 0xF1, 0x4C, 0x80, 0x00, 0x1F, 0xFC };
        header[3] |= (byte)((length >> 11) & 3);
        header[4] = (byte)(length >> 3);
        header[5] |= (byte)((length & 7) << 5);
        var whole = new byte[length];
        header.CopyTo(whole);
        packet.CopyTo(whole.AsSpan(7));
        return whole;
    }

    private static double Rms(short[] original, int frame, int channel, ReadOnlySpan<short> decoded, bool difference)
    {
        double sum = 0;
        for (var n = 0; n < Frame; n++)
        {
            var want = At(original, frame, n, channel);
            var got = At(decoded, frame, n, channel);
            var value = difference ? got - want : want;
            sum += (double)value * value;
        }
        return Math.Sqrt(sum / Frame);
    }

    private static int At(ReadOnlySpan<short> sound, int frame, int n, int channel)
    {
        var i = (frame * Frame + n) * 2 + channel;
        return (uint)i < (uint)sound.Length ? sound[i] : 0;
    }
}
