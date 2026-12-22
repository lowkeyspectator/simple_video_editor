using System.Buffers.Binary;

namespace SimpleVideoEditor.Sound;

/// <summary>Turns 48 kHz stereo into the format of a sound device.</summary>
/// <param name="bytes">For every sample. Four when it is a floating point number, and two to four when it is a whole one.</param>
/// <param name="real">Samples are floating point numbers.</param>
public sealed class Fitting(int rate, int channels, int bytes, bool real)
{
    private Resample? resample;
    private float[] sound = [];
    private int ready;

    /// <summary>Frames a second that the device plays.</summary>
    public int Rate => rate;
    /// <summary>Bytes for each of them.</summary>
    public int Frame => channels * bytes;

    /// <summary>Takes some sound, and returns how many of the device's frames can be written now.</summary>
    public int Take(ReadOnlySpan<float> stereo)
    {
        resample ??= new(Resample.Rate, Resample.Channels, rate);
        resample.Push(stereo);
        // A few more than that, because some may be left from the last time.
        var most = (int)((long)stereo.Length / Resample.Channels * rate / Resample.Rate) + 16;
        if (sound.Length < most * Resample.Channels) sound = new float[most * Resample.Channels];
        return ready = resample.Pull(sound);
    }

    /// <summary>Writes those frames. The first two channels of every device are front left and right, and a single one gets both.</summary>
    /// <param name="target">Exactly as long as they are.</param>
    public void Write(Span<byte> target)
    {
        target.Clear();
        for (var i = 0; i < ready; i++)
        {
            var frame = target.Slice(i * Frame, Frame);
            var (left, right) = (sound[2 * i], sound[2 * i + 1]);
            if (channels == 1) Write(frame, (left + right) / 2);
            else
            {
                Write(frame, left);
                Write(frame[bytes..], right);
            }
        }
    }

    private void Write(Span<byte> sample, float value)
    {
        if (real) { BinaryPrimitives.WriteSingleLittleEndian(sample, value); return; }
        // The upper bytes of a number with four.
        var whole = (int)(Math.Clamp(value, -1, 1) * (double)int.MaxValue);
        for (var i = 0; i < bytes; i++) sample[i] = (byte)(whole >> 8 * (4 - bytes + i));
    }

    /// <summary>What comes next has nothing to do with what was before.</summary>
    public void Restart() => resample = null;
}
