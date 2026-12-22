using System.Diagnostics;
using System.Runtime.InteropServices;

namespace SimpleVideoEditor.Whole;

/// <summary>One of the test videos, whose every picture carries its own number.</summary>
/// <param name="Made">What make.sh calls it.</param>
/// <param name="Name">What it is called in the app.</param>
/// <param name="Beep">There is a beep every so many seconds.</param>
internal sealed record Sample(string Made, string Name, double Beep)
{
    /// <summary>When each picture comes up, and its number, as Windows itself reads the file. Some numbers come twice.</summary>
    public List<(double Time, int Number)> Pictures { get; init; } = [];
    /// <summary>The app lets a picture count from this long before its time.</summary>
    public const double Early = 0.002;
    public double Length => Pictures[^1].Time + (Pictures[^1].Time - Pictures[0].Time) / (Pictures.Count - 1);

    /// <summary>Which of its pictures is up at a time.</summary>
    public int IndexAt(double time) => Math.Max(0, Pictures.FindLastIndex(p => p.Time <= time + Early));
    public int At(double time) => Pictures[IndexAt(time)].Number;
}

/// <summary>A range of a video in the highlights.</summary>
internal sealed record Clip(Sample From, double Start, double End)
{
    public double Length => End - Start;
}

/// <summary>How one clip gives way to the next: at once, through black, or in a crossfade, which shows both and is that much shorter.</summary>
internal enum Between { Cut, Black, Both }

/// <summary>What Windows itself finds in a video.</summary>
/// <param name="Pictures">When each picture comes up, its number, and how bright its 16 cells are: 16 is black, and 235 is white.</param>
/// <param name="Beeps">When each beep begins.</param>
/// <param name="Notes">For every tenth of a second, how loud each of the test song's five notes is. 1 is as loud as it gets.</param>
/// <param name="Trouble">Why it can't be looked at, or null.</param>
internal sealed record Found(List<(double Time, int Number, byte[] Cells)> Pictures, List<double> Beeps, List<(double Time, double[] Loud)> Notes, string? Trouble);

/// <summary>What the highlights have to look and sound like, worked out from the list alone.</summary>
internal sealed class Expected
{
    /// <summary>When each picture is due, and its number. Where two clips overlap, the picture that shows more.</summary>
    public List<(double Time, int Number)> Pictures { get; } = [];
    /// <summary>When each beep begins that is loud enough to be found for sure.</summary>
    public List<double> Beeps { get; } = [];
    /// <summary>When each beep begins, also those that a fade makes quiet.</summary>
    public List<double> Heard { get; } = [];
    public List<double> Cuts { get; } = [];
    /// <summary>Where a fade leaves no number that can be read on the screen.</summary>
    public List<(double From, double To)> Unclear { get; } = [];
    public double Length { get; }

    private readonly Between between;
    private readonly List<(Clip Clip, double Start, double In, double Out)> placed = [];

    public Expected(IReadOnlyList<Clip> clips, Between between = Between.Cut)
    {
        this.between = between;
        for (var i = 0; i < clips.Count; i++)
        {
            var (clip, before, after) = (clips[i], Join(i - 1), Join(i));
            if (between == Between.Both) Length -= before;
            var start = Length;
            Cuts.Add(start);
            placed.Add((clip, start, before, after));
            var (from, to) = between == Between.Both ? (clip.Start + before / 2, clip.End - after / 2) : (clip.Start, clip.End);
            foreach (var (time, number) in clip.From.Pictures.Skip(clip.From.IndexAt(from)).TakeWhile(p => p.Time < to - 0.004))
                Pictures.Add((start + Math.Max(from, time) - clip.Start, number));
            for (var b = Math.Ceiling(clip.Start / clip.From.Beep) * clip.From.Beep; b < clip.End; b += clip.From.Beep)
            {
                Heard.Add(start + b - clip.Start);
                if (Level(placed[^1], Heard[^1]) > 0.6) Beeps.Add(Heard[^1]);
            }
            if (before > 0) Unclear.Add(between == Between.Both ? (start + before * 0.3, start + before * 0.7) : (start - before * 0.44, start + before * 0.44));
            Length += clip.Length;
        }

        // Half a second from each clip to the next, but never more than a third of either.
        double Join(int first) => between == Between.Cut || first < 0 || first + 1 >= clips.Count ? 0 : Math.Min(0.5, Math.Min(clips[first].Length, clips[first + 1].Length) / 3);
    }

    /// <summary>Which picture is due at a time.</summary>
    public int At(double time)
    {
        var i = Pictures.FindLastIndex(p => p.Time <= time + Sample.Early);
        return Pictures[Math.Max(0, i)].Number;
    }

    /// <summary>How much of a clip there is at a time while it's on. Through black, each clip has half of the time, and in the middle there is nothing for a sixth of it.</summary>
    private double Level((Clip Clip, double Start, double In, double Out) p, double time)
    {
        return Math.Min(Ramp(time - p.Start, p.In), Ramp(p.Start + p.Clip.Length - time, p.Out));
        double Ramp(double since, double join) => join == 0 ? 1 : Math.Clamp(between == Between.Black ? (since - join / 12) / (join * 5 / 12) : since / join, 0, 1);
    }

    /// <summary>How far the cells of a picture are from what they should be at this time, at most. The brightness goes from 16 to 235.</summary>
    public double Off(double time, byte[] cells)
    {
        var on = placed.Where(p => time > p.Start - 1e-4 && time < p.Start + p.Clip.Length - 1e-4).DefaultIfEmpty(placed[^1]).ToList();
        var best = double.MaxValue;
        // On the edge between two pictures either one is right, in each of the two clips.
        double[] edges = [0, -0.004, 0.004];
        foreach (var a in edges)
            foreach (var b in on.Count > 1 ? edges : [0])
            {
                var worst = 0.0;
                for (var cell = 0; cell < cells.Length; cell++)
                {
                    var light = 16.0;
                    for (var i = 0; i < on.Count; i++)
                    {
                        var number = on[i].Clip.From.At(on[i].Clip.Start + time - on[i].Start + (i == 0 ? a : b));
                        if ((number >> (cells.Length - 1 - cell) & 1) != 0) light += 219 * Level(on[i], time);
                    }
                    worst = Math.Max(worst, Math.Abs(light - cells[cell]));
                }
                best = Math.Min(best, worst);
            }
        return best;
    }

    /// <summary>Whether a fade is on.</summary>
    public bool Fading(double time) => placed.Any(p => time > p.Start && time < p.Start + p.Clip.Length && Level(p, time) < 1);

    /// <summary>
    /// Compares the notes in a finished video with the song that has to be under all of it: five seconds with a note each,
    /// again and again, which fade out during the last two seconds. Tells what is wrong, or null.
    /// </summary>
    public string? Song(List<(double Time, double[] Loud)> notes, double volume, out string summary)
    {
        var (wrong, compared, most) = (new List<string>(), 0, 0.0);
        foreach (var (time, loud) in notes)
        {
            var within = time % 1;
            // Every second begins with a chirp. And a beep is so loud that nothing else can be heard next to it.
            if (within is < 0.06 or > 0.899 || time + 0.1 > Length || Heard.Any(b => time + 0.1 > b - 0.02 && time < b + 0.08)) continue;
            var due = 0.3 * volume * Math.Clamp((Length - time - 0.05) / Math.Min(2, Length / 3), 0, 1);
            compared++;
            for (var i = 0; i < loud.Length; i++)
            {
                var off = loud[i] - (i == (int)(time % 5) ? due : 0);
                most = Math.Max(most, Math.Abs(off));
                if (Math.Abs(off) > 0.002 + due * 0.1) wrong.Add($"note {i + 1} is {loud[i]:0.0000} loud instead of {loud[i] - off:0.0000} at {time:0.0} s");
            }
        }
        summary = $"the song is heard at all {compared} moments that were compared, at most {most / (0.3 * volume) * 100:0} % louder or quieter than it should be";
        return compared < Length ? $"only {compared} moments could be compared" : wrong.Count == 0 ? null : $"{wrong.Count} times not: {string.Join(", ", wrong.Take(5))}";
    }
}

/// <summary>Reads the numbers off the screen, where a video fills all of it.</summary>
internal static unsafe class Numbers
{
    [DllImport("user32")] private static extern nint GetDC(nint window);
    [DllImport("gdi32")] private static extern nint CreateCompatibleDC(nint dc);
    [DllImport("gdi32")] private static extern nint CreateDIBSection(nint dc, int* info, uint use, out byte* bits, nint section, uint offset);
    [DllImport("gdi32")] private static extern nint SelectObject(nint dc, nint what);
    [DllImport("gdi32")] private static extern bool BitBlt(nint to, int x, int y, int width, int height, nint from, int fromX, int fromY, uint how);
    [DllImport("gdi32")] private static extern bool GdiFlush();

    [DllImport("dwmapi")] private static extern int DwmFlush();
    /// <summary>The dialog in front of a window, or the window itself when there is none.</summary>
    [DllImport("user32")] public static extern nint GetLastActivePopup(nint window);

    private static nint screen, memory;
    private static byte* pixels;
    private static int width, height;

    /// <summary>
    /// 16 black or white cells across the top quarter, the highest first. Below them everything is grey, which tells the
    /// very first picture from a dark screen. -1 if that isn't what is there.
    /// </summary>
    public static int Now()
    {
        if (screen == 0)
        {
            var whole = Tour.Desktop.Whole;
            (width, height) = (whole.Width, whole.Height);
            screen = GetDC(0);
            memory = CreateCompatibleDC(screen);
            var info = stackalloc int[10];
            (info[0], info[1], info[2], info[3]) = (40, width, -2, 1 | 32 << 16);
            SelectObject(memory, CreateDIBSection(memory, info, 0, out pixels, 0, 0));
        }
        BitBlt(memory, 0, 0, width, 1, screen, 0, height / 5, 0x00CC0020);     // below the app's buttons at the top
        BitBlt(memory, 0, 1, width, 1, screen, 0, height * 2 / 5, 0x00CC0020);
        GdiFlush();
        var number = 0;
        for (var i = 0; i < 16; i++)
        {
            var light = Light((int)((i + 0.5) * width / 16), 0);
            if (light is > 80 and < 170) return -1;
            number = number * 2 + (light > 125 ? 1 : 0);
        }
        var grey = 0;
        for (var i = 0; i < 40; i++) grey += Light(width / 3 + i * 7, 1);
        return grey / 40 is > 50 and < 130 ? number : -1;
    }

    private static int Light(int x, int row)
    {
        var p = pixels + (row * width + x) * 4;
        return (p[0] + p[1] + p[2]) / 3;
    }

    /// <summary>Every picture that was up during some seconds, and when it was first seen.</summary>
    public static Watched Watch(double seconds)
    {
        var seen = new List<(double, int)>();
        var clock = Stopwatch.StartNew();
        var looks = 0;
        double last = 0, longest = 0;
        while (true)
        {
            // Once for everything that Windows puts on the screen.
            DwmFlush();
            var at = clock.Elapsed.TotalSeconds;
            if (at >= seconds) return new(seen, looks, longest);
            var number = Now();
            looks++;
            (longest, last) = (Math.Max(longest, at - last), at);
            if (seen.Count == 0 || seen[^1].Item2 != number) seen.Add((at, number));
        }
    }

    /// <summary>Waits for a picture. Returns after how many seconds it was there, or null.</summary>
    public static double? Wait(Func<int, bool> fits, double seconds)
    {
        var clock = Stopwatch.StartNew();
        while (!fits(Now())) if (clock.Elapsed.TotalSeconds > seconds) return null;
        return clock.Elapsed.TotalSeconds;
    }
}

/// <param name="Looks">How often it was looked at the screen.</param>
/// <param name="Blind">The longest time between two looks, in seconds.</param>
internal sealed record Watched(List<(double At, int Number)> Seen, int Looks, double Blind)
{
    /// <summary>The first look at what was played. What is on the screen before it begins doesn't count, and the very first pictures can be gone before anybody looks.</summary>
    public (double At, int Number)? Begin(Expected due, double speed)
    {
        var early = due.Pictures.TakeWhile(p => p.Time < 0.4 * speed).Select(p => p.Number).ToHashSet();
        var i = Seen.FindIndex(s => early.Contains(s.Number));
        return i < 0 ? null : Seen[i];
    }

    /// <summary>Compares what was on the screen with what should have been.</summary>
    /// <param name="speed">How fast it was played.</param>
    /// <returns>What was wrong, or null.</returns>
    public string? Compare(Expected due, double speed, out string summary)
    {
        var seen = Begin(due, speed) is { } first ? Seen.SkipWhile(s => s.At < first.At).ToList() : [];
        if (seen.Count < 3) { summary = $"only {seen.Count} pictures"; return $"it never played: {string.Join(", ", Seen.Take(8).Select(s => $"#{s.Number} at {s.At:0.00} s"))}"; }
        var strange = new List<string>();
        var found = new List<(double At, double Due)>();
        var unclear = new List<double>();
        var next = 0;
        foreach (var (at, number) in seen)
        {
            if (number < 0 && due.Unclear.Count > 0) { unclear.Add(at); continue; }
            var i = due.Pictures.FindIndex(next, p => p.Number == number);
            // A picture that comes back, or one from somewhere else.
            // The cells and the grey under them are looked at one after the other. In a fade from black the cells can still be dark, and the grey isn't any more.
            if (i < 0 && number == 0 && due.Unclear.Count > 0) { unclear.Add(at); continue; }
            if (i < 0) { strange.Add($"#{number} at {at:0.000} s"); continue; }
            next = i;
            found.Add((at, due.Pictures[i].Time));
        }
        if (found.Count < 3) { summary = $"only {found.Count} pictures"; return $"wrong pictures: {string.Join(", ", strange.Take(8))}"; }
        // The clock of this test and the video's began at different moments, and only that difference may be there.
        var offs = found.Select(f => f.Due - f.At * speed).Order().ToList();
        var middle = offs[offs.Count / 2];
        // Only in the middle of a fade may there be no number.
        strange.AddRange(unclear.Where(at => !due.Unclear.Any(u => at * speed + middle > u.From - 0.08 && at * speed + middle < u.To + 0.08)).Select(at => $"no number at {at:0.000} s"));
        var late = found.Max(f => middle - (f.Due - f.At * speed)) / speed;
        var early = found.Max(f => f.Due - f.At * speed - middle) / speed;
        var gaps = found.Zip(found.Skip(1), (a, b) => (a.Due, Took: b.At - a.At)).OrderByDescending(g => g.Took).ToList();
        var passed = due.Pictures.Count(p => p.Time >= found[0].Due && p.Time <= found[^1].Due && !due.Unclear.Any(u => p.Time > u.From && p.Time < u.To));
        summary = $"{found.Count} of {passed} pictures seen in {found[^1].At - found[0].At:0.0} s, at most {late * 1000:0} ms late and {early * 1000:0} ms early, longest wait {gaps[0].Took * 1000:0} ms at {gaps[0].Due:0.00} s ({Looks} looks, {Blind * 1000:0} ms apart at most)";
        if (strange.Count > 0) return $"{strange.Count} wrong pictures: {string.Join(", ", strange.Take(6))}";
        var pace = (found[^1].Due - found[0].Due) / (found[^1].At - found[0].At) / speed;
        return Math.Abs(pace - 1) > 0.03 ? $"it runs at {pace:0.000} times the right speed" : null;
    }
}
