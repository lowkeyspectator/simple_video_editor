using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using SimpleVideoEditor.Mp4;
using Windows.Win32;
using Windows.Win32.Graphics.Dxgi.Common;
using Windows.Win32.Media.MediaFoundation;

namespace SimpleVideoEditor.Media.Tests;

/// <summary>Prints what this version of Windows makes of each test video.</summary>
internal static class Facts
{
    public static async Task All()
    {
        await Check.Run("Facts about this PC", Machine);
        foreach (var file in Films.All.Concat(Directory.EnumerateFiles(@"windows\Tests\videos\others"))) await Check.Run("Facts about " + Path.GetFileName(file), () => Film(file));
    }

    private static void Machine()
    {
        Check.Note($"{RuntimeInformation.OSDescription} {RuntimeInformation.ProcessArchitecture}, {Environment.ProcessorCount} processors, {RuntimeInformation.FrameworkDescription}");
        foreach (var software in new[] { false, true })
        {
            using var gpu = new Gpu(software);
            var formats = new[] { DXGI_FORMAT.DXGI_FORMAT_NV12, DXGI_FORMAT.DXGI_FORMAT_P010, DXGI_FORMAT.DXGI_FORMAT_R8_UNORM, DXGI_FORMAT.DXGI_FORMAT_R8G8_UNORM, DXGI_FORMAT.DXGI_FORMAT_R16_UNORM, DXGI_FORMAT.DXGI_FORMAT_R16G16_UNORM, DXGI_FORMAT.DXGI_FORMAT_B8G8R8A8_UNORM };
            Check.Note($"{(software ? "software" : "hardware")}: {gpu.Name}, video on the chip: {gpu.Manager is not null}, drawable: {string.Join(" ", formats.Where(gpu.Supports).Select(f => f.ToString()[12..]))}");
        }
        foreach (var (name, kind) in new[] { ("H264", PInvoke.MFVideoFormat_H264), ("HEVC", PInvoke.MFVideoFormat_HEVC), ("AV1", PInvoke.MFVideoFormat_AV1), ("VP90", PInvoke.MFVideoFormat_VP90), ("MPEG2", PInvoke.MFVideoFormat_MPEG2) })
            Check.Note($"{name}: decoders [{string.Join(", ", Mf.Names(PInvoke.MFT_CATEGORY_VIDEO_DECODER, kind, input: true))}], encoders [{string.Join(", ", Mf.Names(PInvoke.MFT_CATEGORY_VIDEO_ENCODER, kind, input: false))}], of them on the chip [{string.Join(", ", Mf.Names(PInvoke.MFT_CATEGORY_VIDEO_ENCODER, kind, input: false, hardware: true))}]");
    }

    private static string Letters(Guid kind)
    {
        var bytes = kind.ToByteArray();
        return bytes[3] == 0 ? BitConverter.ToUInt32(bytes).ToString() : Encoding.Latin1.GetString(bytes, 0, 4);
    }

    private static unsafe string Describe(Com<IMFMediaType>? type)
    {
        if (type is null) return "none";
        var words = new List<string> { Letters(Mf.Kind(type)) };
        foreach (var (name, key) in new[] { ("size", PInvoke.MF_MT_FRAME_SIZE), ("rate", PInvoke.MF_MT_FRAME_RATE), ("aspect", PInvoke.MF_MT_PIXEL_ASPECT_RATIO) })
            if (Mf.Pair(type, key) is var (a, b)) words.Add($"{name} {a}/{b}");
        foreach (var (name, key) in new[] { ("matrix", PInvoke.MF_MT_YUV_MATRIX), ("primaries", PInvoke.MF_MT_VIDEO_PRIMARIES), ("curve", PInvoke.MF_MT_TRANSFER_FUNCTION), ("range", PInvoke.MF_MT_VIDEO_NOMINAL_RANGE), ("turn", PInvoke.MF_MT_VIDEO_ROTATION),
            ("interlace", PInvoke.MF_MT_INTERLACE_MODE), ("stride", PInvoke.MF_MT_DEFAULT_STRIDE), ("Hz", PInvoke.MF_MT_AUDIO_SAMPLES_PER_SECOND), ("channels", PInvoke.MF_MT_AUDIO_NUM_CHANNELS), ("bits", PInvoke.MF_MT_AUDIO_BITS_PER_SAMPLE) })
            if (Mf.Number(type, key) is { } n) words.Add($"{name} {(int)n}");
        MFVideoArea area;
        if (((IMFAttributes*)type.Ptr)->GetBlob(PInvoke.MF_MT_MINIMUM_DISPLAY_APERTURE, new Span<byte>(&area, sizeof(MFVideoArea))).Succeeded) words.Add($"shown {area.OffsetX.value},{area.OffsetY.value} {area.Area.cx}x{area.Area.cy}");
        return string.Join(", ", words);
    }

    private static unsafe void Film(string file)
    {
        var movie = Movie.Knows(file) ? Movie.TryRead(file) : null;
        using (var reader = Mf.Open(file))
        {
            Check.Note($"says it lasts {Mf.Duration(reader):0.0000}, index says {movie?.Duration:0.0000}");
            using var picture = Mf.Native(reader, Mf.Video);
            using var sound = Mf.Native(reader, Mf.Sound);
            Check.Note("picture: " + Describe(picture));
            Check.Note("sound: " + Describe(sound));
        }
        if (movie is not null)
        {
            Print("pictures", Opener.Compare(file, Mf.Video, movie.Video!, 60));
            if (movie.Sound is { } heard) Print("sound", Opener.Compare(file, Mf.Sound, heard, 60));
            void Print(string what, List<(double Windows, double Own)> times) => Check.Note($"{what}, Windows' time and our own: {string.Join("  ", times.Take(9).Select(t => $"{t.Windows:0.0000} {t.Own:0.0000}"))} ... {(times.Count > 0 ? $"{times[^1].Windows:0.0000} {times[^1].Own:0.0000}" : "")}");
        }

        using var gpu = new Gpu();
        var watch = Stopwatch.StartNew();
        MediaInfo info;
        try { info = new Opener(Path.Combine(Path.GetTempPath(), "sve-facts")).Open(file, gpu, default); }
        catch (EditorException e) { Check.Note($"{e.GetType().Name}: {e.Message} {(e as MissingCodecException)?.Store}"); return; }
        Check.Note($"opened in {watch.ElapsedMilliseconds} ms: {info.Width}x{info.Height}, {info.Duration:0.0000} s, {info.Frames.Count} pictures at {info.Frames.Rate:0.000}, sound {info.HasSound}, lead {info.Lead:0.0000} {info.SoundLead:0.0000}{(info.Playable == file ? "" : ", plays a copy")}");
        watch.Restart();
        using var pictures = new PictureReader(info, gpu);
        var first = pictures.At(0)!;
        Check.Note($"first picture after {watch.ElapsedMilliseconds} ms at {first.Time:0.0000}, {first.Format}, turn {pictures.Turn}");

        // Every picture in order, first only decoded and then drawn as well.
        watch.Restart();
        var count = 0;
        for (var i = 0; i < info.Frames.Count; i++) if (pictures.At(info.Frames.At(i)) is not null) count++;
        var decoded = watch.Elapsed.TotalSeconds;
        using var painter = new Painter(gpu);
        int width = Math.Min(640, info.Width), height = (int)Math.Round(width * (double)info.Height / info.Width);
        using var canvas = new Canvas(gpu, width, height, whole: true);
        var pixels = new byte[width * height * 4];
        var numbers = new List<int>();
        watch.Restart();
        for (var i = 0; i < info.Frames.Count; i++) numbers.Add(Number(info.Frames.At(i)));
        var drawn = watch.Elapsed.TotalSeconds;
        Check.Note($"{count} pictures decoded at {count / decoded:0} fps, decoded and drawn at {count / drawn:0} fps");
        Check.Note("numbers " + Ranges(numbers));

        var chance = new Random(1);
        double slowest = 0, total = 0;
        var wrong = new List<string>();
        for (var i = 0; i < 40; i++)
        {
            var n = chance.Next(info.Frames.Count);
            watch.Restart();
            var seen = Number(info.Frames.At(n) + 0.4 / info.Frames.Rate);
            slowest = Math.Max(slowest, watch.Elapsed.TotalMilliseconds);
            total += watch.Elapsed.TotalMilliseconds;
            if (seen != numbers[n]) wrong.Add($"#{seen} instead of #{numbers[n]} at {info.Frames.At(n):0.0000}");
        }
        Check.Note($"40 jumps: {total / 40:0} ms each, slowest {slowest:0} ms, {wrong.Count} wrong {string.Join(", ", wrong.Take(5))}");

        if (!info.HasSound) return;
        watch.Restart();
        using var ears = new SoundReader(info.Playable, info.SoundLead);
        ears.Seek(0);
        var blocks = new List<(double At, float[] Samples)>();
        while (ears.Read() is var (at, samples)) blocks.Add((at, samples.ToArray()));
        var took = watch.Elapsed.TotalSeconds;
        Check.Note($"sound: {ears.Rate} Hz, {ears.Channels} channels, {blocks.Count} blocks, decoded {info.Duration / took:0} times faster than it plays; starts {string.Join(" ", blocks.Take(6).Select(b => $"{b.At:0.0000}+{b.Samples.Length / ears.Channels}"))}");
        Check.Note("beeps " + string.Join(" ", Films.Beeps(blocks, ears.Rate, ears.Channels).Select(b => $"{b:0.0000}")));
        var again = new List<string>();
        foreach (var second in new[] { 0.0, 1, 3, 5.5 }.Where(s => s < info.Duration - 1))
        {
            ears.Seek(second);
            var part = new List<(double, float[])>();
            while (part.Count < 80 && ears.Read() is var (at, samples)) part.Add((at, samples.ToArray()));
            again.Add($"from {second}: starts {part[0].Item1:0.0000}, first beep {Films.Beeps(part, ears.Rate, ears.Channels).FirstOrDefault(-1):0.0000}");
        }
        Check.Note(string.Join("; ", again));

        int Number(double time)
        {
            painter.Paint(pictures.At(time)!, pictures.Turn, (0, 0, width, height), canvas);
            canvas.Read(pixels, width * 4);
            return Films.Number(new(width, height, pixels));
        }
    }

    private static string Ranges(List<int> numbers)
    {
        var words = new List<string>();
        for (int i = 0, from = 0; i < numbers.Count; i++)
            if (i + 1 == numbers.Count || numbers[i + 1] != numbers[i] + 1) { words.Add(from == i ? $"{numbers[i]}" : $"{numbers[from]}-{numbers[i]}"); from = i + 1; }
        return string.Join(" ", words.Take(40)) + (words.Count > 40 ? $" and {words.Count - 40} more" : "");
    }
}
