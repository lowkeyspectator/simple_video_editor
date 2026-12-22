using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Media.MediaFoundation;
using Windows.Win32.System.Com;

namespace SimpleVideoEditor.Media;

/// <summary>Windows' encoder or decoder, talked to directly, with a buffer for what comes out.</summary>
internal sealed unsafe class Transform : IDisposable
{
    private Com<IMFTransform>? transform;
    private Com<IMFMediaBuffer>? buffer;
    private Com<IMFSample>? sample;
    private byte[] held = [];

    public IMFTransform* Ptr => transform!.Ptr;
    /// <summary>What the last output copied out. Kept until the next one.</summary>
    public ReadOnlySpan<byte> Output => held;

    public Transform(Guid id, int room)
    {
        Mf.Start();
        Guid type = id, side = IMFTransform.IID_Guid;
        void* found;
        PInvoke.CoCreateInstance(&type, null, CLSCTX.CLSCTX_INPROC_SERVER, &side, &found).ThrowOnFailure();
        transform = new((IMFTransform*)found);
        try { Allocate(Math.Max(room, 1)); }
        catch { Dispose(); throw; }
    }

    /// <summary>Grows the output buffer to what Windows asks for, and at least this many bytes.</summary>
    public void Fit(int least)
    {
        MFT_OUTPUT_STREAM_INFO info;
        Ptr->GetOutputStreamInfo(0, &info);
        var want = Math.Max(least, (int)info.cbSize);
        if (want > held.Length) Allocate(want);
    }

    public void Tell(MFT_MESSAGE_TYPE message) => Ptr->ProcessMessage(message, 0);

    /// <summary>The sound as ordinary numbers, which is what a decoder is asked for.</summary>
    public Com<IMFMediaType> Floats()
    {
        for (uint i = 0; ; i++)
        {
            IMFMediaType* offered;
            Ptr->GetOutputAvailableType(0, i, &offered).ThrowOnFailure();
            var type = new Com<IMFMediaType>(offered);
            if (Mf.Kind(type) != PInvoke.MFAudioFormat_Float) { type.Dispose(); continue; }
            try { Ptr->SetOutputType(0, type, 0); }
            catch { type.Dispose(); throw; }
            return type;
        }
    }

    public HRESULT ProcessInput(ReadOnlySpan<byte> bytes, long time, long duration)
    {
        IMFMediaBuffer* memory;
        PInvoke.MFCreateMemoryBuffer((uint)bytes.Length, &memory).ThrowOnFailure();
        using var owned = new Com<IMFMediaBuffer>(memory);
        memory->Lock(out var room, out _, out _);
        bytes.CopyTo(new Span<byte>(room, bytes.Length));
        memory->Unlock();
        memory->SetCurrentLength((uint)bytes.Length);
        IMFSample* made;
        PInvoke.MFCreateSample(&made).ThrowOnFailure();
        using var packet = new Com<IMFSample>(made);
        made->AddBuffer(memory);
        made->SetSampleTime(time);
        made->SetSampleDuration(duration);
        return Ptr->ProcessInput(0, made, 0);
    }

    public HRESULT ProcessOutput(out long time, out int bytes)
    {
        time = 0;
        bytes = 0;
        var sound = buffer ?? throw new ObjectDisposedException(nameof(Transform));
        var filled = sample ?? throw new ObjectDisposedException(nameof(Transform));
        sound.Ptr->SetCurrentLength(0);
        var output = new MFT_OUTPUT_DATA_BUFFER { pSample = filled.Ptr };
        uint status;
        var result = Ptr->ProcessOutput(0, 1, &output, &status);
        if (output.pEvents is not null) ((IUnknown*)output.pEvents)->Release();
        if (result.Failed) return result;
        long ticks;
        filled.Ptr->GetSampleTime(&ticks);
        time = ticks;
        sound.Ptr->Lock(out var data, out _, out var length);
        try
        {
            bytes = (int)length;
            if (bytes > held.Length) held = new byte[bytes];
            if (bytes > 0) new ReadOnlySpan<byte>(data, bytes).CopyTo(held);
            return result;
        }
        finally { sound.Ptr->Unlock(); }
    }

    public void Dispose()
    {
        transform?.Dispose();
        sample?.Dispose();
        buffer?.Dispose();
        transform = null;
        sample = null;
        buffer = null;
    }

    private void Allocate(int room)
    {
        IMFMediaBuffer* memory;
        PInvoke.MFCreateMemoryBuffer((uint)room, &memory).ThrowOnFailure();
        var nextBuffer = new Com<IMFMediaBuffer>(memory);
        IMFSample* empty;
        PInvoke.MFCreateSample(&empty).ThrowOnFailure();
        var nextSample = new Com<IMFSample>(empty);
        try { empty->AddBuffer(memory); }
        catch { nextSample.Dispose(); nextBuffer.Dispose(); throw; }
        sample?.Dispose();
        buffer?.Dispose();
        sample = nextSample;
        buffer = nextBuffer;
        if (held.Length < room) held = new byte[room];
    }
}
