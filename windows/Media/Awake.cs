using System.Runtime.InteropServices;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.System.Power;
using Windows.Win32.System.Threading;

namespace SimpleVideoEditor.Media;

/// <summary>Keeps the PC from going to sleep, and from slowing the app down while its window is hidden.</summary>
internal sealed unsafe class Awake : IDisposable
{
    private readonly HANDLE request;

    /// <param name="why">Windows shows this to people who ask what keeps their PC awake.</param>
    public Awake(string why)
    {
        fixed (char* text = why)
        {
            var reason = new REASON_CONTEXT { Flags = POWER_REQUEST_CONTEXT_FLAGS.POWER_REQUEST_CONTEXT_SIMPLE_STRING };
            reason.Reason.SimpleReasonString = text;
            request = PInvoke.PowerCreateRequest(reason);
        }
        PInvoke.PowerSetRequest(request, POWER_REQUEST_TYPE.PowerRequestSystemRequired);
        PInvoke.PowerSetRequest(request, POWER_REQUEST_TYPE.PowerRequestExecutionRequired);
        Hurry(true);
    }

    private static void Hurry(bool on)
    {
        const uint speed = 1;       // PROCESS_POWER_THROTTLING_EXECUTION_SPEED
        var state = new PROCESS_POWER_THROTTLING_STATE { Version = 1, ControlMask = on ? speed : 0, StateMask = 0 };
        PInvoke.SetProcessInformation(PInvoke.GetCurrentProcess(), PROCESS_INFORMATION_CLASS.ProcessPowerThrottling, MemoryMarshal.AsBytes(new ReadOnlySpan<PROCESS_POWER_THROTTLING_STATE>(in state)));
    }

    public void Dispose()
    {
        Hurry(false);
        PInvoke.PowerClearRequest(request, POWER_REQUEST_TYPE.PowerRequestExecutionRequired);
        PInvoke.PowerClearRequest(request, POWER_REQUEST_TYPE.PowerRequestSystemRequired);
        PInvoke.CloseHandle(request);
    }
}
