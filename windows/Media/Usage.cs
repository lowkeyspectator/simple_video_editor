using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.System.Performance;
using Windows.Win32.System.Power;
using Windows.Win32.System.ProcessStatus;

namespace SimpleVideoEditor.Media;

/// <summary>What this app takes from the PC right now.</summary>
public sealed class Usage
{
    // Bytes as Task Manager counts them; 0 to 1 of all cores since the last reading; 0 to 1 of the graphics chip, as Task
    // Manager counts it: the busiest of its parts. Null when nobody knows.
    public readonly record struct Reading(long Memory, double? Processor, PowerSource Power, double? Graphics);

    private long then = Stopwatch.GetTimestamp();
    private TimeSpan used = Environment.CpuUsage.TotalTime;
    private readonly Engines engines = new();
    private Task<double?>? asked;
    private double? graphics;

    /// <summary>For one thread at a time. What it says about the graphics chip is from the time before, because Windows can take long to answer that.</summary>
    public Reading Read()
    {
        if (asked is null or { IsCompleted: true })
        {
            graphics = asked is { IsCompletedSuccessfully: true } ? asked.Result : null;
            asked = Task.Run(engines.Busiest);
        }
        return new(Memory(), Processor(), Power(), graphics);
    }

    /// <summary>On a network drive or share. Only looks at the name and the letter, so a server that is gone can't hold the app up.</summary>
    public static bool Remote(string file)
    {
        var path = file.Replace('/', '\\');
        if (path.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase)) return true;
        if (path.StartsWith(@"\\?\") || path.StartsWith(@"\\.\")) path = path[4..];
        else if (path.StartsWith(@"\\")) return path.Split('\\', StringSplitOptions.RemoveEmptyEntries).Length > 1;
        if (path.Length < 2 || !char.IsAsciiLetter(path[0]) || path[1] != ':') return false;
        try { return new DriveInfo(path[..2]).DriveType == DriveType.Network; }
        catch (Exception e) when (e is IOException or ArgumentException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>The private working set, which Task Manager shows as "Memory".</summary>
    private static unsafe long Memory()
    {
        var counters = new Counters();
        var process = PInvoke.GetCurrentProcess();
        var room = (PROCESS_MEMORY_COUNTERS*)&counters;
        // Older Windows refuses the newer size, or leaves its last numbers empty. All it has then is what the app asked for.
        if (!PInvoke.GetProcessMemoryInfo(process, room, (uint)sizeof(Counters)))
            PInvoke.GetProcessMemoryInfo(process, room, (uint)(sizeof(Counters) - sizeof(nuint) - sizeof(ulong)));
        return (long)(counters.PrivateWorkingSetSize > 0 ? counters.PrivateWorkingSetSize : counters.PrivateUsage);
    }

    private double? Processor()
    {
        var now = Stopwatch.GetTimestamp();
        var passed = Stopwatch.GetElapsedTime(then, now);
        if (passed.TotalSeconds < 0.2) return null;     // too short to judge
        var total = Environment.CpuUsage.TotalTime;
        var share = (total - used) / passed / Environment.ProcessorCount;
        (then, used) = (now, total);
        return Math.Clamp(share, 0, 1);
    }

    private static unsafe PowerSource Power()
    {
        SYSTEM_POWER_STATUS status;
        // BatteryFlag: 128 is no battery, 255 is unknown.
        if (!PInvoke.GetSystemPowerStatus(&status) || status.BatteryFlag is 128 or 255) return PowerSource.Mains;
        return status.ACLineStatus == 0 ? PowerSource.Battery : PowerSource.Plugged;
    }

    /// <summary>PROCESS_MEMORY_COUNTERS_EX2, which starts like the older kinds.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct Counters
    {
        public uint Size, PageFaultCount;
        public nuint PeakWorkingSetSize, WorkingSetSize, QuotaPeakPagedPoolUsage, QuotaPagedPoolUsage, QuotaPeakNonPagedPoolUsage, QuotaNonPagedPoolUsage, PagefileUsage, PeakPagefileUsage, PrivateUsage, PrivateWorkingSetSize;
        public ulong SharedCommitUsage;
    }

    /// <summary>The parts of the graphics chips that draw, decode, compress and so on. Windows counts what each program takes of each. Closes itself, because nobody says which reading was the last.</summary>
    private sealed unsafe class Engines() : SafeHandleZeroOrMinusOneIsInvalid(ownsHandle: true)
    {
        private readonly string mine = $"pid_{Environment.ProcessId}_";
        private PDH_HCOUNTER counter;
        private byte[] room = [];
        private int failures;

        /// <summary>From 0 to 1. Null the first time, because Windows compares two looks, and when it doesn't tell.</summary>
        public double? Busiest()
        {
            if (failures > 2) return null;      // asking on and on wouldn't help
            var first = IsInvalid;
            if (first && !Open() || PInvoke.PdhCollectQueryData((PDH_HQUERY)handle) != 0) return Fail();
            if (first) return null;

            uint size = 0, count = 0;
            PInvoke.PdhGetFormattedCounterArray(counter, PDH_FMT.PDH_FMT_DOUBLE, &size, &count, null);      // only says how much room it takes
            if (size > room.Length) room = new byte[size * 2];
            var shares = new Dictionary<string, double>();
            fixed (byte* start = room)
            {
                var items = (PDH_FMT_COUNTERVALUE_ITEM_W*)start;
                size = (uint)room.Length;
                if (size == 0 || PInvoke.PdhGetFormattedCounterArray(counter, PDH_FMT.PDH_FMT_DOUBLE, &size, &count, items) != 0) return Fail();
                for (var i = 0; i < count; i++)
                {
                    // Such as "pid_1234_luid_0x00000000_0x0000C1D2_phys_0_eng_3_engtype_VideoEncode", for every program and part.
                    var name = MemoryMarshal.CreateReadOnlySpanFromNullTerminated(items[i].szName.Value);
                    if (items[i].FmtValue.CStatus > 1 || !name.StartsWith(mine)) continue;      // 0 and 1 stand for good values
                    var end = name.IndexOf("_engtype_");
                    var part = name[mine.Length..(end < 0 ? name.Length : end)].ToString();
                    shares[part] = shares.GetValueOrDefault(part) + items[i].FmtValue.doubleValue;
                }
            }
            failures = 0;
            return Math.Clamp(shares.Values.DefaultIfEmpty().Max() / 100, 0, 1);

            double? Fail()
            {
                failures++;
                return null;
            }
        }

        private bool Open()
        {
            PDH_HQUERY query;
            if (PInvoke.PdhOpenQuery(default(PCWSTR), 0, &query) != 0) return false;
            SetHandle((nint)query);
            PDH_HCOUNTER made;
            fixed (char* path = @"\GPU Engine(*)\Utilization Percentage")
                if (PInvoke.PdhAddEnglishCounter(query, path, 0, &made) != 0) return false;
            counter = made;
            return true;
        }

        protected override bool ReleaseHandle() => PInvoke.PdhCloseQuery((PDH_HQUERY)handle) == 0;
    }
}
