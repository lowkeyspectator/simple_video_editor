using System.Diagnostics;
using SimpleVideoEditor.Mp4;

namespace SimpleVideoEditor.Media.Tests;

/// <summary>Exports highlights in many ways and checks every picture and beep of the finished video.</summary>
internal static class Exports
{
    internal readonly record struct Clip(string File, double Start, double End, double Pace = 1, double Volume = 1);

    private static readonly string Folder = Directory.CreateTempSubdirectory("sve exports ").FullName;
    private static readonly Clip[] Usual = [new("x264.mp4", 3.5, 5), new("x264.mp4", 10.2, 12.2), new("x264.mp4", 7.1, 8)];
    private static readonly ExportSettings Small = new() { Height = 480 };

    public static async Task All(Engine engine)
    {
        await Test("Exports three clips", Usual, Small);
        await Test("Exports from different cameras", [new("x264.mp4", 3.5, 5), new("count30.mp4", 10.2, 12.2), new("fast60.mp4", 4.1, 5.3), new("mono44.mp4", 7.1, 8), new("x264.mkv", 1.1, 2.4), new("surround.mp4", 2.6, 3.4)], Small);
        await Test("Exports slow motion", [new("x264.mp4", 3.5, 5, 0.5), new("x264.mp4", 10.2, 11.2)], Small);
        await Test("Exports twice as fast", [new("x264.mp4", 3.5, 8.5, 2), new("x264.mp4", 10.2, 11.2)], Small);
        await Test("Exports quieter clips", [new("x264.mp4", 3.5, 5, 1, 0.25), new("x264.mp4", 10.2, 12.2, 1, 0), new("x264.mp4", 7.6, 8.6)], Small);
        await Test("Exports clips without sound among others", [new("silent.mp4", 3.5, 5), new("x264.mp4", 10.2, 12.2)], Small);
        await Test("Exports without any sound", [new("silent.mp4", 3.5, 5), new("ntsc.mp4", 1, 2)], Small);
        await Test("Exports at 60 fps", Usual, Small with { Fps = 60 });
        await Test("Exports at 24 fps", Usual, Small with { Fps = 24 });
        await Test("Exports at 29.97 fps", [new("ntsc.mp4", 1, 4)], Small);
        await Test("Exports a camera's uncompressed sound", [new("camera.mov", 3.5, 5), new("x264.mp4", 7.1, 8)], Small);
        await Test("Exports uneven footage", [new("uneven.mp4", 3.5, 6.5)], Small);
        await Test("Exports footage turned upright", [new("rotated.mp4", 3.5, 5), new("tall.mp4", 7.1, 8)], Small);
        await Test("Exports upright with black bars", Usual, Small with { Shape = Shape.Tall });
        await Test("Exports upright, cropped", Usual, Small with { Shape = Shape.Tall, Fill = true });
        await Test("Exports a square", Usual, Small with { Shape = Shape.Square });
        await Test("Exports upright footage in a wide picture", [new("tall.mp4", 3.5, 5)], Small with { Shape = Shape.Wide });
        await Test("Exports a video made by the Mac app", [new("macreel.mp4", 0.5, 4.2)], Small);
        await Test("Exports a trimmed video", [new("trimmed.mp4", 0, 2.3), new("trimmed.mp4", 7.6, 9)], Small);
        await Test("Exports full HD", [new("big.mp4", 3.3, 5.8), new("big.mp4", 7.2, 8)], new() { Height = 1080 });
        if (engine.MakesSmaller)
        {
            await Test("Exports HEVC", Usual, Small with { Smaller = true });
            await Test("Exports HEVC in full HD", [new("big.mp4", 3.7, 4.7)], new() { Height = 1080, Smaller = true });
            await Test("Exports HEVC upright", [new("tall.mp4", 3.5, 4.5)], new() { Height = 1080, Smaller = true });
            // Windows' own encoder would crash, so this becomes H.264.
            await Test("Exports what is too tall for HEVC", [new("tall.mp4", 3.5, 4)], new() { Height = 2160, Smaller = true });
        }
        await Test("Exports HDR footage", [new("hdr.mp4", 3.5, 5)], Small);
        await Test("Exports HEVC footage", [new("hevc-open.mp4", 3.9, 5)], Small);
        foreach (var name in new[] { "x264.mp4", "long.mp4", "hevc.mp4", "big.mp4", "count30.mp4", "rotated.mp4", "hdr.mp4", "macreel.mp4", "uneven.mp4" })
            await Test($"Copies {name} untouched", name switch
            {
                "big.mp4" => [new(name, 3.5, 5), new(name, 7.2, 9.2), new(name, 1.1, 2)],
                "macreel.mp4" => [new(name, 0.4, 2.1), new(name, 2.6, 4.2)],
                _ => [new(name, 3.5, 5), new(name, 10.2, 12.2), new(name, 7.1, 8)],
            }, ExportSettings.Original);

        await Test("Copies from three recordings untouched", [new("x264.mp4", 3.5, 5), new("long.mp4", 10.2, 12.2), new("count30nob.mp4", 1.1, 3)], ExportSettings.Original);
        await Test("Copies from two HEVC recordings untouched", [new("hevc.mp4", 3.5, 5), new("hevc-open.mp4", 10.2, 12.2), new("hevc.mp4", 7.1, 8)], ExportSettings.Original);
        await Test("Copies with and without sound untouched", [new("silent.mp4", 3.5, 5), new("x264.mp4", 10.2, 12.2), new("silent.mp4", 7.1, 8)], ExportSettings.Original);

        await Check.Run("Copies many clips that begin and end a little beside a picture", async () =>
        {
            var random = new Random(5);
            var clips = new List<Clip>();
            var numbers = new List<int>();
            while (clips.Count < 40)
            {
                int first = random.Next(500), count = random.Next(5, 40);
                clips.Add(new("x264.mp4", Beside(first), Beside(first + count)));
                numbers.AddRange(Enumerable.Range(first, count));
            }
            var file = Path.Combine(Folder, "many.mp4");
            var watch = Stopwatch.StartNew();
            await engine.ExportAsync(await Plan(engine, [.. clips], tidy: false), ExportSettings.Original, file);
            double length = Movie.Read(file).Duration, wanted = clips.Sum(c => c.End - c.Start);
            var took = watch.Elapsed.TotalSeconds;
            var seen = new Seen(file);
            var shown = seen.Lasting(length).Select(p => p.Number).ToList();
            Check.Note($"{clips.Count} clips, {length:0.000} s instead of {wanted:0.000}, in {took:0.0} s, {shown.Count} pictures ({seen.Pictures.Count - shown.Count} hidden)");
            Check.Near(length, numbers.Count / 30.0, 0.001, "length");
            Check.That(shown.SequenceEqual(numbers), $"it shows {Facts.Ranges(shown)} instead of {Facts.Ranges(numbers)}");
            File.Delete(file);

            double Beside(int picture) => Math.Max(0, picture / 30.0 + random.NextDouble() * 0.008 - 0.004);
        });
        await Check.Run("Cancels an export without leaving anything behind", async () =>
        {
            foreach (var settings in new[] { new ExportSettings { Height = 1080 }, ExportSettings.Original })
            {
                var folder = Directory.CreateDirectory(Path.Combine(Folder, "cancel")).FullName;
                var target = Path.Combine(folder, "old.mp4");
                File.WriteAllText(target, "still here");
                using var cancel = new CancellationTokenSource();
                var watch = new Stopwatch();
                var progress = new Direct(v => { if (v > 0.1 && !cancel.IsCancellationRequested) { watch.Start(); cancel.Cancel(); } });
                try { await engine.ExportAsync(await Plan(engine, [new("big.mp4", 0.1, 9)]), settings, target, progress, cancel.Token); Check.That(false, "wasn't cancelled"); }
                catch (OperationCanceledException) { }
                Check.Note($"stopped {watch.ElapsedMilliseconds} ms after it was asked to");
                Check.That(watch.ElapsedMilliseconds < 1500, "took too long to stop");
                Check.That(File.ReadAllText(target) == "still here", "the old file is gone");
                Check.That(Directory.GetFileSystemEntries(folder).Length == 1, "left something behind: " + string.Join(", ", Directory.GetFileSystemEntries(folder)));
            }
        });

        await Check.Run("Doesn't start when the file to replace is in use", async () =>
        {
            var target = Path.Combine(Folder, "busy.mp4");
            using var busy = File.Create(target);
            try { await engine.ExportAsync(await Plan(engine, Usual), Small, target); Check.That(false, "went ahead"); }
            catch (EditorException e) { Check.Note(e.Message); }
        });
        await Check.Run("Keeps the new video when the old one can't be replaced", async () =>
        {
            var folder = Directory.CreateDirectory(Path.Combine(Folder, "opened")).FullName;
            string target = Path.Combine(folder, "Game.mp4"), left = Path.Combine(folder, ".simple_video_editor-left.mp4");
            File.WriteAllText(target, "the old one");
            File.WriteAllText(left, "from last week");
            File.SetLastWriteTimeUtc(left, DateTime.UtcNow.AddDays(-7));
            FileStream? busy = null;
            var reel = await Plan(engine, [new("x264.mp4", 3.5, 5)]);
            // Somebody opens the old video while the new one is being made.
            string made;
            try { made = await engine.ExportAsync(reel, Small, target, new Direct(v => { if (v > 0.5) busy ??= File.OpenRead(target); })); }
            finally { busy?.Dispose(); }
            Check.That(made == Path.Combine(folder, "Game 2.mp4"), $"says that the new one is {made}");
            Check.That(File.ReadAllText(target) == "the old one", "the old file is gone");
            Check.That(Directory.GetFiles(folder).Select(f => Path.GetFileName(f)!).Order(StringComparer.Ordinal).SequenceEqual(["Game 2.mp4", "Game.mp4"]), "the folder holds " + string.Join(", ", Directory.GetFiles(folder)));
            Check.Near(Movie.Read(Path.Combine(folder, "Game 2.mp4")).Duration, 1.5, 0.05, "length");
        });
        await Check.Run("Copes with damaged recordings", () => Damage(engine));
        Directory.Delete(Folder, true);

        Task Test(string name, Clip[] clips, ExportSettings settings) => Check.Run(name, async () =>
        {
            if (clips.Any(c => c.File.StartsWith('h')) && !Mf.Has(Windows.Win32.PInvoke.MFT_CATEGORY_VIDEO_DECODER, Windows.Win32.PInvoke.MFVideoFormat_HEVC, input: true)) throw new NotHere("This PC has no HEVC decoder.");
            var reel = await Plan(engine, clips);
            var file = Path.Combine(Folder, name + ".mp4");
            var reported = new List<double>();
            var watch = Stopwatch.StartNew();
            Check.That(await engine.ExportAsync(reel, settings, file, new Direct(reported.Add)) == file, "has another name");
            var took = watch.Elapsed.TotalSeconds;
            Verify(reel, settings, file, took);
            Check.That(reported.Count > (took > 1 ? 3 : 0) && reported.Zip(reported.Skip(1)).All(p => p.Second >= p.First) && reported[^1] <= 1, "the progress jumps about: " + string.Join(" ", reported.Take(20).Select(r => r.ToString("0.00"))));
            Check.That(Directory.GetFiles(Folder).Length == 1, "left something behind: " + string.Join(", ", Directory.GetFiles(Folder)));
            File.Delete(file);
        });
    }

    /// <summary>Bad copies, and cards that were pulled out too early. The engine may say that it can't go on, but it must never crash or hang.</summary>
    private static async Task Damage(Engine engine)
    {
        var folder = Directory.CreateDirectory(Path.Combine(Folder, "damage")).FullName;
        var noisy = File.ReadAllBytes(Films.At("x264.mp4"));
        new Random(3).NextBytes(noisy.AsSpan(noisy.Length * 2 / 5, noisy.Length / 20));
        // With the index in front, a file seems to be complete even if its end is missing.
        var whole = Path.Combine(folder, "whole.mp4");
        Splicer.Join([new(Films.At("x264.mp4"), 0, 20)], whole);
        var cut = File.ReadAllBytes(whole);
        foreach (var (name, data) in new[] { ("noisy.mp4", noisy), ("short.mp4", cut[..(cut.Length * 3 / 5)]) })
        {
            var file = Path.Combine(folder, name);
            File.WriteAllBytes(file, data);
            MediaInfo video;
            try { video = await engine.OpenAsync(file); }
            catch (EditorException e) { Check.Note($"{name}: {e.Message}"); continue; }
            var numbers = new List<int>();
            var end = "";
            await Task.Run(() =>
            {
                using var gpu = new Gpu();
                using var eye = new Eye(gpu, video);
                try { for (var i = 0; i < video.Frames.Count; i++) numbers.Add(eye.Number(video.Frames.At(i))); }
                catch (Exception e) { end = $", then {e.GetType().Name}: {e.Message}"; }
            });
            Check.Note($"{name}: {video.Duration:0.0} s, numbers {Facts.Ranges(numbers)}{end}");
            Check.That(numbers.Take(200).Index().All(n => n.Item == n.Index), "even the good part is wrong");
            var picture = await engine.PictureAsync(new(file, 19, 160, 0));
            Check.Note($"a small picture of its end: {(picture is null ? "none" : "#" + Films.Number(picture))}; {(await engine.MomentsAsync(file)).Count} moments");
            foreach (var settings in new[] { Small, ExportSettings.Original })
            {
                var target = Path.Combine(folder, "made.mp4");
                var watch = Stopwatch.StartNew();
                try
                {
                    await engine.ExportAsync(await Plan(engine, [new(file, 7, 14)]), settings, target);
                    Check.Note($"exported in {watch.Elapsed.TotalSeconds:0.0} s: {Movie.Read(target).Duration:0.0} s");
                }
                catch (EditorException e) { Check.Note($"after {watch.Elapsed.TotalSeconds:0.0} s: {e.Message} {e.InnerException?.Message}"); }
                File.Delete(target);
            }
            Check.That(Directory.GetFiles(folder).Length == 2, "left something behind: " + string.Join(", ", Directory.GetFiles(folder)));
            File.Delete(file);
        }
    }

    internal sealed class Direct(Action<double> report) : IProgress<double> { public void Report(double value) => report(value); }

    /// <param name="tidy">Clips begin and end where a picture does, because the editor sees to that. Lists from other systems can be a little off.</param>
    internal static async Task<Reel> Plan(Engine engine, Clip[] clips, bool tidy = true, Finish? finish = null)
    {
        var files = new Dictionary<string, MediaInfo>();
        foreach (var file in clips.Select(c => Films.At(c.File)).Distinct()) files[file] = await engine.OpenAsync(file);
        var shots = clips.Select(c => (Clip: c, files[Films.At(c.File)].Frames)).Select(c => new Shot
        {
            Path = Films.At(c.Clip.File), Title = c.Clip.File, Start = tidy ? c.Frames.Snap(c.Clip.Start) : c.Clip.Start, End = tidy ? c.Frames.Snap(c.Clip.End) : c.Clip.End,
            Speed = c.Clip.Pace == 1 ? null : c.Clip.Pace, Volume = c.Clip.Volume == 1 ? null : c.Clip.Volume,
        }).ToList();
        return new(shots, shots.ToDictionary(s => s.Id, s => new Footage(s.Path, 0)), files, finish);
    }

    private static void Verify(Reel reel, ExportSettings settings, string file, double took)
    {
        var original = settings.IsOriginal;
        var first = reel.Pieces[0].Source;
        var turned = original && first.Movie!.Video!.Rotation != 0;
        var movie = Movie.Read(file);
        var seen = new Seen(file, original ? null : (w, h) => Reel.Place(first, (w, h), settings.Fill));
        var expected = new List<(double Time, int Number)>();
        if (original)
            foreach (var p in reel.Pieces)
                for (var i = p.Source.Frames.Index(p.Start); p.Source.Frames.At(i) < p.End - 0.004 && i < p.Source.Frames.Count; i++)
                {
                    expected.Add((p.At + p.Source.Frames.At(i) - p.Start, Films.NumberAt(p.Source, i)));
                    if (i + 1 == p.Source.Frames.Count) break;
                }
        else
        {
            var (count, seconds) = reel.Timing(settings);
            foreach (var (p, time) in reel.Pictures((count, seconds))) expected.Add((expected.Count * (double)seconds / count, Films.NumberAt(p.Source, p.Source.Frames.Index(time))));
            Check.That((seen.Width, seen.Height) == reel.Size(settings), $"it is {seen.Width}x{seen.Height} instead of {reel.Size(settings)}, and its index says {movie.Video!.Stored}");
        }
        var shown = seen.Lasting(movie.Duration);
        Check.Note($"{reel.Duration:0.00} s in {took:0.00} s, {shown.Count} pictures ({seen.Pictures.Count - shown.Count} hidden), {new FileInfo(file).Length / 1000} kB{(original ? $" (the window says {reel.Bytes / 1000})" : "")}, {movie.Video!.Codec}, beeps {string.Join(" ", seen.Beeps.Select(b => $"{b.At:0.000}/{b.Pitch:0}Hz/{b.Level:0.00}"))}");
        Check.That(Boxes.IndexFirst(file), "the index isn't in front");
        // Pictures with ten bits per colour can't be made again everywhere.
        if (original && Path.GetFileName(first.File) != "hdr.mp4") Check.That(shown.Count == seen.Pictures.Count, "the pictures at the cuts weren't made again");
        if (!original) Check.That(movie.Video!.Codec == (settings.Smaller && reel.Size(settings).Height <= 3072 ? "hvc1" : "avc1"), "another kind of video: " + movie.Video!.Codec);
        if (!original)
        {
            var video = movie.Video!;
            var notes = Box.In(video.Entries[0], 86, video.Entries[0].Length).Count(b => b.Type == "colr");
            Check.That(notes == 1 && video.Note is (1, 1, 1, false), $"{notes} colour notes, read as {video.Note}");
        }
        Check.That(shown.Count == expected.Count, $"{shown.Count} pictures instead of {expected.Count}: {Facts.Ranges([.. shown.Select(p => p.Number)])}");
        if (!turned)
        {
            var wrong = shown.Zip(expected).Where(p => ((p.First.Number ^ p.Second.Number) & p.First.Visible) != 0).ToList();
            Check.That(wrong.Count == 0, $"{wrong.Count} wrong pictures: {string.Join(", ", wrong.Take(8).Select(w => $"#{w.First.Number & w.First.Visible} instead of #{w.Second.Number & w.First.Visible} at {w.First.Time:0.000}"))}");
        }
        var late = shown.Zip(expected).Select(p => p.First.Time - p.Second.Time).DefaultIfEmpty().MaxBy(Math.Abs);
        Check.That(Math.Abs(late) < 0.002, $"a picture is {late * 1000:0.0} ms off");
        Check.Near(movie.Duration, reel.Duration, 0.05, "length");
        Check.That((movie.Sound is not null) == reel.HasSound, "sound");

        var beeps = new List<(double At, double Level)>();
        foreach (var p in reel.Pieces)
            foreach (var b in Films.BeepsOf(p.Source))
                if (b >= p.Start - 0.0005 && b < p.End - 0.03 && p.Shot.Loudness > 0) beeps.Add((p.At + (b - p.Start) / p.Shot.Pace, p.Shot.Loudness * Films.Loud(p.Source)));
        // Of a beep that begins right before a cut, only a click is left. And copied sound is cut in packets of 21 ms, so up
        // to half a packet of a beep on the other side of a cut can be left as well.
        var seams = reel.Starts.Append(reel.Duration).Concat(reel.Pieces.SelectMany(p => Films.SeamsOf(p.Source).Select(s => p.At + s - p.Start))).ToList();
        var heard = seen.Beeps.Where(h => !seams.Exists(s => h.At > s - 0.032 && h.At < s + (original ? 0.017 : -0.001)) || beeps.Exists(b => Math.Abs(b.At - h.At) < 0.017)).ToList();
        Check.That(heard.Count == beeps.Count, $"{heard.Count} beeps instead of {beeps.Count}: expected {string.Join(" ", beeps.Select(b => $"{b.At:0.000}"))}");
        // Slowing sound down without changing its pitch blurs the moment it begins.
        var slow = reel.Pieces.Any(p => p.Shot.Pace != 1);
        var slack = original ? 0.0165 : slow ? 0.02 : 0.004;
        foreach (var (h, b) in heard.Zip(beeps))
        {
            // At the very beginning the sound fades in for a moment, because that is how AAC works.
            Check.Near(h.At, b.At, b.At < 0.05 ? 0.06 : slack, "beep");
            if (b.At > 0.05) Check.Near(h.Pitch, 1000, 25, "pitch");
            if (!original) Check.Near(h.Level, b.Level, slow ? 0.12 : 0.06, "level");
        }
    }
}
