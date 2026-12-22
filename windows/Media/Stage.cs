using System.Diagnostics;
using Windows.Win32;
using Windows.Win32.Graphics.Direct3D11;
using Windows.Win32.Graphics.Dwm;
using Windows.Win32.Graphics.Dxgi;
using Windows.Win32.Graphics.Dxgi.Common;

namespace SimpleVideoEditor.Media;

/// <summary>Where the player's pictures appear. Windows puts them on the screen by itself, without XAML in between.</summary>
internal sealed unsafe class Stage(Gpu gpu) : IDisposable
{
    private readonly Painter painter = new(gpu);
    private Com<IDXGISwapChain1>? chain;
    private Canvas? canvas;
    private int turn;

    public Gpu Gpu => gpu;
    /// <summary>In real pixels, and how many of them make one of XAML's.</summary>
    public (int Width, int Height, double Scale) Size { get; private set; }
    public nint Chain => chain is null ? 0 : (nint)chain.Ptr;
    /// <summary>What was painted last. Null when everything is black.</summary>
    public Decoded? Picture { get; private set; }
    public MediaInfo? Video { get; private set; }
    /// <summary>When it is due, in the time of what is open.</summary>
    public double Time { get; private set; }
    /// <summary>For tests: called right before something goes to the screen.</summary>
    public Action<Stage>? Presenting { get; init; }

    /// <summary>Takes on another size, with the same picture. The first one makes the chain.</summary>
    public void Fit((int Width, int Height, double Scale) size)
    {
        canvas?.Dispose();
        canvas = null;
        if (chain is null) chain = Make(size.Width, size.Height);
        else if ((size.Width, size.Height) != (Size.Width, Size.Height))
        {
            // Windows only lets go of the old images once nothing waits to be drawn into them.
            gpu.Flush();
            chain.Ptr->ResizeBuffers(0, (uint)size.Width, (uint)size.Height, DXGI_FORMAT.DXGI_FORMAT_UNKNOWN, 0);
        }
        using (var back = Back()) canvas = Canvas.Over(gpu, back, size.Width, size.Height);
        // XAML stretches everything by the scale of the screen, but these are real pixels already. Some versions of Windows
        // don't admit to the interface that introduced this, only to the one after it.
        using (var three = chain.As<IDXGISwapChain3>())
        {
            var shrink = new DXGI_MATRIX_3X2_F { _11 = (float)(1 / size.Scale), _22 = (float)(1 / size.Scale) };
            if (three is not null) three.Ptr->SetMatrixTransform(&shrink);
        }
        Size = size;
        if (Picture is null) Black(); else Paint(Picture);
        Present();
    }

    private Com<IDXGISwapChain1> Make(int width, int height)
    {
        using var device = gpu.Device.As<IDXGIDevice>()!;
        IDXGIAdapter* found;
        device.Ptr->GetAdapter(&found);
        using var adapter = new Com<IDXGIAdapter>(found);
        var id = IDXGIFactory2.IID_Guid;
        void* parent;
        adapter.Ptr->GetParent(&id, &parent);
        using var factory = new Com<IDXGIFactory2>((IDXGIFactory2*)parent);
        var d = new DXGI_SWAP_CHAIN_DESC1
        {
            Width = (uint)width, Height = (uint)height, Format = DXGI_FORMAT.DXGI_FORMAT_B8G8R8A8_UNORM, SampleDesc = new() { Count = 1 },
            BufferUsage = DXGI_USAGE.DXGI_USAGE_RENDER_TARGET_OUTPUT, BufferCount = 3, Scaling = DXGI_SCALING.DXGI_SCALING_STRETCH,
            SwapEffect = DXGI_SWAP_EFFECT.DXGI_SWAP_EFFECT_FLIP_SEQUENTIAL, AlphaMode = DXGI_ALPHA_MODE.DXGI_ALPHA_MODE_IGNORE,
        };
        IDXGISwapChain1* made;
        factory.Ptr->CreateSwapChainForComposition(gpu.Device.Unknown, &d, null, &made);
        return new(made);
    }

    /// <summary>The image that is drawn next.</summary>
    internal Com<ID3D11Texture2D> Back()
    {
        var id = ID3D11Texture2D.IID_Guid;
        void* texture;
        chain!.Ptr->GetBuffer(0, &id, &texture);
        return new((ID3D11Texture2D*)texture);
    }

    /// <summary>Paints a picture as big as it fits, with black around it. Present puts it on the screen.</summary>
    /// <param name="turn">Clockwise, in degrees, to make it upright.</param>
    public void Paint(Decoded picture, int turn, MediaInfo video, double time)
    {
        // Until somebody says how big it should be, there is nothing to paint on.
        if (canvas is null) return;
        Picture = null;
        (this.turn, Video, Time) = (turn, video, time);
        Paint(picture);
        Picture = picture;
    }

    // The painter keeps what it painted last, so it can do that again after the picture itself was let go.
    private void Paint(Decoded picture) => painter.Paint(picture, turn, Reel.Place(Video!, (Size.Width, Size.Height), fill: false), canvas!);

    public void Clear()
    {
        Picture = null;
        Black();
        Present();
    }

    private void Black()
    {
        if (canvas is null) return;
        ReadOnlySpan<float> black = [0, 0, 0, 1];
        gpu.Context.Ptr->ClearRenderTargetView(canvas.Views[0], black);
    }

    /// <summary>Puts it on the screen with the next refresh. Never waits: a picture that hasn't been seen yet is replaced.</summary>
    public void Present()
    {
        if (chain is null) return;
        Presenting?.Invoke(this);
        chain.Ptr->Present(0, 0);
        if (gpu.Lost) throw new InvalidOperationException("The graphics chip was reset.");
    }

    /// <summary>Hands over the chain, for when somebody still uses it after everything else is gone.</summary>
    public Com<IDXGISwapChain1>? Detach()
    {
        var left = chain;
        chain = null;
        return left;
    }

    public void Dispose()
    {
        canvas?.Dispose();
        chain?.Dispose();
        painter.Dispose();
    }
}

/// <summary>Follows the screen's refreshes.</summary>
internal sealed unsafe class Beat
{
    private long last;
    private int waits;

    /// <summary>From one to the next, in ticks of the Stopwatch.</summary>
    public long Length { get; private set; } = Stopwatch.Frequency / 60;

    /// <summary>Asks again how often the screen refreshes.</summary>
    public void Look()
    {
        var info = new DWM_TIMING_INFO { cbSize = (uint)sizeof(DWM_TIMING_INFO) };
        if (PInvoke.DwmGetCompositionTimingInfo(default, &info).Failed) return;
        var said = (long)info.qpcRefreshPeriod;
        if (said > Stopwatch.Frequency / 1000 && said < Stopwatch.Frequency / 20) Length = said;
    }

    /// <summary>Waits for the next refresh, and says when it was.</summary>
    public long Wait()
    {
        // Without a screen, or while it is off, Windows may not wait at all.
        if (PInvoke.DwmFlush().Failed || Stopwatch.GetElapsedTime(last).TotalMilliseconds < 1.5) Thread.Sleep(4);
        last = Stopwatch.GetTimestamp();
        // The window may move to another screen, and some screens refresh less often to save power.
        if (++waits % 64 == 0) Look();
        return last;
    }
}
