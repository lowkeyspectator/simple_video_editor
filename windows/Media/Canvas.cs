using Windows.Win32.Graphics.Direct3D11;
using Windows.Win32.Graphics.Dxgi.Common;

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

    /// <summary>Draws into a texture that Windows made for its encoder.</summary>
    public Canvas(Gpu gpu, ID3D11Texture2D* texture, int width, int height)
    {
        (this.gpu, Width, Height) = (gpu, width, height);
        drawn = readable = [];
        Views = [gpu.Target(texture, DXGI_FORMAT.DXGI_FORMAT_R8_UNORM), gpu.Target(texture, DXGI_FORMAT.DXGI_FORMAT_R8G8_UNORM)];
    }

    /// <summary>Copies what was drawn into an array without gaps.</summary>
    public void Read(byte[] to, int pitch)
    {
        fixed (byte* start = to) Read(start, pitch);
    }

    /// <summary>Copies what was drawn into ordinary memory, row after row. Colour comes after brightness.</summary>
    /// <param name="pitch">Bytes from the start of one row to the next.</param>
    public void Read(byte* to, int pitch)
    {
        var context = gpu.Context.Ptr;
        for (var i = 0; i < drawn.Length; i++)
        {
            var copy = (ID3D11Resource*)readable[i].Ptr;
            context->CopyResource(copy, (ID3D11Resource*)drawn[i].Ptr);
            context->Map(copy, 0, D3D11_MAP.D3D11_MAP_READ, 0, out var map);
            int rows = i == 0 ? Height : Height / 2, bytes = Whole ? Width * 4 : Width;
            for (var y = 0; y < rows; y++, to += pitch) Buffer.MemoryCopy((byte*)map.pData + (long)y * map.RowPitch, to, bytes, bytes);
            context->Unmap(copy, 0);
        }
    }

    public void Dispose()
    {
        foreach (var view in Views) view.Dispose();
        foreach (var texture in drawn) texture.Dispose();
        foreach (var texture in readable) texture.Dispose();
    }
}
