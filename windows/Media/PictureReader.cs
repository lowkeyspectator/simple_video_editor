using System.Drawing;
using Windows.Win32;
using Windows.Win32.Media.MediaFoundation;

namespace SimpleVideoEditor.Media;

/// <summary>How a video's decoded pictures are stored.</summary>
/// <param name="Width">Of what is stored, padding included. So is Height.</param>
/// <param name="Shown">The part of it that is meant to be seen.</param>
/// <param name="Deep">Ten bits for each number instead of eight.</param>
internal sealed record Format(int Width, int Height, Rectangle Shown, bool Deep, Colours Colours)
{
    /// <summary>Bytes in a row.</summary>
    public int Row => Width * (Deep ? 2 : 1);

    /// <summary>Where the visible part of the brightness (0) or the colour (1) begins, in bytes from the start.</summary>
    public long Offset(int part, int pitch) => part == 0 ? (long)Shown.Y * pitch + Shown.X * (Deep ? 2 : 1)
        : (long)(Height + Shown.Y / 2) * pitch + Shown.X / 2 * (Deep ? 4 : 2);
}

/// <summary>A decoded picture. Windows only has room for a few, so let go of each one soon.</summary>
/// <param name="Time">When it appears, in the video's own time.</param>
internal sealed class Decoded(Com<IMFSample> sample, double time, Format format) : IDisposable
{
    public Com<IMFSample> Sample => sample;
    public double Time => time;
    public Format Format => format;
    public void Dispose() => sample.Dispose();
}

/// <summary>Finds and decodes the pictures of one video.</summary>
internal sealed unsafe class PictureReader : IDisposable
{
    /// <summary>Decoding on is quicker than starting afresh when the wanted picture is this close, in seconds.</summary>
    private const double Near = 1.5;

    /// <summary>Whether to start afresh to get to a later picture. That is no help without a key picture on the way.</summary>
    private bool Far(double from, double to) => to > from + Near && (video.Movie is null || video.Frames.Key((from + to) / 2, (to - from) / 2) is not null);

    private readonly MediaInfo video;
    private readonly Com<IMFDXGIDeviceManager>? chip;       // decodes them, unless it is null
    private Com<IMFSourceReader> reader;
    private readonly double slack;
    /// <summary>Clockwise, in degrees, to make its pictures upright.</summary>
    public int Turn { get; }
    private Format format;
    private Decoded? now, next;
    private double since;               // the current picture is the right one from here on
    private double? latest;             // when the one that Windows gave last appears
    private bool ended;
    private readonly (int Count, double From, double Until) hidden;

    // What the graphics chip has to do with this, and who knows if it gets it right.
    private readonly Kind? kind;
    private readonly Judge? judge;
    private readonly Func<Com<IMFSample>, Com<IMFSample>>? spoil;

    /// <param name="plain">Leave the decoding to the processor, even if the graphics chip offers it.</param>
    /// <param name="sure">Find out first whether the graphics chip gets this kind of video right. Otherwise it may, until somebody finds out that it doesn't. If it can't even draw, this fails.</param>
    public PictureReader(MediaInfo video, Gpu gpu, bool plain = false, bool sure = false)
    {
        this.video = video;
        // Times are rounded here and there. That must never show the picture before the one that was meant.
        slack = Math.Min(0.25 / video.Frames.Rate, 0.002);
        chip = plain ? null : gpu.Manager;
        reader = Start(chip);
        format = Look();
        using var stored = Mf.Native(reader, Mf.Video);
        if (gpu.Judge is not null)
        {
            judge = gpu.Judge;
            // Even if the processor decodes it, the chip still draws it.
            var known = chip is null ? default : new Kind(stored is null ? default : Mf.Kind(stored), format.Deep, format.Width, format.Height);
            var fine = sure ? judge.Sure(video, known) : judge.Trusts(known);
            if (sure && !judge.Draws)
            {
                reader.Dispose();
                throw new InvalidOperationException("The graphics chip doesn't draw what it should.");
            }
            if (fine) kind = known;
            else if (chip is not null)
            {
                reader.Dispose();
                chip = null;
                reader = Start(chip);
                format = Look();
            }
        }
        spoil = chip is null ? null : gpu.Spoil?.Invoke();
        Turn = video.Movie?.Video?.Rotation ?? (int)(stored is null ? 0 : Mf.Number(stored, PInvoke.MF_MT_VIDEO_ROTATION) ?? 0);
        hidden = Hidden(video);
    }

    /// <summary>The graphics chip decodes this, and somebody found out that it gets such videos wrong. Another reader won't use it any more.</summary>
    public bool Wrong => kind is { } known && !judge!.Trusts(known);

    /// <summary>Has somebody find out in the background whether the graphics chip gets this right. Null when it isn't used, or not to be relied on.</summary>
    public Task? Ask() => kind is { } known ? judge!.Ask(video, known) : null;

    /// <summary>
    /// Windows' own decoders come first, with the graphics chip or without. The one that the chip's maker may have
    /// brought along is for what they can't read.
    /// </summary>
    private Com<IMFSourceReader> Start(Com<IMFDXGIDeviceManager>? chip) =>
        Open(video.Playable, chip) ?? Open(video.Playable, chip, convert: true) ?? (chip is null ? null : Open(video.Playable, chip, convert: true, makers: true))
        ?? throw EditorException.NoVideo(new ClipName(video.File).Title);

    /// <summary>
    /// Phones trim a video by saying that it begins later, and leave what comes before in the file. How many of those
    /// pictures have to be decoded to get to the beginning, when the first of them would be shown, and the first moment
    /// that can do without them.
    /// </summary>
    private static (int, double, double) Hidden(MediaInfo video)
    {
        if (video.Playable != video.File || video.Movie?.Video is not { Timeline: [var start, ..] } track || track.ShownAt(0) >= start.Media) return default;
        long from = 0, until = long.MaxValue;
        foreach (var key in Enumerable.Range(0, track.Count).Where(track.IsKey).Select(track.ShownAt))
        {
            if (key > start.Media) { until = key; break; }
            from = key;
        }
        return (Enumerable.Range(0, track.Count).Count(i => track.ShownAt(i) >= from && track.ShownAt(i) < start.Media), Time(from), Time(until));

        double Time(long media) => (media - start.Media) / (double)track.Timescale;
    }

    private static Com<IMFSourceReader>? Open(string file, Com<IMFDXGIDeviceManager>? chip, bool convert = false, bool makers = false)
    {
        var reader = Mf.Open(file, chip, convert, makers, pictures: true);
        if (Mf.Only(reader, Mf.Video))
            // Only videos with ten bits offer the first.
            foreach (var kind in Shallow(reader, file) ? new[] { PInvoke.MFVideoFormat_NV12 } : [PInvoke.MFVideoFormat_P010, PInvoke.MFVideoFormat_NV12])
            {
                using var type = Mf.Type(PInvoke.MFMediaType_Video, kind);
                if (reader.Ptr->SetCurrentMediaType(Mf.Video, type).Succeeded) return reader;
            }
        reader.Dispose();
        return null;
    }

    /// <summary>
    /// Windows' decoder for VP9 offers ten bits for every video, and then waits forever when there are only eight.
    /// The first byte of a compressed picture tells.
    /// </summary>
    private static bool Shallow(Com<IMFSourceReader> reader, string file)
    {
        using var stored = Mf.Native(reader, Mf.Video);
        if (stored is null || Mf.Kind(stored) != PInvoke.MFVideoFormat_VP90) return false;
        using var other = Mf.Open(file);
        if (!Mf.Only(other, Mf.Video)) return false;
        using var picture = Mf.Read(other, Mf.Video, out _, out _);
        if (picture is null) return false;
        using var bytes = new Pixels(picture, 0);
        return (*bytes.Data & 0x10) == 0;
    }

    private Format Look()
    {
        using var type = Mf.Current(reader, Mf.Video);
        using var stored = Mf.Native(reader, Mf.Video);
        var (width, height) = Mf.Pair(type, PInvoke.MF_MT_FRAME_SIZE) ?? (0, 0);
        var shown = new Rectangle(0, 0, width, height);
        if (Mf.Shown(type) is { } part) shown.Intersect(part);
        var colours = new Colours((MFVideoTransferMatrix)Tag(PInvoke.MF_MT_YUV_MATRIX), (MFVideoTransferFunction)Tag(PInvoke.MF_MT_TRANSFER_FUNCTION),
            (MFVideoPrimaries)Tag(PInvoke.MF_MT_VIDEO_PRIMARIES), (MFNominalRange)Tag(PInvoke.MF_MT_VIDEO_NOMINAL_RANGE));
        return new(width, height, shown, Mf.Kind(type) == PInvoke.MFVideoFormat_P010, colours);

        uint Tag(Guid key) => Mf.Number(type, key) is { } said and not 0 ? said : stored is null ? 0 : Mf.Number(stored, key) ?? 0;
    }

    /// <summary>The picture on screen at a time: the last one that has appeared by then. It stays valid until the next call.</summary>
    /// <param name="early">Take the first one that is no earlier than this many seconds before. Saves decoding the ones after it.</param>
    /// <param name="passing">Gets every picture that is decoded on the way there. Each stays valid until the next one.</param>
    public Decoded? At(double time, double early = 0, CancellationToken cancel = default, Action<Decoded>? passing = null)
    {
        var until = time + slack;
        if (now is null || until < since || !ended && Far((next ?? now).Time, until)) Jump(time, cancel);
        while (true)
        {
            cancel.ThrowIfCancellationRequested();
            if (now is not null && early > 0 && now.Time >= time - early) return now;
            next ??= Read();
            if (next is null || now is not null && next.Time > until) return now;
            // Before the first picture appears, it stands in for what is missing.
            since = now is null ? Math.Min(time, next.Time) : next.Time;
            now?.Dispose();
            (now, next) = (next, null);
            passing?.Invoke(now);
        }
    }

    // MARK: For playing, where nothing may keep the picture that is due waiting

    public Decoded? Now => now;
    /// <summary>The one after it, if it was decoded already.</summary>
    public Decoded? Next => next;
    /// <summary>From when on Follow moves on to that one.</summary>
    public double Due => (next?.Time ?? double.MaxValue) - slack;

    /// <summary>Moves on to the picture that was decoded ahead, if its time has come. Otherwise the current one stays.</summary>
    public Decoded? Follow(double time)
    {
        if (next is null || next.Time > time + slack) return now;
        since = next.Time;
        now?.Dispose();
        (now, next) = (next, null);
        return now;
    }

    /// <summary>Decodes the picture after the current one, for Follow. False at the end.</summary>
    public bool Ahead() => (next ??= Read()) is not null;

    /// <summary>
    /// Windows decodes ahead. When that has just brought it to the end of the file and it has to go somewhere else, it
    /// sometimes waits forever for the last pictures, although it has thrown them away itself. That happened with 19 to 28
    /// of them left, so 100 leaves some room. Once the end was reached, it never happened.
    /// </summary>
    private bool Risky => !ended && latest is { } time && video.Frames.Count - video.Frames.Index(time) <= 100;

    private void Jump(double time, CancellationToken cancel)
    {
        foreach (var back in new[] { 0, 1, 5, 25, double.PositiveInfinity })
        {
            cancel.ThrowIfCancellationRequested();
            now?.Dispose();
            next?.Dispose();
            now = null;
            if (Risky)
            {
                var old = reader;
                reader = Start(chip);
                old.Dispose();
                format = Look();
            }
            ended = false;
            var target = Math.Max(0, time - back);
            Mf.Seek(reader, Mf.Ticks(target + video.Lead + slack / 2));
            next = Read();
            // Some versions of Windows claim that everything from before the beginning is shown right at the beginning.
            if (target < hidden.Until && next?.Time > hidden.From / 2)
                for (var i = 0; i < hidden.Count && next is not null; i++) { next.Dispose(); next = Read(); }
            // Some pictures that claim to stand on their own don't, and decoding only gets going at the one after.
            if (next is not null && next.Time <= time + slack || back >= time) return;
        }
    }

    private Decoded? Read()
    {
        if (ended) return null;
        var sample = Mf.Read(reader, Mf.Video, out var ticks, out var changed);
        if (changed) format = Look();
        ended = sample is null;
        if (sample is null) return null;
        if (spoil is not null) sample = spoil(sample);
        var time = ticks / 1e7 - video.Lead;
        // Pictures come in the order they are shown. Now and then Windows forgets to say when that is.
        if (now is not null && time <= now.Time) time = now.Time + 1 / video.Frames.Rate;
        latest = time;
        return new(sample, time, format);
    }

    public void Dispose()
    {
        now?.Dispose();
        next?.Dispose();
        reader.Dispose();
    }
}
