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
    /// <summary>Hears what the graphics chip does, whenever that may have changed.</summary>
    public Action<Chip>? Uses { get; init; }

    /// <summary>See <see cref="Remake"/>.</summary>
    public IReadOnlyList<string>? Make(Movie like, IReadOnlyList<Patch> patches, IProgress<double>? progress, CancellationToken cancel)
    {
        var codec = like.Video!.Codec;
        if (codec is not ("avc1" or "avc3" or "hvc1" or "hev1")) return null;
        var kind = codec.StartsWith("avc", StringComparison.Ordinal) ? PInvoke.MFVideoFormat_H264 : PInvoke.MFVideoFormat_HEVC;
        // The processor comes last.
        foreach (var make in (Func<Gpu>[])[.. Gpu.All, () => new Gpu(software: true)])
        {
            try
            {
                using var gpu = make();
                if (gpu.Real ? !Encoder.OnChip(kind, gpu) : !Encoder.InSoftware(kind, like.Video!.Stored)) continue;
                return Make(kind, like, patches, gpu, progress, cancel);
            }
            catch (Exception e) when (e is not OperationCanceledException) { }
            finally { Uses?.Invoke(Chip.Unused); }
        }
        return null;
    }

    private List<string> Make(Guid kind, Movie like, IReadOnlyList<Patch> patches, Gpu gpu, IProgress<double>? progress, CancellationToken cancel)
    {
        Directory.CreateDirectory(folder);
        double done = 0, total = patches.Sum(p => p.Pictures.Count);
        var quality = Patch.Quality;
        var made = new List<string>();
        using var readers = new Readers(gpu);
        foreach (var patch in patches)
        {
            var file = Path.Combine(folder, $"{made.Count}.mp4");
            var usual = patch.Pictures.Select(p => p.File).Distinct().Max(f => Patch.Bits(find(f).Movie?.Video ?? like.Video!));
            Write(patch, file, usual, progress);
            // Nobody knows what the quality means to every graphics chip. To some it may be nearly lossless, and a video that
            // gets several times bigger helps nobody. The first picture always takes as much as many of the others.
            while (quality > 50 && new FileInfo(file).Length * 8 > usual * 3 * (patch.Pictures.Count + 10))
            {
                quality -= 15;
                File.Delete(file);
                Write(patch, file, usual, null);
            }
            made.Add(file);
        }
        return made;

        void Write(Patch patch, string file, double usual, IProgress<double>? told)
        {
            // For encoders that don't know how to aim for a quality: more than they would need for it.
            var bits = (int)Math.Clamp(usual * 2 * 30, 1_000_000, 150_000_000);
            Encoder? encoder = null;
            try
            {
                foreach (var (source, time) in patch.Pictures)
                {
                    cancel.ThrowIfCancellationRequested();
                    var picture = readers.For(find(source)).At(time, 0, cancel) ?? throw new InvalidOperationException("A picture is missing.");
                    var format = picture.Format;
                    if (encoder is null)
                    {
                        encoder = new(file, new(kind, format.Shown.Width, format.Shown.Height, (30, 1), format.Colours, format.Deep, bits, quality), gpu.Manager);
                        Uses?.Invoke(encoder.Use(gpu));
                    }
                    using var blank = encoder.Blank(cancel);
                    if (!Copy(picture, blank, gpu)) throw new InvalidOperationException("Only one of the pictures is on the graphics chip.");
                    encoder.Add(blank);
                    told?.Report(++done / total);
                }
                encoder?.Finish();
            }
            finally { encoder?.Dispose(); }
        }
    }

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
