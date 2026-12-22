using Windows.Win32;

namespace SimpleVideoEditor.Media.Tests;

/// <summary>
/// What is in a finished file, read in the plainest way there is: Windows' decoder and ordinary memory. None of the
/// code that finds, scales or colours pictures in the engine takes part, so its mistakes can't hide here.
/// </summary>
internal sealed unsafe class Seen
{
    /// <summary>When each picture appears, the number in it, and which of its bits could be seen at all.</summary>
    public List<(double Time, int Number, int Visible)> Pictures { get; } = [];
    public List<Beep> Beeps { get; private set; } = [];
    public int Width { get; private set; }
    public int Height { get; private set; }
    /// <summary>Brightness of the top left and the bottom right corner in the first picture.</summary>
    public (int First, int Last) Corners { get; private set; }

    /// <param name="Pitch">In Hz.</param>
    /// <param name="Level">From 0 to 1.</param>
    public readonly record struct Beep(double At, double Pitch, double Level);

    /// <param name="place">Where in the finished picture the recording's own picture is, if it doesn't fill it.</param>
    public Seen(string file, Func<int, int, (double X, double Y, double Width, double Height)>? place = null)
    {
        using (var reader = Mf.Open(file))
        {
            if (!Mf.Only(reader, Mf.Video)) throw new InvalidOperationException("no pictures");
            using var type = Mf.Type(PInvoke.MFMediaType_Video, PInvoke.MFVideoFormat_NV12);
            reader.Ptr->SetCurrentMediaType(Mf.Video, type).ThrowOnFailure();
            while (true)
            {
                using var sample = Mf.Read(reader, Mf.Video, out var ticks, out var changed);
                if (sample is null) break;
                using var now = Mf.Current(reader, Mf.Video);
                var (stored, _) = Mf.Pair(now, PInvoke.MF_MT_FRAME_SIZE)!.Value;
                if (Width == 0)
                {
                    // Video is stored in whole blocks, and the decoder knows how much of them is meant to be seen.
                    using var native = Mf.Native(reader, Mf.Video)!;
                    (Width, Height) = Mf.Shown(now) is { } shown ? (shown.Width, shown.Height) : Mf.Pair(native, PInvoke.MF_MT_FRAME_SIZE)!.Value;
                }
                using var pixels = new Pixels(sample, stored);
                if (Pictures.Count == 0) Corners = (pixels.Data[2L * pixels.Pitch + 2], pixels.Data[(Height - 3L) * pixels.Pitch + Width - 3]);
                var (x, y, w, h) = place?.Invoke(Width, Height) ?? (0, 0, Width, Height);
                int number = 0, visible = 0;
                for (var i = 0; i < 16; i++)
                {
                    int column = (int)(x + w * (i + 0.5) / 16), row = (int)(y + h / 8);
                    number <<= 1;
                    visible <<= 1;
                    if (column < 2 || column >= Width - 2 || row < 0 || row >= Height) continue;
                    visible |= 1;
                    if (pixels.Data[(long)row * pixels.Pitch + column] > 125) number |= 1;
                }
                Pictures.Add((ticks / 1e7, number, visible));
            }
        }
        using (var reader = Mf.Open(file)) if (!Mf.Only(reader, Mf.Sound)) return;
        using var ears = new SoundReader(file, 0);
        ears.Seek(0);
        var blocks = new List<(double At, float[] Samples)>();
        while (ears.Read() is var (at, samples)) blocks.Add((at, samples.ToArray()));
        Beeps = Listen(blocks, ears.Rate, ears.Channels);
    }

    /// <summary>Without the few that joining can leave in a file although they are gone in a blink, or only begin when it is over.</summary>
    /// <param name="length">The file's, in seconds.</param>
    public List<(double Time, int Number, int Visible)> Lasting(double length) =>
        Pictures.Where((p, i) => (i + 1 == Pictures.Count ? length : Pictures[i + 1].Time) - p.Time > 0.0005).ToList();

    /// <summary>Finds every beep in the first channel.</summary>
    /// <param name="threshold">Compressed sound can be heard very faintly a little before it begins. That doesn't count.</param>
    public static List<Beep> Listen(List<(double At, float[] Samples)> blocks, int rate, int channels, float threshold = 0.09f)
    {
        var line = new List<float>();
        var start = blocks.Count > 0 ? blocks[0].At : 0;
        foreach (var (at, samples) in blocks)
        {
            // Times are rounded a little, but a real gap counts.
            var missing = (int)Math.Round((at - start) * rate) - line.Count;
            if (missing > rate / 500) line.AddRange(new float[missing]);
            for (var i = 0; i + channels <= samples.Length; i += channels) line.Add(samples[i]);
        }
        var found = new List<Beep>();
        var quiet = rate;
        for (var i = 0; i < line.Count; i++)
        {
            if (Math.Abs(line[i]) <= threshold) { quiet++; continue; }
            if (quiet > rate / 20)
            {
                // The first few milliseconds may still be fading in.
                int from = i + rate / 200, to = Math.Min(line.Count - 1, from + rate / 50), crossings = 0, first = -1, last = -1;
                var power = 0.0;
                for (var k = from; k < to; k++)
                {
                    power += line[k] * line[k];
                    if (line[k] < 0 == line[k + 1] < 0) continue;
                    crossings++;
                    if (first < 0) first = k;
                    last = k;
                }
                // Where compressed sound was cut, a tiny bit of a beep can be left. That is only a click.
                var level = Math.Sqrt(2 * power / Math.Max(1, to - from));
                if (level > 0.05) found.Add(new(start + i / (double)rate, crossings < 3 ? 0 : (crossings - 1) / 2.0 * rate / (last - first), level));
            }
            quiet = 0;
        }
        return found;
    }
}
