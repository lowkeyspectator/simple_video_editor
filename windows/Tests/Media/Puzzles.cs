using System.Diagnostics;
using Windows.Win32;
using Windows.Win32.Media.MediaFoundation;

namespace SimpleVideoEditor.Media.Tests;

/// <summary>Looks closely at the things Windows does differently than expected.</summary>
internal static class Puzzles
{
    public static async Task All()
    {
        foreach (var (name, kind) in new[] { ("NV12", PInvoke.MFVideoFormat_NV12), ("P010", PInvoke.MFVideoFormat_P010) })
            await Check.Apart($"Puzzle: VP9 as {name}", () => Vp9(kind));
    }

    private static unsafe void Vp9(Guid kind)
    {
        if (!Mf.Has(PInvoke.MFT_CATEGORY_VIDEO_DECODER, PInvoke.MFVideoFormat_VP90, input: true)) throw new NotHere("This PC has no decoder for it.");
        using var reader = Mf.Open(Films.At("vp9.webm"));
        Mf.Only(reader, Mf.Video);
        using var type = Mf.Type(PInvoke.MFMediaType_Video, kind);
        Check.Note($"taken: 0x{reader.Ptr->SetCurrentMediaType(Mf.Video, type).Value:X8}");
        var words = new List<string>();
        var watch = Stopwatch.StartNew();
        for (var i = 0; i < 40 && watch.ElapsedMilliseconds < 3000; i++)
        {
            IMFSample* sample = null;
            var read = reader.Ptr->ReadSample(Mf.Video, 0, out _, out var flags, out var ticks, &sample);
            words.Add($"0x{read.Value:X} {(MF_SOURCE_READER_FLAG)flags} {ticks / 1e7:0.000} {(sample is null ? "nothing" : "a picture")}");
            if (i == 0) Check.Note($"the first after {watch.ElapsedMilliseconds} ms");
            if (sample is not null) new Com<IMFSample>(sample).Dispose();
            if (read.Failed) break;
        }
        Check.Note($"after {watch.ElapsedMilliseconds} ms: {string.Join("; ", words)}");
    }
}
