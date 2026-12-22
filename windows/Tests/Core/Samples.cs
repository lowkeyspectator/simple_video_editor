using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using SimpleVideoEditor.Mp4;

namespace SimpleVideoEditor.Tests;

/// <summary>The videos made by Tests/videos/make.sh, and what ffmpeg sees and hears in a video, as a second opinion on our own code.</summary>
internal static class Samples
{
    private static readonly string? Folder = Environment.GetEnvironmentVariable("VIDEOS");
    /// <summary>Where joined videos are left, so they can be tried on other systems too.</summary>
    private static readonly string? Keep = Environment.GetEnvironmentVariable("JOINED");

    public static string Get(string name)
    {
        Assert.SkipWhen(Folder is null, "VIDEOS doesn't name a folder with the test videos.");
        return Path.GetFullPath(Path.Combine(Folder!, name));
    }

    /// <summary>Videos that other systems made. They are kept with the tests, because only those systems can make them.</summary>
    public static string Other(string name)
    {
        for (var folder = new DirectoryInfo(AppContext.BaseDirectory); folder is not null; folder = folder.Parent)
            if (Path.Combine(folder.FullName, "Tests", "videos", "others", name) is var file && File.Exists(file)) return file;
        throw new FileNotFoundException("It isn't above " + AppContext.BaseDirectory, name);
    }

    public static string Output(string name)
    {
        var folder = Keep ?? Path.Combine(Path.GetTempPath(), "simple_video_editor-tests");
        Directory.CreateDirectory(folder);
        return Path.GetFullPath(Path.Combine(folder, name));
    }

    /// <summary>Every picture in the order it is shown: when it appears, and the number drawn in it.</summary>
    public static List<(double Time, int Number)> Pictures(string file) => Remembered(file, "pictures", () => Look(file));

    private static List<(double Time, int Number)> Look(string file)
    {
        var cells = Task.Run(() => Run("ffmpeg", "-v", "error", "-i", file, "-map", "0:v:0", "-vf", "crop=iw:4:0:ih/8-2,scale=16:1:flags=area,format=gray", "-fps_mode", "passthrough", "-enc_time_base", "-1", "-f", "rawvideo", "-"));
        var times = Text(Run("ffprobe", "-v", "error", "-select_streams", "v:0", "-show_entries", "frame=best_effort_timestamp_time", "-of", "csv=p=0", file))
            .Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => double.Parse(l.Trim().TrimEnd(','), CultureInfo.InvariantCulture)).ToList();
        var pictures = cells.Result;
        Assert.Equal(times.Count, pictures.Length / 16);
        return [.. times.Select((t, i) => (t, pictures.AsSpan(i * 16, 16).ToArray().Aggregate(0, (n, cell) => n * 2 + (cell > 127 ? 1 : 0))))];
    }

    /// <summary>The pictures people see. Those hidden by joining last a millionth of a second.</summary>
    public static List<(double Time, int Number)> Seen(string file) => Remembered(file, "seen", () =>
    {
        var all = Pictures(file);
        var end = double.TryParse(Probe(file, "v:0", "stream=duration"), CultureInfo.InvariantCulture, out var d) ? d : double.MaxValue;
        return (List<(double Time, int Number)>)[.. all.Where((p, i) => (i + 1 < all.Count ? all[i + 1].Time : end) - p.Time > 0.0005)];
    });

    // The recordings are looked at again and again. Videos made by a test are new each time.
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, Lazy<object>> known = new();
    private static T Remembered<T>(string file, string what, Func<T> look) where T : notnull =>
        Folder is not null && file.StartsWith(Path.GetFullPath(Folder), StringComparison.Ordinal) ? (T)known.GetOrAdd(what + file, _ => new(() => look())).Value : look();

    private static string Probe(string file, string stream, string entry) =>
        Text(Run("ffprobe", "-v", "error", "-select_streams", stream, "-show_entries", entry, "-of", "csv=p=0", file)).Trim().TrimEnd(',');

    /// <summary>The frame rate other programs will believe it has.</summary>
    public static string Rate(string file) => Probe(file, "v:0", "stream=r_frame_rate,avg_frame_rate").Replace(",", " or ", StringComparison.Ordinal) + " fps";

    /// <summary>Stands in for Windows: makes pictures next to a cut again.</summary>
    public static IReadOnlyList<string>? Remake(Movie like, IReadOnlyList<Patch> patches, IProgress<double>? progress, CancellationToken cancel)
    {
        var folder = Directory.CreateTempSubdirectory("patches-").FullName;
        var format = Probe(like.Path, "v:0", "stream=pix_fmt");
        var counts = patches.SelectMany(p => p.Pictures).Select(p => p.File).Distinct().ToDictionary(f => f, f => new Counter(Movie.Read(f).Video!));
        return [.. patches.Select((patch, n) =>
        {
            // Neighbouring pictures of one file.
            var runs = new List<(string File, int From, int To)>();
            foreach (var (file, time) in patch.Pictures)
            {
                var i = counts[file].At(time);
                if (runs.Count > 0 && runs[^1].File == file && runs[^1].To + 1 == i) runs[^1] = runs[^1] with { To = i }; else runs.Add((file, i, i));
            }
            var chosen = string.Concat(runs.Select((r, k) => $"[{k}:v:0]select='between(n,{r.From},{r.To})',setpts=N/30/TB[p{k}];"));
            var made = Path.Combine(folder, $"{n}.mp4");
            string[] codec = like.Video!.Codec.StartsWith("avc", StringComparison.Ordinal)
                ? ["-c:v", "libx264", "-preset", "veryfast", "-crf", "12", "-bf", "2", "-g", "600"]
                : ["-c:v", "libx265", "-preset", "superfast", "-x265-params", "log-level=none:keyint=600", "-crf", "14", "-tag:v", "hvc1"];
            Run("ffmpeg", ["-v", "error", "-nostdin", "-y", .. runs.SelectMany(r => (string[])["-noautorotate", "-ignore_editlist", "1", "-i", r.File]),
                "-filter_complex", $"{chosen}{string.Concat(runs.Select((_, k) => $"[p{k}]"))}concat=n={runs.Count}:v=1:a=0,settb=1/30,setpts=N[o]", "-map", "[o]", "-fps_mode", "passthrough", "-enc_time_base", "1:30", "-pix_fmt", format, .. codec, made]);
            progress?.Report((n + 1.0) / patches.Count);
            return made;
        })];
    }

    /// <summary>Counts all pictures in a file in the order they are shown, as ffmpeg does when it ignores the file's edit list.</summary>
    private sealed class Counter(Track track)
    {
        private readonly long[] shown = [.. Enumerable.Range(0, track.Count).Select(track.ShownAt).Order()];

        public int At(double time)
        {
            var part = track.Timeline.Last(p => p.At <= time + 0.0004);
            var i = Array.FindLastIndex(shown, s => s <= part.Media + (time - part.At + 0.0004) * track.Timescale);
            Assert.True(i >= 0);
            return i;
        }
    }

    /// <summary>When each beep starts, on the video's own timeline.</summary>
    public static List<double> Beeps(string file) => [.. Remembered(file, "beeps", () => Listen(file))];

    private static List<double> Listen(string file)
    {
        // Sound that starts late or has a gap is filled up with silence, so that counting samples gives the time.
        var data = MemoryMarshal.Cast<byte, short>(Run("ffmpeg", "-v", "error", "-i", file, "-map", "0:a:0", "-af", "aresample=48000:async=1:min_hard_comp=0.01:first_pts=0", "-ac", "1", "-f", "s16le", "-"));
        var beeps = new List<double>();
        var quiet = 48000;
        for (var i = 0; i < data.Length; i++)
        {
            if (Math.Abs((int)data[i]) <= 3000) { quiet++; continue; }
            if (quiet > 4800) beeps.Add(i / 48000.0);
            quiet = 0;
        }
        return beeps;
    }

    public static string Text(byte[] data) => System.Text.Encoding.UTF8.GetString(data);

    public static byte[] Run(string program, params string[] arguments)
    {
        using var process = Process.Start(new ProcessStartInfo(program, arguments) { RedirectStandardOutput = true, RedirectStandardError = true })!;
        var problems = process.StandardError.ReadToEndAsync();
        using var output = new MemoryStream();
        process.StandardOutput.BaseStream.CopyTo(output);
        process.WaitForExit();
        Assert.True(process.ExitCode == 0 && problems.Result.Trim().Length == 0, $"{program} {string.Join(' ', arguments)}\n{problems.Result}");
        return output.ToArray();
    }
}
