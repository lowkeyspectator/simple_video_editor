using System.Diagnostics;
using SimpleVideoEditor.Mp4;
using Windows.Win32;
using Windows.Win32.Media.MediaFoundation;
using Clip = SimpleVideoEditor.Media.Tests.Exports.Clip;

namespace SimpleVideoEditor.Media.Tests;

/// <summary>
/// Exports clips with fades between them, and then each clip by itself. Mixed here, the second kind has to give every
/// frame of the first.
/// </summary>
internal static class Fades
{
    private static readonly string Folder = Directory.CreateTempSubdirectory("sve fades ").FullName;

    public static async Task All(Engine engine)
    {
        // Every clip begins with a frame of the finished video, because all lengths are whole halves of a second.
        var small = new ExportSettings { Height = 480, Fps = 30, Shape = Shape.Wide };
        Clip[] usual = [new("x264.mp4", 3.5, 5), new("count30.mp4", 10, 12), new("x264.mp4", 7, 8.5)], mixed = [new("tall.mp4", 3.5, 5), new("x264.mp4", 10, 11.5), new("rotated.mp4", 7, 8.5)];
        await Test("Crossfades", Fade.Crossfade, small, usual);
        await Test("Fades through black", Fade.Black, small, usual);
        await Test("Crossfades between places in one video", Fade.Crossfade, small, new("long.mp4", 3.5, 5.5), new("long.mp4", 4, 6), new("long.mp4", 12, 13.5));
        await Test("Crossfades between shapes", Fade.Crossfade, small, mixed);
        await Test("Crossfades between shapes that are cropped", Fade.Crossfade, small with { Fill = true }, mixed);
        await Test("Crossfades between shapes in an upright picture", Fade.Crossfade, small with { Shape = Shape.Tall }, mixed);
        await Test("Crossfades next to slow motion, at 60 fps", Fade.Crossfade, small with { Fps = 60 }, new("x264.mp4", 3.5, 5, 0.5), new("fast60.mp4", 4, 6));
        await Test("Fades through black at 24 fps", Fade.Black, small with { Fps = 24 }, usual);
        await Test("Crossfades between HDR and ordinary footage", Fade.Crossfade, small, new("x264.mp4", 3.5, 5), new("hdr.mp4", 10, 12), new("x264.mp4", 7, 8.5));
        await Test("Crossfades in full HD", Fade.Crossfade, small with { Height = 1080 }, new("big.mp4", 3.5, 5), new("big.mp4", 7, 8.5));
        Directory.Delete(Folder, true);

        Task Test(string name, Fade fade, ExportSettings settings, params Clip[] clips) => Check.Run(name, async () =>
        {
            if (clips.Any(c => c.File.StartsWith('h')) && !Mf.Has(PInvoke.MFT_CATEGORY_VIDEO_DECODER, PInvoke.MFVideoFormat_HEVC, input: true)) throw new NotHere("This PC has no HEVC decoder.");
            var reel = await Exports.Plan(engine, clips, finish: new(fade));
            var watch = Stopwatch.StartNew();
            var frames = await Export(reel, settings);
            var took = watch.Elapsed.TotalSeconds;
            var alone = new List<List<float[]>>();
            foreach (var clip in clips) alone.Add(await Export(await Exports.Plan(engine, [clip]), settings));
            Compare(reel, settings, frames, alone, took);
        });

        async Task<List<float[]>> Export(Reel reel, ExportSettings settings)
        {
            var file = Path.Combine(Folder, "made.mp4");
            await engine.ExportAsync(reel, settings, file);
            Check.Near(Movie.Read(file).Duration, reel.Duration, 0.02, "length");
            var frames = Look(file, reel.Size(settings));
            File.Delete(file);
            return frames;
        }
    }

    private static void Compare(Reel reel, ExportSettings settings, List<float[]> frames, List<List<float[]>> alone, double took)
    {
        var size = reel.Size(settings);
        double rate = reel.RateFor(settings), worst = 0;
        int single = 0, mixed = 0, wrong = 0;
        var first = "";
        Check.That(frames.Count == Math.Round(reel.Duration * rate), $"{frames.Count} frames instead of {reel.Duration * rate:0.0}");
        for (var n = 0; n < frames.Count; n++)
        {
            var layers = reel.Arrangement.Layers(n / rate, size, Place);
            if (layers is [{ Shown: 1.0 }]) single++; else mixed++;
            var off = 0.0;
            for (var field = 0; field < Across * Down; field++)
            {
                double y = 16, u = 128, v = 128;
                foreach (var (part, _, shown) in layers)
                {
                    if (Inside(field, size, Place(part)) is not { } inside) { y = double.NaN; break; }      // an edge goes through it
                    if (!inside) continue;
                    var i = (int)Math.Round(n - reel.Arrangement.Start(part) * rate);
                    var picture = alone[part][Math.Min(i, alone[part].Count - 1)];
                    y += (picture[3 * field] - y) * shown;
                    u += (picture[3 * field + 1] - u) * shown;
                    v += (picture[3 * field + 2] - v) * shown;
                }
                if (double.IsNaN(y)) continue;
                off = Math.Max(off, Math.Max(Math.Abs(frames[n][3 * field] - y), Math.Max(Math.Abs(frames[n][3 * field + 1] - u), Math.Abs(frames[n][3 * field + 2] - v))));
            }
            worst = Math.Max(worst, off);
            // One frame too early or too late makes 7 of 100 more or less of a picture, which is 15 where one is black and the other white.
            if (off <= 8) continue;
            if (wrong++ == 0) first = $"the first at {n / rate:0.000}, {off:0} of 255 off, made of {string.Join(" and ", layers.Select(l => $"{l.Shown:0.00} of clip {l.Part + 1}"))}";
        }
        Check.Note($"{reel.Duration:0.00} s of {size.Width} x {size.Height} in {took:0.00} s, {single} frames of one picture and {mixed} mixed ones, no place is more than {worst:0.0} of 255 off");
        Check.That(wrong == 0, $"{wrong} wrong frames: {first}");
        Check.That(mixed > 0, "nothing fades");

        (double X, double Y, double Width, double Height) Place(int part) => Reel.Place(reel.Pieces[part].Source, size, settings.Fill);
    }

    private const int Across = 32, Down = 18;

    /// <summary>Whether one of the fields a picture is divided into shows a clip's own picture. Null when only a part of it does.</summary>
    private static bool? Inside(int field, (int Width, int Height) size, (double X, double Y, double Width, double Height) place)
    {
        double width = size.Width / (double)Across, height = size.Height / (double)Down, left = field % Across * width, top = field / Across * height;
        bool? sideways = Between(left, left + width, place.X, place.X + place.Width, size.Width), downwards = Between(top, top + height, place.Y, place.Y + place.Height, size.Height);
        return sideways == false || downwards == false ? false : sideways == true && downwards == true ? true : null;

        // Compressing blurs an edge by a few points.
        static bool? Between(double from, double to, double start, double end, int whole) =>
            to < start - 8 || from > end + 8 ? false : (start <= 0 || from > start + 8) && (end >= whole || to < end - 8) ? true : null;
    }

    /// <summary>How bright and how coloured every field of every picture is, read in the plainest way there is.</summary>
    private static unsafe List<float[]> Look(string file, (int Width, int Height) size)
    {
        var looks = new List<float[]>();
        using var reader = Mf.Open(file);
        if (!Mf.Only(reader, Mf.Video)) throw new InvalidOperationException("no pictures");
        using var type = Mf.Type(PInvoke.MFMediaType_Video, PInvoke.MFVideoFormat_NV12);
        reader.Ptr->SetCurrentMediaType(Mf.Video, type).ThrowOnFailure();
        while (true)
        {
            using var sample = Mf.Read(reader, Mf.Video, out _, out _);
            if (sample is null) return looks;
            using var now = Mf.Current(reader, Mf.Video);
            var (stored, rows) = Mf.Pair(now, PInvoke.MF_MT_FRAME_SIZE)!.Value;
            using var pixels = new Pixels(sample, stored);
            var look = new float[3 * Across * Down];
            byte* dark = pixels.Data, hue = pixels.Data + (long)rows * pixels.Pitch;
            for (var field = 0; field < Across * Down; field++)
            {
                int left = field % Across * size.Width / Across, right = (field % Across + 1) * size.Width / Across, top = field / Across * size.Height / Down, bottom = (field / Across + 1) * size.Height / Down;
                long y = 0, u = 0, v = 0;
                for (var row = top; row < bottom; row++)
                    for (var column = left; column < right; column++) y += dark[(long)row * pixels.Pitch + column];
                for (var row = top / 2; row < bottom / 2; row++)
                    for (var column = left / 2; column < right / 2; column++) { u += hue[(long)row * pixels.Pitch + 2 * column]; v += hue[(long)row * pixels.Pitch + 2 * column + 1]; }
                float all = (right - left) * (bottom - top), half = (right / 2 - left / 2) * (bottom / 2 - top / 2);
                (look[3 * field], look[3 * field + 1], look[3 * field + 2]) = (y / all, u / half, v / half);
            }
            looks.Add(look);
        }
    }
}
