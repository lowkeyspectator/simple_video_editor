using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;

namespace SimpleVideoEditor.Tests;

/// <summary>The videos made by Tests/videos/make.sh, and what ffmpeg sees and hears in a video, as a second opinion on our own code.</summary>
internal static class Footage
{
    private static readonly string? Folder = Environment.GetEnvironmentVariable("VIDEOS");
    /// <summary>Where joined videos are left, so they can be tried on other systems too.</summary>
    private static readonly string? Keep = Environment.GetEnvironmentVariable("JOINED");

    public static string Get(string name)
    {
        Assert.SkipWhen(Folder is null, "VIDEOS doesn't name a folder with the test videos.");
        return Path.GetFullPath(Path.Combine(Folder!, name));
    }

    public static string Output(string name)
    {
        var folder = Keep ?? Path.Combine(Path.GetTempPath(), "simple_video_editor-tests");
        Directory.CreateDirectory(folder);
        return Path.GetFullPath(Path.Combine(folder, name));
    }

    /// <summary>Every picture in the order it is shown: when it appears, and the number drawn in it.</summary>
    public static List<(double Time, int Number)> Pictures(string file)
    {
        var cells = Task.Run(() => Run("ffmpeg", "-v", "error", "-i", file, "-map", "0:v:0", "-vf", "crop=iw:4:0:ih/8-2,scale=16:1:flags=area,format=gray", "-fps_mode", "passthrough", "-enc_time_base", "-1", "-f", "rawvideo", "-"));
        var times = Text(Run("ffprobe", "-v", "error", "-select_streams", "v:0", "-show_entries", "frame=best_effort_timestamp_time", "-of", "csv=p=0", file))
            .Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => double.Parse(l.Trim().TrimEnd(','), CultureInfo.InvariantCulture)).ToList();
        var pictures = cells.Result;
        Assert.Equal(times.Count, pictures.Length / 16);
        return [.. times.Select((t, i) => (t, pictures.AsSpan(i * 16, 16).ToArray().Aggregate(0, (n, cell) => n * 2 + (cell > 127 ? 1 : 0))))];
    }

    /// <summary>The pictures people see. Those hidden by joining last a millionth of a second.</summary>
    public static List<(double Time, int Number)> Seen(string file)
    {
        var all = Pictures(file);
        return [.. all.Where((p, i) => i + 1 == all.Count || all[i + 1].Time - p.Time > 0.0005)];
    }

    /// <summary>When each beep starts, counted in samples from the beginning of the sound.</summary>
    public static List<double> Beeps(string file)
    {
        var data = MemoryMarshal.Cast<byte, short>(Run("ffmpeg", "-v", "error", "-i", file, "-map", "0:a:0", "-ac", "1", "-ar", "48000", "-f", "s16le", "-"));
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
