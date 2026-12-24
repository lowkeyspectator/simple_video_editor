using System.Diagnostics;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Graphics.Direct3D11;
using Windows.Win32.Media.MediaFoundation;

namespace SimpleVideoEditor.Media;

/// <summary>What kind of video to make.</summary>
/// <param name="Kind">H.264 or HEVC.</param>
/// <param name="Timing">Pictures, and the seconds they fill.</param>
/// <param name="Deep">Ten bits for each number instead of eight.</param>
/// <param name="Bits">For a second of pictures, on average.</param>
/// <param name="Quality">From 1 to 100. Then it takes as many bits as it needs.</param>
internal sealed record Recipe(Guid Kind, int Width, int Height, (int Count, int Seconds) Timing, Colours Colours, bool Deep, int Bits, int? Quality = null, bool Sound = false);

/// <summary>Compresses pictures and sound into an MP4 file.</summary>
internal sealed unsafe class Encoder : IDisposable
{
    // Windows' headers define these settings of its encoders, but its metadata leaves them out.
    private static readonly Guid
        RateMode = new("1c0608e9-370c-4710-8a58-cb6181c42423"),
        Quality = new("fcbf57a3-7ea5-4b0c-9644-69b40c39c391"),
        Bits = new("f7222374-2144-4815-b550-a37f8e12ee52"),
        MostBits = new("9651eae4-39b9-4ebf-85ef-d7f444ec7465"),
        KeyEvery = new("95f31b26-95a4-41aa-9303-246a7fc6eef1"),
        InBetween = new("8d390aac-dc5c-4200-b57f-814d04babab2");

    /// <summary>Encoders hold on to some pictures. With this many, none has to wait for another.</summary>
    private const int Most = 20;

    /// <summary>Windows' own encoder for HEVC crashes with taller pictures, and takes the app with it.</summary>
    private const int Tallest = 3072;

    private readonly Recipe recipe;
    private readonly Com<IMFSinkWriter> sink;
    private readonly Com<IMFVideoSampleAllocatorEx> pool;
    private readonly uint video, sound;
    private long pictures, heard;       // written so far

    /// <summary>Seconds of picture and of sound written so far.</summary>
    public double Time => pictures * (double)recipe.Timing.Seconds / recipe.Timing.Count;
    public double SoundTime => heard / (double)Rate;
    private const int Rate = 48000;

    /// <summary>Whether the graphics chip compresses the pictures. Windows leaves that to the processor without a word when the chip can't, for example because they are too large for it.</summary>
    public bool ByChip { get; }

    /// <summary>What the chip does in all when it reads and draws the pictures, too.</summary>
    public Chip Use(Gpu gpu) => !gpu.Real ? Chip.Unused : ByChip ? Chip.Compresses : Chip.Draws;

    /// <summary>Whether the graphics chip can compress this kind of video.</summary>
    public static bool OnChip(Guid kind, Gpu gpu) => gpu.Manager is not null && Mf.Names(PInvoke.MFT_CATEGORY_VIDEO_ENCODER, kind, input: false, hardware: true).Count > 0;

    /// <summary>Whether the processor can. Every PC has what it takes for H.264.</summary>
    public static bool InSoftware(Guid kind, (int Width, int Height) size) => (kind != PInvoke.MFVideoFormat_HEVC || size.Height <= Tallest)
        && Mf.Names(PInvoke.MFT_CATEGORY_VIDEO_ENCODER, kind, input: false, hardware: false).Count > 0;

    /// <param name="chip">Encode on the graphics chip. The pictures are textures then.</param>
    public Encoder(string file, Recipe recipe, Com<IMFDXGIDeviceManager>? chip)
    {
        this.recipe = recipe;
        using var options = Mf.Attributes();
        options.Ptr->SetGUID(PInvoke.MF_TRANSCODE_CONTAINERTYPE, PInvoke.MFTranscodeContainerType_MPEG4);
        // The number of pictures is limited, and that alone keeps us from running ahead.
        options.Ptr->SetUINT32(PInvoke.MF_SINK_WRITER_DISABLE_THROTTLING, 1);
        if (chip is not null)
        {
            options.Ptr->SetUnknown(PInvoke.MF_SINK_WRITER_D3D_MANAGER, chip.Unknown);
            options.Ptr->SetUINT32(PInvoke.MF_READWRITE_ENABLE_HARDWARE_TRANSFORMS, 1);
        }
        IMFSinkWriter* writer;
        PInvoke.MFCreateSinkWriterFromURL(file, null, options, &writer).ThrowOnFailure();
        sink = new(writer);
        try
        {
            using var made = Pictures(recipe.Kind);
            made.Ptr->SetUINT32(PInvoke.MF_MT_AVG_BITRATE, (uint)recipe.Bits);
            made.Ptr->SetUINT32(PInvoke.MF_MT_MPEG2_PROFILE, recipe.Kind == PInvoke.MFVideoFormat_H264 ? (uint)eAVEncH264VProfile.eAVEncH264VProfile_High
                : (uint)(recipe.Deep ? eAVEncH265VProfile.eAVEncH265VProfile_Main_420_10 : eAVEncH265VProfile.eAVEncH265VProfile_Main_420_8));
            writer->AddStream(made, out video);
            using var given = Pictures(recipe.Deep ? PInvoke.MFVideoFormat_P010 : PInvoke.MFVideoFormat_NV12);
            // Some graphics chips refuse wishes that they don't know. Then only the most important ones are left, and at last none.
            for (var wishes = 2; ; wishes--)
            {
                using var how = How(wishes);
                try { writer->SetInputMediaType(video, given, how); break; }
                catch (Exception) when (chip is not null && wishes > 0) { }
            }
            if (recipe.Sound) sound = AddSound();
            writer->BeginWriting();
            ByChip = chip is not null && Chosen();
            if (chip is not null && !ByChip && recipe.Kind == PInvoke.MFVideoFormat_HEVC && recipe.Height > Tallest) throw new InvalidOperationException("Windows' own encoder would crash.");
            pool = Pool(given, chip);
        }
        catch { sink.Dispose(); throw; }
    }

    /// <summary>Whether Windows took an encoder that is on the chip. Only those work on their own, and say so. If nobody can tell, it probably did.</summary>
    private bool Chosen()
    {
        using var more = sink.As<IMFSinkWriterEx>();
        for (uint i = 0; more is not null; i++)
        {
            Guid category = default;
            IMFTransform* found = null;
            try { more.Ptr->GetTransformForStream(video, i, &category, &found); }
            catch (Exception) { }
            if (found is null) break;       // that was the last one
            using var part = new Com<IMFTransform>(found);
            if (category != PInvoke.MFT_CATEGORY_VIDEO_ENCODER) continue;
            IMFAttributes* about = null;
            try { found->GetAttributes(&about); }
            catch (Exception) { }
            using var said = new Com<IMFAttributes>(about);
            return about is not null && about->GetUINT32(PInvoke.MF_TRANSFORM_ASYNC, out var alone).Succeeded && alone != 0;
        }
        return true;
    }

    private Com<IMFMediaType> Pictures(Guid kind)
    {
        var type = Mf.Type(PInvoke.MFMediaType_Video, kind);
        type.Ptr->SetUINT64(PInvoke.MF_MT_FRAME_SIZE, Mf.Pair(recipe.Width, recipe.Height));
        type.Ptr->SetUINT64(PInvoke.MF_MT_FRAME_RATE, Mf.Pair(recipe.Timing.Count, recipe.Timing.Seconds));
        type.Ptr->SetUINT64(PInvoke.MF_MT_PIXEL_ASPECT_RATIO, Mf.Pair(1, 1));
        type.Ptr->SetUINT32(PInvoke.MF_MT_INTERLACE_MODE, (uint)MFVideoInterlaceMode.MFVideoInterlace_Progressive);
        var colours = recipe.Colours;
        foreach (var (key, value) in new[] { (PInvoke.MF_MT_YUV_MATRIX, (uint)colours.Matrix), (PInvoke.MF_MT_TRANSFER_FUNCTION, (uint)colours.Curve), (PInvoke.MF_MT_VIDEO_PRIMARIES, (uint)colours.Primaries), (PInvoke.MF_MT_VIDEO_NOMINAL_RANGE, (uint)colours.Range) })
            if (value != 0) type.Ptr->SetUINT32(key, value);
        return type;
    }

    private Com<IMFAttributes> How(int wishes)
    {
        var how = Mf.Attributes();
        if (wishes == 0) return how;
        // Players can jump to any second without decoding much.
        how.Ptr->SetUINT32(KeyEvery, (uint)Math.Round(2.0 * recipe.Timing.Count / recipe.Timing.Seconds));
        // Pictures that lean on later ones would save a few bits. But Windows' files then show every picture a little too
        // late for the sound, because they lack the note about it.
        how.Ptr->SetUINT32(InBetween, 0);
        if (wishes == 1) return how;
        how.Ptr->SetUINT32(RateMode, (uint)(recipe.Quality is null ? eAVEncCommonRateControlMode.eAVEncCommonRateControlMode_PeakConstrainedVBR : eAVEncCommonRateControlMode.eAVEncCommonRateControlMode_Quality));
        if (recipe.Quality is { } quality) how.Ptr->SetUINT32(Quality, (uint)quality);
        how.Ptr->SetUINT32(Bits, (uint)recipe.Bits);
        // Busy moments may take twice as much.
        how.Ptr->SetUINT32(MostBits, (uint)Math.Min(recipe.Bits * 2L, 240_000_000));
        return how;
    }

    private uint AddSound()
    {
        using var kind = SoundEncoder.Kind();
        sink.Ptr->AddStream(kind, out var stream);
        // The same type on the way in, so the packets are stored as they are.
        sink.Ptr->SetInputMediaType(stream, kind, null);
        return stream;
    }

    private static Com<IMFVideoSampleAllocatorEx> Pool(IMFMediaType* type, Com<IMFDXGIDeviceManager>? chip)
    {
        var id = IMFVideoSampleAllocatorEx.IID_Guid;
        void* made;
        PInvoke.MFCreateVideoSampleAllocatorEx(&id, &made).ThrowOnFailure();
        var pool = new Com<IMFVideoSampleAllocatorEx>((IMFVideoSampleAllocatorEx*)made);
        using var options = Mf.Attributes();
        if (chip is not null)
        {
            pool.Ptr->SetDirectXManager(chip.Unknown);
            options.Ptr->SetUINT32(PInvoke.MF_SA_D3D11_BINDFLAGS, (uint)(D3D11_BIND_FLAG.D3D11_BIND_RENDER_TARGET | D3D11_BIND_FLAG.D3D11_BIND_SHADER_RESOURCE));
            options.Ptr->SetUINT32(PInvoke.MF_SA_D3D11_USAGE, (uint)D3D11_USAGE.D3D11_USAGE_DEFAULT);
        }
        pool.Ptr->InitializeSampleAllocatorEx(2, Most, options, type);
        return pool;
    }

    /// <summary>An empty picture to draw into. Waits until the encoder is done with one.</summary>
    public Com<IMFSample> Blank(CancellationToken cancel)
    {
        var (waited, last) = (0.0, Stopwatch.GetTimestamp());
        for (; ; Thread.Sleep(1))
        {
            cancel.ThrowIfCancellationRequested();
            IMFSample* sample;
            var result = pool.Ptr->AllocateSample(&sample);
            if (result.Succeeded) return Full(new(sample));
            if (result != HRESULT.MF_E_SAMPLEALLOCATOR_EMPTY) result.ThrowOnFailure();
            // Some drivers simply stop. It is better to notice and start over without them. But the clock also goes on while
            // the PC sleeps, and nobody could have done anything then.
            var now = Stopwatch.GetTimestamp();
            waited += Math.Min(1, Stopwatch.GetElapsedTime(last, now).TotalSeconds);
            last = now;
            if (waited > 20) result.ThrowOnFailure();
        }
    }

    /// <summary>Tells the encoder that the whole picture counts. A new one says that it is empty, however much is drawn into it.</summary>
    private static Com<IMFSample> Full(Com<IMFSample> picture)
    {
        IMFMediaBuffer* only;
        picture.Ptr->GetBufferByIndex(0, &only);
        using var buffer = new Com<IMFMediaBuffer>(only);
        using var flat = buffer.As<IMF2DBuffer>() ?? throw new InvalidOperationException("The picture has no rows.");
        flat.Ptr->GetContiguousLength(out var bytes);
        only->SetCurrentLength(bytes);
        return picture;
    }

    /// <summary>Hands in the next picture.</summary>
    public void Add(Com<IMFSample> picture)
    {
        var (count, seconds) = recipe.Timing;
        long from = Ticks(pictures), to = Ticks(++pictures);
        picture.Ptr->SetSampleTime(from);
        picture.Ptr->SetSampleDuration(to - from);
        sink.Ptr->WriteSample(video, picture);

        long Ticks(long n) => (n * 10_000_000 * seconds + count / 2) / count;
    }

    /// <summary>Hands in the next packet of 48 kHz stereo sound. Each one is 1024 samples.</summary>
    public void Add(ReadOnlySpan<byte> packet)
    {
        IMFMediaBuffer* memory;
        PInvoke.MFCreateMemoryBuffer((uint)packet.Length, &memory).ThrowOnFailure();
        using var buffer = new Com<IMFMediaBuffer>(memory);
        memory->Lock(out var data, out _, out _);
        packet.CopyTo(new Span<byte>(data, packet.Length));
        memory->Unlock();
        memory->SetCurrentLength((uint)packet.Length);
        IMFSample* made;
        PInvoke.MFCreateSample(&made).ThrowOnFailure();
        using var sample = new Com<IMFSample>(made);
        made->AddBuffer(memory);
        made->SetSampleTime(heard * 10_000_000 / Rate);
        made->SetSampleDuration(SoundEncoder.Frame * 10_000_000L / Rate);
        ((IMFAttributes*)made)->SetUINT32(PInvoke.MFSampleExtension_CleanPoint, 1);
        sink.Ptr->WriteSample(sound, made);
        heard += SoundEncoder.Frame;
    }

    /// <summary>Waits for the encoder and completes the file.</summary>
    public void Finish() => sink.Ptr->Finalize();

    public void Dispose()
    {
        sink.Dispose();
        pool.Dispose();
    }
}
