using System.Diagnostics;
using System.Runtime.InteropServices;
using Windows.Graphics.DirectX.Direct3D11;
using Windows.Media.Playback;
using Windows.Win32;
using Windows.Win32.Graphics.Direct3D11;
using Windows.Win32.Graphics.Dxgi.Common;
using WinRT;

namespace SimpleVideoEditor.Media.Tests;

/// <summary>Stands in for a screen: takes every picture Windows' media player shows and reads its number.</summary>
internal sealed unsafe class Screen : IDisposable
{
    [DllImport("d3d11.dll")] private static extern int CreateDirect3D11SurfaceFromDXGISurface(void* dxgi, out nint surface);
    private static readonly Guid DxgiSurface = new("cafcb56c-6ac3-4889-bf47-9e23bbd260ec");

    private const int Width = 320, Height = 180;
    private readonly MediaPlayer player;
    private readonly Gpu gpu = new();
    private readonly Com<ID3D11Texture2D> texture, copy;
    private readonly IDirect3DSurface surface;
    private readonly Stopwatch clock = Stopwatch.StartNew();
    private readonly List<(double When, double Position, int Number)> shown = [];

    public Screen(MediaPlayer player)
    {
        this.player = player;
        texture = gpu.Texture(Width, Height, DXGI_FORMAT.DXGI_FORMAT_B8G8R8A8_UNORM, D3D11_BIND_FLAG.D3D11_BIND_RENDER_TARGET | D3D11_BIND_FLAG.D3D11_BIND_SHADER_RESOURCE);
        copy = gpu.Texture(Width, Height, DXGI_FORMAT.DXGI_FORMAT_B8G8R8A8_UNORM, 0, readable: true);
        var id = DxgiSurface;
        void* dxgi;
        texture.Unknown->QueryInterface(&id, &dxgi).ThrowOnFailure();
        Marshal.ThrowExceptionForHR(CreateDirect3D11SurfaceFromDXGISurface(dxgi, out var made));
        surface = MarshalInterface<IDirect3DSurface>.FromAbi(made);
        Marshal.Release(made);
        Marshal.Release((nint)dxgi);
        player.IsVideoFrameServerEnabled = true;
        player.VideoFrameAvailable += Take;
    }

    /// <summary>Seconds since this began.</summary>
    public double Now => clock.Elapsed.TotalSeconds;

    public List<(double When, double Position, int Number)> Shown { get { lock (shown) return [.. shown]; } }

    public void Clear() { lock (shown) shown.Clear(); }

    private void Take(MediaPlayer from, object what)
    {
        try
        {
            var position = from.PlaybackSession.Position.TotalSeconds;
            lock (shown)
            {
                from.CopyFrameToVideoSurface(surface);
                shown.Add((Now, position, Read()));
            }
        }
        catch (Exception e) { lock (shown) if (shown.Count < 3) { Check.Note("no picture: " + e.Message); shown.Add((Now, -1, -1)); } }
    }

    private int Read()
    {
        gpu.Enter();
        try
        {
            var context = gpu.Context.Ptr;
            context->CopyResource((ID3D11Resource*)copy.Ptr, (ID3D11Resource*)texture.Ptr);
            context->Map((ID3D11Resource*)copy.Ptr, 0, D3D11_MAP.D3D11_MAP_READ, 0, out var map);
            var number = 0;
            for (var i = 0; i < 16; i++) number = number << 1 | (((byte*)map.pData)[Height / 8 * map.RowPitch + (Width * i / 16 + Width / 32) * 4 + 1] > 128 ? 1 : 0);
            context->Unmap((ID3D11Resource*)copy.Ptr, 0);
            return number;
        }
        finally { gpu.Leave(); }
    }

    public void Dispose()
    {
        player.VideoFrameAvailable -= Take;
        surface.Dispose();
        copy.Dispose();
        texture.Dispose();
        gpu.Dispose();
    }
}
