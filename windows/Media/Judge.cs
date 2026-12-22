using System.Text;

namespace SimpleVideoEditor.Media;

/// <summary>What a graphics chip has to cope with when it decodes a video: how it is compressed, how finely, and its stored size.</summary>
internal readonly record struct Kind(Guid Codec, bool Deep, int Width, int Height)
{
    /// <summary>Such as “H264 with 8 bits”. Windows makes the numbers for these from four letters.</summary>
    public override string ToString() => $"{Encoding.ASCII.GetString(Codec.ToByteArray(), 0, 4)} with {(Deep ? 10 : 8)} bits";
}

/// <summary>
/// Finds out whether a graphics chip decodes videos as it should. When its driver reports an error, the processor takes
/// over anyway. But some chips give green, garbled or late pictures and don't say a word. So the first time that one
/// decodes a kind of video, the processor decodes two of its pictures as well. If they clearly look different, the chip
/// decodes no such videos any more until the app is closed.
/// </summary>
/// <param name="make">The same chip once more, but with nobody to ask. The check has it to itself, so it never holds up a player.</param>
internal sealed class Judge(Func<Gpu> make)
{
    /// <summary>How long anybody waits for an answer. If it takes longer, that says enough.</summary>
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(10);
    private static readonly Dictionary<string, Judge> all = [];

    /// <summary>Everybody who uses the same chip with the same driver shares one of these.</summary>
    /// <param name="chip">The names of both.</param>
    public static Judge Of(string chip)
    {
        lock (all)
        {
            if (!all.TryGetValue(chip, out var judge)) all[chip] = judge = new(() => new Gpu { Judge = null });
            return judge;
        }
    }

    // What is right for one size can be wrong for another. What is wrong for one isn't tried again with others.
    private readonly Dictionary<Kind, Task> asked = [];
    private readonly HashSet<(Guid, bool)> wrong = [];

    /// <summary>Whether the chip may decode such videos, as far as anybody knows.</summary>
    public bool Trusts(Kind kind)
    {
        lock (asked) return !wrong.Contains((kind.Codec, kind.Deep));
    }

    /// <summary>Has it found out in the background, if nobody asked before. Trusts knows the answer as soon as this is over.</summary>
    /// <param name="video">One of that kind.</param>
    public Task Ask(MediaInfo video, Kind kind)
    {
        lock (asked)
        {
            if (!Trusts(kind)) return Task.CompletedTask;
            if (!asked.TryGetValue(kind, out var work))
                asked[kind] = work = Task.Factory.StartNew(() => Find(video, kind), CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
            return work;
        }
    }

    /// <summary>Waits until that is known.</summary>
    public bool Sure(MediaInfo video, Kind kind) => Ask(video, kind).Wait(Patience) && Trusts(kind);

    /// <summary>On a thread of its own. If this can't tell, the chip goes on.</summary>
    private void Find(MediaInfo video, Kind kind)
    {
        Thread.CurrentThread.Priority = ThreadPriority.BelowNormal;
        Gpu? gpu = null;
        try
        {
            gpu = make();
            if (gpu.Manager is null) return;
            string? problem;
            try { problem = Compare(video, gpu); }
            catch (Exception) when (gpu.Lost) { problem = "Its driver gave up."; }
            if (problem is null) return;
            lock (asked) wrong.Add((kind.Codec, kind.Deep));
            Engine.Notice(new EditorException($"The graphics chip “{gpu.Name}” (driver {gpu.Driver}) gets {kind} wrong, so the processor decodes such videos until the app is closed. {problem}"));
        }
        catch (Exception)
        {
            // The processor can't decode everything. But if something else went wrong, the next one may ask again.
            if (gpu is null || !File.Exists(video.Playable)) lock (asked) asked.Remove(kind);
        }
        finally { gpu?.Dispose(); }
    }

    /// <summary>
    /// Looks at the beginning, and at two more places if that doesn't tell enough. A difference at the beginning alone
    /// proves nothing, because recordings can be damaged, and there every decoder makes up something else.
    /// </summary>
    /// <returns>What is wrong with the chip's pictures. Null when nothing is.</returns>
    private static string? Compare(MediaInfo video, Gpu gpu)
    {
        using var processor = new PictureReader(video, gpu, plain: true);
        using var tiles = new Tiles(gpu, video);
        PictureReader? chip = null;
        try
        {
            var places = new HashSet<double>();
            var bad = new List<string>();
            var good = 0;
            foreach (var share in new[] { 0, 1 / 3.0, 2 / 3.0 })
            {
                if (Place(video, processor, share) is not { } place || !places.Add(place)) continue;
                var wanted = tiles.Take(processor, place);
                if (wanted.Count == 0) continue;
                List<Tiles.Picture> found;
                try { found = tiles.Take(chip ??= new(video, gpu), place); }
                catch (Exception) when (!gpu.Lost) { found = []; }
                // Pictures from another moment say nothing.
                if (found.Count > 0 && (found.Count != wanted.Count || wanted.Zip(found).Any(p => Math.Abs(p.First.Time - p.Second.Time) > 0.25 / video.Frames.Rate))) continue;
                if (found.Count == 0) bad.Add($"There is no picture at {place:0.000} s.");
                else if (tiles.Difference(wanted, found) is { } difference) bad.Add(difference);
                else
                {
                    good++;
                    // Black and grey ones look the same in spite of many mistakes. Then another place may tell more.
                    if (bad.Count == 0 && wanted.Exists(p => p.Colourful)) return null;
                }
                if (bad.Count == 2) break;
            }
            return bad.Count > good ? $"In a video of {video.Width} × {video.Height}: {string.Join(" ", bad)}" : null;
        }
        finally { chip?.Dispose(); }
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
            var pixels = new byte[canvas.Width * canvas.Height * 4];
            painter.Paint(picture, 0, (0, 0, canvas.Width, canvas.Height), canvas);
            canvas.Read(pixels, canvas.Width * 4);
            return new(picture.Time, pixels, All.Any(tile =>
            {
                var colours = new[] { 0, 1, 2 }.Select(c => Bytes(tile).Where(i => i % 4 == c).Average(i => (double)pixels[i])).ToList();
                return colours.Max() - colours.Min() >= 48;
            }));
        }

        private IEnumerable<int> All => Enumerable.Range(0, canvas.Width * canvas.Height / (Tile * Tile));

        /// <summary>Where a tile's blue, green and red are.</summary>
        private IEnumerable<int> Bytes(int tile)
        {
            var across = canvas.Width / Tile;
            var corner = (tile / across * Tile * canvas.Width + tile % across * Tile) * 4;
            for (var y = 0; y < Tile; y++)
                for (var x = 0; x < Tile * 4; x++) if (x % 4 != 3) yield return corner + y * canvas.Width * 4 + x;
        }

        /// <summary>What is wrong with the pictures that were found. Every decoder has to give exactly the same ones, so all of these limits are generous.</summary>
        public string? Difference(List<Picture> wanted, List<Picture> found)
        {
            for (var i = 0; i < wanted.Count; i++)
            {
                byte[] right = wanted[i].Pixels, seen = found[i].Pixels;
                var off = All.Max(tile => Bytes(tile).Average(b => (double)Math.Abs(right[b] - seen[b])));
                if (off >= 24) return $"The picture at {wanted[i].Time:0.000} s is up to {off:0} of 255 off, and on average {Glance.Average(seen)} instead of {Glance.Average(right)}.";
                // One that comes too late can look much like the right one. But it looks even more like the one before.
                if (i > 0 && Glance.Difference(right, seen) is > 1 and var far && Glance.Difference(wanted[i - 1].Pixels, seen) < far / 4) return $"At {wanted[i].Time:0.000} s it still shows the picture before.";
            }
            return null;
        }

        public void Dispose() { canvas.Dispose(); painter.Dispose(); }
    }
}
