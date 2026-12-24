namespace SimpleVideoEditor;

/// <summary>How long something still takes, judged by how fast it went lately.</summary>
public sealed class Pace
{
    // Long enough that one slow clip doesn't throw it off, short enough to follow a change.
    private const double Window = 20;

    private readonly Queue<(double At, double Progress)> samples = new();
    private (double At, double Progress)? first;
    private double last, slept;

    /// <summary>Seconds still to go. Null while nobody can tell.</summary>
    public double? Left { get; private set; }

    /// <param name="now">Seconds on a steady clock.</param>
    /// <param name="progress">From 0 to 1.</param>
    public void Note(double now, double progress)
    {
        var passed = first is null ? 0 : now - last;
        last = now;
        // The PC slept or the app stood still. That was not slow work.
        if (passed > 10) { slept += passed; passed = 0; }
        var at = now - slept;
        // All of it starts over.
        if (samples.Count > 0 && progress < samples.Last().Progress) { samples.Clear(); first = null; }
        var start = first ??= (at, progress);
        samples.Enqueue((at, progress));
        while (at - samples.Peek().At > Window) samples.Dequeue();

        var (then, done) = samples.Peek();
        if (at - start.At < 3 || progress - start.Progress < 0.01 - 1e-9 || progress <= done || at <= then)
        {
            Left = null;
            return;
        }
        var estimate = (1 - progress) * (at - then) / (progress - done);
        // Counts down evenly and drifts towards the new estimate, unless that one is far off.
        if (Left is { } shown && Math.Max(0, shown - passed) is var ticked && estimate >= ticked / 2 && estimate <= ticked * 2)
            estimate = ticked + (estimate - ticked) / 5;
        Left = estimate;
    }

    public static string Text(double? left)
    {
        if (left is not { } seconds) return "Working out the time left…";
        if (seconds < 10) return "A few seconds left";
        if (seconds < 55) return $"About {Round(seconds / 10) * 10} seconds left";
        if (seconds < 90) return "About 1 minute left";
        var minutes = Round(seconds / 60);
        if (minutes < 60) return $"About {minutes} minutes left";
        // In fives, so an hour never has 60 minutes.
        var (hours, rest) = Math.DivRem(Round(seconds / 300) * 5, 60);
        var whole = hours == 1 ? "1 hour" : $"{hours} hours";
        return rest == 0 ? $"About {whole} left" : $"About {whole} {rest} minutes left";

        static int Round(double value) => (int)Math.Round(value, MidpointRounding.AwayFromZero);
    }
}
