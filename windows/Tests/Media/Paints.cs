using System.Diagnostics;
using Windows.Win32;
using Windows.Win32.Media.MediaFoundation;
using static Windows.Win32.Media.MediaFoundation.MFNominalRange;
using static Windows.Win32.Media.MediaFoundation.MFVideoPrimaries;
using static Windows.Win32.Media.MediaFoundation.MFVideoTransferFunction;
using static Windows.Win32.Media.MediaFoundation.MFVideoTransferMatrix;

namespace SimpleVideoEditor.Media.Tests;

/// <summary>Checks colours, and that a picture looks the same whether it goes through ordinary memory or stays on the graphics chip.</summary>
internal static class Paints
{
    private const int Side = 32;

    public static async Task All()
    {
        await Check.Run("Colours come out right", Ordinary);
        await Check.Run("HDR pictures look sensible", Bright);
        await Check.Run("HDR footage is as bright in an export as on the screen", Footage);
        await Check.Run("Fades mix two pictures", Mixes);
        await Check.Run("Pictures on the graphics chip are the same as in memory", Textures);
        await Check.Run("The faster ways to draw give the same pictures", Shortcuts);
        await Check.Run("How long drawing takes", Speed);
    }

    /// <summary>What a video stores for a colour. Everything is between 0 and 1, apart from the result.</summary>
    private static (double Y, double U, double V) Store((double R, double G, double B) c, double red, double blue, bool full, bool deep)
    {
        var y = red * c.R + (1 - red - blue) * c.G + blue * c.B;
        double u = (c.B - y) / (2 - 2 * blue), v = (c.R - y) / (2 - 2 * red), step = deep ? 4 : 1, most = deep ? 1023 : 255;
        return full ? (y * most, 128 * step + u * most, 128 * step + v * most) : ((16 + 219 * y) * step, (128 + 224 * u) * step, (128 + 224 * v) * step);
    }

    /// <summary>The same colour in the red, green and blue of a camera that can record richer ones.</summary>
    private static (double R, double G, double B) Rich((double R, double G, double B) c)
    {
        double r = Math.Pow(c.R, 2.4), g = Math.Pow(c.G, 2.4), b = Math.Pow(c.B, 2.4);
        return (Mix(0.6274, 0.3293, 0.0433), Mix(0.0691, 0.9195, 0.0114), Mix(0.0164, 0.0880, 0.8956));
        double Mix(double x, double y, double z) => Math.Pow(x * r + y * g + z * b, 1 / 2.4);
    }

    /// <summary>A decoded picture of one colour.</summary>
    private static unsafe Decoded Flat((double Y, double U, double V) color, Colours colours, bool deep)
    {
        var format = new Format(2 * Side, 2 * Side, new(0, 0, 2 * Side, 2 * Side), deep, colours);
        int dark = format.Width * format.Height, count = dark * 3 / 2;
        var bytes = (uint)(deep ? count * 2 : count);
        IMFMediaBuffer* memory;
        PInvoke.MFCreateMemoryBuffer(bytes, &memory).ThrowOnFailure();
        using var buffer = new Com<IMFMediaBuffer>(memory);
        memory->Lock(out var data, out _, out _);
        for (var i = 0; i < count; i++)
        {
            var value = (int)Math.Round(Math.Clamp(i < dark ? color.Y : i % 2 == 0 ? color.U : color.V, 0, deep ? 1023 : 255));
            if (deep) ((ushort*)data)[i] = (ushort)(value << 6);
            else data[i] = (byte)value;
        }
        memory->Unlock();
        memory->SetCurrentLength(bytes);
        IMFSample* made;
        PInvoke.MFCreateSample(&made).ThrowOnFailure();
        made->AddBuffer(memory);
        return new(new(made), 0, format);
    }

    private static (int R, int G, int B) OnScreen(Painter painter, Canvas screen, Decoded picture)
    {
        painter.Paint(picture, 0, (0, 0, Side, Side), screen);
        var pixels = new byte[Side * Side * 4];
        screen.Read(pixels, Side * 4);
        var middle = (Side / 2 * Side + Side / 2) * 4;
        return (pixels[middle + 2], pixels[middle + 1], pixels[middle]);
    }

    private static void Ordinary()
    {
        using var gpu = new Gpu();
        using var painter = new Painter(gpu);
        using Canvas screen = new(gpu, Side, Side, whole: true), film = new(gpu, Side, Side, whole: false);
        var kinds = new (string Name, MFVideoTransferMatrix Matrix, double Red, double Blue, bool Full, bool Deep)[]
        {
            ("BT.709", MFVideoTransferMatrix_BT709, 0.2126, 0.0722, false, false), ("BT.601", MFVideoTransferMatrix_BT601, 0.299, 0.114, false, false),
            ("BT.709, full range", MFVideoTransferMatrix_BT709, 0.2126, 0.0722, true, false), ("BT.601, full range", MFVideoTransferMatrix_BT601, 0.299, 0.114, true, false),
            ("BT.709, ten bits", MFVideoTransferMatrix_BT709, 0.2126, 0.0722, false, true), ("BT.2020", MFVideoTransferMatrix_BT2020_10, 0.2627, 0.0593, false, true),
        };
        var worst = 0.0;
        foreach (var kind in kinds)
            foreach (var color in new (double R, double G, double B)[] { (1, 1, 1), (0, 0, 0), (0.5, 0.5, 0.5), (1, 0, 0), (0, 1, 0), (0, 0, 1), (1, 1, 0), (0.2, 0.6, 0.4), (0.9, 0.7, 0.6) })
            {
                var rich = kind.Matrix == MFVideoTransferMatrix_BT2020_10;
                // At the very edge of what ordinary colours can be, rounding shows too much.
                if (rich && color != (0, 0, 0) && Math.Min(color.R, Math.Min(color.G, color.B)) == 0) continue;
                var colours = new Colours(kind.Matrix, MFVideoTransFunc_709, rich ? MFVideoPrimaries_BT2020 : MFVideoPrimaries_BT709, kind.Full ? MFNominalRange_0_255 : MFNominalRange_16_235);
                using var picture = Flat(Store(rich ? Rich(color) : color, kind.Red, kind.Blue, kind.Full, kind.Deep), colours, kind.Deep);
                var (r, g, b) = OnScreen(painter, screen, picture);
                var off = Math.Max(Math.Abs(r - color.R * 255), Math.Max(Math.Abs(g - color.G * 255), Math.Abs(b - color.B * 255)));
                Check.That(off <= 3, $"{kind.Name}: {color} is ({r}, {g}, {b}) on the screen");
                // Whatever it was, it becomes what nearly all videos use.
                painter.Paint(picture, 0, (0, 0, Side, Side), film);
                var stored = new byte[Side * Side * 3 / 2];
                film.Read(stored, Side);
                var (y, u, v) = Store(color, 0.2126, 0.0722, false, false);
                var (fy, fu, fv) = (stored[Side * Side / 2 + Side / 2], stored[Side * Side * 5 / 4 + Side / 2], stored[Side * Side * 5 / 4 + Side / 2 + 1]);
                var far = Math.Max(Math.Abs(fy - y), Math.Max(Math.Abs(fu - u), Math.Abs(fv - v)));
                Check.That(far <= 2, $"{kind.Name}: {color} is stored as ({fy}, {fu}, {fv}) instead of ({y:0.0}, {u:0.0}, {v:0.0})");
                worst = Math.Max(worst, Math.Max(off, far));
            }
        Check.Note($"no value is off by more than {worst:0.0} of 255");
    }

    private static void Bright()
    {
        using var gpu = new Gpu();
        using var painter = new Painter(gpu);
        using var screen = new Canvas(gpu, Side, Side, whole: true);
        (int R, int G, int B) Grey(MFVideoTransferFunction curve, double signal)
        {
            using var picture = Flat(Store((signal, signal, signal), 0.2627, 0.0593, false, true), new(MFVideoTransferMatrix_BT2020_10, curve, MFVideoPrimaries_BT2020, MFNominalRange_16_235), deep: true);
            var seen = OnScreen(painter, screen, picture);
            // Smaller, as it is, and bigger.
            foreach (var side in new[] { Side, 2 * Side, 3 * Side })
            {
                using var film = new Canvas(gpu, side, side, whole: false);
                painter.Paint(picture, 0, (0, 0, side, side), film);
                var stored = new byte[side * side * 3 / 2];
                film.Read(stored, side);
                var (y, u, v) = (stored[side * side / 2 + side / 2], stored[side * side * 5 / 4 + side / 2], stored[side * side * 5 / 4 + side / 2 + 1]);
                Check.That(Math.Abs(y - (16 + 219 * seen.G / 255.0)) < 2 && Math.Abs(u - 128) < 3 && Math.Abs(v - 128) < 3, $"{signal:0.0} is {seen} on the screen, but stored as ({y}, {u}, {v}) at {side} x {side}");
            }
            return seen;
        }
        foreach (var (name, curve, paper) in new[] { ("HLG", MFVideoTransFunc_HLG, 0.75), ("PQ", MFVideoTransFunc_2084, 0.5807) })
        {
            var steps = Enumerable.Range(0, 11).Select(i => Grey(curve, i / 10.0)).ToList();
            var white = Grey(curve, paper);
            Check.Note($"{name}: from dark to bright {string.Join(" ", steps.Select(s => s.G))}, white paper {white.G}");
            Check.That(steps.Append(white).All(s => Math.Abs(s.R - s.G) < 4 && Math.Abs(s.B - s.G) < 4), $"{name}: grey has a tint: {string.Join(" ", steps)}");
            Check.That(steps.Zip(steps.Skip(1)).All(p => p.Second.G >= p.First.G) && steps[0].G < 3 && steps[^1].G > 250, $"{name}: dark and bright are mixed up");
            Check.Near(white.G, 233, 4, name + ": white paper");
        }
    }

    /// <summary>One picture over another, and both over black.</summary>
    private static void Mixes()
    {
        using var gpu = new Gpu();
        using Painter one = new(gpu), other = new(gpu);
        (double R, double G, double B) black = (0, 0, 0), red = (0.8, 0.2, 0.1), blue = (0.1, 0.3, 0.9);
        using var below = Flat(Store(red, 0.2126, 0.0722, false, false), Colours.Usual, deep: false);
        // The other one is from a camera with richer colours.
        using var above = Flat(Store(Rich(blue), 0.2627, 0.0593, false, true), new(MFVideoTransferMatrix_BT2020_10, MFVideoTransFunc_709, MFVideoPrimaries_BT2020, MFNominalRange_16_235), deep: true);
        var worst = 0.0;
        foreach (var whole in new[] { true, false })
        {
            using var canvas = new Canvas(gpu, Side, Side, whole);
            var pixels = new byte[whole ? Side * Side * 4 : Side * Side * 3 / 2];
            foreach (var (lower, upper) in new[] { (1.0, 0.0), (1.0, 0.3), (1.0, 1.0), (0.6, 0.0), (0.6, 0.5), (0.0, 0.8), (0.0, 0.0) })
            {
                // Neither of them fills the canvas, and what was there before has to go.
                one.Paint(below, 0, (0, 8, Side, 16), canvas, lower);
                other.Paint(above, 0, (8, 0, 16, Side), canvas, upper, over: true);
                canvas.Read(pixels, whole ? Side * 4 : Side);
                var off = 0.0;
                for (var i = 0; i < Side * Side; i++)
                {
                    int x = i % Side, y = i / Side, tint = Side * Side + y / 2 * Side + x / 2 * 2;
                    var c = Mix(Mix(black, red, y is >= 8 and < 24 ? lower : 0), blue, x is >= 8 and < 24 ? upper : 0);
                    var wanted = whole ? (c.R * 255, c.G * 255, c.B * 255) : Store(c, 0.2126, 0.0722, false, false);
                    var found = whole ? (pixels[4 * i + 2], pixels[4 * i + 1], pixels[4 * i]) : (pixels[i], pixels[tint], pixels[tint + 1]);
                    off = Math.Max(off, Math.Max(Math.Abs(found.Item1 - wanted.Item1), Math.Max(Math.Abs(found.Item2 - wanted.Item2), Math.Abs(found.Item3 - wanted.Item3))));
                }
                Check.That(off <= 3, $"{lower} of one and {upper} of the other over it {(whole ? "on a screen" : "in a video")}: {off:0.0} of 255 off somewhere");
                worst = Math.Max(worst, off);
            }
        }
        Check.Note($"no value is off by more than {worst:0.0} of 255");

        static (double R, double G, double B) Mix((double R, double G, double B) a, (double R, double G, double B) b, double much) =>
            (a.R + (b.R - a.R) * much, a.G + (b.G - a.G) * much, a.B + (b.B - a.B) * much);
    }

    private static void Shortcuts()
    {
        using var gpu = new Gpu();
        using Painter fast = new(gpu), thorough = new(gpu) { NeverEasy = true };
        using var reader = new PictureReader(Films.Open(Films.At("x264.mp4")), gpu);
        var picture = reader.At(3.5)!;
        foreach (var (width, height) in new[] { (320, 180), (640, 360), (1280, 720) })
            foreach (var whole in new[] { true, false })
            {
                using var canvas = new Canvas(gpu, width, height, whole);
                var most = Take(fast).Zip(Take(thorough)).Max(p => Math.Abs(p.First - p.Second));
                Check.That(most <= 1, $"{(whole ? "a screen" : "a video")} of {width} x {height}: {most} of 255 off somewhere");

                byte[] Take(Painter painter)
                {
                    var bytes = new byte[whole ? width * height * 4 : width * height * 3 / 2];
                    painter.Paint(picture, 0, (0, 0, width, height), canvas);
                    canvas.Read(bytes, whole ? width * 4 : width);
                    return bytes;
                }
            }
    }

    private static void Speed()
    {
        using var gpu = new Gpu();
        using var painter = new Painter(gpu);
        foreach (var (name, width, height) in new[] { ("big.mp4", 1920, 1080), ("big.mp4", 1280, 720), ("big.mp4", 960, 540), ("big.mp4", 320, 180), ("x264.mp4", 1920, 1080) })
        {
            using var reader = new PictureReader(Films.Open(Films.At(name)), gpu);
            using var film = new Canvas(gpu, width, height, whole: false);
            var stored = new byte[width * height * 3 / 2];
            double took = 0;
            for (var i = -2; i < 10; i++)
            {
                var picture = reader.At(1 + i / 30.0)!;
                var from = Stopwatch.GetTimestamp();
                painter.Paint(picture, 0, (0, 0, width, height), film);
                film.Read(stored, width);
                if (i >= 0) took += Stopwatch.GetElapsedTime(from).TotalMilliseconds / 10;
            }
            Check.Note($"{name} at {width} x {height}: {took:0.0} ms a picture");
        }
    }

    private static void Footage()
    {
        if (!Mf.Has(PInvoke.MFT_CATEGORY_VIDEO_DECODER, PInvoke.MFVideoFormat_HEVC, input: true)) throw new NotHere("This PC has no decoder for it.");
        using var gpu = new Gpu();
        using var reader = new PictureReader(Films.Open(Films.At("hdr.mp4")), gpu);
        using var painter = new Painter(gpu);
        var picture = reader.At(3.5)!;
        Check.Note($"{picture.Format}, turned by {reader.Turn}");
        double? first = null;
        foreach (var (width, height) in new[] { (640, 360), (854, 480), (320, 180), (128, 72) })
        {
            using Canvas screen = new(gpu, width, height, whole: true), film = new(gpu, width, height, whole: false);
            painter.Paint(picture, reader.Turn, (0, 0, width, height), screen);
            painter.Paint(picture, reader.Turn, (0, 0, width, height), film);
            byte[] seen = new byte[width * height * 4], stored = new byte[width * height * 3 / 2];
            screen.Read(seen, width * 4);
            film.Read(stored, width);
            double Half(int half) => Enumerable.Range(0, width * height).Where(i => i % width * 2 / width == half).Average(i => (double)stored[i]);
            var colour = stored.Skip(width * height).Average(v => (double)v);
            Check.Note($"{width} x {height}: {Glance.Average(seen)} on the screen, stored as {Half(0):0} on the left, {Half(1):0} on the right, colour {colour:0}");
            var green = seen.Where((_, i) => i % 4 == 1).Average(v => (double)v);
            Check.Near((Half(0) + Half(1)) / 2, 16 + 219 / 255.0 * green, 3, "brightness");
            Check.Near(green, first ??= green, 6, "brightness at another size");
        }
    }

    /// <summary>
    /// With a real graphics chip, pictures never pass through ordinary memory. Windows' stand-in for one can't decode or
    /// compress, but it can hold such pictures, so at least everything around that is tested here.
    /// </summary>
    private static unsafe void Textures()
    {
        using var gpu = new Gpu(software: true, share: true);
        if (gpu.Manager is null) throw new NotHere("Windows' stand-in for a graphics chip can't hold video pictures here.");
        var (width, height) = (640, 360);
        var video = Films.Open(Films.At("x264.mp4"));
        using var decoding = new Gpu(software: true);
        using var reader = new PictureReader(video, decoding);
        using var painter = new Painter(gpu);
        using Canvas film = new(gpu, width, height, whole: false), screen = new(gpu, width, height, whole: true);
        var file = Path.Combine(Path.GetTempPath(), $"sve-textures-{Guid.NewGuid():N}.mp4");
        try
        {
            using (var encoder = new Encoder(file, new(PInvoke.MFVideoFormat_H264, width, height, (30, 1), Colours.Usual, false, 3_000_000), gpu.Manager))
            {
                for (var i = 0; i < 60; i++)
                {
                    var picture = reader.At(5 + i / 30.0)!;
                    using var blank = encoder.Blank(default);
                    using (var straight = Canvas.On(gpu, blank, width, height)) Draw(picture, straight, mixed: i == 8);
                    gpu.Flush();
                    if (i is 7 or 8) Compare(picture, blank, mixed: i == 8);
                    encoder.Add(blank);
                }
                encoder.Finish();
            }
            var numbers = new Seen(file).Pictures.Select(p => p.Number).ToList();
            Check.That(numbers.SequenceEqual(Enumerable.Range(150, 60)), "the finished video shows " + Facts.Ranges(numbers));
        }
        finally { File.Delete(file); }

        void Draw(Decoded picture, Canvas canvas, bool mixed)
        {
            painter.Paint(picture, 0, (0, 0, width, height), canvas);
            // The same one again, smaller and upside down.
            if (mixed) painter.Paint(picture, 180, (160, 100, 320, 180), canvas, 0.4, over: true);
        }

        void Compare(Decoded picture, Com<IMFSample> texture, bool mixed)
        {
            using (var probe = Mf.Texture(texture, out _)) Check.That(probe is not null, "the picture isn't a texture");
            var wanted = new byte[width * height * 3 / 2];
            Draw(picture, film, mixed);
            film.Read(wanted, width);
            var found = new byte[wanted.Length];
            using (var pixels = new Pixels(texture, width))
                fixed (byte* to = found) Pixels.Copy(pixels.Data, pixels.Pitch, to, width, width, height * 3 / 2);
            Check.That(found.SequenceEqual(wanted), $"drawing into a texture gives another picture: {Glance.Difference(found, wanted) * 0.75:0.000} of 255 on average");
            if (mixed) return;

            // Now the texture is what gets drawn.
            texture.Unknown->AddRef();
            using var again = new Decoded(new(texture.Ptr), 0, new(width, height, new(0, 0, width, height), false, Colours.Usual));
            byte[] one = new byte[width * height * 4], two = new byte[one.Length];
            painter.Paint(picture, 0, (0, 0, width, height), screen);
            screen.Read(one, width * 4);
            painter.Paint(again, 0, (0, 0, width, height), screen);
            screen.Read(two, width * 4);
            Check.Note($"drawn from a texture: {Glance.Difference(one, two):0.000} of 255 off on average");
            Check.That(Glance.Difference(one, two) < 1, "a texture looks different from the same picture in memory");
        }
    }
}
