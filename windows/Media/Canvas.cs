using Windows.Win32.Graphics.Direct3D11;
using Windows.Win32.Graphics.Dxgi.Common;
using Windows.Win32.Media.MediaFoundation;

namespace SimpleVideoEditor.Media;

/// <summary>What pictures are drawn into: whole colours for the screen, or brightness and colour apart for a video.</summary>
internal sealed unsafe class Canvas : IDisposable
{
    public int Width { get; }
    public int Height { get; }
    /// <summary>One for whole colours. Otherwise brightness, then colour at half the size.</summary>
    public Com<ID3D11RenderTargetView>[] Views { get; }
    public bool Whole => Views.Length == 1;

    private readonly Gpu gpu;
    // Empty when it draws straight into somebody else's texture.
    private readonly Com<ID3D11Texture2D>[] drawn, readable;

    public Canvas(Gpu gpu, int width, int height, bool whole)
    {
        (this.gpu, Width, Height) = (gpu, width, height);
        (int, int, DXGI_FORMAT)[] parts = whole
            ? [(width, height, DXGI_FORMAT.DXGI_FORMAT_B8G8R8A8_UNORM)]
            : [(width, height, DXGI_FORMAT.DXGI_FORMAT_R8_UNORM), (width / 2, height / 2, DXGI_FORMAT.DXGI_FORMAT_R8G8_UNORM)];
        drawn = [.. parts.Select(p => gpu.Texture(p.Item1, p.Item2, p.Item3, D3D11_BIND_FLAG.D3D11_BIND_RENDER_TARGET))];
        readable = [.. parts.Select(p => gpu.Texture(p.Item1, p.Item2, p.Item3, 0, readable: true))];
        Views = [.. parts.Select((p, i) => gpu.Target(drawn[i], p.Item3))];
    }

    private Canvas(Gpu gpu, ID3D11Texture2D* texture, uint slice, int width, int height)
    {
        (this.gpu, Width, Height) = (gpu, width, height);
        drawn = readable = [];
        Views = [gpu.Target(texture, DXGI_FORMAT.DXGI_FORMAT_R8_UNORM, slice), gpu.Target(texture, DXGI_FORMAT.DXGI_FORMAT_R8G8_UNORM, slice)];
    }

    /// <summary>Draws straight into a picture for an encoder on the graphics chip.</summary>
    public static Canvas On(Gpu gpu, Com<IMFSample> sample, int width, int height)
    {
        using var texture = Mf.Texture(sample, out var slice) ?? throw new InvalidOperationException("The picture isn't on the graphics chip.");
        return new(gpu, texture, slice, width, height);
    }

    private Canvas(Gpu gpu, ID3D11Texture2D* texture, int width, int height)
    {
        (this.gpu, Width, Height) = (gpu, width, height);
        drawn = readable = [];
        Views = [gpu.Target(texture, DXGI_FORMAT.DXGI_FORMAT_B8G8R8A8_UNORM)];
    }

    /// <summary>Draws straight into an image for the screen.</summary>
    public static Canvas Over(Gpu gpu, Com<ID3D11Texture2D> image, int width, int height) => new(gpu, image.Ptr, width, height);

    /// <summary>Copies what was drawn into a picture for an encoder that works in ordinary memory.</summary>
    public void Read(Com<IMFSample> to)
    {
        using var pixels = new Pixels(to, Width);
        Read(pixels.Data, pixels.Pitch);
    }

    /// <summary>Copies what was drawn into an array without gaps.</summary>
    public void Read(byte[] to, int pitch)
    {
        fixed (byte* start = to) Read(start, pitch);
    }

    /// <summary>Copies what was drawn into ordinary memory, row after row. Colour comes after brightness.</summary>
    /// <param name="pitch">Bytes from the start of one row to the next.</param>
    private void Read(byte* to, int pitch)
    {
        gpu.Enter();
        try
        {
            var context = gpu.Context.Ptr;
            for (var i = 0; i < drawn.Length; i++) context->CopyResource((ID3D11Resource*)readable[i].Ptr, (ID3D11Resource*)drawn[i].Ptr);
            for (var i = 0; i < drawn.Length; i++)
            {
                var copy = (ID3D11Resource*)readable[i].Ptr;
                context->Map(copy, 0, D3D11_MAP.D3D11_MAP_READ, 0, out var map);
                var rows = i == 0 ? Height : Height / 2;
                Pixels.Copy((byte*)map.pData, (int)map.RowPitch, to, pitch, Whole ? Width * 4 : Width, rows);
                to += (long)rows * pitch;
                context->Unmap(copy, 0);
            }
        }
        finally { gpu.Leave(); }
    }

    public void Dispose()
    {
        foreach (var view in Views) view.Dispose();
        foreach (var texture in drawn) texture.Dispose();
        foreach (var texture in readable) texture.Dispose();
    }
}
