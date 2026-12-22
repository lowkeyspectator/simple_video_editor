using System.Diagnostics;

namespace SimpleVideoEditor.Media.Tests;

/// <summary>For checks that this machine can't do.</summary>
internal sealed class NotHere(string why) : Exception(why);

/// <summary>Runs checks one after another and prints how each went.</summary>
internal static class Check
{
    /// <summary>Run only the checks whose name contains one of these words, with | between them.</summary>
    public static string? Only;

    private static readonly List<string> problems = [], failed = [];
    private static int passed, skipped;

    public static async Task Run(string name, Func<Task> check)
    {
        if (Only is not null && !Only.Split('|').Any(word => name.Contains(word, StringComparison.OrdinalIgnoreCase))) return;
        problems.Clear();
        var watch = Stopwatch.StartNew();
        var result = "PASS";
        try { await check().WaitAsync(TimeSpan.FromMinutes(2)); }
        catch (NotHere e) { result = "NOT TESTED HERE"; skipped++; Note(e.Message); }
        catch (Exception e) { problems.Add(string.Join("\n", e.ToString().Split('\n').Where(l => !l.Contains("System.Threading") && !l.Contains("End of stack")).Take(9)).Trim()); }
        if (problems.Count > 0) { result = "FAIL"; failed.Add(name); }
        else if (result == "PASS") passed++;
        Console.WriteLine($"{result}  {name}  ({watch.Elapsed.TotalSeconds:0.0} s)");
        foreach (var p in problems.Take(12)) Console.WriteLine("      " + p.Replace("\n", "\n      "));
        if (problems.Count > 12) Console.WriteLine($"      and {problems.Count - 12} more");
    }

    public static Task Run(string name, Action check) => Run(name, () => Task.Run(check));

    public static void That(bool right, string otherwise) { if (!right) problems.Add(otherwise); }
    public static void Near(double found, double wanted, double slack, string what) => That(Math.Abs(found - wanted) <= slack, $"{what}: {found:0.0000} instead of {wanted:0.0000}");
    public static void Note(string text) => Console.WriteLine("      " + text);

    public static int Finish()
    {
        Console.WriteLine($"\n{passed} passed, {failed.Count} failed, {skipped} not tested on this machine");
        foreach (var name in failed) Console.WriteLine("  failed: " + name);
        return failed.Count;
    }
}
