using System.Drawing;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;
using Windows.Win32;
using Windows.Win32.Graphics.Direct3D;
using Windows.Win32.Graphics.Direct3D11;
using Windows.Win32.Graphics.Dxgi.Common;
using Windows.Win32.Media.MediaFoundation;

namespace SimpleVideoEditor.Media;

/// <summary>Draws decoded pictures: upright, at any size, and in the colours of the target. The work itself is in Painter.hlsl.</summary>
internal sealed unsafe class Painter : IDisposable
{
    /// <summary>The same as in Painter.hlsl.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct Settings
    {
        public Vector2 Across, Down, Origin, Unit;
        public Vector4 Inside, Mix0, Mix1, Mix2, Back0, Back1, Back2, Gamut0, Gamut1, Gamut2;
        public int TapsX, TapsY, Light, Tinted, Enlarge, Weave, Unused1, Unused2;
    }

    /// <summary>The shaders for whole colours, for brightness and for colour: for every picture, for easy ones, and for easy ones that get bigger. The easy ones are faster.</summary>
    private static readonly Lazy<byte[]>[] Compiled = [.. new[] { "", "EASY", "EASY BIGGER" }.SelectMany(only => new[] { "Whole", "Dark", "Hue" }.Select(name => new Lazy<byte[]>(() => Compile(name, "ps_4_0", only))))];
    private static readonly Lazy<byte[]> Everywhere = new(() => Compile("Everywhere", "vs_4_0", "EASY"));

    private readonly Gpu gpu;
    private readonly Com<ID3D11VertexShader> everywhere;
    private readonly Com<ID3D11PixelShader>?[] shaders = new Com<ID3D11PixelShader>?[Compiled.Length];      // made when they are needed
    private readonly Com<ID3D11SamplerState> smooth;
    private readonly Com<ID3D11BlendState> mixing;
    private readonly Com<ID3D11Buffer> settings;

    // The picture that was drawn last. Where two overlap, both are kept, because often only one of them is new.
    private readonly Held[] held = [new(), new()];

    /// <summary>A picture where the shaders can read it: one texture, or two when brightness and colour come apart.</summary>
    private sealed class Held
    {
        public readonly List<Com<ID3D11Texture2D>> Textures = [];
        public readonly List<Com<ID3D11ShaderResourceView>> Sources = [];
        public Decoded? Picture;
        public (int Width, int Height, DXGI_FORMAT Kind) Size;
        public bool Weave;

        public void Empty()
        {
            foreach (var source in Sources) source.Dispose();
            foreach (var texture in Textures) texture.Dispose();
            Sources.Clear();
            Textures.Clear();
        }
    }

    /// <summary>Tests compare both ways to draw the same picture.</summary>
    internal bool NeverEasy { get; init; }

    public Painter(Gpu gpu)
    {
        this.gpu = gpu;
        var device = gpu.Device.Ptr;
        fixed (byte* code = Everywhere.Value)
        {
            ID3D11VertexShader* shader;
            device->CreateVertexShader(code, (nuint)Everywhere.Value.Length, null, &shader);
            everywhere = new(shader);
        }
        var sampler = new D3D11_SAMPLER_DESC
        {
            Filter = D3D11_FILTER.D3D11_FILTER_MIN_MAG_LINEAR_MIP_POINT, MaxLOD = float.MaxValue, MaxAnisotropy = 1, ComparisonFunc = D3D11_COMPARISON_FUNC.D3D11_COMPARISON_NEVER,
            AddressU = D3D11_TEXTURE_ADDRESS_MODE.D3D11_TEXTURE_ADDRESS_CLAMP, AddressV = D3D11_TEXTURE_ADDRESS_MODE.D3D11_TEXTURE_ADDRESS_CLAMP, AddressW = D3D11_TEXTURE_ADDRESS_MODE.D3D11_TEXTURE_ADDRESS_CLAMP,
        };
        ID3D11SamplerState* state;
        device->CreateSamplerState(sampler, &state);
        smooth = new(state);
        // So much of the new picture, and the rest of what is there. How much is said when it is drawn.
        const D3D11_BLEND some = D3D11_BLEND.D3D11_BLEND_BLEND_FACTOR, rest = D3D11_BLEND.D3D11_BLEND_INV_BLEND_FACTOR;
        const D3D11_BLEND_OP sum = D3D11_BLEND_OP.D3D11_BLEND_OP_ADD;
        var both = new D3D11_BLEND_DESC();
        both.RenderTarget._0 = new() { BlendEnable = true, SrcBlend = some, DestBlend = rest, BlendOp = sum, SrcBlendAlpha = some, DestBlendAlpha = rest, BlendOpAlpha = sum, RenderTargetWriteMask = 15 };
        ID3D11BlendState* mix;
        device->CreateBlendState(both, &mix);
        mixing = new(mix);
        var room = new D3D11_BUFFER_DESC { ByteWidth = (uint)sizeof(Settings), BindFlags = D3D11_BIND_FLAG.D3D11_BIND_CONSTANT_BUFFER };
        ID3D11Buffer* buffer;
        device->CreateBuffer(room, null, &buffer);
        settings = new(buffer);
    }

    private Com<ID3D11PixelShader> Shader(byte[] code)
    {
        fixed (byte* bytes = code)
        {
            ID3D11PixelShader* shader;
            gpu.Device.Ptr->CreatePixelShader(bytes, (nuint)code.Length, null, &shader);
            return new(shader);
        }
    }

    /// <summary>
    /// Makes one more of the shaders for the screen. That takes a moment, and a video would stand still for so long when the
    /// first clip of another kind or size comes.
    /// </summary>
    /// <returns>False when all of them are there already.</returns>
    public bool Warm()
    {
        // For easy pictures, for easy ones that get bigger, and for all others.
        foreach (var which in new[] { 3, 6, 0 })
        {
            if (shaders[which] is not null) continue;
            shaders[which] = Shader(Compiled[which].Value);
            return true;
        }
        return false;
    }

    internal static byte[] Compile(string name, string version, string only)
    {
        using var file = new StreamReader(typeof(Painter).Assembly.GetManifestResourceStream("Painter.hlsl")!);
        var text = Encoding.UTF8.GetBytes(string.Concat(only.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(o => $"#define {o}\n")) + file.ReadToEnd());
        ID3DBlob* code = null, problems = null;
        const uint optimize = 1 << 15;
        var result = PInvoke.D3DCompile(text, "Painter.hlsl", null, null, name, version, optimize, 0, &code, &problems);
        using var a = new Com<ID3DBlob>(code);
        using var b = new Com<ID3DBlob>(problems);
        if (result.Failed) throw new InvalidOperationException(problems is null ? $"{name}: {result}" : Encoding.UTF8.GetString(Bytes(problems)));
        return Bytes(code).ToArray();

        static ReadOnlySpan<byte> Bytes(ID3DBlob* blob) => new(blob->GetBufferPointer(), (int)blob->GetBufferSize());
    }

    /// <param name="turn">Clockwise, in degrees, to make the picture upright.</param>
    /// <param name="place">Where the upright picture goes. What falls outside the canvas is cut off.</param>
    /// <param name="shown">How much of it there is: 1 hides what is below it, 0 leaves that as it is.</param>
    /// <param name="over">Goes on top of what the canvas holds already. Otherwise there is only black below and beside it.</param>
    /// <param name="side">Tells two pictures that overlap apart: 0 or 1.</param>
    /// <param name="soft">Take the quickest way to make it bigger. It gets as blurred as when Windows does that.</param>
    public void Paint(Decoded picture, int turn, (double X, double Y, double Width, double Height) place, Canvas canvas, double shown = 1, bool over = false, int side = 0, bool soft = false)
    {
        gpu.Enter();
        try
        {
            Load(picture, side);
            // Edges fall on whole points, and even ones, because video has one colour for every two points.
            var step = canvas.Whole ? 1 : 2;
            int left = Even(place.X), top = Even(place.Y), right = Math.Max(left + step, Even(place.X + place.Width)), bottom = Math.Max(top + step, Even(place.Y + place.Height));
            var used = Prepare(held[side], turn, left, top, right - left, bottom - top, canvas.Whole);
            if (soft) used.Enlarge = 0;
            var kind = NeverEasy || used.Light != 0 || used.Weave != 0 ? 0 : used.Enlarge == 0 ? 1 : 2;
            gpu.Context.Ptr->UpdateSubresource((ID3D11Resource*)settings.Ptr, 0, (D3D11_BOX*)null, &used, 0, 0);
            (left, top, right, bottom) = (Math.Max(left, 0), Math.Max(top, 0), Math.Min(right, canvas.Width), Math.Min(bottom, canvas.Height));
            var black = !over && (shown < 1 || left > 0 || top > 0 || right < canvas.Width || bottom < canvas.Height);
            for (var i = 0; i < canvas.Views.Length; i++) Draw(held[side], canvas, i, kind, black, (float)shown, left, top, right - left, bottom - top);
            gpu.Smear?.Invoke(gpu, canvas);

            int Even(double v) => (int)Math.Round(v / step) * step;
        }
        finally { gpu.Leave(); }
    }

    private void Draw(Held what, Canvas canvas, int part, int kind, bool black, float shown, int left, int top, int width, int height)
    {
        var context = gpu.Context.Ptr;
        var view = canvas.Views[part].Ptr;
        if (black)
        {
            ReadOnlySpan<float> stored = canvas.Whole ? [0, 0, 0, 1] : part == 0 ? [16 / 255f, 0, 0, 0] : [128 / 255f, 128 / 255f, 0, 0];
            context->ClearRenderTargetView(view, stored);
        }
        var half = part == 1 ? 2 : 1;
        var viewport = new D3D11_VIEWPORT { TopLeftX = left / half, TopLeftY = top / half, Width = width / half, Height = height / half, MaxDepth = 1 };
        context->RSSetViewports([viewport]);
        context->IASetPrimitiveTopology(D3D_PRIMITIVE_TOPOLOGY.D3D_PRIMITIVE_TOPOLOGY_TRIANGLELIST);
        context->VSSetShader(everywhere, null, 0);
        var which = (canvas.Whole ? 0 : part + 1) + 3 * kind;
        context->PSSetShader(shaders[which] ??= Shader(Compiled[which].Value), null, 0);
        var buffer = settings.Ptr;
        context->PSSetConstantBuffers(0, 1, &buffer);
        var sampler = smooth.Ptr;
        context->PSSetSamplers(0, 1, &sampler);
        var from = stackalloc ID3D11ShaderResourceView*[] { what.Sources[0], what.Sources[1] };
        context->PSSetShaderResources(0, 2, from);
        context->OMSetRenderTargets(1, &view, null);
        // The stored numbers are mixed as they are, and not the light they stand for. That is how a Mac does it, too.
        if (shown < 1) context->OMSetBlendState(mixing, [shown, shown, shown, shown], uint.MaxValue);
        context->Draw(3, 0);
        if (shown < 1) context->OMSetBlendState(null, (float*)null, uint.MaxValue);
        // Whoever uses these textures next must not find them still in use here.
        var none = stackalloc ID3D11ShaderResourceView*[] { null, null };
        context->PSSetShaderResources(0, 2, none);
        context->OMSetRenderTargets(0, null, null);
    }

    private static Settings Prepare(Held what, int turn, int x, int y, int width, int height, bool whole)
    {
        var format = what.Picture!.Format;
        // A place in the upright picture, 0 to 1 both ways, and where that is in the stored one.
        var (across, down, start) = turn switch
        {
            90 => (new Vector2(0, -1), new Vector2(1, 0), new Vector2(0, 1)),
            180 => (new Vector2(-1, 0), new Vector2(0, -1), new Vector2(1, 1)),
            270 => (new Vector2(0, 1), new Vector2(-1, 0), new Vector2(1, 0)),
            _ => (new Vector2(1, 0), new Vector2(0, 1), new Vector2(0, 0)),
        };
        var shown = format.Shown;
        // The graphics chip's decoder leaves its padding in place. Ordinary memory is copied without it.
        var corner = what.Textures.Count == 1 ? new Vector2(shown.X, shown.Y) : Vector2.Zero;
        var extent = new Vector2(shown.Width, shown.Height);
        across = across * extent / width;
        down = down * extent / height;
        var colours = format.Colours.For(shown.Size);
        var light = colours.Light;
        var mix = colours.ToScreen(format.Deep);
        if (light == 0 && !whole) mix = Colours.Then(mix, Colours.ToVideo);
        var back = whole ? Colours.Same : Colours.ToVideo;
        var gamut = colours.ToOrdinary;
        float sideways = across.Length(), downwards = down.Length();
        return new()
        {
            Across = across, Down = down, Origin = corner + start * extent - x * across - y * down, Unit = new(1f / what.Size.Width, 1f / what.Size.Height),
            Inside = new(corner.X + 0.5f, corner.Y + 0.5f, corner.X + extent.X - 0.5f, corner.Y + extent.Y - 0.5f),
            Mix0 = Colours.Vector(mix[0]), Mix1 = Colours.Vector(mix[1]), Mix2 = Colours.Vector(mix[2]),
            Back0 = Colours.Vector(back[0]), Back1 = Colours.Vector(back[1]), Back2 = Colours.Vector(back[2]),
            Gamut0 = Colours.Vector(gamut[0]), Gamut1 = Colours.Vector(gamut[1]), Gamut2 = Colours.Vector(gamut[2]),
            TapsX = Taps(sideways), TapsY = Taps(downwards), Light = light, Weave = what.Weave ? 1 : 0, Enlarge = Math.Min(sideways, downwards) < 0.99 ? 1 : 0,
            Tinted = whole || light != 0 || Math.Abs(mix[0][1]) + Math.Abs(mix[0][2]) > 1e-6 ? 1 : 0,
        };

        // Between two points the graphics chip gives the mean of both. So for pictures of half the size or less, half as many are enough.
        static int Taps(float scale) => Math.Clamp((int)Math.Ceiling((scale < 1.99 ? scale : scale / 2) - 0.01), 1, 8);
    }

    // MARK: Bringing the picture to the shaders

    /// <summary>Paint does this as well, unless it was done before.</summary>
    public void Load(Decoded picture, int side = 0)
    {
        var to = held[side];
        if (to.Picture == picture) return;
        gpu.Enter();
        try
        {
            to.Picture = null;
            using var texture = Mf.Texture(picture.Sample, out var slice);
            if (texture is null) Copy(picture, to);
            else Copy(texture, slice, to);
            to.Weave = Woven(picture);
            to.Picture = picture;
        }
        finally { gpu.Leave(); }
    }

    /// <summary>Whether it was recorded as two halves, a moment apart.</summary>
    private static bool Woven(Decoded picture) => ((IMFAttributes*)picture.Sample.Ptr)->GetUINT32(PInvoke.MFSampleExtension_Interlaced, out var halves).Succeeded && halves != 0;

    /// <summary>Whether a video would store exactly what the recording does, so that a copy is enough.</summary>
    public static bool Keeps(Decoded picture, int turn, (double, double, double, double) place, (int Width, int Height) size) =>
        turn == 0 && !picture.Format.Deep && place == (0, 0, size.Width, size.Height) && picture.Format.Shown.Size == new Size(size.Width, size.Height)
        && picture.Format.Colours.For(picture.Format.Shown.Size).Store709 && !Woven(picture);

    /// <summary>From the decoder's own texture, which shaders may not read.</summary>
    private void Copy(Com<ID3D11Texture2D> texture, uint slice, Held to)
    {
        texture.Ptr->GetDesc(out var d);
        var deep = d.Format != DXGI_FORMAT.DXGI_FORMAT_NV12;
        if (Resize(to, (int)d.Width, (int)d.Height, d.Format))
        {
            to.Textures.Add(gpu.Texture((int)d.Width, (int)d.Height, d.Format, D3D11_BIND_FLAG.D3D11_BIND_SHADER_RESOURCE));
            to.Sources.Add(gpu.Source(to.Textures[0], deep ? DXGI_FORMAT.DXGI_FORMAT_R16_UNORM : DXGI_FORMAT.DXGI_FORMAT_R8_UNORM));
            to.Sources.Add(gpu.Source(to.Textures[0], deep ? DXGI_FORMAT.DXGI_FORMAT_R16G16_UNORM : DXGI_FORMAT.DXGI_FORMAT_R8G8_UNORM));
        }
        gpu.Context.Ptr->CopySubresourceRegion((ID3D11Resource*)to.Textures[0].Ptr, 0, 0, 0, 0, (ID3D11Resource*)texture.Ptr, slice, (D3D11_BOX*)null);
    }

    /// <summary>From ordinary memory. Not every graphics chip has textures for whole video pictures, so brightness and colour get one each.</summary>
    private void Copy(Decoded picture, Held to)
    {
        var format = picture.Format;
        int width = format.Shown.Width + 1 & ~1, height = format.Shown.Height + 1 & ~1;
        DXGI_FORMAT one = format.Deep ? DXGI_FORMAT.DXGI_FORMAT_R16_UNORM : DXGI_FORMAT.DXGI_FORMAT_R8_UNORM, two = format.Deep ? DXGI_FORMAT.DXGI_FORMAT_R16G16_UNORM : DXGI_FORMAT.DXGI_FORMAT_R8G8_UNORM;
        if (Resize(to, width, height, one))
        {
            to.Textures.Add(gpu.Texture(width, height, one, D3D11_BIND_FLAG.D3D11_BIND_SHADER_RESOURCE));
            to.Textures.Add(gpu.Texture(width / 2, height / 2, two, D3D11_BIND_FLAG.D3D11_BIND_SHADER_RESOURCE));
            to.Sources.Add(gpu.Source(to.Textures[0], one));
            to.Sources.Add(gpu.Source(to.Textures[1], two));
        }
        using var pixels = new Pixels(picture.Sample, format.Row);
        for (var part = 0; part < 2; part++)
            gpu.Context.Ptr->UpdateSubresource((ID3D11Resource*)to.Textures[part].Ptr, 0, (D3D11_BOX*)null, pixels.Data + format.Offset(part, pixels.Pitch), (uint)pixels.Pitch, 0);
    }

    /// <summary>False when the textures from the last picture fit this one, too.</summary>
    private static bool Resize(Held to, int width, int height, DXGI_FORMAT format)
    {
        if (to.Size == (width, height, format)) return false;
        to.Empty();
        to.Size = (width, height, format);
        return true;
    }

    public void Dispose()
    {
        foreach (var one in held) one.Empty();
        settings.Dispose();
        mixing.Dispose();
        smooth.Dispose();
        foreach (var shader in shaders) shader?.Dispose();
        everywhere.Dispose();
    }
}
