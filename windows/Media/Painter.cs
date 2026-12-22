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
        public Vector2 Across, Down, Origin, Size;
        public Vector4 Inside, Mix0, Mix1, Mix2, Back0, Back1, Back2, Gamut0, Gamut1, Gamut2;
        public int TapsX, TapsY, Light, Tinted, Enlarge, Weave, Unused1, Unused2;
    }

    private static readonly Lazy<byte[][]> Compiled = new(() => [Compile("Everywhere", "vs_4_0"), Compile("Whole", "ps_4_0"), Compile("Dark", "ps_4_0"), Compile("Hue", "ps_4_0")]);

    private readonly Gpu gpu;
    private readonly Com<ID3D11VertexShader> everywhere;
    private readonly Com<ID3D11PixelShader>[] shaders;      // for whole colours, for brightness, for colour
    private readonly Com<ID3D11SamplerState> smooth;
    private readonly Com<ID3D11Buffer> settings;

    // The picture that was drawn last, where the shaders can read it: one texture, or two when brightness and colour come apart.
    private Decoded? loaded;
    private (int, int, DXGI_FORMAT) size;
    private readonly List<Com<ID3D11Texture2D>> textures = [];
    private readonly List<Com<ID3D11ShaderResourceView>> sources = [];
    private bool weave;

    public Painter(Gpu gpu)
    {
        this.gpu = gpu;
        var device = gpu.Device.Ptr;
        fixed (byte* code = Compiled.Value[0])
        {
            ID3D11VertexShader* shader;
            device->CreateVertexShader(code, (nuint)Compiled.Value[0].Length, null, &shader);
            everywhere = new(shader);
        }
        shaders = [.. Compiled.Value.Skip(1).Select(Shader)];
        var sampler = new D3D11_SAMPLER_DESC
        {
            Filter = D3D11_FILTER.D3D11_FILTER_MIN_MAG_LINEAR_MIP_POINT, MaxLOD = float.MaxValue, MaxAnisotropy = 1, ComparisonFunc = D3D11_COMPARISON_FUNC.D3D11_COMPARISON_NEVER,
            AddressU = D3D11_TEXTURE_ADDRESS_MODE.D3D11_TEXTURE_ADDRESS_CLAMP, AddressV = D3D11_TEXTURE_ADDRESS_MODE.D3D11_TEXTURE_ADDRESS_CLAMP, AddressW = D3D11_TEXTURE_ADDRESS_MODE.D3D11_TEXTURE_ADDRESS_CLAMP,
        };
        ID3D11SamplerState* state;
        device->CreateSamplerState(sampler, &state);
        smooth = new(state);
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

    private static byte[] Compile(string name, string version)
    {
        using var file = typeof(Painter).Assembly.GetManifestResourceStream("Painter.hlsl")!;
        var text = new byte[file.Length];
        file.ReadExactly(text);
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
    /// <param name="place">Where the upright picture goes. What falls outside the canvas is cut off, and what it doesn't cover is black.</param>
    public void Paint(Decoded picture, int turn, (double X, double Y, double Width, double Height) place, Canvas canvas)
    {
        gpu.Enter();
        try
        {
            if (loaded != picture) Load(picture);
            // Edges fall on whole points, and even ones, because video has one colour for every two points.
            var step = canvas.Whole ? 1 : 2;
            int left = Even(place.X), top = Even(place.Y), right = Math.Max(left + step, Even(place.X + place.Width)), bottom = Math.Max(top + step, Even(place.Y + place.Height));
            var used = Prepare(picture.Format, turn, left, top, right - left, bottom - top, canvas.Whole);
            gpu.Context.Ptr->UpdateSubresource((ID3D11Resource*)settings.Ptr, 0, (D3D11_BOX*)null, &used, 0, 0);
            (left, top, right, bottom) = (Math.Max(left, 0), Math.Max(top, 0), Math.Min(right, canvas.Width), Math.Min(bottom, canvas.Height));
            var covered = left == 0 && top == 0 && right == canvas.Width && bottom == canvas.Height;
            for (var i = 0; i < canvas.Views.Length; i++) Draw(canvas, i, covered, left, top, right - left, bottom - top);

            int Even(double v) => (int)Math.Round(v / step) * step;
        }
        finally { gpu.Leave(); }
    }

    private void Draw(Canvas canvas, int part, bool covered, int left, int top, int width, int height)
    {
        var context = gpu.Context.Ptr;
        var view = canvas.Views[part].Ptr;
        if (!covered)
        {
            ReadOnlySpan<float> black = canvas.Whole ? [0, 0, 0, 1] : part == 0 ? [16 / 255f, 0, 0, 0] : [128 / 255f, 128 / 255f, 0, 0];
            context->ClearRenderTargetView(view, black);
        }
        var half = part == 1 ? 2 : 1;
        var viewport = new D3D11_VIEWPORT { TopLeftX = left / half, TopLeftY = top / half, Width = width / half, Height = height / half, MaxDepth = 1 };
        context->RSSetViewports([viewport]);
        context->IASetPrimitiveTopology(D3D_PRIMITIVE_TOPOLOGY.D3D_PRIMITIVE_TOPOLOGY_TRIANGLELIST);
        context->VSSetShader(everywhere, null, 0);
        context->PSSetShader(shaders[canvas.Whole ? 0 : part + 1], null, 0);
        var buffer = settings.Ptr;
        context->PSSetConstantBuffers(0, 1, &buffer);
        var sampler = smooth.Ptr;
        context->PSSetSamplers(0, 1, &sampler);
        var from = stackalloc ID3D11ShaderResourceView*[] { sources[0], sources[1] };
        context->PSSetShaderResources(0, 2, from);
        context->OMSetRenderTargets(1, &view, null);
        context->Draw(3, 0);
        // Whoever uses these textures next must not find them still in use here.
        var none = stackalloc ID3D11ShaderResourceView*[] { null, null };
        context->PSSetShaderResources(0, 2, none);
        context->OMSetRenderTargets(0, null, null);
    }

    private Settings Prepare(Format format, int turn, int x, int y, int width, int height, bool whole)
    {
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
        var corner = textures.Count == 1 ? new Vector2(shown.X, shown.Y) : Vector2.Zero;
        var extent = new Vector2(shown.Width, shown.Height);
        across = across * extent / width;
        down = down * extent / height;
        var colours = format.Colours;
        var light = colours.Light;
        var mix = colours.ToScreen(format.Deep);
        if (light == 0 && !whole) mix = Colours.Then(mix, Colours.ToVideo);
        var back = whole ? Colours.Same : Colours.ToVideo;
        var gamut = colours.ToOrdinary;
        float sideways = across.Length(), downwards = down.Length();
        return new()
        {
            Across = across, Down = down, Origin = corner + start * extent - x * across - y * down, Size = new(size.Item1, size.Item2),
            Inside = new(corner.X + 0.5f, corner.Y + 0.5f, corner.X + extent.X - 0.5f, corner.Y + extent.Y - 0.5f),
            Mix0 = Colours.Vector(mix[0]), Mix1 = Colours.Vector(mix[1]), Mix2 = Colours.Vector(mix[2]),
            Back0 = Colours.Vector(back[0]), Back1 = Colours.Vector(back[1]), Back2 = Colours.Vector(back[2]),
            Gamut0 = Colours.Vector(gamut[0]), Gamut1 = Colours.Vector(gamut[1]), Gamut2 = Colours.Vector(gamut[2]),
            TapsX = Taps(sideways), TapsY = Taps(downwards), Light = light, Weave = weave ? 1 : 0, Enlarge = Math.Min(sideways, downwards) < 0.99 ? 1 : 0,
            Tinted = whole || light != 0 || Math.Abs(mix[0][1]) + Math.Abs(mix[0][2]) > 1e-6 ? 1 : 0,
        };

        static int Taps(float scale) => Math.Clamp((int)Math.Ceiling(scale - 0.01), 1, 8);
    }

    // MARK: Bringing the picture to the shaders

    private void Load(Decoded picture)
    {
        loaded = null;
        IMFMediaBuffer* first;
        picture.Sample.Ptr->GetBufferByIndex(0, &first);
        using var buffer = new Com<IMFMediaBuffer>(first);
        using var shared = buffer.As<IMFDXGIBuffer>();
        if (shared is not null) Copy(shared);
        else Copy(buffer, picture.Format);
        weave = ((IMFAttributes*)picture.Sample.Ptr)->GetUINT32(PInvoke.MFSampleExtension_Interlaced, out var halves).Succeeded && halves != 0;
        loaded = picture;
    }

    /// <summary>From the decoder's own texture, which shaders may not read.</summary>
    private void Copy(IMFDXGIBuffer* buffer)
    {
        var id = ID3D11Texture2D.IID_Guid;
        void* found;
        buffer->GetResource(&id, &found);
        using var texture = new Com<ID3D11Texture2D>((ID3D11Texture2D*)found);
        buffer->GetSubresourceIndex(out var slice);
        texture.Ptr->GetDesc(out var d);
        var deep = d.Format != DXGI_FORMAT.DXGI_FORMAT_NV12;
        if (Resize((int)d.Width, (int)d.Height, d.Format))
        {
            textures.Add(gpu.Texture((int)d.Width, (int)d.Height, d.Format, D3D11_BIND_FLAG.D3D11_BIND_SHADER_RESOURCE));
            sources.Add(gpu.Source(textures[0], deep ? DXGI_FORMAT.DXGI_FORMAT_R16_UNORM : DXGI_FORMAT.DXGI_FORMAT_R8_UNORM));
            sources.Add(gpu.Source(textures[0], deep ? DXGI_FORMAT.DXGI_FORMAT_R16G16_UNORM : DXGI_FORMAT.DXGI_FORMAT_R8G8_UNORM));
        }
        gpu.Context.Ptr->CopySubresourceRegion((ID3D11Resource*)textures[0].Ptr, 0, 0, 0, 0, (ID3D11Resource*)texture.Ptr, slice, (D3D11_BOX*)null);
    }

    /// <summary>From ordinary memory. Not every graphics chip has textures for whole video pictures, so brightness and colour get one each.</summary>
    private void Copy(Com<IMFMediaBuffer> buffer, Format format)
    {
        int width = format.Shown.Width + 1 & ~1, height = format.Shown.Height + 1 & ~1, bytes = format.Deep ? 2 : 1;
        DXGI_FORMAT one = format.Deep ? DXGI_FORMAT.DXGI_FORMAT_R16_UNORM : DXGI_FORMAT.DXGI_FORMAT_R8_UNORM, two = format.Deep ? DXGI_FORMAT.DXGI_FORMAT_R16G16_UNORM : DXGI_FORMAT.DXGI_FORMAT_R8G8_UNORM;
        if (Resize(width, height, one))
        {
            textures.Add(gpu.Texture(width, height, one, D3D11_BIND_FLAG.D3D11_BIND_SHADER_RESOURCE));
            textures.Add(gpu.Texture(width / 2, height / 2, two, D3D11_BIND_FLAG.D3D11_BIND_SHADER_RESOURCE));
            sources.Add(gpu.Source(textures[0], one));
            sources.Add(gpu.Source(textures[1], two));
        }
        using var flat = buffer.As<IMF2DBuffer>();
        byte* data;
        var pitch = format.Width * bytes;
        if (flat is null) buffer.Ptr->Lock(out data, out _, out _);
        else flat.Ptr->Lock2D(out data, out pitch);
        try
        {
            var context = gpu.Context.Ptr;
            var corner = data + (long)format.Shown.Y * pitch + format.Shown.X * bytes;
            context->UpdateSubresource((ID3D11Resource*)textures[0].Ptr, 0, (D3D11_BOX*)null, corner, (uint)pitch, 0);
            corner = data + (long)format.Height * pitch + format.Shown.Y / 2 * (long)pitch + format.Shown.X / 2 * 2 * bytes;
            context->UpdateSubresource((ID3D11Resource*)textures[1].Ptr, 0, (D3D11_BOX*)null, corner, (uint)pitch, 0);
        }
        finally
        {
            if (flat is null) buffer.Ptr->Unlock();
            else flat.Ptr->Unlock2D();
        }
    }

    /// <summary>False when the textures from the last picture fit this one, too.</summary>
    private bool Resize(int width, int height, DXGI_FORMAT format)
    {
        if (size == (width, height, format)) return false;
        Empty();
        size = (width, height, format);
        return true;
    }

    private void Empty()
    {
        foreach (var source in sources) source.Dispose();
        foreach (var texture in textures) texture.Dispose();
        sources.Clear();
        textures.Clear();
    }

    public void Dispose()
    {
        Empty();
        settings.Dispose();
        smooth.Dispose();
        foreach (var shader in shaders) shader.Dispose();
        everywhere.Dispose();
    }
}
