using System.Collections.Concurrent;
using System.Diagnostics;
using Windows.Win32;
using Windows.Win32.Media.MediaFoundation;

namespace SimpleVideoEditor.Media.Tests;

// Parts that give way to one another, and music under them.
internal static partial class PlayerTests
{
    private static async Task Finishes(Engine engine)
    {
        await Check.Run("Player: one part gives way to the next", () => Blends(engine));
        await Check.Run("Player: goes anywhere in a fade", () => Enters(engine));
        await Check.Run("Player: pauses in a fade", () => Holds(engine));
        await Check.Run("Player: pauses in a fade on a slow PC", () => Lags(engine));
        await Check.Run("Player: fades between shapes", () => Shapes(engine));
        await Check.Run("Player: fades at any speed", () => Paces(engine));
        await Check.Run("Player: fades between places in one video", () => Places(engine));
        await Check.Run("Player: fades on a large screen", () => Wide(engine));
        await Check.Run("Player: fades between HDR and ordinary footage", () => Deep(engine));
        await Check.Run("Player: goes on while the next part is still being opened", () => Waits(engine));
        await Check.Run("Player: a fade survives losing the graphics chip", () => Drops(engine));
        await Check.Run("Player: fades leave nothing behind", () => Ebbs(engine));
        await Check.Run("Player: plays with music, and without it when it is gone", () => Songs(engine));
    }

    /// <summary>
    /// What has to be on the screen at every moment, worked out here from what was agreed on. A fade takes half a second,
    /// or a third of the shorter part. In a crossfade the two parts overlap by that, and are mixed evenly. Through black,
    /// each of them gets half of that time, but for the twelfth before the cut and the one after it, which are black.
    /// </summary>
    private sealed class Plan : IDisposable
    {
        private readonly bool over;
        private readonly double[] starts, joins;
        // Two parts that overlap can come from the same video.
        private readonly Dictionary<(string File, int Side), Truth> films = [];
        private readonly Dictionary<int, (int Index, int Width, int Height, byte[] Pixels)> last = [];
        public Programme Show { get; }

        public Plan(Programme show)
        {
            Show = show;
            var (parts, fade) = (show.Parts, show.Arrangement.Fade);
            over = fade == Fade.Crossfade;
            joins = [.. parts.Zip(parts.Skip(1)).Select(p => fade == Fade.None ? 0 : Math.Min(0.5, Math.Min(p.First.Duration, p.Second.Duration) / 3))];
            starts = new double[parts.Count];
            for (var i = 1; i < starts.Length; i++) starts[i] = starts[i - 1] + parts[i - 1].Duration - (over ? joins[i - 1] : 0);
        }

        public double Length => End(starts.Length - 1);
        public double Start(int part) => starts[part];
        public double End(int part) => starts[part] + Show.Parts[part].Duration;
        /// <summary>When it begins to give way to the next part, and when it is gone. Without a crossfade the two share the time around the cut.</summary>
        public (double From, double Until) Join(int part) => over ? (starts[part + 1], End(part)) : (End(part) - joins[part] / 2, End(part) + joins[part] / 2);

        /// <summary>The parts that are on, in their order.</summary>
        public int[] On(double time) => [.. Enumerable.Range(0, starts.Length).Where(p => (p == 0 || time > starts[p] - 1e-6) && (p == starts.Length - 1 || time < End(p) - 1e-6))];

        /// <summary>How much of a part there is, from 0 to 1.</summary>
        public double Share(int part, double time)
        {
            double come = part == 0 ? 1 : Ramp(time - starts[part], joins[part - 1]), go = part == starts.Length - 1 ? 1 : Ramp(End(part) - time, joins[part]);
            return Math.Clamp(Math.Min(come, go), 0, 1);

            double Ramp(double since, double join) => join == 0 ? 1 : over ? since / join : (since - join / 12) / (join * 5 / 12);
        }

        /// <summary>All of the screen or one row of it: blue, green, red and alpha.</summary>
        /// <param name="slides">Which parts and which of their pictures, if not those that should be on.</param>
        public byte[] Paint(double time, (int Width, int Height) size, int? row = null, IReadOnlyList<(int Part, double Time)>? slides = null)
        {
            slides ??= [.. On(time).Select(p => (p, Show.SourceAt(p, time)))];
            var (first, rows) = row is { } y ? (y, 1) : (0, size.Height);
            var sum = new double[size.Width * rows * 4];
            // Usually one of two pictures covers the other. Where both are, they are mixed evenly, and beside the smaller one
            // the larger one is mixed with black. If each sticks out, the one that goes lies on top.
            var cross = slides.Count > 1 && !Covers(slides[0].Part, slides[1].Part) && !Covers(slides[1].Part, slides[0].Part);
            foreach (var (part, source) in slides.Reverse())
            {
                var (left, top, right, bottom) = Edges(part);
                var (pixels, share) = (Film(part, source, right - left, bottom - top), Share(part, time));
                for (var line = Math.Max(first, top); line < Math.Min(first + rows, bottom); line++)
                    for (var column = Math.Max(0, left); column < Math.Min(size.Width, right); column++)
                        for (var i = 0; i < 3; i++)
                        {
                            ref var there = ref sum[((line - first) * size.Width + column) * 4 + i];
                            there = (cross ? there * (1 - share) : there) + share * pixels[((line - top) * (right - left) + column - left) * 4 + i];
                        }
            }
            return [.. sum.Select((v, i) => i % 4 == 3 ? (byte)255 : (byte)Math.Round(v))];

            (int Left, int Top, int Right, int Bottom) Edges(int part)
            {
                var (x, y, width, height) = Reel.Place(Show.Video(part), size, fill: false);
                int left = (int)Math.Round(x), top = (int)Math.Round(y);
                return (left, top, Math.Max(left + 1, (int)Math.Round(x + width)), Math.Max(top + 1, (int)Math.Round(y + height)));
            }

            bool Covers(int one, int other)
            {
                var (a, b) = (Edges(one), Edges(other));
                return a.Left <= b.Left && a.Top <= b.Top && a.Right >= b.Right && a.Bottom >= b.Bottom;
            }
        }

        private byte[] Film(int part, double source, int width, int height)
        {
            var (video, side) = (Show.Video(part), part % 2);
            var index = video.Frames.Index(source);
            if (last.TryGetValue(part, out var l) && (l.Index, l.Width, l.Height) == (index, width, height)) return l.Pixels;
            if (!films.TryGetValue((video.File, side), out var film)) films[(video.File, side)] = film = new(video);
            var pixels = film.At(source, width, height);
            last[part] = (index, width, height, pixels);
            return pixels;
        }

        /// <summary>How far the worst point is off, from 0 to 255.</summary>
        public double Off(Sight s) => Off(s.Tape.Read(s.Row), Paint(s.Time, s.Size, s.Y, s.On));
        public double Off(Picture picture, double time) => Off(picture.Pixels, Paint(time, (picture.Width, picture.Height)));

        private static double Off(ReadOnlySpan<byte> seen, byte[] wanted)
        {
            var most = 0;
            for (var i = 0; i < wanted.Length; i++) if (i % 4 != 3) most = Math.Max(most, Math.Abs(seen[i] - wanted[i]));
            return seen.Length == wanted.Length ? most : 255;
        }

        public void Dispose() { foreach (var film in films.Values) film.Dispose(); }
    }

    /// <summary>
    /// Holds everything that went to the screen while something played against the plan. Tells how many pictures were left
    /// out, apart from those that nobody could have shown.
    /// </summary>
    /// <param name="missing">How many of the pictures may be left out, from 0 to 1, apart from those that are up for hardly longer than a refresh.</param>
    private static int Compare(IEnumerable<Sight> sights, Plan plan, double rate, string what, double missing = 0.03, double late = 20, double slack = 3)
    {
        var seen = sights.Where(s => s.Video is not null).ToList();
        Check.That(seen.Count > 5, $"{what}: only {seen.Count} pictures were seen");
        if (seen.Count < 6) return 0;
        var (show, wrong) = (plan.Show, new List<string>());
        int mixed = 0, old = 0, alone = 0;
        var worst = 0.0;
        foreach (var s in seen)
        {
            var on = plan.On(s.Time);
            // On a busy machine the part that comes can be ready a moment too late. Until then the other one goes on alone.
            if (on is [var goes, var comes] && s.On is [var only] && only.Part == goes && s.Time < plan.Start(comes) + 0.1 * rate) { alone++; continue; }
            if (!on.SequenceEqual(s.On.Select(o => o.Part))) { wrong.Add($"part {string.Join(" and ", s.On.Select(o => o.Part))} instead of {string.Join(" and ", on)} at {s.Time:0.000}"); continue; }
            if (on.Any(p => plan.Share(p, s.Time) < 1)) mixed++;
            foreach (var (part, time) in s.On)
            {
                var frames = show.Video(part).Frames;
                var behind = frames.Index(show.SourceAt(part, s.Time)) - frames.Index(time);
                if (behind > 0) old++;
                if (behind < 0) wrong.Add($"a picture of part {part} that comes later at {s.Time:0.000}");
            }
            var off = plan.Off(s);
            worst = Math.Max(worst, off);
            if (off > slack) wrong.Add($"{off:0} of 255 off at {s.Time:0.000}");
        }
        Check.That(wrong.Count == 0, $"{what}: {wrong.Count} of {seen.Count} are wrong: {string.Join(", ", wrong.Take(8))}");
        Check.That(alone <= 3, $"{what}: a part came too late {alone} times");

        // Where two overlap, each of them has pictures that can be left out.
        var pace = Pace(seen[0].At, seen[^1].At);
        int all = 0, left = 0, impossible = 0, fleeting = 0;
        for (var p = 0; p < show.Parts.Count; p++)
        {
            var (from, until, frames, part) = (Math.Max(seen[0].Time, plan.Start(p)), Math.Min(seen[^1].Time, plan.End(p)), show.Video(p).Frames, show.Parts[p]);
            if (until <= from) continue;
            var wanted = new List<(double Time, int Number)>();
            for (int i = frames.Index(show.SourceAt(p, from)), end = frames.Index(show.SourceAt(p, until)); i <= end; i++) wanted.Add((plan.Start(p) + Math.Max(0, frames.At(i) - part.Start) / part.Pace, i));
            var mine = seen.Where(s => s.On.Any(o => o.Part == p)).ToList();
            var numbers = mine.SelectMany(s => s.On).Where(o => o.Part == p).Select(o => frames.Index(o.Time)).ToHashSet();
            all += wanted.Count;
            left += wanted.Count(w => !numbers.Contains(w.Number));
            if (mine.Count > 1) impossible += Impossible(mine, wanted, rate);
            fleeting += wanted.Zip(wanted.Skip(1)).Count(w => (w.Second.Time - w.First.Time) / rate / pace < 1.5);
        }
        var order = seen.Skip(1).Select(s => (s.Clock - s.Time) / rate * 1000).Order().ToList();
        var fine = missing * all + 0.1 * fleeting + impossible + 1;
        Check.Note($"{what}: {seen.Count} times something new, {mixed} of them in a fade, {old} with a picture that was over and {alone} without the part that comes; no point is more than {worst:0} of 255 off; {left} of {all} pictures left out, and {impossible} had to be; 5% come less than {-order[(int)(order.Count * 0.95)]:0.0} ms before they are due, 5% more than {-order[order.Count / 20]:0.0}");
        Check.That(left <= fine, $"{what}: {left} of {all} pictures were left out instead of {fine:0}");
        Check.That(old <= seen.Count * (missing + 0.02), $"{what}: {old} times a picture was over already");
        Check.That(order[order.Count / 20] > -60, $"{what}: 5% come more than {-order[order.Count / 20]:0} ms too early");
        Check.That(order[(int)(order.Count * 0.95)] < late, $"{what}: 5% come more than {order[(int)(order.Count * 0.95)]:0} ms too late");
        return Math.Max(0, left - impossible);
    }

    // MARK: Checks

    /// <summary>The same two parts with every kind of fade, from beginning to end.</summary>
    private static async Task Blends(Engine engine)
    {
        var count = Films.At("count30.mp4");
        Part[] parts = [new(count, 2, 4), new(count, 8, 10)];
        var left = new Dictionary<Fade, int>();
        foreach (var fade in new[] { Fade.None, Fade.Black, Fade.Crossfade })
        {
            using var plan = new Plan(await Programme(engine, new Arrangement(parts, fade)));
            using var cinema = new Cinema(engine);
            await cinema.Open(plan.Show);
            cinema.Player.Play(1);
            await cinema.Finish(6);
            Check.Near(cinema.Player.Time, fade == Fade.Crossfade ? 3.5 : 4, 1e-6, $"{fade}: how long it takes");
            var sights = cinema.Sights;
            left[fade] = Compare(sights, plan, 1, $"{fade}");
            var (from, until) = plan.Join(0);
            var around = sights.Where(s => s.Video is not null && s.Time > from - 0.05 && s.Time < until + 0.05).ToList();
            Check.Note($"{fade}: around the cut there are {around.Count} pictures in {(around[^1].Time - around[0].Time) * 1000:0} ms, and {around.Zip(around.Skip(1)).Max(p => Ms(p.Second.At - p.First.At)):0} ms at most from one to the next");
            if (fade != Fade.Black) continue;
            var dark = around.Where(s => Brightest(s) <= 1).ToList();
            Check.Note($"{dark.Count} of them are black");
            Check.That(dark.Count > 0, "it never gets black");
        }
        Check.That(left[Fade.Black] <= left[Fade.None] + 3 && left[Fade.Crossfade] <= left[Fade.None] + 3, "more pictures are left out than at a plain cut");

        static int Brightest(Sight s)
        {
            var row = s.Tape.Read(s.Row);
            var most = 0;
            for (var i = 0; i < row.Length; i++) if (i % 4 != 3) most = Math.Max(most, row[i]);
            return most;
        }
    }

    /// <summary>Jumps, and single steps there and back. Outside of the fades, every picture has to be the same as without them.</summary>
    private static async Task Enters(Engine engine)
    {
        string count = Films.At("count30.mp4"), x264 = Films.At("x264.mp4");
        Part[] parts = [new(count, 2, 4), new(x264, 9, 11), new(x264, 3, 5), new(count, 12, 13)];
        var plain = await Programme(engine, parts);
        using var other = new Cinema(engine) { Whole = true };
        await other.Open(plain);
        foreach (var fade in new[] { Fade.Black, Fade.Crossfade })
        {
            using var plan = new Plan(await Programme(engine, new Arrangement(parts, fade)));
            using var cinema = new Cinema(engine) { Whole = true };
            var worst = 0.0;
            // The very first picture can already be a mixed one.
            var opening = Stopwatch.StartNew();
            var middle = (plan.Join(0).From + plan.Join(0).Until) / 2 + 0.04;
            await cinema.Open(plan.Show, middle);
            var opened = opening.Elapsed.TotalMilliseconds;
            Look(middle);
            List<double> ahead = [], back = [], jumps = [], fades = [];
            foreach (var join in new[] { 0, 1 })
            {
                var first = Math.Round(plan.Join(join).From * 30) - 3;
                await Go(first / 30);
                for (var i = 1; i <= 21; i++) ahead.Add(await Go((first + i) / 30));
                for (var i = 20; i >= 0; i--) back.Add(await Go((first + i) / 30));
            }
            var chance = new Random(5);
            for (var i = 0; i < 24; i++)
            {
                var (from, until) = plan.Join(chance.Next(3));
                fades.Add(await Go(from + chance.NextDouble() * (until - from)));
                var (p, time) = (chance.Next(4), 0.0);
                do time = plan.Start(p) + chance.NextDouble() * parts[p].Duration; while (plan.On(time).Any(q => plan.Share(q, time) < 1));
                jumps.Add(await Go(time));
                await other.Player.SeekAsync(plain.Start(p) + time - plan.Start(p));
                Check.That(cinema.Picture!.Pixels.AsSpan().SequenceEqual(other.Picture!.Pixels), $"{fade}: at {time:0.000} it isn't the same picture as without fades");
            }
            Check.Note($"{fade}: open in {opened:0} ms, a step ahead {ahead.Average():0.0} ms ({ahead.Max():0} at most), back {back.Average():0.0} ({back.Max():0}), a jump into a fade {fades.Average():0} ({fades.Max():0}), and elsewhere {jumps.Average():0} ({jumps.Max():0}); no point is more than {worst:0} of 255 off");

            async Task<double> Go(double time)
            {
                var start = Stopwatch.GetTimestamp();
                await cinema.Player.SeekAsync(time);
                var took = Ms(Stopwatch.GetTimestamp() - start);
                Look(time);
                return took;
            }

            void Look(double time)
            {
                Check.Near(cinema.Player.Time, time, 1e-9, $"{fade}: time");
                var off = plan.Off(cinema.Picture!, time);
                worst = Math.Max(worst, off);
                Check.That(off <= 3, $"{fade}: {off:0} of 255 off at {time:0.000}, with part {string.Join(" and ", cinema.Last.On.Select(o => $"{o.Part} at {o.Time:0.000}"))}");
            }
        }
    }

    private static async Task Holds(Engine engine)
    {
        string count = Films.At("count30.mp4"), x264 = Films.At("x264.mp4");
        var chance = new Random(12);
        foreach (var fade in new[] { Fade.Black, Fade.Crossfade })
        {
            using var plan = new Plan(await Programme(engine, new Arrangement([new(count, 2, 4), new(x264, 9, 11)], fade)));
            using var cinema = new Cinema(engine) { Whole = true };
            await cinema.Open(plan.Show);
            var player = cinema.Player;
            var (from, until) = plan.Join(0);
            var worst = 0.0;
            var waited = 0;
            var longest = 0.0;
            for (var i = 0; i < 10; i++)
            {
                await player.SeekAsync(from - 0.1);
                player.Play(1);
                var stop = from + chance.NextDouble() * (until - from);
                var watch = Stopwatch.StartNew();
                while (player.Time < stop && watch.ElapsedMilliseconds < 3000) await Task.Delay(1);
                player.Pause();
                var time = player.Time;
                // The part that comes may still be opening. Two pictures belong only where the plan has two.
                if (fade == Fade.Crossfade)
                {
                    var wanted = plan.On(time);
                    bool There() => cinema.Last.On.Select(o => o.Part).SequenceEqual(wanted);
                    if (!There())
                    {
                        var clock = Stopwatch.StartNew();
                        while (!There() && clock.ElapsedMilliseconds < 3000) await Task.Delay(1);
                        waited++;
                        longest = Math.Max(longest, clock.Elapsed.TotalMilliseconds);
                        Check.That(There(), $"{fade}: paused at {time:0.000}, part {string.Join(" and ", cinema.Last.On.Select(o => o.Part))} is on instead of {string.Join(" and ", wanted)}");
                    }
                }
                await Task.Delay(60);
                var last = cinema.Last;
                Check.Near(time, last.Time, 1e-6, $"{fade}: the time after pausing, and that of the picture on screen");
                Look();
                await Task.Delay(60);
                Check.That(cinema.Last == last, $"{fade}: another picture came after pausing");
                Check.Near(player.Time, time, 1e-9, $"{fade}: the time a little later");
                // Somebody makes the window larger or smaller meanwhile.
                player.Fit(400 + 37 * i, 420 - 19 * i, 1);
                await Task.Delay(80);
                Look();
                player.Fit(640, 360, 1);

                void Look()
                {
                    var off = plan.Off(cinema.Picture!, time);
                    worst = Math.Max(worst, off);
                    Check.That(off <= 3, $"{fade}: {off:0} of 255 off at {time:0.000} in {cinema.Picture!.Width}x{cinema.Picture.Height}");
                }
            }
            Check.Note($"{fade}: no point is more than {worst:0} of 255 off{(fade == Fade.Crossfade ? $", waited {waited} times, {longest:0} ms at most" : "")}");
            // Stopping in the middle again and again leaves nothing out, and nothing comes twice.
            await player.SeekAsync(from - 0.1);
            var before = cinema.Count - 1;
            for (var i = 0; i < 6; i++)
            {
                player.Play(1);
                await Task.Delay(chance.Next(40, 160));
                player.Pause();
                await Task.Delay(40);
            }
            var seen = cinema.Sights.Skip(before).ToList();
            // Pausing in a fade can replace a late picture with the one for that moment. The same pictures again still count twice.
            Check.That(seen.Zip(seen.Skip(1)).All(p => (p.Second.Time > p.First.Time && p.Second.Time < p.First.Time + 0.12) || (p.Second.Time == p.First.Time && !p.First.On.SequenceEqual(p.Second.On))),
                $"{fade}: it went from one to the next like this: {string.Join(" ", seen.Select(s => $"{s.Time:0.000}"))}");
        }
    }

    /// <summary>
    /// Every picture of the part that comes takes longer than its turn. Pausing used to keep the picture from before,
    /// because a fade's time is the moment that was asked for.
    /// </summary>
    private static async Task Lags(Engine engine)
    {
        Chips.Need();
        string count = Films.At("count30.mp4"), x264 = Films.At("x264.mp4");
        using var plan = new Plan(await Programme(engine, new Arrangement([new(count, 2, 4), new(x264, 9, 11)], Fade.Crossfade)));
        var opened = 0;
        // Windows reads back to the key picture before the part. Those pictures are not shown. Slowing them would keep the part closed
        // until after the fade, and a missing part was already replaced with the exact pictures.
        var after = plan.Show.Parts[1].Start + plan.Show.Video(1).Lead - 0.02;
        using var cinema = new Cinema(engine, make: software => new(software, share: true)
        {
            Judge = null,
            // Opening stays quick. Each picture that can be shown, after the first video, is slower than 30 of them a second.
            Spoil = () =>
            {
                var slow = Interlocked.Increment(ref opened) > 1;
                return picture =>
                {
                    if (slow && Takes(picture, after)) Thread.Sleep(60);
                    return picture;
                };
            },
        })
        { Whole = true };
        await cinema.Open(plan.Show);
        var player = cinema.Player;
        var (from, until) = plan.Join(0);
        var chance = new Random(12);
        var worst = 0.0;
        for (var i = 0; i < 10; i++)
        {
            await player.SeekAsync(from - 0.1);
            // So the part that comes is already open. Pausing is then about a late picture, not about one that is still missing.
            await Task.Delay(1500);
            player.Play(1);
            var stop = from + chance.NextDouble() * (until - from);
            var watch = Stopwatch.StartNew();
            while (player.Time < stop && watch.ElapsedMilliseconds < 3000) await Task.Delay(1);
            player.Pause();
            var time = player.Time;
            watch.Restart();
            while (watch.ElapsedMilliseconds < 3000 && !Belongs(time)) await Task.Delay(15);
            var last = cinema.Last;
            Check.Near(player.Time, time, 1e-9, "the time a little later");
            Check.Near(time, last.Time, 1e-6, "the time after pausing, and that of the picture on screen");
            var off = plan.Off(cinema.Picture!, time);
            worst = Math.Max(worst, off);
            Check.That(off <= 3, $"{off:0} of 255 off at {time:0.000}, with part {string.Join(" and ", last.On.Select(o => $"{o.Part} at {o.Time:0.000}"))}");
        }
        Check.Note($"no point is more than {worst:0} of 255 off");

        bool Belongs(double time)
        {
            var last = cinema.Last;
            var wanted = plan.On(time);
            if (Math.Abs(last.Time - time) > 1e-6 || !last.On.Select(o => o.Part).SequenceEqual(wanted)) return false;
            for (var p = 0; p < wanted.Length; p++)
            {
                var frames = plan.Show.Video(wanted[p]).Frames;
                if (frames.Index(last.On[p].Time) != frames.Index(plan.Show.SourceAt(wanted[p], time))) return false;
            }
            return true;
        }
    }

    /// <summary>Whether this picture is at or after a time, on Windows' clock.</summary>
    private static unsafe bool Takes(Com<IMFSample> picture, double time)
    {
        picture.Ptr->GetSampleTime(out var ticks);
        return ticks / 1e7 >= time;
    }

    /// <summary>In a wide window, an upright one, and one where both kinds of pictures leave something free.</summary>
    private static async Task Shapes(Engine engine)
    {
        Part[] parts = [new(Films.At("x264.mp4"), 3, 4.5), new(Films.At("tall.mp4"), 6, 7.5), new(Films.At("count30.mp4"), 9, 10.5), new(Films.At("rotated.mp4"), 12, 13.5)];
        foreach (var fade in new[] { Fade.Black, Fade.Crossfade })
        {
            using var plan = new Plan(await Programme(engine, new Arrangement(parts, fade)));
            using var cinema = new Cinema(engine, make: software => new(software) { Real = true, Patience = 1e9 }) { Whole = true };
            await cinema.Open(plan.Show);
            foreach (var (width, height) in new[] { (640, 360), (300, 500), (700, 700) })
            {
                cinema.Player.Fit(width, height, 1);
                var worst = 0.0;
                foreach (var join in new[] { 0, 1, 2 })
                    foreach (var part in new[] { 0.1, 0.45, 0.5, 0.8 })
                    {
                        var time = plan.Join(join).From + part * (plan.Join(join).Until - plan.Join(join).From);
                        await cinema.Player.SeekAsync(time);
                        var picture = cinema.Picture!;
                        Check.That((picture.Width, picture.Height) == (width, height), $"{picture.Width}x{picture.Height} instead of {width}x{height}");
                        var off = plan.Off(picture, time);
                        worst = Math.Max(worst, off);
                        Check.That(off <= 3, $"{fade} from {join} to {join + 1}, {part:0.00} of it, in {width}x{height}: {off:0} of 255 off");
                    }
                Check.Note($"{fade} in {width}x{height}: no point is more than {worst:0} of 255 off");
            }
        }
        // While it plays, nothing may change its size because of a fade.
        using var show = new Plan(await Programme(engine, new Arrangement(parts, Fade.Crossfade)));
        using var usual = new Cinema(engine);
        await usual.Open(show.Show);
        usual.Player.Play(1);
        await usual.Finish(8);
        Compare(usual.Sights, show, 1, "while it plays");
    }

    private static async Task Paces(Engine engine)
    {
        string count = Films.At("count30.mp4"), x264 = Films.At("x264.mp4"), fast = Films.At("fast60.mp4"), uneven = Films.At("uneven.mp4"), ntsc = Films.At("ntsc.mp4");
        Part[] parts = [new(count, 2, 3.5), new(fast, 1, 1.75, 0.5), new(uneven, 3, 5.4, 2), new(ntsc, 4, 5.5), new(x264, 6, 6.75, 0.5), new(count, 9, 9.75, 0.5)];
        foreach (var (fade, rate, from) in new[] { (Fade.Crossfade, 1.0, 0.0), (Fade.Crossfade, 2.0, 0.0), (Fade.Crossfade, 0.5, 4.0), (Fade.Black, 1.5, 0.0) })
        {
            using var plan = new Plan(await Programme(engine, new Arrangement(parts, fade)));
            using var cinema = new Cinema(engine);
            await cinema.Open(plan.Show, from);
            cinema.Player.Play(rate);
            await cinema.Finish((plan.Length - from) / rate + 2);
            Compare(cinema.Sights, plan, rate, $"{fade} at {rate}x");
            // The last two are in slow motion, so their own pictures change rarely. The fade has to go on all the same.
            var (begin, end) = plan.Join(4);
            var slow = cinema.Sights.Where(s => s.Time > begin && s.Time < end).ToList();
            if (slow.Count < 3) { Check.That(false, $"{fade} at {rate}x: only {slow.Count} pictures in slow motion"); continue; }
            var gaps = slow.Zip(slow.Skip(1)).Select(p => Ms(p.Second.At - p.First.At)).Order().ToList();
            Check.Note($"{fade} at {rate}x: in slow motion it takes {gaps[gaps.Count / 2]:0} ms from one to the next, {gaps[^1]:0} at most");
            Check.That(gaps[gaps.Count / 2] < 50, $"{fade} at {rate}x: a fade in slow motion moves in steps");
        }
    }

    /// <summary>One of these videos can only be entered every ten seconds. The last parts are so short that hardly any time is left to open the next one.</summary>
    private static async Task Places(Engine engine)
    {
        string longer = Films.At("long.mp4"), x264 = Films.At("x264.mp4");
        using var plan = new Plan(await Programme(engine, new Arrangement([new(longer, 3, 4.5), new(longer, 3.5, 5), new(longer, 14, 15.5), new(longer, 14, 15.5), new(x264, 8, 8.3), new(x264, 2, 2.3), new(x264, 6, 6.2)], Fade.Crossfade)));
        using var cinema = new Cinema(engine) { Whole = true };
        await cinema.Open(plan.Show);
        foreach (var join in new[] { 2, 0, 1, 3, 5, 4 })
        {
            var time = (plan.Join(join).From + plan.Join(join).Until) / 2;
            await cinema.Player.SeekAsync(time);
            Check.That(plan.Off(cinema.Picture!, time) <= 3, $"{plan.Off(cinema.Picture!, time):0} of 255 off at {time:0.000}");
        }
        cinema.Whole = false;
        await cinema.Player.SeekAsync(0);
        var before = cinema.Count - 1;
        cinema.Player.Play(1);
        await cinema.Finish(plan.Length + 2);
        Compare(cinema.Sights.Skip(before), plan, 1, "seven places");
        Check.Near(cinema.Player.Time, plan.Length, 1e-6, "time at the end");
    }

    /// <summary>
    /// On a large screen, and without a graphics chip, Windows enlarges small pictures. In a fade to a large one that has
    /// to be done here, and nobody may see the difference.
    /// </summary>
    private static async Task Wide(Engine engine)
    {
        string small = Films.At("x264.mp4"), big = Films.At("big.mp4");
        var size = (Width: 1920, Height: 1080);
        foreach (var real in new[] { false, true })
        {
            using var plan = new Plan(await Programme(engine, new Arrangement([new(small, 3, 4.5), new(small, 7, 8.5), new(big, 2, 3.5), new(small, 10, 11.5)], Fade.Crossfade)));
            using var cinema = new Cinema(engine, size.Width, size.Height, software => new(software) { Real = real, Patience = real ? 1e9 : 1 / 3.0 }) { Whole = true };
            await cinema.Open(plan.Show);
            // Before, in and after each of the fades: how large it is painted, and whether it is right.
            (double Time, bool Large)[] moments = [(0.5, real), (1.25, real), (1.75, real), (2.1, true), (2.4, true), (2.7, true), (3.1, true), (3.4, true), (3.8, real)];
            var said = new List<string>();
            foreach (var (time, large) in moments)
            {
                await cinema.Player.SeekAsync(time);
                var picture = cinema.Picture!;
                Check.That((picture.Width, picture.Height) == (large ? size : (640, 360)), $"it is painted with {picture.Width}x{picture.Height} at {time:0.00}");
                // Pictures are enlarged in a quicker way there, so the edges of the cells differ. In the middle they can't.
                var wanted = plan.Paint(time, (picture.Width, picture.Height));
                double worst = 0, edges = 0;
                for (var i = 0; i < wanted.Length; i++)
                {
                    int x = i / 4 % picture.Width, y = i / 4 / picture.Width, cell = picture.Width / 16;
                    if (i % 4 == 3) continue;
                    var off = Math.Abs(wanted[i] - picture.Pixels[i]);
                    edges = Math.Max(edges, off);
                    if (x % cell > cell / 4 && x % cell < cell * 3 / 4 && y > picture.Height / 16 && y < picture.Height * 3 / 16) worst = Math.Max(worst, off);
                }
                said.Add($"{time:0.00} {picture.Width}x{picture.Height} {worst:0} ({edges:0})");
                Check.That(worst <= 4, $"{worst:0} of 255 off inside a cell at {time:0.00}");
                Check.That(!real || edges <= 3, $"{edges:0} of 255 off at {time:0.00}");
            }
            Check.Note($"{(real ? "with a chip" : "without a chip")}, time, size, and how far the inside of the cells is off (and everything): {string.Join(", ", said)}");
            // It is a lot of work without a chip. But it has to move, and to be on time again after it. When something else on
            // this PC is busy at that moment, it gets another chance.
            cinema.Whole = false;
            for (var tries = 1; ; tries++)
            {
                await cinema.Player.SeekAsync(0);
                var before = cinema.Count;
                cinema.Player.Play(1);
                await cinema.Finish(plan.Length + 2);
                var seen = cinema.Sights.Skip(before).ToList();
                int? still = null;
                foreach (var join in new[] { 0, 1, 2 })
                {
                    var (from, until) = plan.Join(join);
                    var there = seen.Where(s => s.Time >= from && s.Time <= until).ToList();
                    var longest = there.Count < 2 ? double.PositiveInfinity : there.Zip(there.Skip(1)).Max(p => Ms(p.Second.At - p.First.At));
                    Check.Note($"{(real ? "with a chip" : "without a chip")}: {there.Count} pictures in fade {join + 1}, {longest:0} ms at most from one to the next");
                    if (there.Count <= 2 || longest >= 400) still ??= join + 1;
                }
                if (still is null) break;
                Check.That(tries < 3, $"fade {still} stands still, three times in a row");
            }
        }
    }

    private static async Task Deep(Engine engine)
    {
        if (!Mf.Has(PInvoke.MFT_CATEGORY_VIDEO_DECODER, PInvoke.MFVideoFormat_HEVC, input: true)) throw new NotHere("This PC has no HEVC decoder.");
        string small = Films.At("x264.mp4"), hdr = Films.At("hdr.mp4");
        foreach (var fade in new[] { Fade.Black, Fade.Crossfade })
        {
            using var plan = new Plan(await Programme(engine, new Arrangement([new(small, 3.5, 5), new(hdr, 10, 12), new(small, 7, 8.5)], fade)));
            using var cinema = new Cinema(engine) { Whole = true };
            await cinema.Open(plan.Show);
            var worst = 0.0;
            foreach (var join in new[] { 0, 1 })
                foreach (var part in new[] { -0.3, 0.2, 0.5, 0.9, 1.2 })
                {
                    var time = plan.Join(join).From + part * (plan.Join(join).Until - plan.Join(join).From);
                    await cinema.Player.SeekAsync(time);
                    var off = plan.Off(cinema.Picture!, time);
                    worst = Math.Max(worst, off);
                    Check.That(off <= 3, $"{fade}: {off:0} of 255 off at {time:0.000}");
                }
            Check.Note($"{fade}: no point is more than {worst:0} of 255 off");
            cinema.Whole = false;
            await cinema.Player.SeekAsync(0);
            var before = cinema.Count - 1;
            cinema.Player.Play(1);
            await cinema.Finish(plan.Length + 2);
            Compare(cinema.Sights.Skip(before), plan, 1, $"{fade} while it plays");
        }
    }

    /// <summary>A disk that has to wake up, for example. The part that goes stays alone then, and nothing stands still.</summary>
    private static async Task Waits(Engine engine)
    {
        Chips.Need();
        string count = Films.At("count30.mp4"), x264 = Films.At("x264.mp4");
        using var plan = new Plan(await Programme(engine, new Arrangement([new(count, 2, 9), new(x264, 9, 11)], Fade.Crossfade)));
        foreach (var plays in new[] { true, false })
        {
            // Every video but the first takes half a second longer.
            var opened = 0;
            using var cinema = new Cinema(engine, make: software => new(software, share: true)
            {
                Judge = null,
                Spoil = () =>
                {
                    if (Interlocked.Increment(ref opened) > 1) Thread.Sleep(500);
                    return picture => picture;
                },
            }) { Whole = true };
            // So early that nobody needs the next part yet, and then to a moment shortly before it comes.
            await cinema.Open(plan.Show, 0);
            var player = cinema.Player;
            await player.SeekAsync(6.3);
            player.Play(1);
            var watch = Stopwatch.StartNew();
            while (player.Time < 6.62 && watch.ElapsedMilliseconds < 3000) await Task.Delay(1);
            var alone = cinema.Last;
            if (opened < 2 || alone.On.Length > 1) throw new NotHere("It was opened before it was needed.");
            Check.That(alone.On is [{ Part: 0 }], $"there is part {string.Join(" and ", alone.On.Select(o => o.Part))} before the next one is open");
            if (!plays)
            {
                player.Pause();
                var time = player.Time;
                await Task.Delay(900);
                Check.Near(player.Time, time, 1e-9, "time after pausing");
                Check.That(cinema.Last.On.Length == 2 && plan.Off(cinema.Picture!, time) <= 3, $"paused: part {string.Join(" and ", cinema.Last.On.Select(o => o.Part))}, {plan.Off(cinema.Picture!, time):0} of 255 off");
                continue;
            }
            await Task.Delay(700);
            player.Pause();
            var seen = cinema.Sights.Where(s => s.Video is not null && s.Time > 6.3).ToList();
            var both = seen.FindIndex(s => s.On.Length > 1);
            Check.Note($"the next part comes {(both < 0 ? "never" : $"{(seen[both].Time - 6.5) * 1000:0} ms after it should have")}, and it takes {seen.Zip(seen.Skip(1)).Max(p => Ms(p.Second.At - p.First.At)):0} ms at most from one picture to the next");
            Check.That(both > 0 && seen[^1].On is [.., { Part: 1 }], "the next part never comes");
            Check.That(seen.Zip(seen.Skip(1)).Max(p => Ms(p.Second.At - p.First.At)) < 150, "it stood still");
        }
    }

    private static async Task Drops(Engine engine)
    {
        string count = Films.At("count30.mp4"), x264 = Films.At("x264.mp4");
        using var plan = new Plan(await Programme(engine, new Arrangement([new(count, 2, 4), new(x264, 9, 11)], Fade.Crossfade)));
        using var cinema = new Cinema(engine) { Whole = true };
        var player = cinema.Player;
        var chains = 0;
        player.Screen += _ => Interlocked.Increment(ref chains);
        await cinema.Open(plan.Show, 1.7);
        player.Reset = true;
        await Task.Delay(2600);
        Check.That(chains == 2 && player.Time == 1.7 && plan.Off(cinema.Picture!, 1.7) <= 3, $"paused in a fade: {chains} swap chains, {plan.Off(cinema.Picture!, 1.7):0} of 255 off");
        cinema.Whole = false;
        await player.SeekAsync(1);
        var before = cinema.Count - 1;
        player.Play(1);
        while (player.Time < 1.6) await Task.Delay(1);
        player.Reset = true;
        await cinema.Finish(5);
        Check.That(chains == 3, $"{chains} swap chains after the second time");
        var seen = cinema.Sights.Skip(before).Where(s => s.Video is not null).ToList();
        Check.Note($"the pictures stood still for {seen.Zip(seen.Skip(1)).Max(p => Ms(p.Second.At - p.First.At)):0} ms");
        Compare(seen, plan, 1, "while it plays", 0.4, late: 200);
    }

    private static async Task Ebbs(Engine engine)
    {
        var folder = Directory.CreateTempSubdirectory("sve-player-").FullName;
        string one = Path.Combine(folder, "a.mp4"), two = Path.Combine(folder, "b.mp4");
        using var cinema = new Cinema(engine);
        var longest = 0.0;
        for (var i = 0; i < 4; i++)
        {
            File.Copy(Films.At("x264.mp4"), one);
            File.Copy(Films.At("count30.mp4"), two);
            await cinema.Player.OpenAsync(new Arrangement([new(one, 0, 2), new(two, 7, 9), new(one, 5, 7)], Fade.Crossfade), 1.4, default);
            cinema.Player.Play(1);
            await Task.Delay(i % 2 == 0 ? 250 : 5);     // in the middle of the fade, and right before it
            cinema.Player.Close();
            var start = Stopwatch.GetTimestamp();
            foreach (var file in new[] { one, two })
                while (true)
                {
                    try { File.Delete(file); break; }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException && Ms(Stopwatch.GetTimestamp() - start) < 5000) { await Task.Delay(5); }
                }
            longest = Math.Max(longest, Ms(Stopwatch.GetTimestamp() - start));
        }
        Directory.Delete(folder, true);
        Check.Note($"the files can be deleted {longest:0} ms after closing them");
        Check.That(longest < 1000, "files are kept open for too long");

        string count = Films.At("count30.mp4"), x264 = Films.At("x264.mp4");
        var show = await Programme(engine, new Arrangement([new(count, 2, 4), new(x264, 9, 11)], Fade.Crossfade));
        await Round(5);
        var (handles, memory) = Now();
        await Round(25);
        var (after, more) = Now();
        Check.Note($"25 times open, play and close in a fade: {after - handles:+0;-0;0} handles, {(more - memory) / 1e6:+0.0;-0.0;0} MB");
        Check.That(after - handles < 100, "handles are left behind");
        Check.That(more - memory < 80e6, "memory is left behind");

        async Task Round(int times)
        {
            for (var i = 0; i < times; i++)
            {
                await cinema.Open(show, 1.4 + i % 5 * 0.1);
                cinema.Player.Play(1);
                await Task.Delay(100);
                cinema.Player.Close();
            }
            await Task.Delay(300);
        }

        static (int, long) Now()
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            using var self = Process.GetCurrentProcess();
            return (self.HandleCount, self.PrivateMemorySize64);
        }
    }

    private static async Task Songs(Engine engine)
    {
        string x264 = Films.At("x264.mp4"), silent = Films.At("silent.mp4"), song = Path.Combine(Films.Folder, "songs", "song.mp3"), gone = Path.Combine(Films.Folder, "songs", "nobody has this.mp3");
        using var cinema = new Cinema(engine);
        var player = cinema.Player;
        var failures = new ConcurrentQueue<string>();
        player.Failed += e => failures.Enqueue(e.Message);
        foreach (var (what, file, parts, fade) in new (string, string, Part[], Fade)[]
        {
            ("one part under a song", song, [new(x264, 2, 3)], Fade.None),
            ("a part without sound under a song", song, [new(silent, 2, 3)], Fade.None),
            ("a crossfade under a song", song, [new(x264, 2, 3.5), new(silent, 6, 7.5)], Fade.Crossfade),
            ("one part, and the song is gone", gone, [new(x264, 2, 3)], Fade.None),
            ("a crossfade, and the song is gone", gone, [new(x264, 2, 3.5), new(x264, 6, 7.5)], Fade.Crossfade),
        })
        {
            using var plan = new Plan(await Programme(engine, new Arrangement(parts, fade, new Song(file, "A song", 0.5))));
            await cinema.Open(plan.Show);
            var before = cinema.Count - 1;
            player.Play(1);
            await Task.Delay(100);
            // Only a part that is alone changes its volume while it plays.
            player.SetVolume(0.2);
            Check.Near(player.Sound.Volume, 1, 1e-9, $"{what}: volume");
            await cinema.Finish(plan.Length + 2);
            Check.Near(player.Time, plan.Length, 1e-6, $"{what}: time at the end");
            Compare(cinema.Sights.Skip(before), plan, 1, what);
        }
        Check.That(failures.IsEmpty, $"a failure was announced: {string.Join(" / ", failures)}");
    }
}
