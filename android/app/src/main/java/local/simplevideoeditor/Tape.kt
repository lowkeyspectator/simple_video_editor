package local.simplevideoeditor

import android.content.Context
import android.media.MediaCodec
import android.media.MediaFormat
import android.net.Uri
import android.os.SystemClock
import androidx.annotation.OptIn
import androidx.media3.common.C
import androidx.media3.common.Format
import androidx.media3.common.MimeTypes
import androidx.media3.common.audio.AudioProcessingPipeline
import androidx.media3.common.audio.AudioProcessor
import androidx.media3.common.audio.ChannelMixingAudioProcessor
import androidx.media3.common.audio.ToInt16PcmAudioProcessor
import androidx.media3.common.util.MediaFormatUtil
import androidx.media3.common.util.UnstableApi
import androidx.media3.inspector.MediaExtractorCompat
import com.google.common.collect.ImmutableList
import java.io.Closeable
import java.io.IOException
import java.nio.ByteBuffer
import java.nio.ByteOrder
import kotlin.math.max
import kotlin.math.min
import kotlin.math.roundToLong

/**
 * Reads the sound of a file from any moment on, always as two channels of 16 bits.
 *
 * Moments are counted in samples from where the sound really begins, so a moment is the same one however it was
 * reached: by going through everything before it, as an export does, or by jumping there, as the player does. Files
 * can't be asked. An MP3 only knows roughly where a moment is, and many files are longer or shorter than they say.
 *
 * An [endless] one starts over each time it has ended, without a gap.
 */
@OptIn(UnstableApi::class)
class Tape(context: Context, uri: Uri, private val endless: Boolean = false) : Closeable {
    private val file = MediaExtractorCompat(context)
    private val format: MediaFormat
    private var codec: MediaCodec? = null       // nothing for sound that isn't packed
    private val info = MediaCodec.BufferInfo()
    private val steps = AudioProcessingPipeline(ImmutableList.of(ToInt16PcmAudioProcessor(),
        ChannelMixingAudioProcessor().apply { for (n in 1..8) putChannelMixingMatrix(Render.stereo(n)) }))

    /** Samples in a second. */
    var rate = 0
        private set
    /** Seconds into the file at which the sound begins. */
    val begins: Double

    private val late: Long          // the time of the first moment: encoders put a little of nothing before it
    private val after: Long         // and some samples of it after the last one, counted at the rate the file says
    private val said: Int
    private val padding get() = (after * rate / said).toInt()
    private val loose: Boolean      // whether the file only knows roughly where a moment is
    private val safe: Long          // surely not past the end

    private var running = false
    private var fed = false
    private var ended = false
    private var more = false        // whether there is another packet
    private var last = 0L           // the time of the last one that was passed
    private var whole = 0L          // how many samples there are in all, once that is known
    private var round = 0L          // where this time through the file began

    private var held = ShortArray(0)        // the latest sound
    private var first = 0L                  // the moment it begins with
    private var count = 0                   // and how many moments it has

    init {
        try {
            file.setDataSource(uri, 0)
            val track = (0 until file.trackCount).firstOrNull { file.getTrackFormat(it).getString(MediaFormat.KEY_MIME)?.startsWith("audio/") == true }
            if (track == null || file.drmInitData != null) throw IOException("No sound, or protected")
            format = file.getTrackFormat(track)
            file.selectTrack(track)
            val kind = format.getString(MediaFormat.KEY_MIME)!!
            shape(format)
            said = rate
            val warmUp = max(0, format.getInteger(MediaFormat.KEY_ENCODER_DELAY, 0)) * C.MICROS_PER_SECOND / rate
            late = if (warmUp > 0) warmUp else max(0, file.sampleTime)
            begins = (late - warmUp).seconds
            after = max(0, format.getInteger(MediaFormat.KEY_ENCODER_PADDING, 0)).toLong()
            loose = kind.startsWith(MimeTypes.AUDIO_MPEG)
            safe = max(0, format.getLong(MediaFormat.KEY_DURATION, 0) - C.MICROS_PER_SECOND)
            // Android would take them off as well.
            format.removeKey(MediaFormat.KEY_ENCODER_DELAY)
            format.removeKey(MediaFormat.KEY_ENCODER_PADDING)
            if (kind != MimeTypes.AUDIO_RAW) codec = MediaCodec.createDecoderByType(kind)
            start(0)
            bring(0)        // some only say what they really are once the first sound comes out
        } catch (e: Exception) {
            close()
            throw e
        }
    }

    override fun close() {
        codec?.release()
        file.release()
    }

    /** How many seconds it lasts. */
    fun length(): Double {
        if (whole == 0L) bring(FAR)
        return whole.toDouble() / rate
    }

    /** The sound from one moment to another. Where there is none, it is silent. */
    fun cut(from: Long, to: Long): ShortArray {
        val out = ShortArray(((to - from) * 2).toInt())
        var at = max(0, from)
        while (at < to && bring(at)) {
            val begin = max(at, first)
            val end = min(to, first + count - padding)
            if (end > begin) held.copyInto(out, ((begin - from) * 2).toInt(), ((begin - first) * 2).toInt(), ((end - first) * 2).toInt())
            at = max(begin, end)
        }
        return out
    }

    /** Reads on until the moment [at] is there. False if there is none. */
    private fun bring(at: Long): Boolean {
        if (!endless && whole > 0 && at >= whole) return false
        if (at < first || at > first + count + rate) start(at)
        var tries = 0
        while (at >= first + count - padding) {
            if (listen()) continue
            // Only here it is certain how long the file is.
            if (count > 0) whole = first + count - padding - round
            if (whole <= 0 || ++tries > 3) throw IOException("No sound")
            if (!endless) return false
            start(at)
        }
        return true
    }

    private fun start(at: Long) {
        val inside = if (whole > 0) at % whole else at
        round = at - inside
        // If the file ends before, going through the last of it tells how long it is.
        if (!wind(late + inside * C.MICROS_PER_SECOND / rate - EARLY)) wind(last - EARLY)
        // Some decoders leave out more after a flush than at the beginning, so each time is a beginning.
        codec?.run { if (running) stop(); configure(format, null, null, 0); start(); running = true }
        fed = false
        ended = false
        first = at
        count = 0
    }

    /** Goes to the first packet from [time] on. False if there is none. */
    private fun wind(time: Long): Boolean {
        file.seekTo(if (loose) 0 else time.coerceIn(0, safe), MediaExtractorCompat.SEEK_TO_PREVIOUS_SYNC)
        more = file.sampleTrackIndex >= 0
        while (more) {
            last = file.sampleTime
            if (last >= time) return true
            advance()
        }
        return false
    }

    /** Goes to the next packet. At the end of a FLAC file, the library would give the last one again for ever. */
    private fun advance() {
        val time = file.sampleTime
        more = file.advance() && file.sampleTime != time
    }

    /** Takes in a little more sound. False at the end of the file. */
    private fun listen(): Boolean {
        val codec = codec
        if (codec == null) {
            if (!more) return false
            val packet = ByteBuffer.allocateDirect(file.sampleSize.toInt())
            val time = file.sampleTime
            file.readSampleData(packet, 0)
            packet.position(0)
            advance()
            add(packet, time)
            return true
        }
        val since = SystemClock.elapsedRealtime()
        while (!ended) {
            while (!fed) {
                val i = codec.dequeueInputBuffer(0)
                if (i < 0) break
                fed = !more
                if (fed) codec.queueInputBuffer(i, 0, 0, 0, MediaCodec.BUFFER_FLAG_END_OF_STREAM)
                else {
                    codec.queueInputBuffer(i, 0, file.readSampleData(codec.getInputBuffer(i)!!, 0), file.sampleTime, 0)
                    advance()
                }
            }
            val o = codec.dequeueOutputBuffer(info, 10_000)
            if (o == MediaCodec.INFO_OUTPUT_FORMAT_CHANGED) shape(codec.outputFormat)
            if (o < 0) {
                if (SystemClock.elapsedRealtime() - since > 5_000) throw IOException("The decoder got stuck")
                continue
            }
            ended = info.flags and MediaCodec.BUFFER_FLAG_END_OF_STREAM != 0
            val some = info.size > 0
            if (some) add(codec.getOutputBuffer(o)!!, info.presentationTimeUs)
            codec.releaseOutputBuffer(o, false)
            if (some) return true
        }
        return false
    }

    private fun shape(format: MediaFormat) {
        val it = MediaFormatUtil.createFormatFromMediaFormat(format)
        rate = it.sampleRate
        steps.configure(AudioProcessor.AudioFormat(rate, it.channelCount, if (it.pcmEncoding == Format.NO_VALUE) C.ENCODING_PCM_16BIT else it.pcmEncoding))
        steps.flush(AudioProcessor.StreamMetadata.DEFAULT)
    }

    private fun add(bytes: ByteBuffer, time: Long) {
        bytes.order(ByteOrder.nativeOrder())
        val ready = if (steps.isOperational) { steps.queueInput(bytes); steps.output } else bytes
        val new = ready.remaining() / 4
        if (count == 0) first = round + ((time - late) * rate / 1e6).roundToLong()
        // Whoever reads on needs a little from before.
        val keep = min(count, KEEP)
        val before = held
        if (held.size < (keep + new) * 2) held = ShortArray((KEEP + new) * 2)
        before.copyInto(held, 0, (count - keep) * 2, count * 2)
        ready.asShortBuffer().get(held, keep * 2, new * 2)
        ready.position(ready.limit())
        first += count - keep
        count = keep + new
    }

    private companion object {
        const val EARLY = 250_000L      // enough for any decoder to get going
        const val KEEP = 8192           // more than any padding, and than [Rates] looks back
        const val FAR = 1L shl 40
    }
}
