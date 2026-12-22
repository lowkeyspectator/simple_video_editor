using System.Buffers;
using Microsoft.Win32.SafeHandles;

namespace SimpleVideoEditor.Mp4;

/// <summary>
/// The packets of a video's sound: when each one begins, and where it is in the file. With this list, every moment is as
/// near as any other. Windows goes through the file's own tables from their beginning for every packet it wants, and two
/// hours into a video that takes half a second.
/// </summary>
internal sealed class Packets
{
    /// <summary>Bytes between two packets that are read along with them. Any disk goes on that far sooner than it starts again.</summary>
    private const int Between = 1 << 16;
    /// <summary>The most bytes to read at once.</summary>
    private const int Most = 1 << 20;
    /// <summary>No packet of AAC has more bytes.</summary>
    private const int Largest = ushort.MaxValue;

    private readonly Edit part;
    private readonly double scale;
    private readonly long[] offsets;
    private readonly int[] sizes;
    // In the track's own units. Most files only need two numbers for this, because all packets are equally long.
    private readonly long first, step;
    private readonly long[]? times;

    public int Count { get; }
    /// <summary>What a decoder has to know before it gets the first packet.</summary>
    public byte[] Settings { get; }
    /// <summary>Of the sound as it is stored. Two add-ons for low bit rates make twice as many samples or channels of it.</summary>
    public int Rate { get; }
    public int Channels { get; }

    /// <summary>Null when Windows has to find the packets: in other kinds of sound, and in videos that are put together from several parts of a file.</summary>
    public static Packets? Of(Movie movie)
    {
        if (movie.Sound is not { Loose: false, Timeline.Length: 1 } sound) return null;
        var entry = sound.EntryOf?[0] ?? 0;
        if (entry >= sound.Entries.Count || (sound.EntryOf is { } all && all.AsSpan().ContainsAnyExcept(entry))) return null;
        if (Audio.Settings(sound.Entries[entry]) is not { } settings || Look(settings) is not (var rate, var channels)) return null;
        var part = sound.Timeline[0];
        var end = part.Media + (long)Math.Round(part.Length * sound.Timescale);
        var count = 0;
        // Up to where the video ends, or the file, if that was cut short.
        for (var before = long.MinValue; count < sound.Count && sound.ShownAt(count) < end; count++)
        {
            long from = sound.Offsets[count], size = sound.Sizes[count];
            if (from < 0 || size > movie.Bytes - from) break;
            if (size is < 0 or > Largest || sound.ShownAt(count) < before) return null;
            before = sound.ShownAt(count);
        }
        return count == 0 ? null : new(sound, count, settings, rate, channels);
    }

    private Packets(Track sound, int count, byte[] settings, int rate, int channels)
    {
        (part, scale, offsets, sizes) = (sound.Timeline[0], sound.Timescale, sound.Offsets, sound.Sizes);
        (Count, Settings, Rate, Channels) = (count, settings, rate, channels);
        first = sound.ShownAt(0);
        step = count > 1 ? sound.ShownAt(1) - first : sound.Times[1] - sound.Times[0];
        for (var i = 2; i < count && times is null; i++)
            if (sound.ShownAt(i) != first + i * step)
                times = Array.TrueForAll(sound.Shifts, s => s == 0) ? sound.Times : [.. Enumerable.Range(0, count).Select(sound.ShownAt), sound.ShownAt(count - 1) + sound.Times[count] - sound.Times[count - 1]];
    }

    /// <summary>When a packet begins, in seconds from the beginning of the video. What a trimmed video hides comes before 0. The one after the last stands for the end.</summary>
    public double At(int i) => part.At + ((times is null ? first + i * step : times[i]) - part.Media) / scale;

    public int Size(int i) => sizes[i];

    /// <summary>The last packet that has begun at a time, or simply the first.</summary>
    public int Find(double time)
    {
        int low = 0, high = Count - 1;
        while (low < high)
        {
            var middle = (low + high + 1) / 2;
            if (At(middle) <= time) low = middle; else high = middle - 1;
        }
        return low;
    }

    /// <summary>Reads packets and puts them one right after the other.</summary>
    /// <param name="to">The first one that isn't wanted.</param>
    /// <returns>The first one that isn't there. That is an earlier one when the file has become shorter.</returns>
    public int Load(SafeFileHandle file, int from, int to, ref byte[] data)
    {
        var length = 0;
        for (var i = from; i < to; i++) length += sizes[i];
        if (data.Length < length) data = new byte[length];
        for (var at = 0; from < to;)
        {
            // Pictures lie between them. Reading those along is quicker than leaving them out, unless they are large.
            long begin = offsets[from], end = begin + sizes[from];
            var next = from + 1;
            for (; next < to && offsets[next] - end is >= 0 and <= Between && offsets[next] + sizes[next] - begin <= Most; next++) end = offsets[next] + sizes[next];
            var piece = ArrayPool<byte>.Shared.Rent((int)(end - begin));
            try
            {
                var got = 0;
                for (int n; got < end - begin && (n = RandomAccess.Read(file, piece.AsSpan(got, (int)(end - begin) - got), begin + got)) > 0;) got += n;
                for (; from < next; from++)
                {
                    var place = (int)(offsets[from] - begin);
                    if (place + sizes[from] > got) return from;
                    piece.AsSpan(place, sizes[from]).CopyTo(data.AsSpan(at));
                    at += sizes[from];
                }
            }
            finally { ArrayPool<byte>.Shared.Return(piece); }
        }
        return to;
    }

    /// <summary>The rate and the channels that the settings begin with. Null for the rare kinds of AAC that Windows has no decoder for.</summary>
    internal static (int Rate, int Channels)? Look(byte[] settings)
    {
        int[] rates = [96000, 88200, 64000, 48000, 44100, 32000, 24000, 22050, 16000, 12000, 11025, 8000, 7350];
        var place = 0;
        int kind = Bits(5), rate = Hertz(), channels = Bits(4);
        // The add-ons say first what they make of the sound, and then what it is without them.
        if (kind is 5 or 29) kind = Hertz() == 0 ? 0 : Bits(5);
        var shorter = Bits(1) == 1;     // packets of 960 samples instead of 1024
        return kind == 2 && !shorter && rate > 0 && channels is >= 1 and <= 6 ? (rate, channels) : null;

        int Hertz() => Bits(4) is var i && i < rates.Length ? rates[i] : 0;
        int Bits(int count)
        {
            var value = 0;
            for (; count > 0; count--, place++) value = value << 1 | (place / 8 < settings.Length ? settings[place / 8] >> (7 - place % 8) & 1 : 0);
            return value;
        }
    }
}
