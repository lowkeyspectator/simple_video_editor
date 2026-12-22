using SimpleVideoEditor.Sound;
using Windows.Win32;
using Windows.Win32.Media.MediaFoundation;

namespace SimpleVideoEditor.Media;

/// <summary>Decodes the sound of one video.</summary>
internal sealed unsafe class SoundReader : ISoundSource
{
    private readonly string file;
    private readonly double lead, close;
    private Com<IMFSourceReader> reader;
    // The first packets after a jump, once their times are settled.
    private readonly Queue<(double At, float[] Samples)> first = [];
    private float[] block = [];
    private double latest;      // when the last packet from Windows begins
    private bool ended;

    public int Rate { get; private set; }
    public int Channels { get; private set; }

    public SoundReader(MediaInfo video) : this(video.Playable, video.SoundLead, video.SoundEnd) { }

    /// <param name="lead">Windows' own time for the moment the video begins.</param>
    /// <param name="end">Until when it is sure to have sound. 0 when nobody knows.</param>
    public SoundReader(string file, double lead, double end = 0)
    {
        (this.file, this.lead) = (file, lead);
        reader = Start(file);
        try
        {
            // From here on the end may be close. How long the whole file lasts says little about that: sound can end
            // before the pictures do, and for some songs Windows only guesses.
            close = (end > 0 ? end : Math.Min(6, (Mf.Duration(reader) ?? 0) / 2)) - 3;
            Look();
            // Some decoders only find out what they are dealing with from the first packet.
            Next();
            Seek(0);
        }
        catch { reader.Dispose(); throw; }
    }

    private static Com<IMFSourceReader> Start(string file)
    {
        var reader = Mf.Open(file);
        try
        {
            using var type = Mf.Type(PInvoke.MFMediaType_Audio, PInvoke.MFAudioFormat_Float);
            if (!Mf.Only(reader, Mf.Sound)) throw new EditorException("The video has no sound.");
            reader.Ptr->SetCurrentMediaType(Mf.Sound, type).ThrowOnFailure();
            return reader;
        }
        catch { reader.Dispose(); throw; }
    }

    private void Look()
    {
        using var type = Mf.Current(reader, Mf.Sound);
        Rate = (int)(Mf.Number(type, PInvoke.MF_MT_AUDIO_SAMPLES_PER_SECOND) ?? 48000);
        Channels = (int)(Mf.Number(type, PInvoke.MF_MT_AUDIO_NUM_CHANNELS) ?? 2);
    }

    /// <summary>
    /// Windows decodes ahead. When that has just brought it to the end of the sound and it has to go somewhere else, it
    /// sometimes waits forever for the last packet, although it has thrown it away itself. It happened in 3 of 100 jumps
    /// with exactly one packet left, and never once the end was reached.
    /// </summary>
    private bool Risky => !ended && latest > close;

    public void Seek(double time)
    {
        // Decoders need a moment to get going. And when the sound begins later than the pictures, some versions of Windows
        // forget about that and land too far on.
        foreach (var back in new[] { 0.1, 1, 5, 25, double.PositiveInfinity })
        {
            var target = Math.Max(0, time - back + lead);
            if (Risky)
            {
                // Its rate and channels are known already. The new one may only find them out from its first packet.
                var old = reader;
                reader = Start(file);
                old.Dispose();
            }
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
        ended = sample is null;
        if (sample is null) return null;
        latest = ticks / 1e7 - lead;
        IMFMediaBuffer* whole;
        sample.Ptr->ConvertToContiguousBuffer(&whole);
        using var buffer = new Com<IMFMediaBuffer>(whole);
        whole->Lock(out var data, out _, out var bytes);
        try
        {
            var samples = new ReadOnlySpan<float>(data, (int)bytes / sizeof(float));
            if (block.Length < samples.Length) block = new float[samples.Length];
            samples.CopyTo(block);
            return (latest, samples.Length);
        }
        finally { whole->Unlock(); }
    }

    public void Dispose() => reader.Dispose();
}
