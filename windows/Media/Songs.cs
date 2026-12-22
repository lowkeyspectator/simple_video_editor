using SimpleVideoEditor.Sound;

namespace SimpleVideoEditor.Media;

/// <summary>Files with nothing but sound, to be played under the clips.</summary>
internal static unsafe class Songs
{
    public static ISoundSource Open(string file) => new SongReader(file);

    /// <summary>How many seconds one lasts. Null when it can't be played here.</summary>
    public static double? Length(string file)
    {
        try
        {
            using var song = new SongReader(file);
            if (song.Length is { } exact) return exact;
            // Close enough for people, and much quicker than reading all of it.
            using var reader = Mf.Open(file);
            if (Mf.Duration(reader) is { } said) return said;
            while (song.Read() is not null) { }
            return song.Length;
        }
        catch (Exception) { return null; }
    }
}

/// <summary>
/// Music, to the frame: without what encoders put before and after it, so that it can go on into its own beginning. In
/// most kinds of files Windows only gets somewhere near the place it should jump to, and says that it is right there. So
/// frames are counted from the very beginning instead, which takes about a thousandth of the time they last.
/// </summary>
internal sealed class SongReader : ISoundSource
{
    /// <summary>Seconds that are kept when counting. Playing on after a pause goes back a little.</summary>
    private const int Kept = 5;

    private readonly SoundReader sound;
    private readonly SongEnds ends;
    private readonly double zero;                   // Windows' time for the very first frame
    private readonly List<(long At, float[] Samples)> kept = [];
    private int next;                               // of those. When there is none, Windows has to give another one
    private long place;                             // of what Windows gives next. All places count from the very first frame
    private long wanted;                            // what ends before this isn't worth giving
    private bool ended;
    private long? length;                           // of the music

    public SongReader(string file)
    {
        sound = new(file, 0);
        try
        {
            ends = SongEnds.Of(file, Rate);
            length = ends.Length;
            zero = (sound.Read() ?? throw new EndOfStreamException()).At;      // or there is nothing to hear in it
            sound.Seek(0);
        }
        catch { sound.Dispose(); throw; }
    }

    public int Rate => sound.Rate;
    public int Channels => sound.Channels;
    public double? Length => length / (double)Rate;

    public void Seek(double time)
    {
        wanted = ends.Skip + (long)Math.Floor(Math.Max(0, time) * Rate);
        if (ends.Index) { sound.Seek(wanted / (double)Rate + zero); return; }
        next = 0;
        if (wanted >= (kept.Count > 0 ? kept[0].At : place)) return;
        sound.Seek(0);
        kept.Clear();
        (place, ended) = (0, false);
    }

    public (double At, ReadOnlyMemory<float> Samples)? Read()
    {
        if (ends.Index) return sound.Read() is var (time, some) ? (time - zero - ends.Skip / (double)Rate, some) : null;
        while (true)
        {
            if (next == kept.Count && !Decode())
            {
                length ??= Math.Max(0, place - ends.Skip);
                return null;
            }
            var (at, samples) = kept[next++];
            if (at + samples.Length / Channels > wanted) return ((at - ends.Skip) / (double)Rate, samples);
        }
    }

    private bool Decode()
    {
        if (ended || sound.Read() is not { } more) { ended = true; return false; }
        kept.Add((place, more.Samples.ToArray()));
        place += more.Samples.Length / Channels;
        for (; kept[0].At < place - Kept * Rate; next--) kept.RemoveAt(0);
        return true;
    }

    public void Dispose() => sound.Dispose();
}
