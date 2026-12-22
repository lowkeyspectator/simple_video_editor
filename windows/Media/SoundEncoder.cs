using System.Runtime.InteropServices;
using SimpleVideoEditor.Sound;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Media.MediaFoundation;

namespace SimpleVideoEditor.Media;

/// <summary>
/// Windows 10, and Windows 11 from before late 2022, now and then write a packet whose filter no player can undo.
/// Near a sudden loud sound that packet becomes a click, far louder than the sound itself.
/// Each packet is decoded straight away and compared with what was handed in, and a spoiled one is replaced.
/// Newer Windows doesn't need the repair, and its packets are checked in the same way.
/// </summary>
internal sealed class SoundEncoder : IDisposable
{
    public const int Rate = 48000, Frame = 1024;
    private static readonly Guid EncoderId = new("93AF0C51-2275-45D2-A35B-F2BA21CAED00");

    /// <summary>Tests can spoil packets, as Windows 10 does.</summary>
    public Func<int, byte[], byte[]>? Spoil { get; init; }
    /// <summary>In how many places packets had to be replaced.</summary>
    public int Mended { get; private set; }
    /// <summary>The check itself failed, and the packets from there on are as Windows made them.</summary>
    public bool GaveUp { get; private set; }

    private Run? open;

    /// <summary>What the file has to say about the packets.</summary>
    public static unsafe Com<IMFMediaType> Kind()
    {
        using var encoder = new Transform(EncoderId, 64);
        Wire(encoder.Ptr);
        IMFMediaType* current;
        encoder.Ptr->GetOutputCurrentType(0, &current);
        return new(current);
    }

    /// <summary>Turns sound into packets. Each lasts 1024 samples.</summary>
    public IEnumerable<byte[]> Pack(IEnumerable<ReadOnlyMemory<float>> sound)
    {
        Mended = 0;
        GaveUp = false;
        var run = new Run(this);
        open = run;
        try
        {
            foreach (var block in sound)
            {
                run.Accept(block.Span);
                foreach (var packet in run.Ready()) yield return packet;
            }
            run.Close();
            foreach (var packet in run.Ready()) yield return packet;
        }
        finally
        {
            if (ReferenceEquals(open, run)) open = null;
            run.Dispose();
        }
    }

    public void Dispose() => open?.Dispose();

    private static unsafe void Wire(IMFTransform* transform)
    {
        using var made = Mf.Type(PInvoke.MFMediaType_Audio, PInvoke.MFAudioFormat_AAC);
        using var given = Mf.Type(PInvoke.MFMediaType_Audio, PInvoke.MFAudioFormat_PCM);
        foreach (var type in new[] { made, given })
        {
            type.Ptr->SetUINT32(PInvoke.MF_MT_AUDIO_BITS_PER_SAMPLE, 16);
            type.Ptr->SetUINT32(PInvoke.MF_MT_AUDIO_SAMPLES_PER_SECOND, Rate);
            type.Ptr->SetUINT32(PInvoke.MF_MT_AUDIO_NUM_CHANNELS, 2);
        }
        made.Ptr->SetUINT32(PInvoke.MF_MT_AUDIO_AVG_BYTES_PER_SECOND, ExportSettings.SoundBits / 8);
        given.Ptr->SetUINT32(PInvoke.MF_MT_AUDIO_BLOCK_ALIGNMENT, 4);
        given.Ptr->SetUINT32(PInvoke.MF_MT_AUDIO_AVG_BYTES_PER_SECOND, Rate * 4);
        transform->SetOutputType(0, made, 0);
        transform->SetInputType(0, given, 0);
    }

    private sealed unsafe class Run : IDisposable
    {
        private readonly SoundEncoder owner;
        private readonly List<short> pcm = [];
        private readonly List<byte[]> packets = [];
        private readonly List<(int Frame, float[] Samples)> waiting = [];
        private readonly Queue<byte[]> ready = [];
        private readonly Transform encoder;
        private Transform? decoder;
        private long heard;
        private int dropped, first, judged, needed = int.MaxValue;
        private bool ending, flushed;

        public Run(SoundEncoder owner)
        {
            this.owner = owner;
            encoder = new Transform(EncoderId, 6144);
            try
            {
                Wire(encoder.Ptr);
                encoder.Fit(6144);
                encoder.Tell(MFT_MESSAGE_TYPE.MFT_MESSAGE_NOTIFY_BEGIN_STREAMING);
                encoder.Tell(MFT_MESSAGE_TYPE.MFT_MESSAGE_NOTIFY_START_OF_STREAM);
            }
            catch { Dispose(); throw; }
        }

        private Transform Decoder => decoder ??= Listen();

        private static Transform Listen()
        {
            var made = new Transform(AacReader.Decoder, 1 << 17);
            try
            {
                using var kind = AacReader.Kind(Rate, 2, [0x11, 0x90]);
                made.Ptr->SetInputType(0, kind, 0);
                using var floats = made.Floats();
                made.Tell(MFT_MESSAGE_TYPE.MFT_MESSAGE_NOTIFY_BEGIN_STREAMING);
                made.Tell(MFT_MESSAGE_TYPE.MFT_MESSAGE_NOTIFY_START_OF_STREAM);
                return made;
            }
            catch { made.Dispose(); throw; }
        }

        private int Total => first + packets.Count;

        /// <summary>Nobody loses an export over the check. If the decoder fails, the packets go out as Windows made them.</summary>
        private void Check(Action what)
        {
            try { if (!owner.GaveUp) what(); }
            catch (Exception)
            {
                owner.GaveUp = true;
                pcm.Clear();
            }
            Collect();
        }

        public void Accept(ReadOnlySpan<float> samples)
        {
            var frames = samples.Length / 2;
            if (frames == 0) return;
            var shorts = new short[frames * 2];
            for (var i = 0; i < shorts.Length; i++) shorts[i] = (short)MathF.Round(Math.Clamp(samples[i], -1, 1) * 32767);
            if (!owner.GaveUp) pcm.AddRange(shorts);
            var position = heard;
            heard += frames;
            Feed(shorts, position);
            Check(Drain);
        }

        public void Close()
        {
            if (heard == 0) { needed = 0; return; }
            needed = (int)((heard + Frame - 1) / Frame);
            ending = true;
            Check(Drain);
            var silence = new short[Frame * 2];
            var position = heard;
            // The encoder holds a couple of frames back, so a short sound would come out with nothing.
            // Silence after the real sound pushes those packets out, and anything past the length is dropped.
            for (var extra = 0; Total < needed && extra < 4; extra++, position += Frame) Feed(silence, position);
            encoder.Tell(MFT_MESSAGE_TYPE.MFT_MESSAGE_NOTIFY_END_OF_STREAM);
            encoder.Tell(MFT_MESSAGE_TYPE.MFT_MESSAGE_COMMAND_DRAIN);
            PullEncoder();
            Check(FinishDecoder);
            // What the decoder may have kept to itself can't be judged, but leaving it out would be worse.
            judged = needed;
            Collect();
        }

        /// <summary>Asks for whatever the decoder still holds. A repair clears it, so that has to be asked again.</summary>
        private void FinishDecoder()
        {
            while (judged < Math.Min(needed, Total))
            {
                flushed = false;
                var before = judged;
                Decoder.Tell(MFT_MESSAGE_TYPE.MFT_MESSAGE_NOTIFY_END_OF_STREAM);
                Decoder.Tell(MFT_MESSAGE_TYPE.MFT_MESSAGE_COMMAND_DRAIN);
                Drain();
                if (!flushed || judged == before) break;
            }
        }

        public List<byte[]> Ready()
        {
            if (ready.Count == 0) return [];
            var give = new List<byte[]>(ready.Count);
            while (ready.Count > 0) give.Add(ready.Dequeue());
            return give;
        }

        public void Dispose()
        {
            encoder?.Dispose();
            decoder?.Dispose();
            decoder = null;
        }

        private void Feed(ReadOnlySpan<short> interleaved, long position)
        {
            var frames = interleaved.Length / 2;
            var time = position * 10_000_000L / Rate;
            var duration = frames * 10_000_000L / Rate;
            var result = encoder.ProcessInput(MemoryMarshal.AsBytes(interleaved), time, duration);
            if (result == HRESULT.MF_E_NOTACCEPTING)
            {
                PullEncoder();
                result = encoder.ProcessInput(MemoryMarshal.AsBytes(interleaved), time, duration);
            }
            if (result.Failed) result.ThrowOnFailure();
            PullEncoder();
        }

        private void PullEncoder()
        {
            for (var empty = 0; empty < 8;)
            {
                var result = encoder.ProcessOutput(out _, out var bytes);
                if (result == HRESULT.MF_E_TRANSFORM_NEED_MORE_INPUT) break;
                if (result.Failed) result.ThrowOnFailure();
                if (bytes == 0) { empty++; continue; }
                empty = 0;
                if (Total >= needed) return;
                var packet = encoder.Output[..bytes].ToArray();
                if (owner.Spoil is { } spoil) packet = spoil(Total, packet);
                packets.Add(packet);
                Check(() => { Give(Total - 1); Drain(); });
            }
        }

        private void Drain()
        {
            do PullOutputs();
            while (Judge());
        }

        private void PullOutputs()
        {
            for (var spins = 0; spins < 64 && waiting.Count < 16;)
            {
                var result = Decoder.ProcessOutput(out var ticks, out var bytes);
                if (result == HRESULT.MF_E_TRANSFORM_NEED_MORE_INPUT) return;
                if (result == HRESULT.MF_E_TRANSFORM_STREAM_CHANGE) { using var again = Decoder.Floats(); continue; }
                if (result.Failed) result.ThrowOnFailure();
                if (bytes != Frame * 2 * sizeof(float)) { spins++; continue; }
                var frame = (int)Math.Round(ticks / 1e7 * Rate / Frame, MidpointRounding.AwayFromZero);
                if (frame >= needed) return;
                var seen = false;
                foreach (var held in waiting) if (held.Frame == frame) seen = true;
                if (frame < judged || seen) { spins++; continue; }
                spins = 0;
                var pcmOut = new float[Frame * 2];
                MemoryMarshal.Cast<byte, float>(Decoder.Output[..bytes]).CopyTo(pcmOut);
                waiting.Add((frame, pcmOut));
            }
        }

        /// <summary>True when a spoiled frame was replaced and the decoder has to be read again.</summary>
        private bool Judge()
        {
            while (true)
            {
                var index = -1;
                for (var i = 0; i < waiting.Count; i++)
                    if (waiting[i].Frame == judged) { index = i; break; }
                if (index < 0)
                {
                    if (waiting.Count == 0) return false;
                    // They come in order. When a later one is here, the decoder has left this one out.
                    judged = waiting.Min(held => held.Frame);
                    continue;
                }
                var (frame, samples) = waiting[index];
                if (!ending && heard < (frame + 2L) * Frame) return false;
                waiting.RemoveAt(index);
                if (Spoiled(frame, samples))
                {
                    Mend(frame);
                    judged++;
                    Forget();
                    waiting.Clear();
                    flushed = true;
                    // Start again, or the decoder would keep the bad packet in the overlap with the next one.
                    Decoder.Tell(MFT_MESSAGE_TYPE.MFT_MESSAGE_COMMAND_FLUSH);
                    for (var p = Math.Max(first, frame - 1); p < Total; p++) Give(p);
                    return true;
                }
                judged++;
                Forget();
            }
        }

        private void Give(int index)
        {
            if ((uint)(index - first) >= (uint)packets.Count) return;
            var packet = packets[index - first];
            if (packet.Length == 0) return;
            var time = (long)index * Frame * 10_000_000L / Rate;
            var duration = (long)Frame * 10_000_000L / Rate;
            var result = Decoder.ProcessInput(packet, time, duration);
            if (result == HRESULT.MF_E_NOTACCEPTING)
            {
                PullOutputs();
                result = Decoder.ProcessInput(packet, time, duration);
            }
            if (result.Failed) result.ThrowOnFailure();
        }

        /// <summary>What is heard in a frame comes from two packets, and nobody knows which of them is to blame.</summary>
        private void Mend(int frame)
        {
            for (var index = Math.Max(first, frame - 1); index <= frame; index++)
                if (AacPacket.Make(Pair(index), packets[index - first]) is { } made) packets[index - first] = made;
            owner.Mended++;
        }

        // A packet stays here until the frame after it has been judged, because that frame is what shows it was bad.
        private void Collect()
        {
            while (packets.Count > 0 && first < needed)
            {
                var last = first == needed - 1;
                if (!owner.GaveUp && (last ? judged < needed : judged <= first + 1)) return;
                ready.Enqueue(packets[0]);
                packets.RemoveAt(0);
                first++;
            }
        }

        private bool Spoiled(int frame, float[] decoded)
        {
            double loudest = 0;
            for (var near = frame - 1; near <= frame + 1; near++)
                for (var channel = 0; channel < 2; channel++)
                    loudest = Math.Max(loudest, Rms(near, channel, null));
            for (var channel = 0; channel < 2; channel++)
            {
                // A click is a much larger error than the sound around it. Half of that, plus a little, lets ordinary encoder noise through.
                var tooFar = Rms(frame, channel, decoded) > loudest / 2 + 30;
                // An encoder may leave out sounds that nobody hears, but it must not add any.
                var added = Energy(frame, channel, decoded) > Energy(frame, channel, null) * 1.2;
                if (tooFar && added) return true;
            }
            return false;
        }

        private double Rms(int frame, int channel, float[]? decoded)
        {
            double sum = 0;
            var start = (long)frame * Frame;
            for (var n = 0; n < Frame; n++)
            {
                var want = At(start + n, channel);
                var diff = decoded is null ? want : decoded[n * 2 + channel] * 32767.0 - want;
                sum += diff * diff;
            }
            return Math.Sqrt(sum / Frame);
        }

        private double Energy(int frame, int channel, float[]? decoded)
        {
            double sum = 0;
            var start = (long)frame * Frame;
            for (var n = 0; n < Frame; n++)
            {
                var value = decoded is null ? At(start + n, channel) : decoded[n * 2 + channel] * 32767.0;
                sum += value * value;
            }
            return sum / Frame;
        }

        private short At(long sample, int channel)
        {
            if (sample < 0 || sample >= heard) return 0;
            var index = (sample - (long)dropped * Frame) * 2 + channel;
            return (ulong)index < (ulong)pcm.Count ? pcm[(int)index] : (short)0;
        }

        private short[] Pair(int packet)
        {
            var sound = new short[Frame * 4];
            var start = (long)packet * Frame;
            for (var i = 0; i < Frame * 2; i++)
            {
                sound[i * 2] = At(start + i, 0);
                sound[i * 2 + 1] = At(start + i, 1);
            }
            return sound;
        }

        private void Forget()
        {
            var drop = judged - 1 - dropped;
            // Not one by one, because everything after them has to move.
            if (drop < 50) return;
            pcm.RemoveRange(0, drop * Frame * 2);
            dropped += drop;
        }
    }
}
