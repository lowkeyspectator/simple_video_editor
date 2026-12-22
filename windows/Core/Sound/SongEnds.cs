using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using Microsoft.Win32.SafeHandles;
using SimpleVideoEditor.Mp4;

namespace SimpleVideoEditor.Sound;

/// <summary>
/// Where the music in a file really begins and ends. Encoders put a little silence before and after it, and only without
/// that can a song go on into its own beginning. Most files say how much it is. All of this counts decoded frames.
/// </summary>
/// <param name="Skip">How many of them Windows gives before the music begins.</param>
/// <param name="Length">How many of them are music. Null when the file doesn't say.</param>
/// <param name="Index">Windows finds any moment in it. In other files it only gets somewhere near.</param>
internal readonly record struct SongEnds(long Skip, long? Length, bool Index)
{
    /// <param name="rate">Decoded frames a second.</param>
    public static SongEnds Of(string file, int rate)
    {
        try
        {
            if (Movie.TryRead(file) is { } movie) return movie.Sound is { } track ? InMovie(file, track, rate) : default;
            using var data = Open(file);
            return InWave(data) ?? InMp3(data) ?? default(SongEnds);
        }
        // Then it is played as it is, or can't be played at all.
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or IndexOutOfRangeException or FormatException or OverflowException) { return default; }
    }

    private static SafeFileHandle Open(string file) => File.OpenHandle(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

    /// <summary>Less than that at the end of the file.</summary>
    private static byte[] Read(SafeFileHandle file, long at, long most)
    {
        var data = new byte[Math.Clamp(RandomAccess.GetLength(file) - at, 0, most)];
        var read = 0;
        while (read < data.Length && RandomAccess.Read(file, data.AsSpan(read), at + read) is > 0 and var n) read += n;
        return data[..read];
    }

    // MARK: MP4

    private static SongEnds InMovie(string file, Track track, int rate)
    {
        // Windows plays only the first of several parts right.
        if (track.Timeline is not [var part]) return default;
        double skip = Math.Max(0, part.Media - track.ShownAt(0)), music = track.Times[^1] - part.Media;
        // The length of a part is rounded, often to thousandths of a second. The end of the track isn't.
        if (music / track.Timescale - part.Length > 0.0011) music = part.Length * track.Timescale;
        var scale = rate / (double)track.Timescale;
        if (skip == 0 && Apple(file) is var (before, length) && length > 0 && before + length <= track.Times[^1])
            // Where only half of the sound is stored, and decoders guess the other half, they are later by this much. The note leaves that out.
            (skip, music) = (before + (scale == 2 ? 481 : 0), length);
        return new((long)Math.Round(skip * scale), (long)Math.Round(music * scale), true);
    }

    /// <summary>
    /// Apple's apps write a note instead, in words: what comes before the music, what comes after it, and how long it is,
    /// each as a hexadecimal number.
    /// </summary>
    private static (long Before, long Length)? Apple(string file)
    {
        using var data = Open(file);
        for (long at = 0; Read(data, at, 16) is { Length: 16 } head;)
        {
            long size = BinaryPrimitives.ReadUInt32BigEndian(head);
            if (size == 1) size = BinaryPrimitives.ReadInt64BigEndian(head.AsSpan(8));
            if (size < 8) return null;
            if (!head.AsSpan(4).StartsWith("moov"u8)) { at += size; continue; }
            var index = Read(data, at, Math.Min(size, 1 << 28));
            var name = index.AsSpan().IndexOf("iTunSMPB"u8);
            if (name < 0) return null;
            // The text comes after the name and 16 bytes that say it is one.
            var words = Encoding.Latin1.GetString(index.AsSpan(name + 24, 45)).Split(' ', StringSplitOptions.RemoveEmptyEntries);
            return (long.Parse(words[1], NumberStyles.HexNumber), long.Parse(words[3], NumberStyles.HexNumber));
        }
        return null;
    }

    // MARK: WAV

    private static SongEnds? InWave(SafeFileHandle file)
    {
        var head = Read(file, 0, 12);
        if (!head.AsSpan().StartsWith("RIFF"u8) || !head.AsSpan(8).StartsWith("WAVE"u8)) return null;
        var frame = 0;      // bytes in each
        for (long at = 12; Read(file, at, 40) is { Length: >= 8 } part;)
        {
            long size = BinaryPrimitives.ReadUInt32LittleEndian(part.AsSpan(4));
            if (part.AsSpan().StartsWith("fmt "u8))
            {
                var kind = Number(8);
                if (kind == 0xFFFE) kind = Number(32);
                if (kind is not (1 or 3)) return default(SongEnds);     // compressed
                frame = Number(20);
            }
            else if (part.AsSpan().StartsWith("data"u8)) return frame == 0 ? default(SongEnds) : new(0, Math.Min(size, RandomAccess.GetLength(file) - at - 8) / frame, true);
            at += 8 + size + size % 2;

            int Number(int place) => BinaryPrimitives.ReadUInt16LittleEndian(part.AsSpan(place));
        }
        return default(SongEnds);
    }

    // MARK: MP3

    /// <summary>
    /// Many encoders use the first frame for a note, which begins with one of two names. In it is how many frames follow,
    /// and how much silence was added on both sides.
    /// </summary>
    private static SongEnds? InMp3(SafeFileHandle file)
    {
        // Title, artist and cover come first.
        long at = 0;
        while (Read(file, at, 10) is { Length: 10 } tag && tag.AsSpan().StartsWith("ID3"u8))
            at += 10 + ((tag[6] & 127) << 21 | (tag[7] & 127) << 14 | (tag[8] & 127) << 7 | tag[9] & 127) + ((tag[5] & 16) != 0 ? 10 : 0);
        var d = Read(file, at, 8192);
        for (var i = 0; i + 200 < d.Length; i++)
        {
            // The head of a frame of this kind of sound.
            int version = d[i + 1] >> 3 & 3, flow = d[i + 2] >> 4;
            if (d[i] != 0xFF || (d[i + 1] & 0xE6) != 0xE2 || version == 1 || flow is 0 or 15 || (d[i + 2] >> 2 & 3) == 3) continue;
            bool full = version == 3, single = d[i + 3] >> 6 == 3;
            var note = i + 4 + (full ? single ? 17 : 32 : single ? 9 : 17);
            var plain = d.AsSpan(note).StartsWith("Info"u8);
            if (!plain && !d.AsSpan(note).StartsWith("Xing"u8)) return null;
            var holds = d[note + 7];
            if ((holds & 1) == 0) return null;
            long frames = BinaryPrimitives.ReadUInt32BigEndian(d.AsSpan(note + 8));
            // The size, places to jump to and the quality are there or not. After them comes the encoder's name.
            var encoder = note + 12 + ((holds & 2) != 0 ? 4 : 0) + ((holds & 4) != 0 ? 100 : 0) + ((holds & 8) != 0 ? 4 : 0);
            int before = d[encoder + 21] << 4 | d[encoder + 22] >> 4, after = (d[encoder + 22] & 15) << 8 | d[encoder + 23];
            if (!char.IsAsciiLetter((char)d[encoder]) || before + after == 0) return null;
            var samples = full ? 1152 : 576;
            var music = frames * samples - before - after;
            if (music <= 0) return null;
            // Decoders are 529 frames late, of which Windows leaves out 528. And it takes a note called Info for sound.
            return new(before + 1 + (plain ? samples : 0), music, false);
        }
        return null;
    }
}
