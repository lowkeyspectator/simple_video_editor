using SimpleVideoEditor.Sound;
using Windows.Win32;
using Windows.Win32.Media.MediaFoundation;

namespace SimpleVideoEditor.Media;

/// <summary>Decodes the sound of one video.</summary>
internal sealed unsafe class SoundReader : ISoundSource
{
    private readonly Com<IMFSourceReader> reader;
    private readonly double lead;
    // The first packets after a jump, once their times are settled.
    private readonly Queue<(double At, float[] Samples)> first = [];
    private float[] block = [];

    public int Rate { get; private set; }
    public int Channels { get; private set; }

    /// <param name="lead">Windows' own time for the moment the video begins.</param>
    public SoundReader(string file, double lead)
    {
        this.lead = lead;
        reader = Mf.Open(file);
        using var type = Mf.Type(PInvoke.MFMediaType_Audio, PInvoke.MFAudioFormat_Float);
        if (!Mf.Only(reader, Mf.Sound)) throw new EditorException("The video has no sound.");
        reader.Ptr->SetCurrentMediaType(Mf.Sound, type).ThrowOnFailure();
        Look();
        // Some decoders only find out what they are dealing with from the first packet.
        Next();
        Seek(0);
    }

    private void Look()
    {
        using var type = Mf.Current(reader, Mf.Sound);
        Rate = (int)(Mf.Number(type, PInvoke.MF_MT_AUDIO_SAMPLES_PER_SECOND) ?? 48000);
        Channels = (int)(Mf.Number(type, PInvoke.MF_MT_AUDIO_NUM_CHANNELS) ?? 2);
    }

    public void Seek(double time)
    {
        // Decoders need a moment to get going. And when the sound begins later than the pictures, some versions of Windows
        // forget about that and land too far on.
        foreach (var back in new[] { 0.1, 1, 5, 25, double.PositiveInfinity })
        {
            var target = Math.Max(0, time - back + lead);
            Mf.Seek(reader, Mf.Ticks(target));
            Settle();
            if (first.Count == 0 || first.Peek().At <= time || target == 0) return;
        }
    }

    public (double At, ReadOnlyMemory<float> Samples)? Read()
    {
        if (first.TryDequeue(out var early)) return early;
        return Next() is { } next ? (next.At, block.AsMemory(0, next.Length)) : null;
    }

    /// <summary>
    /// Some versions of Windows say that every packet before the video's beginning starts at zero. How long each one is
    /// tells when it really does, counting back from the first that is right.
    /// </summary>
    private void Settle()
    {
        first.Clear();
        var packets = new List<(double At, float[] Samples)>();
        while (packets.Count < 5000 && Next() is { } next)
        {
            packets.Add((next.At, block[..next.Length]));
            if (packets.Count > 1 && packets[^1].At > End(^2) - 0.001) break;
        }
        for (var i = packets.Count - 2; i >= 0; i--)
            if (End(i) > packets[i + 1].At + 0.001) packets[i] = packets[i] with { At = packets[i + 1].At - Length(i) };
        packets.ForEach(first.Enqueue);

        double Length(Index i) => packets[i].Samples.Length / Channels / (double)Rate;
        double End(Index i) => packets[i].At + Length(i);
    }

    /// <summary>Decodes the next packet into the block.</summary>
    private (double At, int Length)? Next()
    {
        using var sample = Mf.Read(reader, Mf.Sound, out var ticks, out var changed);
        if (changed) Look();
        if (sample is null) return null;
        IMFMediaBuffer* whole;
        sample.Ptr->ConvertToContiguousBuffer(&whole);
        using var buffer = new Com<IMFMediaBuffer>(whole);
        whole->Lock(out var data, out _, out var bytes);
        try
        {
            var samples = new ReadOnlySpan<float>(data, (int)bytes / sizeof(float));
            if (block.Length < samples.Length) block = new float[samples.Length];
            samples.CopyTo(block);
            return (ticks / 1e7 - lead, samples.Length);
        }
        finally { whole->Unlock(); }
    }

    public void Dispose() => reader.Dispose();
}
