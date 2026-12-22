using System.Diagnostics;
using System.Runtime.InteropServices;
using SimpleVideoEditor.Sound;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Media.Audio;
using Windows.Win32.System.Com;
using Windows.Win32.System.Threading;

namespace SimpleVideoEditor.Media;

/// <summary>
/// Something that plays 48 kHz stereo sound. Only one thread uses it, and everything may throw once the device is gone.
/// </summary>
internal interface ISpeaker : IDisposable
{
    /// <summary>Set whenever it has played a little and has room for more.</summary>
    WaitHandle Hungry { get; }
    /// <summary>Frames it has been given and hasn't begun to play yet.</summary>
    int Waiting { get; }
    /// <summary>It has room for a fifth of a second.</summary>
    void Give(ReadOnlySpan<float> sound);
    void Start();
    /// <summary>It forgets what it still has, and counts from zero again.</summary>
    void Stop();
    /// <summary>How many seconds of its sound could be heard at a moment just now, in ticks of Stopwatch.</summary>
    (double Seconds, long Moment) Heard { get; }
    /// <summary>Windows plays sound on another device by now, or on none.</summary>
    bool Outdated { get; }
}

/// <summary>
/// The device that Windows plays music and films on. Other apps use it at the same time, and Windows turns our sound into
/// whatever it needs.
/// </summary>
internal sealed unsafe class Speaker : ISpeaker
{
    private const int NotFound = unchecked((int)0x80070490);
    private static readonly Guid Devices = new("BCDE0395-E52F-467C-8E3D-C4579291692E");

    // In the order they were made. They go in the opposite one.
    private readonly Stack<IDisposable> owned = [];
    private readonly Com<IMMDeviceEnumerator> devices;
    private readonly string id;
    private readonly Com<IAudioClient> client;
    private readonly Com<IAudioRenderClient> buffer;
    private readonly Com<IAudioClock> clock;
    private readonly AutoResetEvent hungry = new(false);
    private readonly double second;     // in the units of its clock

    /// <summary>Null when this PC has none at the moment. Throws when it can't be used, as while another app has it all to itself.</summary>
    public static ISpeaker? Open()
    {
        Guid type = Devices, side = IMMDeviceEnumerator.IID_Guid;
        void* made;
        PInvoke.CoCreateInstance(&type, null, CLSCTX.CLSCTX_ALL, &side, &made).ThrowOnFailure();
        return Open(new Com<IMMDeviceEnumerator>((IMMDeviceEnumerator*)made));
    }

    /// <param name="devices">Knows them all. Tests bring one of their own.</param>
    internal static ISpeaker? Open(Com<IMMDeviceEnumerator> devices)
    {
        try
        {
            using var device = Chosen(devices);
            if (device is not null) return new Speaker(devices, device);
        }
        catch
        {
            devices.Dispose();
            throw;
        }
        devices.Dispose();
        return null;
    }

    private Speaker(Com<IMMDeviceEnumerator> devices, Com<IMMDevice> device)
    {
        this.devices = Own(devices);
        Own(hungry);
        try
        {
            id = Name(device);
            var side = IAudioClient.IID_Guid;
            void* made;
            device.Ptr->Activate(&side, CLSCTX.CLSCTX_ALL, null, &made);
            client = Own(new Com<IAudioClient>((IAudioClient*)made));
            var format = new WAVEFORMATEXTENSIBLE
            {
                Format =
                {
                    wFormatTag = 0xFFFE,
                    nChannels = Resample.Channels,
                    nSamplesPerSec = Resample.Rate,
                    nAvgBytesPerSec = Resample.Rate * Resample.Channels * sizeof(float),
                    nBlockAlign = Resample.Channels * sizeof(float),
                    wBitsPerSample = 8 * sizeof(float),
                    cbSize = (ushort)(sizeof(WAVEFORMATEXTENSIBLE) - sizeof(WAVEFORMATEX)),
                },
                Samples = { wValidBitsPerSample = 8 * sizeof(float) },
                dwChannelMask = 3,      // left and right
                SubFormat = PInvoke.MFAudioFormat_Float,
            };
            // Room for a fifth of a second, in units of 100 ns.
            client.Ptr->Initialize(AUDCLNT_SHAREMODE.AUDCLNT_SHAREMODE_SHARED, PInvoke.AUDCLNT_STREAMFLAGS_EVENTCALLBACK | PInvoke.AUDCLNT_STREAMFLAGS_AUTOCONVERTPCM | PInvoke.AUDCLNT_STREAMFLAGS_SRC_DEFAULT_QUALITY,
                2_000_000, 0, (WAVEFORMATEX*)&format, null);
            client.Ptr->SetEventHandle((HANDLE)hungry.SafeWaitHandle.DangerousGetHandle());
            buffer = Service<IAudioRenderClient>();
            clock = Service<IAudioClock>();
            ulong units;
            clock.Ptr->GetFrequency(&units);
            second = units;
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public WaitHandle Hungry => hungry;

    public int Waiting
    {
        get
        {
            uint waiting;
            client.Ptr->GetCurrentPadding(&waiting);
            return (int)waiting;
        }
    }

    public void Give(ReadOnlySpan<float> sound)
    {
        var frames = (uint)(sound.Length / Resample.Channels);
        byte* room;
        buffer.Ptr->GetBuffer(frames, &room);
        sound.CopyTo(new((float*)room, sound.Length));
        buffer.Ptr->ReleaseBuffer(frames, 0);
    }

    public void Start()
    {
        // It may still be set from the last time.
        hungry.Reset();
        client.Ptr->Start();
    }

    public void Stop()
    {
        client.Ptr->Stop();
        client.Ptr->Reset();
    }

    public (double Seconds, long Moment) Heard
    {
        get
        {
            ulong place, moment;
            clock.Ptr->GetPosition(&place, &moment);
            // It tells when that was in units of 100 ns.
            var (then, now) = ((long)(moment * (Stopwatch.Frequency / 1e7)), Stopwatch.GetTimestamp());
            return (place / second, Math.Abs(now - then) < Stopwatch.Frequency ? then : now);
        }
    }

    public bool Outdated
    {
        get
        {
            try
            {
                using var device = Chosen(devices);
                return device is null || Name(device) != id;
            }
            catch (Exception) { return true; }
        }
    }

    public void Dispose()
    {
        while (owned.TryPop(out var one)) one.Dispose();
    }

    /// <summary>The device chosen in Windows' settings. Null when there is none.</summary>
    private static Com<IMMDevice>? Chosen(IMMDeviceEnumerator* devices)
    {
        IMMDevice* device;
        try { devices->GetDefaultAudioEndpoint(EDataFlow.eRender, ERole.eMultimedia, &device); }
        catch (COMException e) when (e.HResult == NotFound) { return null; }
        return new(device);
    }

    private static string Name(IMMDevice* device)
    {
        PWSTR name;
        device->GetId(&name);
        try { return name.ToString(); }
        finally { Marshal.FreeCoTaskMem((nint)name.Value); }
    }

    private T Own<T>(T thing) where T : IDisposable
    {
        owned.Push(thing);
        return thing;
    }

    private Com<T> Service<T>() where T : unmanaged, IComIID
    {
        var side = T.Guid;
        void* made;
        client.Ptr->GetService(&side, &made);
        return Own(new Com<T>((T*)made));
    }

    /// <summary>Has Windows run this thread before others, until the end of it. It plays sound, and that can't wait.</summary>
    public static IDisposable? Hurry()
    {
        try
        {
            uint index = 0;
            fixed (char* kind = "Pro Audio") return PInvoke.AvSetMmThreadCharacteristics(kind, &index) is var task && task != default ? new Hurried(task) : null;
        }
        catch (Exception) { return null; }
    }

    private sealed class Hurried(AVRT_TASK_HANDLE task) : IDisposable
    {
        public void Dispose() => PInvoke.AvRevertMmThreadCharacteristics(task);
    }
}
