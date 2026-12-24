using System.Diagnostics;
using System.Runtime.InteropServices;

namespace SimpleVideoEditor.Media.Tests;

/// <summary>What the app says it takes from the PC is about what it really takes.</summary>
internal static class UsageTests
{
    public static async Task All()
    {
        await Check.Run("Usage: memory", Memory);
        await Check.Run("Usage: processor, busy", Busy);
        await Check.Run("Usage: processor, resting", Resting);
        await Check.Run("Usage: graphics chip", Graphics);
        await Check.Run("Usage: power", Power);
        await Check.Run("Usage: network paths", Remote);
    }

    private static void Memory()
    {
        var usage = new Usage();
        var before = usage.Read().Memory;
        const int size = 100 << 20;
        // Outside the garbage collector, which could give other memory back at the same time.
        var room = Marshal.AllocHGlobal(size);
        try
        {
            for (var i = 0; i < size; i += 4096) Marshal.WriteByte(room, i, 1);
            var after = usage.Read().Memory;
            Check.Note($"{before >> 20} MB, then {after >> 20} MB");
            Check.That(before > 5L << 20 && after < 8L << 30, "the memory can't be right");
            Check.That(after - before is >= 80 << 20 and <= 200 << 20, $"100 MB more showed up as {(after - before) >> 20} MB");
        }
        finally { Marshal.FreeHGlobal(room); }
    }

    private static void Busy()
    {
        // Windows may take a while to get its counters ready the first time, and that would count as resting.
        new Usage().Read();
        var usage = new Usage();
        Check.That(usage.Read().Processor is null, "judged the processor right away");
        var thread = new Thread(() =>
        {
            var watch = Stopwatch.StartNew();
            while (watch.Elapsed.TotalSeconds < 1.5) { }
        });
        thread.Start();
        thread.Join();
        var share = usage.Read().Processor ?? -1;
        var one = 1.0 / Environment.ProcessorCount;
        Check.Note($"one busy thread of {Environment.ProcessorCount}: {share:P1}");
        Check.Near(share, one, one / 3, "one busy thread");
    }

    private static void Resting()
    {
        var usage = new Usage();
        Thread.Sleep(1000);
        var share = usage.Read().Processor;
        Check.That(share < 0.15, $"resting took {share:P1}");
    }

    /// <summary>What it says depends on the machine. But it has to come quickly, and never with an error.</summary>
    private static void Graphics()
    {
        var usage = new Usage();
        var (said, waits) = (new List<double?>(), new List<double>());
        for (var i = 0; i < 5; i++)
        {
            if (i > 0) Thread.Sleep(300);
            var start = Stopwatch.GetTimestamp();
            said.Add(usage.Read().Graphics);
            waits.Add(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
        }
        Check.Note($"{string.Join(", ", said.Select(s => s is { } share ? $"{share:P1}" : "unknown"))}, after {string.Join(", ", waits.Select(w => $"{w:0.0}"))} ms");
        Check.That(said[0] is null, "judged the graphics chip right away");
        Check.That(said.All(s => s is not (< 0 or > 1)), "a share that can't be");
        // Windows needs longer to get its counters ready the first time.
        Check.That(waits.Order().ElementAt(2) < 100, "it takes too long");
    }

    private static void Power()
    {
        var power = new Usage().Read().Power;
        Check.Note($"power: {power}");
        Check.That(Enum.IsDefined(power), $"an unknown power source: {power}");
    }

    private static void Remote()
    {
        var local = Path.Combine(Path.GetTempPath(), "a.mp4");
        foreach (var file in new[] { @"\\server\share\a.mp4", "//server/share/a.mp4", @"\\?\UNC\server\share\a.mp4" })
            Check.That(Usage.Remote(file), $"{file} is on the network");
        var taken = DriveInfo.GetDrives().Select(d => d.Name[0]).ToHashSet();
        var gone = "ZYXWVUTSRQ".First(letter => !taken.Contains(letter));
        foreach (var file in new[] { local, @"\\?\" + local, $@"{gone}:\a.mp4", "a.mp4", "", @"\\", "1:\\a.mp4", "?:*|<>" })
            Check.That(!Usage.Remote(file), $"{file} is not on the network");
    }
}
