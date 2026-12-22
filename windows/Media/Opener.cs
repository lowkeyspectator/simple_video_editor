using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using SimpleVideoEditor.Mp4;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Media.MediaFoundation;

namespace SimpleVideoEditor.Media;

/// <summary>Finds out what a video file holds, and what Windows makes of its timeline.</summary>
/// <param name="cache">A folder for copies of videos that Windows can't follow.</param>
internal sealed unsafe class Opener(string cache)
{
    public MediaInfo Open(string file, Gpus gpus, CancellationToken cancel)
    {
        var name = new ClipName(file).Title;
        if (!File.Exists(file)) throw EditorException.Missing([name]);
        try
        {
            var known = Movie.Knows(file) && Movie.TryRead(file) is { } movie ? MediaInfo.From(movie) : null;
            var info = known is null ? Ask(file, name) : Follow(known, cancel);
            // Decoding some of it is the only sure sign that this PC can play it.
            try { info = Show(info, gpus.Fast, cancel); }
            catch (Exception e) when (e is not OperationCanceledException) { info = Show(info, gpus.Slow, cancel); }
            return info.HasSound && !Plays(info) ? info with { HasSound = false, Unheard = Sound(info) } : info;
        }
        catch (Exception e) when (e is not OperationCanceledException) { throw Explain(e, file); }
    }

    private static MediaInfo Show(MediaInfo info, Gpu gpu, CancellationToken cancel)
    {
        using var pictures = new PictureReader(info, gpu);
        var first = pictures.At(0, cancel: cancel) ?? throw EditorException.NoVideo(new ClipName(info.File).Title);
        return info with { Hdr = first.Format.Colours.Hdr };
    }

    private static bool Plays(MediaInfo info)
    {
        try { using var sound = Sounds.Open(info); return true; }
        catch (Exception) { return false; }
    }

    /// <summary>What people call the kind of sound that this PC has no decoder for.</summary>
    private static string Sound(MediaInfo info)
    {
        using var reader = Mf.Open(info.Playable);
        using var type = Mf.Native(reader, Mf.Sound);
        var kind = type is null ? default : Mf.Kind(type);
        var codec = info.Movie?.Sound?.Codec ?? "";
        if (codec == "ac-3" || kind == PInvoke.MFAudioFormat_Dolby_AC3) return "Dolby Digital";
        if (codec == "ec-3" || kind == PInvoke.MFAudioFormat_Dolby_DDPlus) return "Dolby Digital Plus";
        return codec.StartsWith("dts", StringComparison.Ordinal) || kind == PInvoke.MFAudioFormat_DTS ? "DTS" : "its kind of sound";
    }

    // MARK: Files with an index

    /// <summary>Compares the times in the file's index with the ones Windows gives.</summary>
    private MediaInfo Follow(MediaInfo info, CancellationToken cancel)
    {
        var movie = info.Movie!;
        info = Measure(info, movie);
        if (movie.Video!.Timeline.Length == 1 && movie.Sound is null or { Timeline.Length: 1 }) return info;
        // Windows garbles videos that are put together from several parts of a file. A plain copy plays right everywhere.
        var copy = CopyOf(info);
        try
        {
            if (File.Exists(copy)) File.SetLastAccessTimeUtc(copy, DateTime.UtcNow);
            else Copy(info, copy, cancel);
            return Measure(info with { Playable = copy }, Movie.Read(copy));
        }
        catch (Exception e) when (e is not OperationCanceledException) { return info; }
    }

    /// <summary>Fills in how far Windows' own times are off. The pictures' lead is measured the way they will be read.</summary>
    public static MediaInfo Measure(MediaInfo info, Movie movie)
    {
        var video = movie.Video!;
        double? found = null;
        if (FrontStream.Helps(info.Playable))
            try { found = Lead(info.Playable, Mf.Video, video, reindexed: true); }
            catch (Exception e) when (e is not OperationCanceledException) { }
        // A lead from one way of reading and a reader that goes the other way would be seconds off.
        var reindexed = found is not null;
        var lead = found ?? Lead(info.Playable, Mf.Video, video) ?? 0;
        // Sound is always read from the file itself, so its lead is only a stand-in for the pictures when both were measured that way.
        var sound = movie.Sound is { } heard ? Lead(info.Playable, Mf.Sound, heard) ?? (reindexed ? 0 : lead) : lead;
        return info with { Lead = lead, SoundLead = sound, Reindexed = reindexed };
    }

    /// <summary>How much later than its index says Windows plays a track.</summary>
    private static double? Lead(string file, uint stream, Track track, bool reindexed = false)
    {
        // Some versions of Windows move whatever comes before the beginning to zero, so what comes later tells best.
        var times = Compare(file, stream, track, 16, reindexed);
        var sure = times.Where(t => t.Own > Past).ToList();
        if (sure.Count == 0)
        {
            // So much comes before the beginning that nobody wants to wait for the rest.
            if (times.Count < 2) return null;
            if (times[^1].Windows - times[0].Windows < (times[^1].Own - times[0].Own) / 2) return 0;
            sure = times;
        }
        var off = sure.Select(t => t.Windows - t.Own).Order().ToList();
        return off[off.Count / 2];
    }

    /// <summary>Seconds after the beginning from which times can be trusted.</summary>
    private const double Past = 0.05;
    /// <summary>How many packets to look at. That is a few seconds of a video.</summary>
    private const int Enough = 400;

    /// <summary>When the first packets play, according to Windows and according to the file's index.</summary>
    /// <param name="count">How many to look at after the beginning.</param>
    /// <param name="reindexed">Read the pictures through another index. The sound is never read that way.</param>
    internal static List<(double Windows, double Own)> Compare(string file, uint stream, Track track, int count, bool reindexed = false)
    {
        var times = new List<(double, double)>();
        if (track.Timeline.Length == 0) return times;
        var start = track.Timeline[0];
        using var reader = Mf.Open(file, reindexed: reindexed && stream == Mf.Video);
        if (!Mf.Only(reader, stream)) return times;
        // Uncompressed sound comes in other portions than the index lists, so only their size tells how long each one is.
        using var type = track.Loose ? Mf.Native(reader, stream) : null;
        double flow = type is null ? 0 : Mf.Number(type, PInvoke.MF_MT_AUDIO_AVG_BYTES_PER_SECOND) ?? 0, before = 0;
        if (track.Loose && flow == 0) return times;
        for (var i = 0; (track.Loose || i < track.Count) && i < Enough && count > 0; i++)
        {
            using var packet = Mf.Read(reader, stream, out var ticks, out _);
            if (packet is null) break;
            var own = start.At + (track.ShownAt(track.Loose ? 0 : i) - start.Media) / (double)track.Timescale + before;
            times.Add((ticks / 1e7, own));
            if (own > Past) count--;
            if (!track.Loose) continue;
            packet.Ptr->GetTotalLength(out var bytes);
            before += bytes / flow;
        }
        return times;
    }

    private string CopyOf(MediaInfo info)
    {
        var id = $"{info.File}|{info.Bytes}|{File.GetLastWriteTimeUtc(info.File).Ticks}";
        return Path.Combine(cache, Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(id)))[..24] + ".mp4");
    }

    /// <summary>Copies a video so that it has the same pictures and sounds at the same times, but in one plain run.</summary>
    private void Copy(MediaInfo info, string copy, CancellationToken cancel)
    {
        Directory.CreateDirectory(cache);
        using var scraps = new Scraps();
        Cut[] all = [new(info.File, 0, info.Duration)];
        string rough = copy + ".rough", part = copy + ".part";
        try
        {
            // The first one hides pictures at each cut, which makes players flicker. But it can be read, unlike the
            // original, so it can provide the pictures for a better one.
            Splicer.Join(all, rough, null, cancel);
            var readable = Measure(info with { Playable = rough }, Movie.Read(rough));
            Splicer.Join(all, part, null, cancel, new Remaker(_ => readable, scraps.Folder).Make);
            File.Move(part, copy, overwrite: true);
        }
        finally { File.Delete(rough); File.Delete(part); }
    }

    /// <summary>Deletes copies that nobody has needed for a while.</summary>
    public void Clean()
    {
        try
        {
            if (!Directory.Exists(cache)) return;
            long kept = 0;
            foreach (var copy in new DirectoryInfo(cache).EnumerateFiles().OrderByDescending(f => f.LastAccessTimeUtc))
            {
                kept += copy.Length;
                if (kept < 20_000_000_000 && copy.LastAccessTimeUtc > DateTime.UtcNow.AddDays(-7) && copy.Extension == ".mp4") continue;
                try { copy.Delete(); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    // MARK: Other kinds of files

    /// <summary>Everything Windows can tell about a file whose index we can't read.</summary>
    private static MediaInfo Ask(string file, string name)
    {
        using var reader = Mf.Open(file);
        using var type = Mf.Native(reader, Mf.Video) ?? throw EditorException.NoVideo(name);
        using var sound = Mf.Native(reader, Mf.Sound);
        var (width, height) = Mf.Pair(type, PInvoke.MF_MT_FRAME_SIZE) ?? throw EditorException.NoVideo(name);
        if (Mf.Shown(type) is { } shown) (width, height) = (shown.Width, shown.Height);
        if (Mf.Pair(type, PInvoke.MF_MT_PIXEL_ASPECT_RATIO) is ( > 0, > 0) and var (x, y)) width = (int)Math.Round(width * (double)x / y);
        if ((Mf.Number(type, PInvoke.MF_MT_VIDEO_ROTATION) ?? 0) % 180 != 0) (width, height) = (height, width);

        // A second or two of pictures tell the frame rate better than the header does, and when the first one is shown.
        Mf.Only(reader, Mf.Video);
        var times = new List<double>();
        while (times.Count < 60)
        {
            using var picture = Mf.Read(reader, Mf.Video, out var ticks, out _);
            if (picture is null) break;
            times.Add(ticks / 1e7);
        }
        if (times.Count == 0) throw EditorException.NoVideo(name);
        times.Sort();
        var rate = times.Count > 8 && times[^1] > times[0] ? (times.Count - 1) / (times[^1] - times[0])
            : Mf.Pair(type, PInvoke.MF_MT_FRAME_RATE) is ( > 0, > 0) and var (n, d) ? n / (double)d : 30;
        rate = Usual(rate);
        var duration = End(reader, Mf.Duration(reader) ?? 0, 1 / rate) - times[0];
        return new()
        {
            File = file, Bytes = new FileInfo(file).Length, Duration = duration, Width = width, Height = height, HasSound = sound is not null,
            Frames = new(rate, duration), Lead = times[0], SoundLead = times[0],
        };
    }

    /// <summary>Times in some files are rounded to a thousandth of a second, so what is measured is a little off.</summary>
    private static double Usual(double rate)
    {
        foreach (var usual in new[] { 24000 / 1001.0, 24, 25, 30000 / 1001.0, 30, 48, 50, 60000 / 1001.0, 60, 120000 / 1001.0, 120 })
            if (Math.Abs(rate - usual) < usual * 0.0006) return usual;
        return rate;
    }

    /// <summary>When the last picture ends. The file's own length includes sound that may go on for longer.</summary>
    private static double End(IMFSourceReader* reader, double said, double each)
    {
        long last = 0;
        try
        {
            if (said > 3) Mf.Seek(reader, Mf.Ticks(said - 2));
            while (true)
            {
                using var picture = Mf.Read(reader, Mf.Video, out var ticks, out _);
                if (picture is null) break;
                last = Math.Max(last, ticks);
            }
        }
        catch (COMException) { }
        return last > 0 ? last / 1e7 + each : said;
    }

    // MARK: What stands in the way

    /// <summary>Says in plain words why a video can't be opened.</summary>
    private static EditorException Explain(Exception problem, string file)
    {
        var name = new ClipName(file).Title;
        if (Lacking(file) is { } codec) return new MissingCodecException(name, codec.Name, codec.Store);
        if (problem is IOException or UnauthorizedAccessException) return new($"“{name}” can't be read. {problem.Message}", problem);
        // The file's own index often tells what is wrong with it, for example that its end is missing.
        try { if (Movie.Knows(file)) Movie.Read(file); }
        catch (InvalidDataException e) { return new($"“{name}” can't be opened. {e.Message}", e); }
        catch (Exception) { }
        return problem as EditorException ?? new(EditorException.NoVideo(name).Message, problem);
    }

    /// <summary>The add-on this video needs, if Windows has no decoder for it.</summary>
    private static (string Name, string Store)? Lacking(string file)
    {
        try
        {
            using var reader = Mf.Open(file);
            using var type = Mf.Native(reader, Mf.Video);
            if (type is null) return null;
            var kind = Mf.Kind(type);
            if (Mf.Has(PInvoke.MFT_CATEGORY_VIDEO_DECODER, kind, input: true)) return null;
            if (kind == PInvoke.MFVideoFormat_HEVC || kind == PInvoke.MFVideoFormat_HEVC_ES || kind == PInvoke.MFVideoFormat_H265) return ("HEVC", "https://apps.microsoft.com/detail/9nmzlz57r3t7");
            if (kind == PInvoke.MFVideoFormat_AV1) return ("AV1", "https://apps.microsoft.com/detail/9mvzqvxjbq9v");
            if (kind == PInvoke.MFVideoFormat_VP90 || kind == PInvoke.MFVideoFormat_VP80) return ("VP9", "https://apps.microsoft.com/detail/9n4d0msmp0pt");
            if (kind == PInvoke.MFVideoFormat_MPEG2) return ("MPEG-2", "https://apps.microsoft.com/detail/9n95q1zzpmh4");
            return null;
        }
        catch (Exception) { return null; }
    }
}
