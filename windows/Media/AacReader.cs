using Microsoft.Win32.SafeHandles;
using SimpleVideoEditor.Mp4;
using SimpleVideoEditor.Sound;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Media.MediaFoundation;
using Windows.Win32.System.Com;

namespace SimpleVideoEditor.Media;

/// <summary>
/// Decodes AAC, which is the sound of nearly every MP4 and MOV file. Windows only does the decoding. Finding the packets
/// is our own work, and that makes a jump to any place of a long video take a fraction of a millisecond.
/// </summary>
internal sealed unsafe class AacReader : ISoundSource
{
    private static readonly Guid Decoder = new("32D186A7-218F-4C75-8876-DD77273A8999");
    /// <summary>Packets to read from the file at once: a third of a second.</summary>
    private const int Some = 16;
    /// <summary>Bytes for what one packet can become. The largest are 2048 samples of 8 channels.</summary>
    private const int Room = 1 << 17;

    private readonly Packets packets;
    private readonly double zero;           // when the first packet begins. The decoder gets times that count from there
    private readonly SafeFileHandle file;
    private readonly Com<IMFTransform> decoder;
    private readonly Com<IMFMediaBuffer> sound;
    private readonly Com<IMFSample> filled; // holds that buffer
    private byte[] stored = [];             // packets from the file, one right after the other
    private int next, loaded, place;        // the packet that is due, the first one that isn't stored, and where the due one is
    private bool sure, fed, ended;
    private float[] block = [];

    public int Rate { get; private set; }
    public int Channels { get; private set; }

    /// <summary>Throws when Windows' decoder doesn't take this sound.</summary>
    public AacReader(string file, Packets packets)
    {
        Mf.Start();
        (this.packets, zero) = (packets, packets.At(0));
        this.file = File.OpenHandle(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        try
        {
            using var kind = Kind(packets);
            Guid type = Decoder, side = IMFTransform.IID_Guid;
            void* found;
            PInvoke.CoCreateInstance(&type, null, CLSCTX.CLSCTX_INPROC_SERVER, &side, &found).ThrowOnFailure();
            decoder = new((IMFTransform*)found);
            IMFMediaBuffer* memory;
            PInvoke.MFCreateMemoryBuffer(Room, &memory).ThrowOnFailure();
            sound = new(memory);
            IMFSample* empty;
            PInvoke.MFCreateSample(&empty).ThrowOnFailure();
            filled = new(empty);
            empty->AddBuffer(memory);

            decoder.Ptr->SetInputType(0, kind, 0);
            Choose();
            Tell(MFT_MESSAGE_TYPE.MFT_MESSAGE_NOTIFY_BEGIN_STREAMING);
            Tell(MFT_MESSAGE_TYPE.MFT_MESSAGE_NOTIFY_START_OF_STREAM);
            // Only the first packet tells whether the sound uses the add-ons for low bit rates.
            if (Next() is null) throw new InvalidDataException("There is no sound in its packets.");
            sure = true;
            Seek(0);
        }
        catch { Dispose(); throw; }
    }

    /// <summary>The kind of sound, as Windows' own reader of MP4 files describes it.</summary>
    private static Com<IMFMediaType> Kind(Packets packets)
    {
        var type = Mf.Type(PInvoke.MFMediaType_Audio, PInvoke.MFAudioFormat_AAC);
        type.Ptr->SetUINT32(PInvoke.MF_MT_AUDIO_SAMPLES_PER_SECOND, (uint)packets.Rate);
        type.Ptr->SetUINT32(PInvoke.MF_MT_AUDIO_NUM_CHANNELS, (uint)packets.Channels);
        type.Ptr->SetUINT32(PInvoke.MF_MT_AUDIO_BITS_PER_SAMPLE, 16);
        type.Ptr->SetUINT32(PInvoke.MF_MT_AAC_PAYLOAD_TYPE, 0);
        // The settings come after the end of a HEAACWAVEINFO, which holds nothing but zeros.
        byte[] data = [.. new byte[12], .. packets.Settings];
        var key = PInvoke.MF_MT_USER_DATA;
        fixed (byte* bytes = data) type.Ptr->SetBlob(&key, bytes, (uint)data.Length);
        return type;
    }

    /// <summary>Takes the sound as it is, and not mixed down to two channels.</summary>
    private void Choose()
    {
        for (uint i = 0; ; i++)
        {
            IMFMediaType* offered;
            decoder.Ptr->GetOutputAvailableType(0, i, &offered).ThrowOnFailure();
            using var type = new Com<IMFMediaType>(offered);
            if (Mf.Kind(type) != PInvoke.MFAudioFormat_Float) continue;
            decoder.Ptr->SetOutputType(0, type, 0);
            Rate = (int)(Mf.Number(type, PInvoke.MF_MT_AUDIO_SAMPLES_PER_SECOND) ?? 48000);
            Channels = (int)(Mf.Number(type, PInvoke.MF_MT_AUDIO_NUM_CHANNELS) ?? 2);
            return;
        }
    }

    private void Tell(MFT_MESSAGE_TYPE what) => decoder.Ptr->ProcessMessage(what, 0);

    /// <summary>
    /// Seconds to decode before the place that is wanted. A packet only sounds right after the one before it. Where one
    /// of the add-ons is used, the sound only says every two seconds how, and until then the high notes or one side are missing.
    /// </summary>
    private double Before => (Rate, Channels) == (packets.Rate, packets.Channels) ? 0.1 : 2.5;

    public void Seek(double time)
    {
        Tell(MFT_MESSAGE_TYPE.MFT_MESSAGE_COMMAND_FLUSH);
        // Where packets are long, the one before may be further away.
        next = loaded = Math.Max(0, Math.Min(packets.Find(time - Before), packets.Find(time) - 1));
        ended = false;
    }

    /// <summary>Jumps, and reads all that is needed up to another time in one go. Disks with a moving head need that, if several parts of a video are wanted side by side.</summary>
    /// <param name="turn">Held while it reads.</param>
    public void Seek(double time, double end, Lock turn)
    {
        Seek(time);
        place = 0;
        lock (turn) loaded = packets.Load(file, next, packets.Find(end) + 1, ref stored);
    }

    public (double At, ReadOnlyMemory<float> Samples)? Read() => Next() is { } found ? (found.At, block.AsMemory(0, found.Length)) : null;

    /// <summary>Decodes the next packet into the block.</summary>
    private (double At, int Length)? Next()
    {
        while (true)
        {
            sound.Ptr->SetCurrentLength(0);
            var output = new MFT_OUTPUT_DATA_BUFFER { pSample = filled };
            uint status;
            var result = decoder.Ptr->ProcessOutput(0, 1, &output, &status);
            if (output.pEvents is not null) ((IUnknown*)output.pEvents)->Release();
            if (result.Succeeded)
            {
                var taken = Take();
                if (taken.Length > 0) return taken;
            }
            else if (result == HRESULT.MF_E_TRANSFORM_NEED_MORE_INPUT)
            {
                if (Feed()) continue;
                if (ended) return null;
                // The decoder may still hold something back.
                ended = true;
                Tell(MFT_MESSAGE_TYPE.MFT_MESSAGE_NOTIFY_END_OF_STREAM);
                Tell(MFT_MESSAGE_TYPE.MFT_MESSAGE_COMMAND_DRAIN);
            }
            else if (result == HRESULT.MF_E_TRANSFORM_STREAM_CHANGE) Choose();
            else Skip(result);
        }
    }

    /// <summary>A damaged packet leaves a hole in the sound, and the next one may be fine. But if the very first is, Windows' reader may know better what this is.</summary>
    private void Skip(HRESULT problem)
    {
        if (!sure || !fed) problem.ThrowOnFailure();
        fed = false;
        Tell(MFT_MESSAGE_TYPE.MFT_MESSAGE_COMMAND_FLUSH);
    }

    private (double At, int Length) Take()
    {
        long ticks;
        filled.Ptr->GetSampleTime(&ticks);
        sound.Ptr->Lock(out var data, out _, out var bytes);
        try
        {
            var samples = new ReadOnlySpan<float>(data, (int)bytes / sizeof(float));
            if (block.Length < samples.Length) block = new float[samples.Length];
            samples.CopyTo(block);
            return (ticks / 1e7 + zero, samples.Length);
        }
        finally { sound.Ptr->Unlock(); }
    }

    /// <summary>Hands the next packet to the decoder. False when there is none.</summary>
    private bool Feed()
    {
        while (next < packets.Count)
        {
            if (next == loaded)
            {
                place = 0;
                loaded = packets.Load(file, next, Math.Min(packets.Count, next + Some), ref stored);
                if (next == loaded) return false;       // somebody has shortened the file
            }
            var i = next++;
            var bytes = stored.AsSpan(place, packets.Size(i));
            place += bytes.Length;
            if (bytes.IsEmpty) continue;
            IMFMediaBuffer* memory;
            PInvoke.MFCreateMemoryBuffer((uint)bytes.Length, &memory).ThrowOnFailure();
            using var buffer = new Com<IMFMediaBuffer>(memory);
            memory->Lock(out var room, out _, out _);
            bytes.CopyTo(new Span<byte>(room, bytes.Length));
            memory->Unlock();
            memory->SetCurrentLength((uint)bytes.Length);
            IMFSample* made;
            PInvoke.MFCreateSample(&made).ThrowOnFailure();
            using var packet = new Com<IMFSample>(made);
            made->AddBuffer(memory);
            made->SetSampleTime(Mf.Ticks(packets.At(i) - zero));
            made->SetSampleDuration(Mf.Ticks(packets.At(i + 1) - packets.At(i)));
            fed = true;
            var result = decoder.Ptr->ProcessInput(0, made, 0);
            if (result.Succeeded) return true;
            Skip(result);
        }
        return false;
    }

    public void Dispose()
    {
        decoder?.Dispose();
        filled?.Dispose();
        sound?.Dispose();
        file?.Dispose();
    }
}

/// <summary>Opens the sound of videos in the quickest way that each of them allows.</summary>
internal static class Sounds
{
    /// <summary>How many packets to remember the places of. Three hours have half a million, and they take 6 MB.</summary>
    private const int Most = 1_500_000;
    // The one that was used last comes last.
    private static readonly List<(string File, long Bytes, DateTime Modified, Packets? Packets)> known = [];

    public static ISoundSource Open(MediaInfo video)
    {
        if (video.Movie?.Sound?.Codec == "mp4a")
        {
            try { if (PacketsOf(video.Playable) is { } packets) return new AacReader(video.Playable, packets); }
            catch (Exception e) { Engine.Notice(e); }
        }
        return new SoundReader(video);
    }

    /// <summary>Null when Windows has to find the sound in the file.</summary>
    public static Packets? PacketsOf(string file)
    {
        var now = new FileInfo(file);
        var (bytes, modified) = now.Exists ? (now.Length, now.LastWriteTimeUtc) : default;
        lock (known)
        {
            var i = known.FindIndex(k => k.File == file && k.Bytes == bytes && k.Modified == modified);
            if (i >= 0)
            {
                var found = known[i];
                known.RemoveAt(i);
                known.Add(found);
                return found.Packets;
            }
        }
        var packets = Movie.TryRead(file) is { } movie ? Packets.Of(movie) : null;
        lock (known)
        {
            known.RemoveAll(k => k.File == file);
            known.Add((file, bytes, modified, packets));
            // Short ones count too, or there could be endlessly many of them.
            while (known.Count > 1 && known.Sum(k => 5000L + (k.Packets?.Count ?? 0)) > Most) known.RemoveAt(0);
        }
        return packets;
    }
}
