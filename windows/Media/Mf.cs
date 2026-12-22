using System.Drawing;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Graphics.Direct3D11;
using Windows.Win32.Media.MediaFoundation;
using Windows.Win32.System.Com.StructuredStorage;
using Windows.Win32.System.Variant;

namespace SimpleVideoEditor.Media;

/// <summary>The small things that every use of Media Foundation needs.</summary>
internal static unsafe class Mf
{
    // What to ask a source reader about.
    public const uint Video = 0xFFFFFFFC, Sound = 0xFFFFFFFD, Streams = 0xFFFFFFFE, File = 0xFFFFFFFF;

    private static readonly Lazy<bool> started = new(() =>
    {
        try { return PInvoke.MFStartup(PInvoke.MF_VERSION, PInvoke.MFSTARTUP_FULL).Succeeded; }
        catch (DllNotFoundException) { return false; }
    });

    /// <summary>Has to come first. Some editions of Windows are sold without its video features.</summary>
    public static void Start()
    {
        if (!started.Value) throw new EditorException("This edition of Windows comes without its video features. In Settings, search for “optional features” and add the Media Feature Pack.");
    }

    /// <summary>Windows counts time in ten-millionths of a second.</summary>
    public static long Ticks(double seconds) => (long)Math.Round(seconds * 1e7);

    public static Com<IMFAttributes> Attributes()
    {
        Start();
        IMFAttributes* a;
        PInvoke.MFCreateAttributes(&a, 8).ThrowOnFailure();
        return new(a);
    }

    public static Com<IMFMediaType> Type(Guid major, Guid kind)
    {
        Start();
        IMFMediaType* t;
        PInvoke.MFCreateMediaType(&t).ThrowOnFailure();
        t->SetGUID(PInvoke.MF_MT_MAJOR_TYPE, major);
        t->SetGUID(PInvoke.MF_MT_SUBTYPE, kind);
        return new(t);
    }

    public static uint? Number(IMFMediaType* type, Guid key) => ((IMFAttributes*)type)->GetUINT32(key, out var value).Succeeded ? value : null;
    public static Guid Kind(IMFMediaType* type) => ((IMFAttributes*)type)->GetGUID(PInvoke.MF_MT_SUBTYPE, out var value).Succeeded ? value : default;

    /// <summary>Two numbers that Windows stores as one: a width and a height, or a fraction.</summary>
    public static (int First, int Second)? Pair(IMFMediaType* type, Guid key) =>
        ((IMFAttributes*)type)->GetUINT64(key, out var value).Succeeded ? ((int)(value >> 32), (int)value) : null;
    public static ulong Pair(int first, int second) => (ulong)(uint)first << 32 | (uint)second;

    /// <summary>The part of a stored picture that is meant to be seen. Null when the type doesn't say.</summary>
    public static Rectangle? Shown(IMFMediaType* type)
    {
        MFVideoArea area;
        return ((IMFAttributes*)type)->GetBlob(PInvoke.MF_MT_MINIMUM_DISPLAY_APERTURE, new Span<byte>(&area, sizeof(MFVideoArea))).Succeeded
            ? new(area.OffsetX.value, area.OffsetY.value, area.Area.cx, area.Area.cy) : null;
    }

    /// <param name="manager">Lets Windows' decoders use the graphics chip.</param>
    /// <param name="convert">Let Windows turn unusual kinds of pictures into usual ones.</param>
    /// <param name="makers">Also try the decoders that the makers of graphics chips bring along. Windows' own ones use the chip without them.</param>
    /// <param name="pictures">Nothing else is wanted from the file. Then Windows can be helped to find its way in long ones.</param>
    public static Com<IMFSourceReader> Open(string file, Com<IMFDXGIDeviceManager>? manager = null, bool convert = false, bool makers = false, bool pictures = false)
    {
        using var options = Attributes();
        if (manager is not null) options.Ptr->SetUnknown(PInvoke.MF_SOURCE_READER_D3D_MANAGER, manager.Unknown);
        if (makers) options.Ptr->SetUINT32(PInvoke.MF_READWRITE_ENABLE_HARDWARE_TRANSFORMS, 1);
        if (convert) options.Ptr->SetUINT32(PInvoke.MF_SOURCE_READER_ENABLE_ADVANCED_VIDEO_PROCESSING, 1);
        if (pictures && FrontStream.Reader(file, options) is { } quick) return quick;
        IMFSourceReader* reader;
        PInvoke.MFCreateSourceReaderFromURL(file, options, &reader).ThrowOnFailure();
        return new(reader);
    }

    /// <summary>Reads from only one of a file's streams. False when it has no such stream.</summary>
    public static bool Only(IMFSourceReader* reader, uint stream)
    {
        reader->SetStreamSelection(Streams, false);
        return reader->SetStreamSelection(stream, true).Succeeded;
    }

    /// <summary>The kind of data in the file itself. Null when it has no such stream.</summary>
    public static Com<IMFMediaType>? Native(IMFSourceReader* reader, uint stream)
    {
        IMFMediaType* type;
        return reader->GetNativeMediaType(stream, 0, &type).Succeeded ? new(type) : null;
    }

    /// <summary>What the reader turns it into.</summary>
    public static Com<IMFMediaType> Current(IMFSourceReader* reader, uint stream)
    {
        IMFMediaType* type;
        reader->GetCurrentMediaType(stream, &type);
        return new(type);
    }

    public static double? Duration(IMFSourceReader* reader)
    {
        return reader->GetPresentationAttribute(File, PInvoke.MF_PD_DURATION, out var value).Succeeded && value.vt == VARENUM.VT_UI8 ? value.uhVal / 1e7 : null;
    }

    /// <summary>Continues at the last picture before a moment that can be decoded on its own.</summary>
    public static void Seek(IMFSourceReader* reader, long ticks)
    {
        // Some files hold more than they say. Windows refuses to jump there, but it reads on into it.
        if (Duration(reader) is { } end) ticks = Math.Min(ticks, Ticks(end - 0.001));
        var position = new PROPVARIANT();
        position.vt = VARENUM.VT_I8;
        position.hVal = Math.Max(0, ticks);
        reader->SetCurrentPosition(default(Guid), position);
    }

    /// <summary>The next picture or packet of sound, and Windows' own time for it. Null at the end.</summary>
    /// <param name="changed">It is stored in another way than the ones before.</param>
    public static Com<IMFSample>? Read(IMFSourceReader* reader, uint stream, out long ticks, out bool changed)
    {
        changed = false;
        while (true)
        {
            IMFSample* sample = null;
            reader->ReadSample(stream, 0, out _, out var flags, out ticks, &sample).ThrowOnFailure();
            var what = (MF_SOURCE_READER_FLAG)flags;
            changed |= what.HasFlag(MF_SOURCE_READER_FLAG.MF_SOURCE_READERF_CURRENTMEDIATYPECHANGED);
            if (sample is not null) return new(sample);
            if (what.HasFlag(MF_SOURCE_READER_FLAG.MF_SOURCE_READERF_ENDOFSTREAM)) return null;
        }
    }

    /// <summary>The texture that holds a picture, when it is on the graphics chip. Several can share one, each in its own slice.</summary>
    public static Com<ID3D11Texture2D>? Texture(IMFSample* sample, out uint slice)
    {
        slice = 0;
        IMFMediaBuffer* first;
        sample->GetBufferByIndex(0, &first);
        using var buffer = new Com<IMFMediaBuffer>(first);
        using var shared = buffer.As<IMFDXGIBuffer>();
        if (shared is null) return null;
        var id = ID3D11Texture2D.IID_Guid;
        void* texture;
        shared.Ptr->GetResource(&id, &texture);
        shared.Ptr->GetSubresourceIndex(out slice);
        return new((ID3D11Texture2D*)texture);
    }

    // MARK: What this PC can do

    /// <summary>Whether Windows has a decoder that reads a kind of data, or an encoder that writes it.</summary>
    public static bool Has(Guid category, Guid kind, bool input) => Names(category, kind, input).Count > 0;

    /// <summary>The names of those decoders or encoders. The ones on the graphics chip come first.</summary>
    /// <param name="hardware">Only the ones on the chip, or only the others.</param>
    public static List<string> Names(Guid category, Guid kind, bool input, bool? hardware = null)
    {
        Start();
        var names = new List<string>();
        var wanted = new MFT_REGISTER_TYPE_INFO { guidMajorType = PInvoke.MFMediaType_Video, guidSubtype = kind };
        const MFT_ENUM_FLAG others = MFT_ENUM_FLAG.MFT_ENUM_FLAG_SYNCMFT | MFT_ENUM_FLAG.MFT_ENUM_FLAG_ASYNCMFT | MFT_ENUM_FLAG.MFT_ENUM_FLAG_LOCALMFT;
        var which = hardware switch { true => MFT_ENUM_FLAG.MFT_ENUM_FLAG_HARDWARE, false => others, null => MFT_ENUM_FLAG.MFT_ENUM_FLAG_HARDWARE | others };
        if (PInvoke.MFTEnumEx(category, which | MFT_ENUM_FLAG.MFT_ENUM_FLAG_SORTANDFILTER, input ? wanted : null, input ? null : wanted, out var list, out var count).Failed) return names;
        for (var i = 0; i < count; i++)
        {
            using var found = new Com<IMFActivate>(list[i]);
            PWSTR name;
            if (((IMFAttributes*)list[i])->GetAllocatedString(PInvoke.MFT_FRIENDLY_NAME_Attribute, out name, out _).Succeeded) { names.Add(name.ToString()); PInvoke.CoTaskMemFree(name.Value); }
            else names.Add("");
        }
        PInvoke.CoTaskMemFree(list);
        return names;
    }
}
