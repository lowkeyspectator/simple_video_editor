using System.Text;

namespace SimpleVideoEditor.Media;

/// <summary>What a graphics chip has to cope with when it decodes a video: how it is compressed, how finely, and its stored size.</summary>
internal readonly record struct Kind(Guid Codec, bool Deep, int Width, int Height)
{
    /// <summary>Such as “H264 with 8 bits”. Windows makes the numbers for these from four letters.</summary>
    public override string ToString() => $"{Encoding.ASCII.GetString(Codec.ToByteArray(), 0, 4)} with {(Deep ? 10 : 8)} bits";
}

/// <summary>
/// Finds out whether a graphics chip shows videos as it should. When its driver reports an error, the processor takes
/// over anyway. But some chips give green, garbled or late pictures and don't say a word. So the first time that one
/// shows a kind of video, the processor decodes and draws two of its pictures as well. If they clearly look different,
/// the chip decodes no such videos any more until the app is closed. If even the drawing is wrong, it does nothing at all.
/// </summary>
/// <param name="make">The same chip once more, but with nobody to ask. The check has it to itself, so it never holds up a player.</param>
internal sealed class Judge(Func<Gpu> make)
{
    private static readonly Dictionary<string, Judge> all = [];

    /// <summary>
    /// How long to wait for an answer. A small PC can need several seconds to decode a few large pictures itself. But if it
    /// takes much longer, something hangs. Tests have less patience.
    /// </summary>
    public TimeSpan Patience { get; init; } = TimeSpan.FromSeconds(25);
    /// <summary>What to call the chip.</summary>
    public string Chip { get; init; } = "a test";

    /// <summary>Everybody who uses the same chip with the same driver shares one of these.</summary>
    /// <param name="chip">The names of both.</param>
    /// <param name="which">The chip's place in Windows' list.</param>
    public static Judge Of(string chip, int which)
    {
        lock (all)
        {
            if (!all.TryGetValue(chip, out var judge)) all[chip] = judge = new(() => new Gpu(which: which) { Judge = null }) { Chip = chip };
            return judge;
        }
    }

    // What is right for one size can be wrong for another. What is wrong for one isn't tried again with others.
    private readonly Dictionary<Kind, Task<bool>> asked = [];
    private readonly HashSet<(Guid, bool)> wrong = [];
    // What somebody has waited for in vain.
    private readonly HashSet<Kind> late = [];
    private volatile bool blind;

    /// <summary>Whether the chip may draw, as far as anybody knows. Tests can say so.</summary>
    public bool Draws { get => !blind; internal set => blind = !value; }

    /// <summary>Whether the chip may decode such videos, as far as anybody knows.</summary>
    public bool Trusts(Kind kind)
    {
        lock (asked) return !wrong.Contains((kind.Codec, kind.Deep));
    }

    /// <summary>Has it found out in the background, if nobody asked before. Trusts and Draws know the answer as soon as this is over.</summary>
    /// <param name="video">One of that kind.</param>
    /// <param name="kind">The default for a chip that doesn't decode it and only draws.</param>
    /// <returns>False if it is wrong, or if the chip hardly gave any pictures. Whoever gets some from it all the same can go on.</returns>
    public Task<bool> Ask(MediaInfo video, Kind kind)
    {
        lock (asked)
        {
            if (!Trusts(kind) || !Draws) return Task.FromResult(false);
            if (!asked.TryGetValue(kind, out var work))
                asked[kind] = work = Task.Factory.StartNew(() => Find(video, kind), CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
            return work;
        }
    }

    /// <summary>Waits until that is known. If it takes too long, nobody else has to wait, and the answer is no until there is one.</summary>
    public bool Sure(MediaInfo video, Kind kind)
    {
        var work = Ask(video, kind);
        bool enough;
        lock (asked) enough = late.Contains(kind);
        if (work.Wait(enough ? TimeSpan.Zero : Patience)) return work.Result && Trusts(kind);
        lock (asked) enough = !late.Add(kind);
        if (!enough) Engine.Notice(new EditorException($"The graphics chip ({Chip}) couldn't show within {Patience.TotalSeconds:0} s that it {(kind == default ? "draws pictures right" : $"gets {kind} right at {kind.Width} × {kind.Height}. Until it does, the processor decodes such videos for exports and small pictures")}."));
        return false;
    }

    /// <summary>On a thread of its own. If there is nothing to compare its pictures with, the chip goes on.</summary>
    private bool Find(MediaInfo video, Kind kind)
    {
        Thread.CurrentThread.Priority = ThreadPriority.BelowNormal;
        Gpu? gpu = null;
        try
        {
            gpu = make();
            (Fault Fault, string Problem)? found;
            try { found = Compare(video, gpu); }
            catch (Exception) when (gpu.Lost) { found = (kind == default ? Fault.Draws : Fault.Decodes, "Its driver gave up."); }
            if (found is not { } verdict) return true;
            if (verdict.Fault == Fault.Draws) Draws = false;
            if (verdict.Fault == Fault.Decodes) lock (asked) wrong.Add((kind.Codec, kind.Deep));
            var what = verdict.Fault switch
            {
                Fault.Draws => "draws pictures wrong, so the processor does that",
                Fault.Decodes => $"gets {kind} wrong, so the processor decodes such videos",
                _ => $"couldn't show that it gets {kind} right at {kind.Width} × {kind.Height}, so the processor decodes such videos for exports and small pictures",
            };
            Engine.Notice(new EditorException($"The graphics chip “{gpu.Name}” (driver {gpu.Driver}) {what} until the app is closed. {verdict.Problem}"));
            return false;
        }
        catch (Exception)
        {
            // The processor can't decode everything. But if something else went wrong, the next one may ask again.
            if (gpu is null || !File.Exists(video.Playable)) lock (asked) asked.Remove(kind);
            return true;
        }
        finally { gpu?.Dispose(); }
    }

    private enum Fault
    {
        /// <summary>It can't even draw what the processor decoded.</summary>
        Draws,
        /// <summary>It decodes something else than the processor.</summary>
        Decodes,
        /// <summary>Now and then it gives none at all. They may be too large, or the player already has its only decoder.</summary>
        Refuses,
    }

    /// <summary>
    /// Looks at the beginning, and at two more places if that doesn't tell enough. A difference at the beginning alone
    /// proves nothing, because recordings can be damaged, and there every decoder makes up something else.
    /// </summary>
    /// <returns>What is wrong with the chip's pictures. Null when nothing is.</returns>
    private static (Fault, string)? Compare(MediaInfo video, Gpu gpu)
    {
        // Nothing in here goes through the chip, so this is how the video really looks.
        using var own = new Gpu(software: true);
        using var processor = new PictureReader(video, own, plain: true);
        using Tiles truth = new(own, video), tiles = new(gpu, video);
        PictureReader? chip = null;
        try
        {
            var places = new HashSet<double>();
            var bad = new List<string>();
            int good = 0, refused = 0;
            foreach (var share in new[] { 0, 1 / 3.0, 2 / 3.0 })
            {
                // If only the first picture stands on its own, one half a second later has to do. All are complete by then.
                if (Place(video, processor, share) is not { } place || !places.Add(place) && !places.Add(place += 0.5)) continue;
                var wanted = truth.Take(processor, place);
                if (wanted.Count == 0) continue;
                // Whoever decoded them, the chip has to draw them right.
                var drawn = tiles.Take(processor, place);
                if (tiles.Difference(wanted, drawn) is { } mistake) return (Fault.Draws, Sum([mistake]));
                var found = drawn;
                if (gpu.Manager is not null)
                    try { found = tiles.Take(chip ??= new(video, gpu), place); }
                    catch (Exception) when (!gpu.Lost)
                    {
                        // Perhaps there was no room for one more decoder. The next place gets a new one.
                        found = [];
                        chip?.Dispose();
                        chip = null;
                    }
                // Pictures from another moment say nothing.
                if (found.Count > 0 && (found.Count != drawn.Count || drawn.Zip(found).Any(p => Math.Abs(p.First.Time - p.Second.Time) > 0.25 / video.Frames.Rate))) continue;
                if (found.Count == 0)
                {
                    refused++;
                    bad.Add($"There is no picture at {place:0.000} s.");
                }
                else if (tiles.Difference(drawn, found) is { } difference) bad.Add(difference);
                else
                {
                    good++;
                    // Black and grey ones look the same in spite of many mistakes. Then another place may tell more.
                    if (bad.Count == 0 && wanted.Exists(p => p.Colourful)) return null;
                }
                if (bad.Count == 2) break;
            }
            return bad.Count > good ? (refused > 0 ? Fault.Refuses : Fault.Decodes, Sum(bad)) : null;
        }
        finally { chip?.Dispose(); }

        string Sum(List<string> all) => $"In a video of {video.Width} × {video.Height}: {string.Join(" ", all)}";
    }

    /// <summary>A moment whose picture stands on its own. After a jump, the ones before it can be incomplete, and rightly so.</summary>
    private static double? Place(MediaInfo video, PictureReader reader, double share)
    {
        var time = share * video.Duration;
        if (video.Frames.Key(time, double.MaxValue) is { } key) return key;
        // Not every kind of file has an index that tells. But half a second after the first picture that a jump leads to, all are complete.
        return share == 0 ? 0 : reader.At(time, time)?.Time + 0.5;
    }

    /// <summary>Takes small pictures, and compares them tile by tile, so that a mistake in one corner counts as well.</summary>
    private sealed class Tiles : IDisposable
    {
        /// <summary>The longer side of the pictures, and both sides of a tile.</summary>
        private const int Side = 128, Tile = 8;

        /// <param name="Pixels">All of it, and below that its middle, enlarged.</param>
        /// <param name="Colourful">At least one tile has a clear colour.</param>
        public sealed record Picture(double Time, byte[] Pixels, bool Colourful);

        private readonly Painter painter;
        private readonly Canvas canvas;

        public Tiles(Gpu gpu, MediaInfo video)
        {
            painter = new(gpu);
            // Whether it is upright doesn't matter here.
            canvas = new(gpu, Whole(video.Width), Whole(video.Height), whole: true);

            int Whole(int length) => Math.Max(1, (int)Math.Round((double)length * Side / Math.Max(video.Width, video.Height) / Tile)) * Tile;
        }

        /// <summary>The picture at a time and the one after it, because a chip can also show each of them too late.</summary>
        public List<Picture> Take(PictureReader reader, double time)
        {
            var taken = new List<Picture>();
            if (reader.At(time) is not { } first) return taken;
            taken.Add(Take(first));
            if (reader.Ahead()) taken.Add(Take(reader.Next!));
            return taken;
        }

        private Picture Take(Decoded picture)
        {
            var shown = picture.Format.Shown;
            double width = shown.Width * 1.5, height = shown.Height * 1.5;
            // Enlarging takes other steps than anything else.
            byte[] pixels = [.. Draw((0, 0, canvas.Width, canvas.Height)), .. Draw(((canvas.Width - width) / 2, (canvas.Height - height) / 2, width, height))];
            return new(picture.Time, pixels, Means(pixels).Any(tile => tile.Max() - tile.Min() >= 48));

            byte[] Draw((double, double, double, double) place)
            {
                var drawn = new byte[canvas.Width * canvas.Height * 4];
                painter.Paint(picture, 0, place, canvas);
                canvas.Read(drawn, canvas.Width * 4);
                return drawn;
            }
        }

        /// <summary>The average blue, green and red of every tile.</summary>
        private double[][] Means(byte[] pixels)
        {
            int across = canvas.Width / Tile, row = canvas.Width * 4;
            var means = new double[pixels.Length / (Tile * Tile * 4)][];
            for (var tile = 0; tile < means.Length; tile++)
            {
                var sums = new double[3];
                var corner = tile / across * Tile * row + tile % across * Tile * 4;
                for (var y = 0; y < Tile; y++)
                    for (var x = 0; x < Tile; x++)
                        for (var c = 0; c < 3; c++) sums[c] += pixels[corner + y * row + x * 4 + c];
                means[tile] = [.. sums.Select(s => s / (Tile * Tile))];
            }
            return means;
        }

        /// <summary>What is wrong with the pictures that were found. All decoders have to give exactly the same ones, and all chips draw them nearly alike, so these limits are generous.</summary>
        public string? Difference(List<Picture> wanted, List<Picture> found)
        {
            for (var i = 0; i < wanted.Count; i++)
            {
                byte[] right = wanted[i].Pixels, seen = found[i].Pixels;
                var apart = right.Zip(seen, (a, b) => (byte)Math.Abs(a - b)).ToArray();
                var off = Means(apart).Max(tile => tile.Average());
                if (off >= 24) return $"The picture at {wanted[i].Time:0.000} s is up to {off:0} of 255 off, and on average {Glance.Average(seen)} instead of {Glance.Average(right)}.";
                // One that comes too late can look much like the right one. But it looks even more like the one before.
                if (i > 0 && Glance.Difference(right, seen) is > 1 and var far && Glance.Difference(wanted[i - 1].Pixels, seen) < far / 4) return $"At {wanted[i].Time:0.000} s it still shows the picture before.";
            }
            return null;
        }

        public void Dispose() { canvas.Dispose(); painter.Dispose(); }
    }
}
