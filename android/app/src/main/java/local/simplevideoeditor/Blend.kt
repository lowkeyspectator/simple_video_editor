package local.simplevideoeditor

import android.content.Context
import android.os.SystemClock
import androidx.annotation.OptIn
import androidx.media3.common.C
import androidx.media3.common.Format
import androidx.media3.common.MimeTypes
import androidx.media3.common.audio.AudioProcessingPipeline
import androidx.media3.common.audio.AudioProcessor
import androidx.media3.common.audio.ChannelMixingAudioProcessor
import androidx.media3.common.audio.SonicAudioProcessor
import androidx.media3.common.audio.ToInt16PcmAudioProcessor
import androidx.media3.common.util.UnstableApi
import androidx.media3.exoplayer.audio.AudioSink
import androidx.media3.exoplayer.audio.ForwardingAudioSink
import com.google.common.collect.ImmutableList
import java.nio.ByteBuffer
import java.nio.ByteOrder
import kotlin.math.abs
import kotlin.math.max
import kotlin.math.min
import kotlin.math.roundToLong

/** What a reel's sound has besides its clips one after the other. */
class Score(val clips: List<Voiced>, val seams: Seams, val song: Song?)

/**
 * Adds the music and the fades to the reel's sound, just before it goes to the loudspeaker.
 *
 * Everything becomes one stream without a break, in which each sample has its place in the reel, and where a clip has no
 * sound it is quiet. So the music runs on whatever the clips do. The player tells the time by the sound, so the
 * picture, the clips and the music can't drift apart. Anything without music and fades goes straight through.
 */
@OptIn(UnstableApi::class)
class Blend(private val context: Context, private val phone: AudioSink) : ForwardingAudioSink(phone) {
    private var score: Score? = null
    private var mix: Mix? = null
    private var offset = 0L                 // between the player's time and the time in the clip that is described next
    private var base = 0L                   // the player's time when the reel begins
    private var limit = 0L                  // where the clip ends, in samples from the beginning of the reel, as all places
    private var steps: AudioProcessingPipeline? = null
    private var next = UNKNOWN              // where the clip's next sample belongs
    private var at = UNKNOWN                // where the next one for the phone belongs
    private var begun = C.TIME_UNSET        // where the player went last
    private var known = false               // whether [base] is that of the sound to come
    private var last = 0L                   // when there was sound last

    private var out = ByteBuffer.allocateDirect(0)      // on its way to the phone
    private var mixed = true
    private var asked = 0L
    private var patience = 0L

    private val ByteBuffer.frames get() = remaining() / FRAME
    private fun place(time: Long) = ((time - base) * RATE / 1e6).roundToLong()

    override fun configure(config: AudioSink.AudioSinkConfig) {
        val own = config.format.customData as? Own
        val new = own?.score
        if (new !== score) {
            leave()
            score = new
            if (new != null) {
                mix = Mix(context, new, RATE, patient = false)
                phone.configure(AudioSink.AudioSinkConfig.Builder(FORMAT).setTimeline(config.timeline).setMediaPeriodId(config.mediaPeriodId).build())
            }
        }
        if (own == null || new == null) return phone.configure(config)
        val source = AudioProcessor.AudioFormat(config.format)
        steps = AudioProcessingPipeline(ImmutableList.of(ToInt16PcmAudioProcessor(),
            ChannelMixingAudioProcessor().apply { for (n in 1..8) putChannelMixingMatrix(Render.stereo(n)) },
            SonicAudioProcessor().apply { setOutputSampleRateHz(RATE) })).apply {
            try { configure(source) } catch (e: AudioProcessor.UnhandledAudioFormatException) { throw AudioSink.ConfigurationException(e, config.format) }
            flush(AudioProcessor.StreamMetadata.DEFAULT)
        }
        val starts = new.seams.starts
        base = offset + own.from - starts[own.index].micros
        limit = ((starts.getOrNull(own.index + 1) ?: new.seams.end) * RATE).roundToLong()
        next = UNKNOWN
        known = true
    }

    private fun leave() {
        mix?.close()
        mix = null
        score = null
        steps = null
        forget()
    }

    private fun forget() {
        at = UNKNOWN
        next = UNKNOWN
        begun = C.TIME_UNSET
        last = SystemClock.elapsedRealtime()
        patience = LONG
        mixed = true
        out.limit(0)
    }

    override fun setOutputStreamOffsetUs(offset: Long) {
        this.offset = offset
        known = false
        super.setOutputStreamOffsetUs(offset)
    }

    /** The player goes on from [position]. */
    fun begin(position: Long) { begun = position }

    override fun handleDiscontinuity() = if (score == null) phone.handleDiscontinuity() else next = UNKNOWN

    override fun handleBuffer(buffer: ByteBuffer, time: Long, count: Int): Boolean {
        if (score == null) return phone.handleBuffer(buffer, time, count)
        if (!deliver()) return false
        if (buffer.hasRemaining()) take(buffer, time)
        return deliver()
    }

    /** Puts the sound that belongs at [time] in its place. Whatever overlaps is cut, and holes are filled with silence. */
    private fun take(sound: ByteBuffer, time: Long) {
        last = SystemClock.elapsedRealtime()
        val steps = steps!!
        val place = place(time)
        // Times in recordings are a little uneven, which would be heard as clicks.
        if (next == UNKNOWN || abs(place - next) > RATE / 16) {
            next = place
            steps.flush(AudioProcessor.StreamMetadata.DEFAULT)
        }
        if (at == UNKNOWN) at = max(0, place)
        done = false
        out.clear()
        if (steps.isOperational) {
            steps.queueInput(sound)
            var ready = steps.output
            while (ready.hasRemaining()) { add(ready); ready = steps.output }
        } else add(sound)
        send()
    }

    /** Takes all of [sound], and keeps what isn't there yet and still belongs to the clip. */
    private fun add(sound: ByteBuffer) {
        val count = sound.frames
        val ready = at + out.position() / FRAME
        val from = max(0, ready - next)
        val until = min(count.toLong(), limit - next)
        if (from < until) {
            silence(next - ready)
            val part = sound.duplicate()
            part.limit(sound.position() + until.toInt() * FRAME).position(sound.position() + from.toInt() * FRAME)
            room(part.remaining() / FRAME)
            out.put(part)
        }
        next += count
        sound.position(sound.limit())
    }

    private fun silence(count: Long) {
        if (count <= 0) return
        room(count.toInt())
        out.put(ByteArray(count.toInt() * FRAME))
    }

    /** Makes room for so many more samples. */
    private fun room(count: Int) {
        if (out.capacity() - out.position() >= count * FRAME) { out.limit(out.capacity()); return }
        val old = out
        out = ByteBuffer.allocateDirect((old.position() + count * FRAME) * 3 / 2 / FRAME * FRAME).order(ByteOrder.nativeOrder())
        old.flip()
        out.put(old)
    }

    /** What was collected is ready to go. */
    private fun send() {
        out.flip()
        mixed = !out.hasRemaining()
        asked = SystemClock.elapsedRealtime()
    }

    /** Hands over what is waiting. False while the phone can't take any more, or while the music is on its way. */
    private fun deliver(): Boolean {
        val mix = mix ?: return true
        if (out.hasRemaining()) {
            if (!mixed) {
                if (!mix.ready(at, out.frames) && SystemClock.elapsedRealtime() - asked < patience) return false
                mix.add(out, at)
                mixed = true
                patience = SHORT
            }
            val before = out.frames
            val all = phone.handleBuffer(out, base + (at * 1e6 / RATE).roundToLong(), 1)
            at += before - out.frames
            if (!all) return false
        }
        return true
    }

    /** Whether the phone will soon have nothing left to play when the player is at [position], although the clip goes on. */
    fun low(position: Long): Boolean {
        if (score == null || !known || SystemClock.elapsedRealtime() - last < 80) return false
        if (at == UNKNOWN) at = if (begun == C.TIME_UNSET) return false else max(0, place(begun))
        return at < limit && at - place(position) < RATE / 7
    }

    /** Goes on without sound from the clip. */
    fun keep() { if (deliver()) quiet(limit) }

    private fun quiet(until: Long): Boolean {
        val count = min(until - at, RATE / 10L)
        if (count <= 0) return false
        out.clear()
        silence(count)
        send()
        return deliver()
    }

    override fun playToEndOfStream() {
        val score = score ?: return phone.playToEndOfStream()
        // It is called again and again until everything is out.
        if (at == UNKNOWN && known && begun != C.TIME_UNSET) at = max(0, place(begun))
        if (at != UNKNOWN) {
            val end = (score.seams.end * RATE).roundToLong()
            if (!deliver()) return
            while (at < end) if (!quiet(end)) return
        }
        done = true
        phone.playToEndOfStream()
    }

    private var done = false
    override fun isEnded() = (score == null || done) && phone.isEnded

    /** Waiting for the music isn't a reason for the player to stop and wait for more of the clip. */
    override fun hasPendingData() = score != null && !mixed || phone.hasPendingData()

    // Music can only be added to sound that has been decoded.
    override fun getFormatSupport(format: Format) = if (sealed(format)) AudioSink.SINK_FORMAT_UNSUPPORTED else super.getFormatSupport(format)
    override fun supportsFormat(format: Format) = !sealed(format) && super.supportsFormat(format)
    private fun sealed(format: Format) = (format.customData as? Own)?.score != null && format.sampleMimeType != MimeTypes.AUDIO_RAW

    override fun flush() {
        forget()
        done = false
        phone.flush()
    }

    override fun reset() {
        leave()
        phone.reset()
    }

    override fun release() {
        leave()
        phone.release()
    }

    private companion object {
        const val RATE = 48_000
        const val FRAME = 4
        const val UNKNOWN = Long.MIN_VALUE
        /** How long to wait for the music, in milliseconds: after a jump, and when it has been playing. */
        const val LONG = 1_000L
        const val SHORT = 100L
        val FORMAT: Format = Format.Builder().setSampleMimeType(MimeTypes.AUDIO_RAW).setPcmEncoding(C.ENCODING_PCM_16BIT).setSampleRate(RATE).setChannelCount(2).build()
    }
}
