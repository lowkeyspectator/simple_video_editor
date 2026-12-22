using Windows.Win32;
using Windows.Win32.Media.MediaFoundation;

namespace SimpleVideoEditor.Media;

/// <summary>Holds a picture's memory in place while it is read or written. Brightness comes first, then colour.</summary>
internal sealed unsafe class Pixels : IDisposable
{
    private readonly Com<IMFMediaBuffer> buffer;
    private readonly Com<IMF2DBuffer>? flat;

    public byte* Data { get; }
    /// <summary>Bytes from the start of one row to the next.</summary>
    public int Pitch { get; }

    /// <param name="width">Bytes in a row, for memory that doesn't tell how its rows lie.</param>
    public Pixels(Com<IMFSample> sample, int width)
    {
        IMFMediaBuffer* first;
        sample.Ptr->GetBufferByIndex(0, &first);
        buffer = new(first);
        flat = buffer.As<IMF2DBuffer>();
        byte* data;
        var pitch = width;
        if (flat is null) first->Lock(out data, out _, out _);
        else flat.Ptr->Lock2D(out data, out pitch);
        Data = data;
        Pitch = pitch;
    }

    public static void Copy(byte* from, int step, byte* to, int pitch, int bytes, int rows)
    {
        for (var y = 0; y < rows; y++) Buffer.MemoryCopy(from + (long)y * step, to + (long)y * pitch, bytes, bytes);
    }

    public void Dispose()
    {
        if (flat is null) buffer.Ptr->Unlock();
        else flat.Ptr->Unlock2D();
        flat?.Dispose();
        buffer.Dispose();
    }
}
