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

    // How long the graphics chip takes to enlarge pictures: for one point of each of the last few, and what counts.
    private readonly Meter meter = new(gpu);
    private readonly Queue<(double Each, double Points)> lately = new();
    private (double Each, double Points)? speed;
    private (bool, Colours) look;
    private double measured;
    private int unanswered;

    public Gpu Gpu => gpu;
    /// <summary>Of the element that shows it, in real pixels, and how many of them make one of XAML's.</summary>
    public (int Width, int Height, double Scale) Size { get; private set; }
    /// <summary>Of what is painted. Windows stretches that to the size of the element.</summary>
    public (int Width, int Height) Drawn { get; private set; }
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
        Size = size;
        Learn();
        Stretch();
        if (Picture is null) Black(); else Paint(Picture);
        Present();
    }

    /// <summary>
    /// How large the images have to be. As large as the element, because enlarging pictures here makes them crisper than
    /// Windows does. But that can be too much for a small graphics chip with a large screen. And without a chip it takes
    /// the processor several times longer than everything else together. Then they only get as large as the video needs,
    /// and Windows stretches them while it draws the window.
    /// </summary>
    private (int Width, int Height) Suits()
    {
        if (Video is null) return (Size.Width, Size.Height);
        var place = Reel.Place(Video, (Size.Width, Size.Height), fill: false);
        var part = Math.Min(1, Video.Width / place.Width);
        if (part == 1 || Quick(place.Width * place.Height)) return (Size.Width, Size.Height);
        return (Math.Max(1, (int)Math.Round(Size.Width * part)), Math.Max(1, (int)Math.Round(Size.Height * part)));
    }

    /// <summary>How long a picture is up, in seconds. Hardly any screen shows more than 120 of them.</summary>
    private double Interval => 1 / Math.Min(120, Video!.Frames.Rate);

    /// <summary>Whether the chip enlarges a picture to that many points quickly enough, as far as it is known.</summary>
    private bool Quick(double points)
    {
        // A chip that can't even tell how long it takes is better left alone.
        if (unanswered > 30) return false;
        if (speed is not { } known) return gpu.Real;
        // Some of the time doesn't depend on the size, so small pictures make the chip seem slower than it is. If that was
        // quick enough, it may try a much larger one.
        return known.Each * (points > 2 * known.Points ? known.Points : points) < gpu.Patience * Interval;
    }

    /// <summary>Takes in how long the chip needed for the picture that was measured last, if that is known by now.</summary>
    private void Learn()
    {
        if (meter.Read() is not { } time || Video is null) return;
        unanswered = 0;
        lately.Enqueue((time / measured, measured));
        if (lately.Count > 5) lately.Dequeue();
        // It may have been asleep or busy with something else, so the second best counts. If it can't keep up at all, two are enough.
        if (lately.Count == 5 || lately.Count > 1 && lately.All(t => t.Each * t.Points > Interval)) speed = lately.OrderBy(t => t.Each).ElementAt(1);
    }

    /// <summary>Makes the images as large as they have to be, and tells Windows how to stretch them.</summary>
    private void Stretch()
    {
        var (width, height) = Suits();
        if (Drawn != (width, height))
        {
            canvas?.Dispose();
            canvas = null;
            if (chain is null) chain = Make(width, height);
            else
            {
                // Windows only lets go of the old images once nothing waits to be drawn into them.
                gpu.Flush();
                chain.Ptr->ResizeBuffers(0, (uint)width, (uint)height, DXGI_FORMAT.DXGI_FORMAT_UNKNOWN, 0);
            }
            using var back = Back();
            canvas = Canvas.Over(gpu, back, width, height);
            Drawn = (width, height);
        }
        // XAML counts in its own pixels, but these are real ones. Some versions of Windows don't admit to the interface that
        // introduced this, only to the one after it. It counts from the next picture on.
        using var three = chain!.As<IDXGISwapChain3>();
        var stretch = new DXGI_MATRIX_3X2_F { _11 = (float)(Size.Width / Size.Scale / width), _22 = (float)(Size.Height / Size.Scale / height) };
        if (three is not null) three.Ptr->SetMatrixTransform(&stretch);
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
        Learn();
        (this.turn, Video, Time) = (turn, video, time);
        // Some colours are much more work than others, HDR above all.
        var colours = (picture.Format.Deep, picture.Format.Colours);
        if (look != colours)
        {
            look = colours;
            lately.Clear();
            speed = null;
        }
        if (Drawn != Suits()) Stretch();
        Paint(picture);
        Picture = picture;
    }

    // The painter keeps what it painted last, so it can do that again after the picture itself was let go.
    private void Paint(Decoded picture)
    {
        var place = Reel.Place(Video!, Drawn, fill: false);
        var enlarges = place.Width > Video!.Width * 1.01;
        // Nothing of what Windows' decoders do with the chip meanwhile may be measured, too. After a jump the chip may still
        // be busy with decoding this very picture, so it is fetched first.
        gpu.Enter();
        try
        {
            painter.Load(picture);
            var measures = enlarges && meter.Begin();
            painter.Paint(picture, turn, place, canvas!);
            if (measures)
            {
                meter.End();
                measured = place.Width * place.Height;
            }
        }
        finally { gpu.Leave(); }
        if (enlarges) unanswered++;
    }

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
        meter.Dispose();
    }
}

/// <summary>Finds out how long the graphics chip works on something. It tells later, and nobody ever waits for that.</summary>
internal sealed unsafe class Meter(Gpu gpu) : IDisposable
{
    private readonly Com<ID3D11Query> around = Query(gpu, D3D11_QUERY.D3D11_QUERY_TIMESTAMP_DISJOINT), first = Query(gpu, D3D11_QUERY.D3D11_QUERY_TIMESTAMP), last = Query(gpu, D3D11_QUERY.D3D11_QUERY_TIMESTAMP);
    private bool open;

    private static Com<ID3D11Query> Query(Gpu gpu, D3D11_QUERY what)
    {
        var d = new D3D11_QUERY_DESC { Query = what };
        ID3D11Query* query;
        gpu.Device.Ptr->CreateQuery(&d, &query);
        return new(query);
    }

    /// <summary>False as long as the last answer isn't there. Then End must not be called.</summary>
    public bool Begin()
    {
        if (open) return false;
        gpu.Context.Ptr->Begin((ID3D11Asynchronous*)around.Ptr);
        gpu.Context.Ptr->End((ID3D11Asynchronous*)first.Ptr);
        return true;
    }

    public void End()
    {
        gpu.Context.Ptr->End((ID3D11Asynchronous*)last.Ptr);
        gpu.Context.Ptr->End((ID3D11Asynchronous*)around.Ptr);
        open = true;
    }

    /// <summary>
    /// In seconds. Null as long as the chip isn't that far, and when it changed its speed in between. Some only pretend to
    /// have a clock, but nothing is drawn in no time at all.
    /// </summary>
    public double? Read()
    {
        D3D11_QUERY_DATA_TIMESTAMP_DISJOINT about;
        ulong from, to;
        if (!open || !Ask(around, &about, (uint)sizeof(D3D11_QUERY_DATA_TIMESTAMP_DISJOINT)) || !Ask(first, &from, sizeof(ulong)) || !Ask(last, &to, sizeof(ulong))) return null;
        open = false;
        return (bool)about.Disjoint || about.Frequency == 0 || to <= from ? null : (to - from) / (double)about.Frequency;
    }

    private bool Ask(Com<ID3D11Query> query, void* answer, uint size)
    {
        // The answer comes by itself once the picture is on its way to the screen. “Not yet” isn't an error.
        const uint leave = 1;
        return gpu.Context.Ptr->GetData((ID3D11Asynchronous*)query.Ptr, answer, size, leave).Value == 0;
    }

    public void Dispose()
    {
        around.Dispose();
        first.Dispose();
        last.Dispose();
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
