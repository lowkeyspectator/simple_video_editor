using System.Diagnostics;
using System.Runtime.InteropServices;

namespace SimpleVideoEditor.Tour;

/// <summary>Finds out what a program spends its time on, by looking hundreds of times a second where each of its threads is.</summary>
internal static unsafe class Busy
{
    [DllImport("kernel32")] private static extern nint OpenThread(uint rights, bool inherit, uint id);
    [DllImport("kernel32")] private static extern uint SuspendThread(nint thread);
    [DllImport("kernel32")] private static extern uint ResumeThread(nint thread);
    [DllImport("kernel32")] private static extern bool GetThreadContext(nint thread, byte* context);
    [DllImport("kernel32")] private static extern bool QueryThreadCycleTime(nint thread, out ulong cycles);
    [DllImport("kernel32")] private static extern int GetThreadDescription(nint thread, out nint text);
    [DllImport("kernel32")] private static extern nint LocalFree(nint memory);
    [DllImport("kernel32")] private static extern bool CloseHandle(nint handle);
    [DllImport("ntdll")] private static extern int NtQueryInformationThread(nint thread, int what, out nint start, int size, nint none);
    [DllImport("winmm")] private static extern uint timeBeginPeriod(uint ms);
    [DllImport("winmm")] private static extern uint timeEndPeriod(uint ms);

    private sealed class Seen
    {
        public nint Handle;
        public string Name = "";
        public ulong Last, Cycles;
        public readonly Dictionary<string, ulong> Places = [];
    }

    /// <summary>A line for each thread that works, with its share of all the work and the files it was found in.</summary>
    public static string Look(Process app, double seconds)
    {
        app.Refresh();
        var files = app.Modules.Cast<ProcessModule>().Select(m => (From: m.BaseAddress, To: m.BaseAddress + m.ModuleMemorySize, Name: m.ModuleName)).ToArray();
        string File(nint place) => files.FirstOrDefault(f => place >= f.From && place < f.To).Name ?? "made while running";
        var arm = RuntimeInformation.ProcessArchitecture == Architecture.Arm64;
        var threads = new List<Seen>();
        foreach (ProcessThread t in app.Threads)
        {
            var handle = OpenThread(0x84A, false, (uint)t.Id);
            if (handle == 0) continue;
            NtQueryInformationThread(handle, 9, out var start, sizeof(nint), 0);
            GetThreadDescription(handle, out var text);
            QueryThreadCycleTime(handle, out var cycles);
            threads.Add(new() { Handle = handle, Last = cycles, Name = $"“{Marshal.PtrToStringUni(text)}” from {File(start)}" });
            LocalFree(text);
        }
        var room = stackalloc byte[1400];
        var context = (byte*)(((nint)room + 15) & ~15);
        var clock = Stopwatch.StartNew();
        timeBeginPeriod(1);
        while (clock.Elapsed.TotalSeconds < seconds)
        {
            foreach (var t in threads)
            {
                if (!QueryThreadCycleTime(t.Handle, out var now) || now - t.Last < 50_000) continue;
                var spent = now - t.Last;
                t.Last = now;
                t.Cycles += spent;
                *(uint*)(context + (arm ? 0 : 0x30)) = arm ? 0x400001u : 0x100001u;
                if (SuspendThread(t.Handle) == uint.MaxValue) continue;
                var known = GetThreadContext(t.Handle, context);
                ResumeThread(t.Handle);
                var place = known ? File(*(nint*)(context + (arm ? 0x108 : 0xF8))) : "?";
                t.Places[place] = t.Places.GetValueOrDefault(place) + spent;
            }
            Thread.Sleep(1);
        }
        timeEndPeriod(1);
        foreach (var t in threads) CloseHandle(t.Handle);
        var all = Math.Max(1, threads.Sum(t => (double)t.Cycles));
        string Shares(IEnumerable<(string Name, double Cycles)> places) => string.Join(", ", places.OrderByDescending(p => p.Cycles).Take(6).Select(p => $"{p.Name} {p.Cycles / all * 100:0} %"));
        var lines = threads.GroupBy(t => t.Name).Select(g => (Name: g.Key, Count: g.Count(), Cycles: g.Sum(t => (double)t.Cycles), Places: g.SelectMany(t => t.Places).GroupBy(p => p.Key).Select(p => (p.Key, p.Sum(x => (double)x.Value)))))
            .Where(l => l.Cycles > all / 100).OrderByDescending(l => l.Cycles)
            .Select(l => $"        {l.Cycles / all * 100:0} % {l.Name} ({l.Count}): {Shares(l.Places)}");
        return $"        of its work, {Shares(threads.SelectMany(t => t.Places).GroupBy(p => p.Key).Select(p => (p.Key, p.Sum(x => (double)x.Value))))}\n{string.Join("\n", lines)}";
    }
}
