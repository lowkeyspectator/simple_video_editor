using System.Drawing;
using SimpleVideoEditor.Mp4;
using Windows.Win32;
using Windows.Win32.Graphics.Direct3D11;
using Windows.Win32.Media.MediaFoundation;

namespace SimpleVideoEditor.Media;

/// <summary>Makes the pictures next to a cut again, so much alike that nobody can tell them from the copied ones around them.</summary>
/// <param name="find">What is known about a recording.</param>
/// <param name="folder">Where to put them.</param>
internal sealed unsafe class Remaker(Func<string, MediaInfo> find, string folder)
{
    /// <summary>For a test that compares.</summary>
    internal bool Between { get; init; }

    /// <summary>See <see cref="Remake"/>.</summary>
    public IReadOnlyList<string>? Make(Movie like, IReadOnlyList<Patch> patches, IProgress<double>? progress, CancellationToken cancel)
    {
        var codec = like.Video!.Codec;
        if (codec is not ("avc1" or "avc3" or "hvc1" or "hev1")) return null;
        var kind = codec.StartsWith("avc", StringComparison.Ordinal) ? PInvoke.MFVideoFormat_H264 : PInvoke.MFVideoFormat_HEVC;
        foreach (var chip in new[] { true, false })
        {
            try
            {
                using var gpu = new Gpu(software: !chip);
                if (chip ? !Encoder.OnChip(kind, gpu) : !Encoder.InSoftware(kind, like.Video!.Stored)) continue;
                return Make(kind, like, patches, gpu, progress, cancel);
            }
            catch (Exception e) when (e is not OperationCanceledException) { }
        }
        return null;
    }

    private List<string> Make(Guid kind, Movie like, IReadOnlyList<Patch> patches, Gpu gpu, IProgress<double>? progress, CancellationToken cancel)
    {
        Directory.CreateDirectory(folder);
        double done = 0, total = patches.Sum(p => p.Pictures.Count);
        var made = new List<string>();
        using var readers = new Readers(gpu);
        foreach (var patch in patches)
        {
            var file = Path.Combine(folder, $"{made.Count}.mp4");
            Encoder? encoder = null;
            try
            {
                foreach (var (source, time) in patch.Pictures)
                {
                    cancel.ThrowIfCancellationRequested();
                    var picture = readers.For(find(source)).At(time, 0, cancel) ?? throw new InvalidOperationException("A picture is missing.");
                    var format = picture.Format;
                    encoder ??= new(file, new(kind, format.Shown.Width, format.Shown.Height, (30, 1), format.Colours, format.Deep, Bits(like, format), 90, Between: Between), gpu.Manager);
                    using var blank = encoder.Blank(cancel);
                    if (!Copy(picture, blank, gpu)) throw new InvalidOperationException("Only one of the pictures is on the graphics chip.");
                    encoder.Add(blank);
                    progress?.Report(++done / total);
                }
                encoder?.Finish();
            }
            finally { encoder?.Dispose(); }
            made.Add(file);
        }
        return made;
    }

    /// <summary>For encoders that don't know how to aim for a quality: far more than the recording itself has.</summary>
    private static int Bits(Movie like, Format format) =>
        (int)Math.Clamp(like.Bytes * 8 / Math.Max(1, like.Duration) * 3, format.Shown.Width * format.Shown.Height * 6.0, 150_000_000);

    /// <summary>Exactly as it was decoded. Only the padding stays behind. False when only one of the two is on the graphics chip.</summary>
    internal static bool Copy(Decoded picture, Com<IMFSample> to, Gpu gpu)
    {
        var format = picture.Format;
        Rectangle shown = format.Shown;
        using var source = Mf.Texture(picture.Sample, out var from);
        using var target = Mf.Texture(to, out var slice);
        if (source is not null && target is not null)
        {
            var box = new D3D11_BOX { left = (uint)shown.Left, top = (uint)shown.Top, right = (uint)shown.Right, bottom = (uint)shown.Bottom, back = 1 };
            gpu.Context.Ptr->CopySubresourceRegion((ID3D11Resource*)target.Ptr, slice, 0, 0, 0, (ID3D11Resource*)source.Ptr, from, &box);
            gpu.Flush();
            return true;
        }
        if (source is not null || target is not null) return false;
        var bytes = shown.Width * (format.Deep ? 2 : 1);
        using Pixels old = new(picture.Sample, format.Row), made = new(to, bytes);
        for (var part = 0; part < 2; part++)
            Pixels.Copy(old.Data + format.Offset(part, old.Pitch), old.Pitch, made.Data + (long)part * shown.Height * made.Pitch, made.Pitch, bytes, shown.Height / (part + 1));
        return true;
    }
}
