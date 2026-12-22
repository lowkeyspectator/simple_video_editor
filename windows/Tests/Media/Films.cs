namespace SimpleVideoEditor.Media.Tests;

/// <summary>The test videos. Every picture carries its own number, and there is a beep at every whole second.</summary>
internal static class Films
{
    public static string Folder = "";
    public static string At(string name) => Path.Combine(Folder, name);
    public static IEnumerable<string> All => Directory.EnumerateFiles(Folder).Order(StringComparer.Ordinal);

    /// <summary>The number in a picture: 16 black or white cells across the top quarter.</summary>
    public static int Number(Picture p)
    {
        var n = 0;
        for (var i = 0; i < 16; i++) n = n << 1 | (p.Pixels[(p.Height / 8 * p.Width + p.Width * i / 16 + p.Width / 32) * 4 + 1] > 128 ? 1 : 0);
        return n;
    }

    /// <summary>When each beep begins, from all of a video's sound.</summary>
    public static List<double> Beeps(IEnumerable<(double At, float[] Samples)> sound, int rate, int channels)
    {
        var found = new List<double>();
        var quiet = 1.0;        // seconds since the last loud sample
        foreach (var (at, samples) in sound)
            for (var i = 0; i + channels <= samples.Length; i += channels)
            {
                if (Math.Abs(samples[i]) > 0.02f)
                {
                    if (quiet > 0.2) found.Add(at + i / channels / (double)rate);
                    quiet = 0;
                }
                else quiet += 1.0 / rate;
            }
        return found;
    }
}
