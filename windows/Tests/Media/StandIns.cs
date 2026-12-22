using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;

namespace SimpleVideoEditor.Media.Tests;

/// <summary>Stands in for a sound device. It plays in real time and remembers everything.</summary>
internal sealed class FakeSpeaker : ISpeaker
{
    private const int Period = 480, Room = 9600;

    /// <summary>How fast its own clock is.</summary>
    public double Speed { get; init; } = 1;
    /// <summary>Seconds from the start to the first sound.</summary>
    public double Delay { get; init; } = 0.02;
    /// <summary>How far its reports can be off, in seconds.</summary>
    public double Jitter { get; init; }
    /// <summary>It is silent at once and everything fails, as it does after a device was unplugged.</summary>
    public bool Broken
    {
        get => Volatile.Read(ref broken);
        set
        {
            lock (Gate)
            {
                Volatile.Write(ref broken, value);
                if (started) (run.End, run.Ended) = (Stopwatch.GetTimestamp(), true);
                started = false;
            }
        }
    }
    public bool Outdated { get; set; }
    public bool Disposed { get; private set; }
    /// <summary>Can't be opened, and says why.</summary>
    public int Refuses { get; init; }
    /// <summary>Set along with the one that a caller waits for, when that isn't its own. As Windows knows it.</summary>
    public nint Bell { set => bell = new(false) { SafeWaitHandle = new(value, ownsHandle: false) }; }
    /// <summary>Holds up its next caller for so many seconds, as a computer does that has too much to do.</summary>
    public double Hang { set => Volatile.Write(ref hang, value); }

    /// <summary>What it played from one start to the next stop.</summary>
    public sealed class Run
    {
        public List<float> Sound { get; } = [];
        /// <summary>When which frames came out.</summary>
        public List<(long When, int First, int Count)> Periods { get; } = [];
        public int Taken { get; set; }
        /// <summary>How often it had nothing to play although more was to come.</summary>
        public int Gaps { get; set; }
        /// <summary>When its first frame comes out. Zero until that is known.</summary>
        public long Began { get; set; }
        public volatile bool Ended;
        public long End { get; set; }

        /// <summary>The frame that comes out at a moment.</summary>
        public double At(long moment)
        {
            for (var i = Periods.Count - 1; i >= 0; i--)
                if (Periods[i].When <= moment) return Periods[i].First + Math.Min(Periods[i].Count, (moment - Periods[i].When) * 48000.0 / Stopwatch.Frequency);
            return 0;
        }
    }

    /// <summary>One for every start. Whoever looks into one that hasn't ended holds the lock.</summary>
    public volatile Run[] Runs = [];
    public Lock Gate { get; } = new();

    /// <summary>When the first sound that isn't silence came out of it.</summary>
    public long FirstSound
    {
        get
        {
            lock (Gate)
            {
                if (Runs.Length == 0) return long.MaxValue;
                var frame = Math.Max(0, Runs[0].Sound.FindIndex(v => v != 0)) / 2;
                return Runs[0].Began + (long)(frame / 48000.0 / Speed * Stopwatch.Frequency);
            }
        }
    }

    private readonly AutoResetEvent hungry = new(false);
    private readonly Random random = new(5);
    private Run run = new();
    private bool started, broken;
    private double next, hang;
    private AutoResetEvent? bell;
    private double stall;           // the longest that this machine kept a thread waiting that wanted to sleep for 5 ms

    public FakeSpeaker() => new Thread(() =>
    {
        while (!Disposed)
        {
            var before = Stopwatch.GetTimestamp();
            Thread.Sleep(5);
            stall = Math.Max(stall, Stopwatch.GetElapsedTime(before).TotalSeconds);
            lock (Gate) if (Pass(Stopwatch.GetTimestamp())) { hungry.Set(); bell?.Set(); }
        }
    }) { IsBackground = true, Priority = ThreadPriority.Highest }.Start();

    /// <summary>Everything came in time, in one go. When the whole machine stands still for a moment, nobody can be blamed.</summary>
    /// <param name="starts">How often it should have started by now.</param>
    public void Smooth(int starts)
    {
        if (Runs[^1].Gaps == 0 && Runs.Length == starts) return;
        var what = $"{Runs[^1].Gaps} gaps, {Runs.Length} starts instead of {starts}";
        if (stall > 0.03) Check.Note($"{what}, but this machine stood still for {stall * 1000:0} ms");
        else Check.That(false, what);
    }

    /// <summary>Plays everything that was due until now.</summary>
    private bool Pass(long now)
    {
        var some = false;
        for (; started && next <= now; next += Period / 48000.0 / Speed * Stopwatch.Frequency)
        {
            var n = Math.Min(Period, run.Sound.Count / 2 - run.Taken);
            run.Periods.Add(((long)next + (long)(Delay * Stopwatch.Frequency), run.Taken, n));
            if (run.Began == 0) run.Began = run.Periods[0].When;
            run.Taken += n;
            some = true;
        }
        return some;
    }

    private T Do<T>(Func<long, T> what)
    {
        if (Interlocked.Exchange(ref hang, 0) is > 0 and var pause) Thread.Sleep(TimeSpan.FromSeconds(pause));
        if (Broken) throw new COMException("The device was unplugged.", unchecked((int)0x88890004));
        lock (Gate)
        {
            var now = Stopwatch.GetTimestamp();
            Pass(now);
            return what(now);
        }
    }

    public WaitHandle Hungry => hungry;
    public int Waiting => Do(_ => run.Sound.Count / 2 - run.Taken);

    public void Give(ReadOnlySpan<float> sound)
    {
        var copy = sound.ToArray();
        Do(_ =>
        {
            if (run.Sound.Count / 2 - run.Taken + copy.Length / 2 > Room) throw new COMException("Too much.", unchecked((int)0x88890006));
            if (run.Periods.Count > 0 && run.Periods[^1].Count < Period) run.Gaps++;
            run.Sound.AddRange(copy);
            return 0;
        });
    }

    public void Start() => Do(now =>
    {
        if (started) throw new COMException("Started twice.", unchecked((int)0x88890005));
        Runs = [.. Runs, run];
        (started, next) = (true, now);
        return 0;
    });

    public void Stop() => Do(now =>
    {
        if (started) (run.End, run.Ended) = (now, true);
        (started, run) = (false, new());
        return 0;
    });

    public (double Seconds, long Moment) Heard => Do(now =>
    {
        var frame = started ? run.At(now) : 0;
        return (frame > 0 ? frame / 48000 + (random.NextDouble() * 2 - 1) * Jitter : 0, now);
    });

    /// <summary>Like a real one, it may be let go after it broke.</summary>
    public void Dispose()
    {
        lock (Gate)
        {
            if (started) (run.End, run.Ended) = (Stopwatch.GetTimestamp(), true);
            (started, Disposed) = (false, true);
        }
    }
}

/// <summary>
/// Stands in for the part of Windows that knows about sound devices. It hands out the same objects with the same methods,
/// which do what Microsoft's documentation says and refuse what it forbids. What they play goes to a made-up device.
/// </summary>
[GeneratedComClass]
internal sealed partial class FakeWindows : IDevices
{
    private static readonly StrategyBasedComWrappers wrappers = new();
    private readonly List<nint> handed = [];

    /// <summary>The device that sound comes from. Null when there is none.</summary>
    public volatile FakeSpeaker? Chosen;
    /// <summary>What a caller did although it mustn't.</summary>
    public List<string> Wrong { get; } = [];

    /// <summary>A reference to one of the objects for a caller, who has to give it back.</summary>
    public nint Hand(object thing, Guid side)
    {
        // The first one stays here, to count the others in the end.
        var whole = wrappers.GetOrCreateComInterfaceForObject(thing, CreateComInterfaceFlags.None);
        lock (handed) handed.Add(whole);
        Marshal.ThrowExceptionForHR(Marshal.QueryInterface(whole, in side, out var one));
        return one;
    }

    /// <summary>How many weren't given back. Only for the very end, because it lets go of its own.</summary>
    public int Kept()
    {
        var left = 0;
        foreach (var same in handed.GroupBy(one => one))
        {
            var count = 0;
            foreach (var one in same) count = Marshal.Release(one);
            left += count;
        }
        return left;
    }

    /// <summary>Remembers what was wrong, and gives the answer for it.</summary>
    public int Refuse(string what, uint answer)
    {
        lock (Wrong) Wrong.Add(what);
        return (int)answer;
    }

    public int GetDefaultAudioEndpoint(int flow, int role, out nint device)
    {
        device = 0;
        // For playing, and for music and films.
        if ((flow, role) != (0, 1)) return Refuse($"it asks for the default device of flow {flow} and role {role}", 0x80070057);
        if (Chosen is not { } chosen) return unchecked((int)0x80070490);
        device = Hand(new FakeDevice(this, chosen), typeof(IDevice).GUID);
        return 0;
    }

    public int EnumAudioEndpoints(int flow, uint states, out nint all) { all = 0; return Refuse("it asks for a list", 0x80004001); }
    public int GetDevice(nint id, out nint device) { device = 0; return Refuse("it asks for a device by name", 0x80004001); }
    public int RegisterEndpointNotificationCallback(nint client) => Refuse("it wants to be called back", 0x80004001);
    public int UnregisterEndpointNotificationCallback(nint client) => Refuse("it doesn't want to be called back", 0x80004001);
}

[GeneratedComClass]
internal sealed partial class FakeDevice(FakeWindows windows, FakeSpeaker speaker) : IDevice
{
    public int Activate(in Guid side, uint context, nint options, out nint made)
    {
        made = 0;
        if (side != typeof(IClient).GUID || context == 0 || options != 0) return windows.Refuse($"it asks a device for {side}", 0x80004002);
        if (speaker.Broken) return unchecked((int)0x88890004);
        made = windows.Hand(new FakeClient(windows, speaker), side);
        return 0;
    }

    public int GetId(out nint id) { id = Marshal.StringToCoTaskMemUni($"{{0.0.0.00000000}}.{speaker.GetHashCode()}"); return 0; }
    public int OpenPropertyStore(uint access, out nint store) { store = 0; return windows.Refuse("it asks for properties", 0x80004001); }
    public int GetState(out uint state) { state = 1; return 0; }
}

/// <summary>What plays on a device, in all its three roles.</summary>
[GeneratedComClass]
internal sealed unsafe partial class FakeClient(FakeWindows windows, FakeSpeaker speaker) : IClient, IRender, ITime
{
    private const int Room = 9600, Units = 384000;      // it counts bytes instead of frames
    private bool ready, belled, started, stale;
    private uint asked;
    private readonly float[] room = GC.AllocateArray<float>(Room * 2, pinned: true);

    public int Initialize(int share, uint flags, long duration, long period, nint format, nint session)
    {
        if (ready) return windows.Refuse("Initialize comes twice", 0x88890002);
        // Shared, with an event, and turned into the device's own format: 48 kHz stereo in floating point, as WAVEFORMATEXTENSIBLE.
        var sound = Convert.ToHexString(new ReadOnlySpan<byte>((void*)format, 40));
        if ((share, flags, period, session) != (0, 0x88040000, 0, 0) || duration is < 1_000_000 or > 2_000_000 || sound != "FEFF020080BB000000DC05000800200016002000030000000300000000001000800000AA00389B71")
            return windows.Refuse($"Initialize gets {share}, 0x{flags:X8}, {duration}, {period}, {sound}, {session}", 0x80070057);
        if (speaker.Refuses != 0) return speaker.Refuses;
        ready = true;
        return 0;
    }

    public int SetEventHandle(nint handle)
    {
        if (!ready) return windows.Refuse("SetEventHandle comes before Initialize", 0x88890001);
        speaker.Bell = handle;
        belled = true;
        return 0;
    }

    public int GetService(in Guid side, out nint service)
    {
        service = 0;
        if (!ready) return windows.Refuse("GetService comes before Initialize", 0x88890001);
        if (side != typeof(IRender).GUID && side != typeof(ITime).GUID) return windows.Refuse($"it asks for the service {side}", 0x80004002);
        service = windows.Hand(this, side);
        return 0;
    }

    public int Start()
    {
        if (!ready || !belled) return windows.Refuse("Start comes too early", 0x88890014);
        if (started) return windows.Refuse("Start comes twice", 0x88890005);
        if (stale) return windows.Refuse("Start comes without Reset", 0x88890005);
        return Try(() => { speaker.Start(); started = true; });
    }

    public int Stop()
    {
        if (!started) return 1;
        (started, stale) = (false, true);
        return Try(speaker.Stop);
    }

    public int Reset()
    {
        if (started) return windows.Refuse("Reset comes before Stop", 0x88890005);
        if (asked != 0) return windows.Refuse("Reset comes while it still writes", 0x8889000B);
        stale = false;
        return Try(() => { _ = speaker.Waiting; });
    }

    public int GetCurrentPadding(out uint frames)
    {
        uint waiting = 0;
        var result = Try(() => waiting = (uint)speaker.Waiting);
        frames = waiting;
        return result;
    }

    public int GetBuffer(uint frames, out nint data)
    {
        data = 0;
        if (asked != 0) return windows.Refuse("GetBuffer comes twice", 0x88890007);
        if (Try(() => { if (frames > Room - speaker.Waiting) windows.Refuse($"GetBuffer asks for {frames} frames", 0x88890006); }) is not 0 and var problem) return problem;
        asked = frames;
        Array.Fill(room, float.NaN);
        fixed (float* first = room) data = (nint)first;
        return 0;
    }

    public int ReleaseBuffer(uint frames, uint flags)
    {
        if (asked == 0 || frames != asked || flags != 0) return windows.Refuse($"ReleaseBuffer gets {frames} frames instead of {asked}, and flags {flags}", 0x88890009);
        asked = 0;
        var sound = room[..(int)(frames * 2)];
        if (sound.Any(float.IsNaN)) return windows.Refuse("some of the sound isn't written", 0x88890009);
        return Try(() => speaker.Give(sound));
    }

    public int GetFrequency(out ulong frequency) { frequency = Units; return 0; }

    public int GetPosition(out ulong position, out ulong moment)
    {
        (double Seconds, long Moment) heard = default;
        var result = Try(() => heard = speaker.Heard);
        (position, moment) = ((ulong)(heard.Seconds * Units), (ulong)(heard.Moment * (1e7 / Stopwatch.Frequency)));
        return result;
    }

    public int GetCharacteristics(out uint what) { what = 1; return 0; }
    public int GetBufferSize(out uint frames) { frames = Room; return 0; }
    public int GetStreamLatency(out long latency) { latency = 0; return 0; }
    public int IsFormatSupported(int share, nint format, nint closest) => windows.Refuse("it asks about formats", 0x80004001);
    public int GetMixFormat(out nint format) { format = 0; return windows.Refuse("it asks for the device's format", 0x80004001); }
    public int GetDevicePeriod(nint usual, nint shortest) => windows.Refuse("it asks for the device's period", 0x80004001);

    private static int Try(Action what)
    {
        try { what(); return 0; }
        catch (COMException e) { return e.HResult; }
    }
}

// Windows' own interfaces, written down from Microsoft's headers: every method in its place.

/// <summary>IMMDeviceEnumerator</summary>
[GeneratedComInterface, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6")]
internal partial interface IDevices
{
    [PreserveSig] int EnumAudioEndpoints(int flow, uint states, out nint all);
    [PreserveSig] int GetDefaultAudioEndpoint(int flow, int role, out nint device);
    [PreserveSig] int GetDevice(nint id, out nint device);
    [PreserveSig] int RegisterEndpointNotificationCallback(nint client);
    [PreserveSig] int UnregisterEndpointNotificationCallback(nint client);
}

/// <summary>IMMDevice</summary>
[GeneratedComInterface, Guid("D666063F-1587-4E43-81F1-B948E807363F")]
internal partial interface IDevice
{
    [PreserveSig] int Activate(in Guid side, uint context, nint options, out nint made);
    [PreserveSig] int OpenPropertyStore(uint access, out nint store);
    [PreserveSig] int GetId(out nint id);
    [PreserveSig] int GetState(out uint state);
}

/// <summary>IAudioClient</summary>
[GeneratedComInterface, Guid("1CB9AD4C-DBFA-4C32-B178-C2F568A703B2")]
internal partial interface IClient
{
    [PreserveSig] int Initialize(int share, uint flags, long duration, long period, nint format, nint session);
    [PreserveSig] int GetBufferSize(out uint frames);
    [PreserveSig] int GetStreamLatency(out long latency);
    [PreserveSig] int GetCurrentPadding(out uint frames);
    [PreserveSig] int IsFormatSupported(int share, nint format, nint closest);
    [PreserveSig] int GetMixFormat(out nint format);
    [PreserveSig] int GetDevicePeriod(nint usual, nint shortest);
    [PreserveSig] int Start();
    [PreserveSig] int Stop();
    [PreserveSig] int Reset();
    [PreserveSig] int SetEventHandle(nint handle);
    [PreserveSig] int GetService(in Guid side, out nint service);
}

/// <summary>IAudioRenderClient</summary>
[GeneratedComInterface, Guid("F294ACFC-3146-4483-A7BF-ADDCA7C260E2")]
internal partial interface IRender
{
    [PreserveSig] int GetBuffer(uint frames, out nint data);
    [PreserveSig] int ReleaseBuffer(uint frames, uint flags);
}

/// <summary>IAudioClock</summary>
[GeneratedComInterface, Guid("CD63314F-3FBA-4A1B-812C-EF96358728E7")]
internal partial interface ITime
{
    [PreserveSig] int GetFrequency(out ulong frequency);
    [PreserveSig] int GetPosition(out ulong position, out ulong moment);
    [PreserveSig] int GetCharacteristics(out uint what);
}
