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
/// Something that plays 48 kHz stereo sound. Its frames are always counted at that rate. Only one thread uses it, and
/// everything may throw once the device is gone.
/// </summary>
internal interface ISpeaker : IDisposable
{
    /// <summary>Set whenever it has played a little and has room for more.</summary>
    WaitHandle Hungry { get; }
    /// <summary>Frames it can hold.</summary>
    int Room { get; }
    /// <summary>Frames it takes in one go.</summary>
    int Period { get; }
    /// <summary>Frames it has been given and hasn't begun to play yet.</summary>
    int Waiting { get; }
    void Give(ReadOnlySpan<float> sound);
    void Start();
    /// <summary>It forgets what it still has, and counts from zero again.</summary>
    void Stop();
    /// <summary>How many seconds of its sound could be heard at a moment just now, in ticks of Stopwatch.</summary>
    (double Seconds, long Moment) Heard { get; }
    /// <summary>Windows plays sound on another device by now, or on none.</summary>
    bool Outdated { get; }
}

/// <summary>The device that Windows plays music and films on. Other apps use it at the same time.</summary>
internal sealed unsafe class Speaker : ISpeaker
{
    private const int NotFound = unchecked((int)0x80070490);
    private const int Extensible = 0xFFFE;      // a format that tells with a Guid what it is
    private static readonly Guid Devices = new("BCDE0395-E52F-467C-8E3D-C4579291692E");

    // In the order they were made. They go in the opposite one.
    private readonly Stack<IDisposable> owned = [];
    private readonly Com<IMMDeviceEnumerator> devices;
    private readonly string id;
    private readonly Com<IAudioClient> client;
    private readonly Com<IAudioRenderClient> buffer;
    private readonly Com<IAudioClock> clock;
    private readonly AutoResetEvent hungry = new(false);
    private readonly Fitting? fitting;  // null when Windows turns our sound into what the device needs
    private readonly int rate;          // at which Windows counts our frames
    private readonly double second;     // in the units of its clock

    public int Room { get; }
    public int Period { get; }
    /// <summary>Windows refused our format, so the device gets its own one.</summary>
    public bool Fits => fitting is not null;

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
            (Com<IAudioClient> Client, Fitting? Fitting) begun;
            try { begun = Begin(device, itself: false); }
            catch (Exception) { begun = Begin(device, itself: true); }
            (client, fitting) = (Own(begun.Client), begun.Fitting);
            rate = fitting?.Rate ?? Resample.Rate;
            client.Ptr->SetEventHandle((HANDLE)hungry.SafeWaitHandle.DangerousGetHandle());
            // It isn't always as large as it should be.
            uint frames;
            client.Ptr->GetBufferSize(&frames);
            // A little less, because a frame more can come out when the rate is changed.
            Room = (int)((long)frames * Resample.Rate / rate) - 2;
            long usual, shortest;
            client.Ptr->GetDevicePeriod(&usual, &shortest);
            Period = (int)(usual * Resample.Rate / 10_000_000);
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

    /// <summary>
    /// Has a device play for this app. Windows turns our sound into what the device needs. If it ever refuses that, the
    /// sound has to come in the format that the device has itself, which Windows always takes.
    /// </summary>
    private static (Com<IAudioClient>, Fitting?) Begin(IMMDevice* device, bool itself)
    {
        // Each try needs a new one.
        var side = IAudioClient.IID_Guid;
        void* made;
        device->Activate(&side, CLSCTX.CLSCTX_ALL, null, &made);
        var client = new Com<IAudioClient>((IAudioClient*)made);
        WAVEFORMATEX* its = null;
        try
        {
            if (itself)
            {
                client.Ptr->GetMixFormat(&its);
                var fitting = Fit(its);
                // Windows decides how much it can hold, just as its documentation says.
                client.Ptr->Initialize(AUDCLNT_SHAREMODE.AUDCLNT_SHAREMODE_SHARED, PInvoke.AUDCLNT_STREAMFLAGS_EVENTCALLBACK, 0, 0, its, null);
                return (client, fitting);
            }
            var format = new WAVEFORMATEXTENSIBLE
            {
                Format =
                {
                    wFormatTag = Extensible,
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
            // It should hold a fifth of a second, in units of 100 ns.
            client.Ptr->Initialize(AUDCLNT_SHAREMODE.AUDCLNT_SHAREMODE_SHARED, PInvoke.AUDCLNT_STREAMFLAGS_EVENTCALLBACK | PInvoke.AUDCLNT_STREAMFLAGS_AUTOCONVERTPCM | PInvoke.AUDCLNT_STREAMFLAGS_SRC_DEFAULT_QUALITY,
                2_000_000, 0, (WAVEFORMATEX*)&format, null);
            return (client, null);
        }
        catch
        {
            client.Dispose();
            throw;
        }
        finally { Marshal.FreeCoTaskMem((nint)its); }
    }

    /// <summary>Turns our sound into a format that Windows described.</summary>
    private static Fitting Fit(WAVEFORMATEX* format)
    {
        // The short description has a number for what the long one has a Guid that begins with the same number.
        var kind = format->wFormatTag == Extensible ? ((WAVEFORMATEXTENSIBLE*)format)->SubFormat : new Guid(format->wFormatTag, 0, 0x10, 0x80, 0, 0, 0xAA, 0, 0x38, 0x9B, 0x71);
        var (channels, bytes) = (format->nChannels, format->nBlockAlign / format->nChannels);
        var real = kind == PInvoke.MFAudioFormat_Float;
        if (real ? bytes != 4 : kind != PInvoke.MFAudioFormat_PCM || bytes is < 2 or > 4) throw new NotSupportedException($"The sound device wants {bytes} bytes of {kind}.");
        return new((int)format->nSamplesPerSec, channels, bytes, real);
    }

    public WaitHandle Hungry => hungry;

    public int Waiting
    {
        get
        {
            uint waiting;
            client.Ptr->GetCurrentPadding(&waiting);
            // Rounded up, so it is only zero when nothing is left.
            return (int)(((long)waiting * Resample.Rate + rate - 1) / rate);
        }
    }

    public void Give(ReadOnlySpan<float> sound)
    {
        var frames = fitting?.Take(sound) ?? sound.Length / Resample.Channels;
        if (frames == 0) return;
        byte* room;
        buffer.Ptr->GetBuffer((uint)frames, &room);
        if (fitting is null) sound.CopyTo(new((float*)room, sound.Length));
        else fitting.Write(new(room, frames * fitting.Frame));
        buffer.Ptr->ReleaseBuffer((uint)frames, 0);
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
        fitting?.Restart();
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

    /// <summary>
    /// Gets this thread ready to play sound, until the end of it: it may use Windows' objects, and Windows runs it before
    /// others, because sound can't wait.
    /// </summary>
    public static Ready Prepare() => new();

    internal sealed class Ready : IDisposable
    {
        // Usually .NET has done that already. Zero is COINIT_MULTITHREADED.
        private readonly bool entered = PInvoke.CoInitializeEx(null, 0).Succeeded;
        private readonly AVRT_TASK_HANDLE task;

        public Ready()
        {
            try
            {
                uint index = 0;
                fixed (char* kind = "Pro Audio") task = PInvoke.AvSetMmThreadCharacteristics(kind, &index);
            }
            catch (Exception) { }
        }

        /// <summary>It runs before others. Windows may have too many such threads already.</summary>
        public bool First => task != default;

        public void Dispose()
        {
            if (First) PInvoke.AvRevertMmThreadCharacteristics(task);
            if (entered) PInvoke.CoUninitialize();
        }
    }
}
