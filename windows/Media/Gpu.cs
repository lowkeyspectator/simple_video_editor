using Windows.Win32;
using Windows.Win32.Graphics.Direct3D;
using Windows.Win32.Graphics.Direct3D11;
using Windows.Win32.Graphics.Dxgi;
using Windows.Win32.Graphics.Dxgi.Common;
using Windows.Win32.Media.MediaFoundation;

namespace SimpleVideoEditor.Media;

/// <summary>Draws with the PC's graphics chip, or with Windows' own stand-in when there is none.</summary>
internal sealed unsafe class Gpu : IDisposable
{
    public Com<ID3D11Device> Device { get; }
    public Com<ID3D11DeviceContext> Context { get; }
    /// <summary>Lets Windows decode and compress video on the chip. Null when it can't do that.</summary>
    public Com<IMFDXGIDeviceManager>? Manager { get; }
    /// <summary>False for Windows' stand-in, which leaves the work to the processor. Tests can claim otherwise.</summary>
    public bool Real { get; init; }
    /// <summary>Knows what the chip gets wrong. Null when there is no chip, or nobody to ask because it is being tried out.</summary>
    public Judge? Judge { get; init; }
    /// <summary>
    /// How much of the time between two pictures enlarging one for the screen may take. The rest is for decoding, for
    /// Windows and for other apps. Tests can have more patience.
    /// </summary>
    public double Patience { get; init; } = 1 / 3.0;
    /// <summary>For tests: what a broken chip makes of the pictures that it decodes. Called once for every video.</summary>
    public Func<Func<Com<IMFSample>, Com<IMFSample>>>? Spoil { get; init; }
    /// <summary>For tests: what a broken chip does to everything that it draws.</summary>
    public Action<Gpu, Canvas>? Smear { get; init; }

    private readonly Com<ID3D11Multithread> gate;
    // When there was no graphics chip, this tells whether something has changed since then.
    private readonly Com<IDXGIFactory2>? offers;
    private static int refusals;

    /// <param name="software">Leave the graphics chip alone.</param>
    /// <param name="share">Hand its pictures on as textures even if it can't decode, so that tests can do so without a graphics chip.</param>
    /// <param name="which">Its place in Windows' list of graphics chips. The first one is the usual one.</param>
    public Gpu(bool software = false, bool share = false, int which = 0)
    {
        Mf.Start();
        const D3D11_CREATE_DEVICE_FLAG colours = D3D11_CREATE_DEVICE_FLAG.D3D11_CREATE_DEVICE_BGRA_SUPPORT, video = D3D11_CREATE_DEVICE_FLAG.D3D11_CREATE_DEVICE_VIDEO_SUPPORT;
        using var other = which > 0 ? Listed(which) : null;
        // When somebody picks one, Windows insists on this answer.
        var kind = other is null ? D3D_DRIVER_TYPE.D3D_DRIVER_TYPE_HARDWARE : D3D_DRIVER_TYPE.D3D_DRIVER_TYPE_UNKNOWN;
        var made = software || which > 0 && other is null ? null : Create(kind, colours | video, other) ?? Create(kind, colours, other);
        (Device, Context) = made ?? StandIn();
        var judge = made is null ? null : Judge.Of($"{Name}, driver {Driver}", which);
        if (judge is { Draws: false })
        {
            // Somebody has already found out that this chip is no use.
            Context.Dispose();
            Device.Dispose();
            (made, judge) = (null, null);
            (Device, Context) = StandIn();
        }
        Real = made is not null && !Imitates(About());
        // While its driver is updated, the chip is gone for some seconds. Windows doesn't always say when it is back. In case
        // the changes never end, only the first few of these stand-ins pay attention.
        if (!software && which == 0 && !Real && Interlocked.Increment(ref refusals) <= 10)
        {
            using var adapter = Adapter();
            var id = IDXGIFactory2.IID_Guid;
            void* parent;
            adapter.Ptr->GetParent(&id, &parent);
            offers = new((IDXGIFactory2*)parent);
        }
        // Windows' decoders use the same device from their own threads.
        gate = Context.As<ID3D11Multithread>()!;
        gate.Ptr->SetMultithreadProtected(true);

        using var decoder = Device.As<ID3D11VideoDevice>();
        if ((decoder is not null || share) && Supports(DXGI_FORMAT.DXGI_FORMAT_NV12))
        {
            IMFDXGIDeviceManager* manager;
            PInvoke.MFCreateDXGIDeviceManager(out var token, &manager).ThrowOnFailure();
            Manager = new(manager);
            manager->ResetDevice(Device.Unknown, token);
        }
        if (Real || Manager is not null) Judge = judge;

        static Tuple<Com<ID3D11Device>, Com<ID3D11DeviceContext>> StandIn() => Create(D3D_DRIVER_TYPE.D3D_DRIVER_TYPE_WARP, colours) ?? throw new EditorException("Windows can't draw pictures on this PC. Installing its updates may help.");
    }

    private static Tuple<Com<ID3D11Device>, Com<ID3D11DeviceContext>>? Create(D3D_DRIVER_TYPE kind, D3D11_CREATE_DEVICE_FLAG flags, Com<IDXGIAdapter>? adapter = null)
    {
        ReadOnlySpan<D3D_FEATURE_LEVEL> levels = [D3D_FEATURE_LEVEL.D3D_FEATURE_LEVEL_11_1, D3D_FEATURE_LEVEL.D3D_FEATURE_LEVEL_11_0, D3D_FEATURE_LEVEL.D3D_FEATURE_LEVEL_10_1, D3D_FEATURE_LEVEL.D3D_FEATURE_LEVEL_10_0];
        ID3D11Device* device = null;
        ID3D11DeviceContext* context = null;
        var result = PInvoke.D3D11CreateDevice(adapter is null ? null : adapter.Ptr, kind, default, flags, levels, PInvoke.D3D11_SDK_VERSION, &device, out _, &context);
        return result.Succeeded ? new(new(device), new(context)) : null;
    }

    /// <summary>
    /// Makes one for each graphics chip in the PC. The usual one comes first, because it is good enough and saves power.
    /// But in a PC with two, only the other may be able to compress videos, or have a driver that works.
    /// </summary>
    public static IReadOnlyList<Func<Gpu>> All
    {
        get
        {
            List<Func<Gpu>> all = [() => new Gpu()];
            for (var i = 1; Listed(i) is { } adapter; i++)
            {
                var which = i;
                if (!Imitates(adapter.Ptr->GetDesc())) all.Add(() => new Gpu(which: which));
                adapter.Dispose();
            }
            return all;
        }
    }

    /// <summary>Null after the last one.</summary>
    private static Com<IDXGIAdapter>? Listed(int which)
    {
        var id = IDXGIFactory2.IID_Guid;
        void* made;
        if (PInvoke.CreateDXGIFactory1(&id, &made).Failed) return null;
        using var factory = new Com<IDXGIFactory2>((IDXGIFactory2*)made);
        IDXGIAdapter* found = null;
        try { factory.Ptr->EnumAdapters((uint)which, &found); }
        catch (Exception) { return null; }
        return found is null ? null : new(found);
    }

    /// <summary>Whether it is Windows' stand-in. Windows lists that, too, and passes it off as the graphics chip when there is no working driver.</summary>
    private static bool Imitates(DXGI_ADAPTER_DESC about) => about is { VendorId: 0x1414, DeviceId: 0x8C };

    public bool Supports(DXGI_FORMAT format)
    {
        const uint needed = (uint)(D3D11_FORMAT_SUPPORT.D3D11_FORMAT_SUPPORT_TEXTURE2D | D3D11_FORMAT_SUPPORT.D3D11_FORMAT_SUPPORT_SHADER_SAMPLE | D3D11_FORMAT_SUPPORT.D3D11_FORMAT_SUPPORT_RENDER_TARGET);
        return Device.Ptr->CheckFormatSupport(format, out var support).Succeeded && (support & needed) == needed;
    }

    /// <summary>
    /// Its driver was updated or gave up, so nothing made with it works any more. Or it was caught drawing nonsense. Or it
    /// is only a stand-in, and by now there may be a graphics chip.
    /// </summary>
    public bool Lost => Judge is { Draws: false } || Device.Ptr->GetDeviceRemovedReason().Failed || offers is not null && !(bool)offers.Ptr->IsCurrent();

    /// <summary>Keeps other threads out while several steps belong together.</summary>
    public void Enter() => gate.Ptr->Enter();
    public void Leave() => gate.Ptr->Leave();

    /// <summary>Starts everything that was asked for. Some encoders take a picture as it is now, finished or not.</summary>
    public void Flush() => Context.Ptr->Flush();

    public string Name => About().Description.ToString();

    /// <summary>What it says about itself.</summary>
    internal DXGI_ADAPTER_DESC About()
    {
        using var adapter = Adapter();
        return adapter.Ptr->GetDesc();
    }

    /// <summary>The version of its driver.</summary>
    internal string Driver
    {
        get
        {
            using var adapter = Adapter();
            var id = IDXGIDevice.IID_Guid;
            long version = 0;
            return adapter.Ptr->CheckInterfaceSupport(&id, &version).Failed ? "unknown" : $"{version >> 48 & 0xFFFF}.{version >> 32 & 0xFFFF}.{version >> 16 & 0xFFFF}.{version & 0xFFFF}";
        }
    }

    private Com<IDXGIAdapter> Adapter()
    {
        using var device = Device.As<IDXGIDevice>()!;
        IDXGIAdapter* found;
        device.Ptr->GetAdapter(&found);
        return new(found);
    }

    // MARK: Making things

    /// <param name="readable">For reading back what was drawn. Such a texture can't be drawn into itself.</param>
    public Com<ID3D11Texture2D> Texture(int width, int height, DXGI_FORMAT format, D3D11_BIND_FLAG use, bool readable = false)
    {
        var d = new D3D11_TEXTURE2D_DESC
        {
            Width = (uint)width, Height = (uint)height, MipLevels = 1, ArraySize = 1, Format = format, SampleDesc = new() { Count = 1 },
            Usage = readable ? D3D11_USAGE.D3D11_USAGE_STAGING : D3D11_USAGE.D3D11_USAGE_DEFAULT, BindFlags = use,
            CPUAccessFlags = readable ? D3D11_CPU_ACCESS_FLAG.D3D11_CPU_ACCESS_READ : 0,
        };
        ID3D11Texture2D* texture;
        Device.Ptr->CreateTexture2D(d, null, &texture);
        return new(texture);
    }

    /// <summary>For taking colours from a texture. Pictures that keep brightness and colour apart need two of these.</summary>
    public Com<ID3D11ShaderResourceView> Source(ID3D11Texture2D* texture, DXGI_FORMAT format)
    {
        var d = new D3D11_SHADER_RESOURCE_VIEW_DESC { Format = format, ViewDimension = D3D_SRV_DIMENSION.D3D_SRV_DIMENSION_TEXTURE2D };
        d.Texture2D.MipLevels = 1;
        ID3D11ShaderResourceView* view;
        Device.Ptr->CreateShaderResourceView((ID3D11Resource*)texture, d, &view);
        return new(view);
    }

    /// <summary>For drawing into a texture, or into one of several that Windows made as one.</summary>
    public Com<ID3D11RenderTargetView> Target(ID3D11Texture2D* texture, DXGI_FORMAT format, uint slice = 0)
    {
        var d = new D3D11_RENDER_TARGET_VIEW_DESC { Format = format, ViewDimension = D3D11_RTV_DIMENSION.D3D11_RTV_DIMENSION_TEXTURE2DARRAY };
        d.Texture2DArray.FirstArraySlice = slice;
        d.Texture2DArray.ArraySize = 1;
        ID3D11RenderTargetView* view;
        Device.Ptr->CreateRenderTargetView((ID3D11Resource*)texture, d, &view);
        return new(view);
    }

    public void Dispose()
    {
        Manager?.Dispose();
        offers?.Dispose();
        gate.Dispose();
        Context.Dispose();
        Device.Dispose();
    }
}

/// <summary>The ones that everything but exporting shares. They live as long as the app does.</summary>
internal sealed class Gpus
{
    private Gpu? fast, slow;

    /// <summary>Tests can bring their own. True means to leave the graphics chip alone.</summary>
    public Func<bool, Gpu> Make { get; init; } = software => new Gpu(software);

    public Gpu Fast { get { lock (this) return fast is null or { Lost: true } ? fast = Make(false) : fast; } }
    /// <summary>For what the graphics chip can't manage.</summary>
    public Gpu Slow { get { lock (this) return slow ??= Make(true); } }
}
