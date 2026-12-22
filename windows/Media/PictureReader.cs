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

    private readonly MediaInfo video;
    private readonly Com<IMFSourceReader> reader;
    private readonly double slack;
    /// <summary>Clockwise, in degrees, to make its pictures upright.</summary>
    public int Turn { get; }
    private Format format;
    private Decoded? now, next;
    private double since;               // the current picture is the right one from here on
    private bool ended;

    public PictureReader(MediaInfo video, Gpu gpu)
    {
        this.video = video;
        // Times are rounded here and there. That must never show the picture before the one that was meant.
        slack = Math.Min(0.25 / video.Frames.Rate, 0.002);
        reader = Open(video.Playable, gpu, convert: false) ?? Open(video.Playable, gpu, convert: true) ?? throw EditorException.NoVideo(new ClipName(video.File).Title);
        format = Look();
        using var stored = Mf.Native(reader, Mf.Video);
        Turn = video.Movie?.Video?.Rotation ?? (int)(stored is null ? 0 : Mf.Number(stored, PInvoke.MF_MT_VIDEO_ROTATION) ?? 0);
    }

    private static Com<IMFSourceReader>? Open(string file, Gpu gpu, bool convert)
    {
        var reader = Mf.Open(file, gpu.Manager, convert);
        if (Mf.Only(reader, Mf.Video))
            // Only videos with ten bits offer the first.
            foreach (var kind in new[] { PInvoke.MFVideoFormat_P010, PInvoke.MFVideoFormat_NV12 })
            {
                using var type = Mf.Type(PInvoke.MFMediaType_Video, kind);
                if (reader.Ptr->SetCurrentMediaType(Mf.Video, type).Succeeded) return reader;
            }
        reader.Dispose();
        return null;
    }

    private Format Look()
    {
        using var type = Mf.Current(reader, Mf.Video);
        using var stored = Mf.Native(reader, Mf.Video);
        var (width, height) = Mf.Pair(type, PInvoke.MF_MT_FRAME_SIZE) ?? (0, 0);
        var shown = new Rectangle(0, 0, width, height);
        MFVideoArea area;
        if (((IMFAttributes*)type.Ptr)->GetBlob(PInvoke.MF_MT_MINIMUM_DISPLAY_APERTURE, new Span<byte>(&area, sizeof(MFVideoArea))).Succeeded)
            shown.Intersect(new(area.OffsetX.value, area.OffsetY.value, area.Area.cx, area.Area.cy));
        var colours = new Colours((MFVideoTransferMatrix)Tag(PInvoke.MF_MT_YUV_MATRIX), (MFVideoTransferFunction)Tag(PInvoke.MF_MT_TRANSFER_FUNCTION),
            (MFVideoPrimaries)Tag(PInvoke.MF_MT_VIDEO_PRIMARIES), (MFNominalRange)Tag(PInvoke.MF_MT_VIDEO_NOMINAL_RANGE));
        return new(width, height, shown, Mf.Kind(type) == PInvoke.MFVideoFormat_P010, colours);

        uint Tag(Guid key) => Mf.Number(type, key) is { } said and not 0 ? said : stored is null ? 0 : Mf.Number(stored, key) ?? 0;
    }

    /// <summary>The picture on screen at a time: the last one that has appeared by then. It stays valid until the next call.</summary>
    /// <param name="early">Take the first one that is no earlier than this many seconds before. Saves decoding the ones after it.</param>
    public Decoded? At(double time, double early = 0, CancellationToken cancel = default)
    {
        var until = time + slack;
        if (now is null || until < since || !ended && until > (next ?? now).Time + Near) Jump(time, cancel);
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
        }
    }

    private void Jump(double time, CancellationToken cancel)
    {
        foreach (var back in new[] { 0, 1, 5, 25, double.PositiveInfinity })
        {
            cancel.ThrowIfCancellationRequested();
            now?.Dispose();
            next?.Dispose();
            now = null;
            ended = false;
            Mf.Seek(reader, Mf.Ticks(Math.Max(0, time - back) + video.Lead + slack / 2));
            next = Read();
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
        return sample is null ? null : new(sample, ticks / 1e7 - video.Lead, format);
    }

    public void Dispose()
    {
        now?.Dispose();
        next?.Dispose();
        reader.Dispose();
    }
}
