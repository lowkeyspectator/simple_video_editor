using System.Diagnostics;
using SimpleVideoEditor.Mp4;
using Windows.Win32;

namespace SimpleVideoEditor.Media.Tests;

/// <summary>Prints what Windows' encoders and its MP4 writer make of our pictures and sound.</summary>
internal static class WriterFacts
{
    private static readonly string Folder = Directory.CreateTempSubdirectory("sve-writer-").FullName;

    public static async Task All()
    {
        await Check.Run("Facts about writing H.264", () => Make("small.mp4", "x264.mp4", PInvoke.MFVideoFormat_H264, 640, 360, 150, 3_000_000, sound: true, details: true));
        await Check.Run("Facts about writing full HD", () => Make("hd.mp4", "big.mp4", PInvoke.MFVideoFormat_H264, 1920, 1080, 120, 18_000_000, (60, 1)));
        await Check.Run("Facts about writing HEVC", () => Make("hevc.mp4", "x264.mp4", PInvoke.MFVideoFormat_HEVC, 640, 360, 150, 2_000_000, sound: true, details: true));
        await Check.Run("Facts about writing HEVC in full HD", () => Make("hevc-hd.mp4", "big.mp4", PInvoke.MFVideoFormat_HEVC, 1920, 1080, 60, 12_000_000, (60, 1)));
        // What the pictures next to a cut in 4K footage are asked for.
        await Check.Run("Facts about writing 4K", () => Make("uhd.mp4", "big.mp4", PInvoke.MFVideoFormat_H264, 3840, 2160, 12, 150_000_000, quality: Patch.Quality));
        await Check.Run("Facts about writing HEVC in 4K", () => Make("hevc-uhd.mp4", "big.mp4", PInvoke.MFVideoFormat_HEVC, 3840, 2160, 12, 150_000_000, quality: Patch.Quality));
        foreach (var name in new[] { "x264.mp4", "big.mp4", "hevc.mp4", "hdr.mp4" }) await Check.Run($"Facts about making pictures of {name} again", () => Again(name));
        await Check.Run("Makes pictures again without letting them get far too big", Modest);
        Directory.Delete(Folder, true);
    }

    private static void Make(string name, string from, Guid kind, int width, int height, int count, int bits, (int, int)? timing = null, bool sound = false, bool details = false, int? quality = null)
    {
        if (!Mf.Has(PInvoke.MFT_CATEGORY_VIDEO_ENCODER, kind, input: false)) throw new NotHere("This PC has no encoder for it.");
        using var gpu = new Gpu();
        var video = Films.Open(Films.At(from));
        var file = Path.Combine(Folder, name);
        var rate = timing ?? (30, 1);
        var watch = Stopwatch.StartNew();
        double drawing = 0, waiting = 0, encoding = 0, decoding = 0;
        using (var encoder = new Encoder(file, new(kind, width, height, rate, Colours.Usual, false, bits, quality, sound), null))
        {
            var ready = watch.Elapsed.TotalSeconds;
            using var painter = new Painter(gpu);
            using var canvas = new Canvas(gpu, width, height, whole: false);
            using var pictures = new PictureReader(video, gpu);
            using var ears = sound ? new SoundReader(video.Playable, video.SoundLead) : null;
            ears?.Seek(0);
            using var sounds = new SoundEncoder();
            using var packets = ears is null ? null : sounds.Pack(Heard(ears)).GetEnumerator();
            for (var i = 0; i < count; i++)
            {
                var from1 = watch.Elapsed.TotalSeconds;
                var picture = pictures.At(i * (double)rate.Item2 / rate.Item1)!;
                var from2 = watch.Elapsed.TotalSeconds;
                painter.Paint(picture, pictures.Turn, Reel.Place(video, (width, height), false), canvas);
                var from3 = watch.Elapsed.TotalSeconds;
                using var blank = encoder.Blank(default);
                var from4 = watch.Elapsed.TotalSeconds;
                canvas.Read(blank);
                var from5 = watch.Elapsed.TotalSeconds;
                encoder.Add(blank);
                encoding += watch.Elapsed.TotalSeconds - from5;
                decoding += from2 - from1;
                waiting += from4 - from3;
                drawing += from3 - from2 + from5 - from4;
                // Always a little ahead of the pictures, or Windows waits with writing them, and soon has no empty one left.
                while (packets is not null && encoder.SoundTime < encoder.Time + 0.5 && packets.MoveNext()) encoder.Add(packets.Current);
            }
            var fed = watch.Elapsed.TotalSeconds;
            encoder.Finish();
            Check.Note($"{count} pictures of {width}x{height} at {count / (watch.Elapsed.TotalSeconds - ready):0} fps: ready after {ready:0.00} s, decoding {decoding:0.00}, drawing {drawing:0.00}, waiting {waiting:0.00}, handing in {encoding:0.00}, finishing {watch.Elapsed.TotalSeconds - fed:0.00}");
        }
        var bytes = new FileInfo(file).Length;
        Check.Note($"{bytes / 1000} kB, {bytes * 8 / (count * (double)rate.Item2 / rate.Item1) / 1e6:0.00} Mbit/s, {bits / 1e6:0.0} asked for");
        if (details) Boxes.Print(file);
        var made = Films.Open(file);
        Check.Note($"length {made.Duration:0.0000}, {made.Frames.Count} pictures, {made.Movie?.Video?.KeyTimes().Length} key, first at {made.Frames.At(0):0.0000}, second {made.Frames.At(1):0.0000}, lead {made.Lead:0.0000} {made.SoundLead:0.0000}, playable {made.Playable == file}");
        using var reader = new PictureReader(made, gpu);
        using var brush = new Painter(gpu);
        using var small = new Canvas(gpu, 320, (int)Math.Round(320.0 * height / width), whole: true);
        var numbers = new List<int>();
        for (var i = 0; i < made.Frames.Count; i++)
        {
            brush.Paint(reader.At(made.Frames.At(i))!, reader.Turn, (0, 0, small.Width, small.Height), small);
            var pixels = new byte[small.Width * small.Height * 4];
            small.Read(pixels, small.Width * 4);
            numbers.Add(Films.Number(new(small.Width, small.Height, pixels)));
        }
        Check.Note("numbers " + Facts.Ranges(numbers));
        if (!sound) return;
        using var heard = new SoundReader(made.Playable, 0);
        heard.Seek(0);
        var blocks = new List<(double, float[])>();
        while (heard.Read() is var (when, some)) blocks.Add((when, some.ToArray()));
        Check.Note($"sound in Windows' own time: starts {blocks[0].Item1:0.0000}, beeps {string.Join(" ", Seen.Listen(blocks, heard.Rate, heard.Channels).Select(b => $"{b.At:0.0000}"))}");
    }

    /// <summary>The sound of a video, without anything before its beginning.</summary>
    private static IEnumerable<ReadOnlyMemory<float>> Heard(SoundReader ears)
    {
        while (ears.Read() is var (at, samples))
        {
            var skip = Math.Max(0, (int)Math.Round(-at * ears.Rate) * 2);
            if (skip < samples.Length) yield return samples[skip..];
        }
    }

    /// <summary>To some graphics chips the usual quality may be nearly lossless. Here it is the recording that seems to have hardly any bits.</summary>
    private static void Modest()
    {
        MediaInfo lean = Films.Open(Films.At("x264.mp4")), rich = Films.Open(Films.At("big.mp4"));
        const int from = 105, count = 60;
        var patch = new Patch([.. Enumerable.Range(from, count).Select(i => (rich.File, rich.Frames.At(i)))]);
        var sizes = new List<long>();
        foreach (var known in new[] { rich, rich with { Movie = lean.Movie } })
        {
            var made = new Remaker(_ => known, Path.Combine(Folder, $"modest{sizes.Count}")).Make(known.Movie!, [patch], null, default);
            if (made is not [var file]) { Check.That(false, "nothing was made"); return; }
            sizes.Add(new FileInfo(file).Length);
            var numbers = new Seen(file).Pictures.ConvertAll(p => p.Number);
            Check.That(numbers.SequenceEqual(Enumerable.Range(from, count).Select(i => Films.NumberAt(rich, i))), "wrong pictures: " + Facts.Ranges(numbers));
        }
        Check.Note($"{sizes[0] / 1000} kB at the usual quality, {sizes[1] / 1000} kB when that is too much");
        Check.That(sizes[1] * 3 < sizes[0] * 2, "it is hardly smaller");
    }

    /// <summary>The way pictures next to a cut are made: straight from the decoder into the encoder.</summary>
    private static void Again(string name)
    {
        var hevc = name.StartsWith('h');
        if (hevc && !Mf.Has(PInvoke.MFT_CATEGORY_VIDEO_ENCODER, PInvoke.MFVideoFormat_HEVC, input: false)) throw new NotHere("This PC has no encoder for it.");
        using var gpu = new Gpu(software: true);
        var video = Films.Open(Films.At(name));
        var file = Path.Combine(Folder, $"again-{name}");
        const int from = 105, count = 90;
        var watch = Stopwatch.StartNew();
        using (var pictures = new PictureReader(video, gpu))
        {
            Encoder? encoder = null;
            for (var i = 0; i < count; i++)
            {
                var picture = pictures.At(video.Frames.At(from + i))!;
                var f = picture.Format;
                try { encoder ??= new(file, new(hevc ? PInvoke.MFVideoFormat_HEVC : PInvoke.MFVideoFormat_H264, f.Shown.Width, f.Shown.Height, (30, 1), f.Colours, f.Deep, 20_000_000, Patch.Quality), null); }
                catch (Exception e) when (f.Deep) { throw new NotHere("The encoder doesn't take ten bits per colour. " + e.Message); }
                using var blank = encoder.Blank(default);
                Check.That(Remaker.Copy(picture, blank, gpu), "the picture wasn't copied");
                encoder.Add(blank);
            }
            encoder!.Finish();
            encoder.Dispose();
        }
        var took = watch.Elapsed.TotalSeconds;
        var again = Films.Open(file);
        using var old = new PictureReader(video, gpu);
        using var made = new PictureReader(again, gpu);
        double worst = 99, sum = 0;
        for (var i = 0; i < count; i++)
        {
            var likeness = Likeness(old.At(video.Frames.At(from + i))!, made.At(again.Frames.At(i))!);
            worst = Math.Min(worst, likeness);
            sum += likeness;
        }
        var movie = Movie.Read(file).Video!;
        Check.Note($"{movie.Count} pictures ({count} wanted), {movie.KeyTimes().Length} key, {movie.Codec} {movie.Stored}, {count / took:0} fps, {new FileInfo(file).Length * 8 / 3.0 / 1e6:0.0} Mbit/s next to the recording's {video.Flow * 8 / 1e6 * 30 / video.Frames.Rate:0.0}, likeness {sum / count:0.0} dB, worst {worst:0.0} dB");
    }

    /// <summary>How alike two pictures are, in decibels. Above 45 nobody sees a difference.</summary>
    public static unsafe double Likeness(Decoded a, Decoded b)
    {
        using Pixels one = new(a.Sample, a.Format.Row), two = new(b.Sample, b.Format.Row);
        double sum = 0;
        int width = a.Format.Shown.Width, height = a.Format.Shown.Height;
        byte* p = one.Data + a.Format.Offset(0, one.Pitch), q = two.Data + b.Format.Offset(0, two.Pitch);
        for (var y = 0; y < height; y++, p += one.Pitch, q += two.Pitch)
            for (var x = 0; x < width; x++)
            {
                double d = a.Format.Deep ? (((ushort*)p)[x] - ((ushort*)q)[x]) / 256.0 : p[x] - q[x];
                sum += d * d;
            }
        return 10 * Math.Log10(255.0 * 255 / Math.Max(1e-9, sum / (width * height)));
    }
}
