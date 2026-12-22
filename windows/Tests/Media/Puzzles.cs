using System.Diagnostics;
using Windows.Win32;
using Windows.Win32.Media.MediaFoundation;

namespace SimpleVideoEditor.Media.Tests;

/// <summary>Looks closely at the things Windows does differently than expected.</summary>
internal static class Puzzles
{
    public static async Task All()
    {
        await Check.Run("Puzzle: the first pictures of a trimmed video", () => Decode("trimmed.mp4", 70));
        await Check.Run("Puzzle: AV1 pictures", () => Decode("av1.mp4", 70));
        await Check.Run("Puzzle: AV1 pictures, held for a while", () => Held("av1.mp4", 130));
        await Check.Run("Puzzle: VP9", Vp9);
    }

    private static unsafe int Number(IMFSample* sample, int width)
    {
        using var held = new Com<IMFSample>(sample);
        held.Unknown->AddRef();
        using var pixels = new Pixels(held, width);
        var n = 0;
        for (var i = 0; i < 16; i++) n = n << 1 | (pixels.Data[45L * pixels.Pitch + 640 * i / 16 + 20] > 125 ? 1 : 0);
        return n;
    }

    private static unsafe Com<IMFSourceReader> Reader(string name, Guid kind)
    {
        var reader = Mf.Open(Films.At(name));
        Mf.Only(reader, Mf.Video);
        using var type = Mf.Type(PInvoke.MFMediaType_Video, kind);
        reader.Ptr->SetCurrentMediaType(Mf.Video, type).ThrowOnFailure();
        return reader;
    }

    private static unsafe void Decode(string name, int count)
    {
        using var reader = Reader(name, PInvoke.MFVideoFormat_NV12);
        var words = new List<string>();
        for (var i = 0; i < count; i++)
        {
            using var sample = Mf.Read(reader, Mf.Video, out var ticks, out _);
            if (sample is null) break;
            words.Add($"{ticks / 1e7:0.0000} #{Number(sample, 640)}");
        }
        Check.Note(string.Join("  ", words));
    }

    private static unsafe void Held(string name, int count)
    {
        using var reader = Reader(name, PInvoke.MFVideoFormat_NV12);
        var words = new List<string>();
        var samples = new Queue<(Com<IMFSample> Sample, int First, int Order)>();
        for (var i = 0; i < count; i++)
        {
            var sample = Mf.Read(reader, Mf.Video, out var ticks, out _);
            if (sample is null) break;
            samples.Enqueue((sample, Number(sample, 640), (int)Math.Round(ticks / 1e7 * 30)));
            if (samples.Count < 3) continue;
            var (old, first, order) = samples.Dequeue();
            var later = Number(old, 640);
            if (first != order || later != order) words.Add($"picture {order}: at once #{first}, two later #{later}");
            old.Dispose();
        }
        Check.Note($"{words.Count} odd: {string.Join("; ", words)}");
    }

    private static unsafe void Vp9()
    {
        foreach (var kind in new[] { PInvoke.MFVideoFormat_P010, PInvoke.MFVideoFormat_NV12 })
        {
            using var reader = Mf.Open(Films.At("vp9.webm"));
            Mf.Only(reader, Mf.Video);
            using var type = Mf.Type(PInvoke.MFMediaType_Video, kind);
            var result = reader.Ptr->SetCurrentMediaType(Mf.Video, type);
            Check.Note($"{(kind == PInvoke.MFVideoFormat_P010 ? "P010" : "NV12")}: 0x{result.Value:X8}");
            if (result.Failed) continue;
            var words = new List<string>();
            var watch = Stopwatch.StartNew();
            for (var i = 0; i < 40 && watch.ElapsedMilliseconds < 3000; i++)
            {
                IMFSample* sample = null;
                var read = reader.Ptr->ReadSample(Mf.Video, 0, out _, out var flags, out var ticks, &sample);
                words.Add($"0x{read.Value:X} {(MF_SOURCE_READER_FLAG)flags} {ticks / 1e7:0.000} {(sample is null ? "nothing" : "a picture")}");
                if (sample is not null) new Com<IMFSample>(sample).Dispose();
                if (read.Failed) break;
            }
            Check.Note($"after {watch.ElapsedMilliseconds} ms: {string.Join("; ", words)}");
        }
    }
}
