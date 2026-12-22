using SimpleVideoEditor.Sound;

namespace SimpleVideoEditor;

/// <summary>How loud a video is, a few seconds at a time, so even one of several hours shows its sound at once.</summary>
public static class Levels
{
    /// <summary>Levels a second. That is enough for the closest zoom, so zooming never has to listen again.</summary>
    public const int Rate = 400;
    /// <summary>Seconds in one block, and how many levels that is.</summary>
    public const int Seconds = 8, Count = Rate * Seconds;

    /// <summary>The loudest sample, from 0 to 1, in every 1/400 of a second. An array for each block.</summary>
    public static float[][] Read(ISoundSource sound, int first, int blocks, CancellationToken cancel = default)
    {
        var levels = new float[blocks][];
        for (var i = 0; i < blocks; i++) levels[i] = new float[Count];
        long begin = (long)first * Count, end = begin + (long)blocks * Count;
        sound.Seek(first * Seconds);
        while (sound.Read() is var (at, samples))
        {
            cancel.ThrowIfCancellationRequested();
            var data = samples.Span;
            var channels = sound.Channels;
            // Placed by its own time, so a gap or a late start in the sound doesn't shift what follows.
            var position = (long)Math.Round(at * sound.Rate);
            var length = data.Length / channels;
            for (var i = (int)Math.Clamp(-position, 0, length); i < length;)
            {
                var slot = (position + i) * Rate / sound.Rate;
                if (slot >= end) return levels;
                var next = (int)Math.Min(length, ((slot + 1) * sound.Rate + Rate - 1) / Rate - position);
                if (slot >= begin)
                {
                    ref var level = ref levels[(slot - begin) / Count][(slot - begin) % Count];
                    // Every channel counts by itself: mixed together, they could cancel each other out.
                    foreach (var sample in data[(i * channels)..(next * channels)])
                        if (Math.Abs(sample) is var loud && loud > level) level = Math.Min(1, loud);
                }
                i = next;
            }
        }
        return levels;
    }
}

/// <summary>The sound along the trim strip. Like the editor, it lives on the interface's thread, and slow work happens elsewhere.</summary>
public sealed class Waveform(IMedia media)
{
    // Half an hour of sound and three megabytes.
    private const int Most = 256;
    // What is read at once, so a long stretch appears bit by bit.
    private const int Some = 15;
    /// <summary>A strip that shows more seconds than this has no sound. Each bar would stand for a long time, and reading it takes too long.</summary>
    public const int Longest = Most / 2 * Levels.Seconds;
    private readonly Dictionary<int, float[]> blocks = [];
    private string? file;
    private (int From, int To)? wanted;
    private CancellationTokenSource? loading;

    /// <summary>More of the sound is known, or another video is open, so it should be drawn again.</summary>
    public event Action? Changed;

    /// <summary>Whether there is any sound to draw.</summary>
    public bool Any => blocks.Count > 0;

    /// <summary>To be called whenever the strip moves or zooms: reads the sound in view, and then half as much on both sides.</summary>
    /// <param name="video">The file that is open, or null.</param>
    public async void Show(string? video, double origin, double span)
    {
        if (span > Longest) video = null;
        if (video != file)
        {
            loading?.Cancel();
            (file, wanted) = (video, null);
            blocks.Clear();
            Changed?.Invoke();
        }
        if (video is null || !(span > 0)) return;
        (int From, int To) near = Around(0), wide = Around(span / 2);
        if (wide == wanted) return;
        var first = wanted is null;
        wanted = wide;
        loading?.Cancel();
        var cancel = (loading = new()).Token;
        try
        {
            // Zooming asks many times a second. Only where it rests is worth listening to.
            if (!first) await Task.Delay(60, cancel);
            foreach (var (from, to) in new[] { near, wide })
                for (var block = from; block <= to; block++)
                {
                    if (blocks.ContainsKey(block)) continue;
                    var last = block;
                    while (last < to && last - block < Some - 1 && !blocks.ContainsKey(last + 1)) last++;
                    var levels = await media.LevelsAsync(video, block, last - block + 1, cancel);
                    if (cancel.IsCancellationRequested || levels is null) return;
                    for (var i = 0; i < levels.Length; i++) blocks[block + i] = levels[i];
                    block = last;
                    Forget(wide);
                    Changed?.Invoke();
                }
        }
        catch (Exception) { }       // the strip works without it, too

        (int, int) Around(double more) => ((int)Math.Max(0, (origin - more) / Levels.Seconds), (int)Math.Max(0, (origin + span + more) / Levels.Seconds));
    }

    private void Forget((int From, int To) near)
    {
        if (blocks.Count <= Most) return;
        foreach (var far in blocks.Keys.Where(b => b < near.From || b > near.To).OrderByDescending(b => Math.Max(near.From - b, b - near.To)).Take(blocks.Count - Most * 3 / 4).ToList()) blocks.Remove(far);
    }

    /// <summary>
    /// Bars for a strip of some width: where each begins, how wide it is, and how high, from 0 to 1. They stand at fixed
    /// times, so they move along with the pictures instead of flickering while the strip scrolls. The first can begin a
    /// little before the strip. There is none where the sound isn't known yet.
    /// </summary>
    public IEnumerable<(double X, double Width, double Height)> Bars(double origin, double span, double width)
    {
        if (blocks.Count == 0 || !(span > 0) || !(width > 1)) yield break;
        double from = origin * Levels.Rate, step = width / (span * Levels.Rate);     // the width of one level
        var each = 1;
        while (each * step < 3) each *= 2;
        for (var bar = (long)Math.Floor(Math.Max(0, from) / each); bar * each < from + span * Levels.Rate; bar++)
        {
            float level = -1;
            for (var i = bar * each; i < (bar + 1) * each;)
            {
                var end = Math.Min((bar + 1) * each, (i / Levels.Count + 1) * Levels.Count);
                if (blocks.TryGetValue((int)(i / Levels.Count), out var block))
                    foreach (var one in block.AsSpan((int)(i % Levels.Count), (int)(end - i))) level = Math.Max(level, one);
                i = end;
            }
            // The square root lets speech show next to a cheer.
            if (level >= 0) yield return ((bar * each - from) * step, each * step - 1, Math.Sqrt(level));
        }
    }
}
