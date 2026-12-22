package local.simplevideoeditor

import android.content.Context
import android.media.AudioTrack
import android.os.Build
import android.os.SystemClock
import androidx.annotation.OptIn
import androidx.media3.common.C
import androidx.media3.common.Format
import androidx.media3.common.MimeTypes
import androidx.media3.common.audio.AudioProcessingPipeline
import androidx.media3.common.audio.AudioProcessor
import androidx.media3.common.audio.DefaultGainProvider
import androidx.media3.common.audio.GainProcessor
import androidx.media3.common.audio.SonicAudioProcessor
import androidx.media3.common.audio.ToInt16PcmAudioProcessor
import androidx.media3.common.util.UnstableApi
import androidx.media3.exoplayer.audio.AudioOutput
import androidx.media3.exoplayer.audio.AudioOutputProvider
import androidx.media3.exoplayer.audio.AudioSink
import androidx.media3.exoplayer.audio.AudioTrackAudioOutput
import androidx.media3.exoplayer.audio.AudioTrackAudioOutputProvider
import androidx.media3.exoplayer.audio.ForwardingAudioOutput
import androidx.media3.exoplayer.audio.ForwardingAudioOutputProvider
import androidx.media3.exoplayer.audio.ForwardingAudioSink
import com.google.common.collect.ImmutableList
import java.nio.ByteBuffer
import java.nio.ByteOrder
import kotlin.math.abs
import kotlin.math.min

/**
 * What makes a clip of the reel its own, for [Clipped], [Voice] and [Blend]: its speed, its volume, and if the reel has
 * music or fades, which clip of it this is, and [from] where in its own time it begins.
 */
class Own(val pace: Double, val loudness: Double, val score: Score? = null, val index: Int = 0, val from: Long = 0) {
    val plain get() = pace == 1.0 && loudness == 1.0
}

/**
 * Gives each clip of the reel its own speed and volume just before its sound goes to the loudspeaker.
 *
 * A player has one speed for everything, and sound that is already on its way out keeps the old one. So [Clipped]
 * squeezes or stretches the times of a clip, the player runs on at its normal speed, and only the sound itself is left
 * to follow. Clips then run into each other without a gap whatever their speeds, as they do in the finished video.
 *
 * It also keeps quiet for as long as a recording has no sound, such as before its microphone got going. The player
 * tells the time by the sound, so it would leap to the next bit of it and leave out all the pictures in between.
 */
@OptIn(UnstableApi::class)
class Voice(private val phone: AudioSink) : ForwardingAudioSink(phone) {
    private var line: Line? = null                  // nothing for sound that stays as it is
    private var pcm: AudioProcessor.AudioFormat? = null     // what the phone gets
    private val later = ArrayList<() -> Unit>()     // has to wait until the clip before has been heard in full
    private var seen: ByteBuffer? = null
    private var done = false
    private var next = C.TIME_UNSET                 // when more sound is due
    private var fresh = true                        // no sound yet since a jump, a new clip or a silence
    private var quiet: ByteBuffer? = null           // silence on its way out

    override fun configure(config: AudioSink.AudioSinkConfig) {
        val own = config.format.customData as? Own
        val raw = config.format.sampleMimeType == MimeTypes.AUDIO_RAW && config.format.pcmEncoding != C.ENCODING_PCM_8BIT
        if (own == null || own.plain || !raw) return then {
            phone.configure(config)
            line = null
            pcm = if (raw) AudioProcessor.AudioFormat(config.format) else null
        }
        val next = Line(own, config.format)
        val changed = AudioSink.AudioSinkConfig.Builder(next.format).setOutputChannelMapping(config.outputChannelMapping)
            .setTimeline(config.timeline).setMediaPeriodId(config.mediaPeriodId).build()
        then { phone.configure(changed); line = next; pcm = next.output }
    }

    override fun handleDiscontinuity() = then { phone.handleDiscontinuity(); line?.begin(); fresh = true }

    override fun setOutputStreamOffsetUs(offset: Long) = then { phone.setOutputStreamOffsetUs(offset) }

    /** The player goes on from [position], whether there is sound at once or only later. */
    fun begin(position: Long) {
        next = position
        fresh = true
        (phone as? Blend)?.begin(position)
    }

    /** Called again and again once the clip has no more sound. The music may have to go on without it. */
    fun keep(position: Long) {
        val blend = phone as? Blend ?: return
        if (!blend.low(position)) return
        line?.end()
        if (settle()) blend.keep()
    }

    private fun then(action: () -> Unit) {
        val l = line
        if (l == null && later.isEmpty()) return action()
        l?.end()
        later += action
    }

    override fun handleBuffer(buffer: ByteBuffer, time: Long, count: Int): Boolean {
        if (!settle()) return false
        done = false
        val l = line
        if (seen !== buffer) {
            if (!fill(time)) return false
            seen = buffer
            l?.expect(time, buffer.remaining())
            next = pcm?.let { time + (length(buffer.remaining(), l?.input ?: it) / (l?.pace ?: 1.0)).toLong() } ?: C.TIME_UNSET
        }
        if (l == null) return phone.handleBuffer(buffer, time, count).also { if (it) seen = null }
        while (l.deliver()) {
            if (!buffer.hasRemaining()) { seen = null; return true }
            l.take(buffer)
        }
        return false
    }

    /** Keeps quiet until the sound at [time] is due. False while the phone can't take any more. */
    private fun fill(time: Long): Boolean {
        val pcm = pcm ?: return true
        while (true) {
            quiet?.let {
                val size = it.limit()
                if (!phone.handleBuffer(it, next, 1)) return false
                next += length(size, pcm)
                quiet = null
            }
            // Times in recordings are a little uneven. Silence for that would be heard as clicks.
            if (next == C.TIME_UNSET || time - next < if (fresh) 1_000 else 60_000) { fresh = false; return true }
            val l = line
            if (l != null && !fresh) { l.end(); if (!l.deliver()) return false; l.begin() }
            fresh = true
            val frames = min((time - next) * pcm.sampleRate / C.MICROS_PER_SECOND + 1, 4096).toInt()
            quiet = ByteBuffer.allocateDirect(frames * pcm.bytesPerFrame).order(ByteOrder.nativeOrder())
        }
    }

    private fun length(bytes: Int, of: AudioProcessor.AudioFormat) = bytes / of.bytesPerFrame * C.MICROS_PER_SECOND / of.sampleRate

    /** Hands over the rest of a clip that has ended. False while the phone can't take any more. */
    private fun settle(): Boolean {
        val l = line
        if (l != null && l.ended && !l.deliver()) return false
        try { later.forEach { it() } } catch (e: AudioSink.ConfigurationException) { throw AudioSink.WriteException(-1, e.format, false) }
        later.clear()
        return true
    }

    override fun playToEndOfStream() {
        line?.end()
        if (settle()) { done = true; phone.playToEndOfStream() }    // or else it is called again in a moment
    }

    override fun isEnded() = (line == null || done) && phone.isEnded

    override fun flush() {
        line?.begin()
        forget()
        phone.flush()
    }

    override fun reset() {
        line = null
        pcm = null
        later.clear()
        forget()
        phone.reset()
    }

    private fun forget() {
        seen = null
        quiet = null
        begin(C.TIME_UNSET)
    }

    /** What one clip's sound goes through. */
    private inner class Line(private val own: Own, source: Format) {
        private val steps = AudioProcessingPipeline(ImmutableList.copyOf(listOfNotNull(
            ToInt16PcmAudioProcessor(),
            if (own.pace != 1.0) SonicAudioProcessor().apply { setSpeed(own.pace.toFloat()) } else null,
            if (own.loudness != 1.0) GainProcessor(DefaultGainProvider.Builder(own.loudness.toFloat()).build()) else null)))
        val pace get() = own.pace
        val input = AudioProcessor.AudioFormat(source)
        val output: AudioProcessor.AudioFormat = try { steps.configure(input) } catch (e: AudioProcessor.UnhandledAudioFormatException) { throw AudioSink.ConfigurationException(e, source) }
        /** What comes out of it. */
        val format: Format = source.buildUpon().setPcmEncoding(output.encoding).setSampleRate(output.sampleRate).setChannelCount(output.channelCount).build()

        private var first = C.TIME_UNSET
        private var taken = 0L
        private var given = 0L
        var ended = false
            private set

        init { begin() }

        /** Ready for sound from anywhere in the clip. */
        fun begin() {
            steps.flush(AudioProcessor.StreamMetadata.DEFAULT)
            first = C.TIME_UNSET
            taken = 0
            given = 0
            ended = false
        }

        fun end() {
            if (!ended) steps.queueEndOfStream()
            ended = true
        }

        /** [bytes] of sound that belongs at [time] are about to be taken in. */
        fun expect(time: Long, bytes: Int) {
            if (ended) begin()
            if (first == C.TIME_UNSET) first = time
            val hole = time - first - (taken / input.bytesPerFrame * C.MICROS_PER_SECOND / input.sampleRate / own.pace).toLong()
            if (abs(hole) > 200_000) first += hole      // the recording leaves something out
            taken += bytes
        }

        fun take(buffer: ByteBuffer) = steps.queueInput(buffer)

        /** Hands over all that is ready. False when the phone can't take any more for now. */
        fun deliver(): Boolean {
            while (true) {
                val ready = steps.output
                val before = ready.remaining()
                if (before == 0) return true
                val all = phone.handleBuffer(ready, first + given / output.bytesPerFrame * C.MICROS_PER_SECOND / output.sampleRate, 1)
                given += before - ready.remaining()
                if (!all) return false
            }
        }
    }
}

/**
 * Makes sound start as soon as there is some. Android first collects half a second of it, which a short clip may not
 * have. Then the sound would wait for the next clip, and the next clip for this one to go on, for ever.
 */
@OptIn(UnstableApi::class)
class Prompt(context: Context) : ForwardingAudioOutputProvider(AudioTrackAudioOutputProvider.Builder(context).build()) {
    override fun getAudioOutput(config: AudioOutputProvider.OutputConfig): AudioOutput {
        val output = super.getAudioOutput(config)
        val track = (output as? AudioTrackAudioOutput)?.audioTrack ?: return output
        val enough = config.sampleRate / 20
        if (Build.VERSION.SDK_INT < 31) return Nudged(output, track, enough)
        track.startThresholdInFrames = enough.coerceAtMost(track.bufferCapacityInFrames)
        return output
    }

    /** Older versions only start with a full buffer. So when nothing comes, the buffer is made smaller for a moment. */
    private class Nudged(output: AudioOutput, private val track: AudioTrack, private val enough: Int) : ForwardingAudioOutput(output) {
        private var since = 0L
        private var small = false

        override fun play() { since = SystemClock.elapsedRealtime(); super.play() }
        override fun pause() { since = 0; super.pause() }
        override fun flush() { grow(); super.flush() }

        override fun getPositionUs(): Long {
            val at = super.getPositionUs()
            if (at > 0) grow()
            else if (!small && since > 0 && SystemClock.elapsedRealtime() - since > 80) { small = true; track.bufferSizeInFrames = enough }
            return at
        }

        private fun grow() { if (small) track.bufferSizeInFrames = track.bufferCapacityInFrames; small = false }
    }
}
