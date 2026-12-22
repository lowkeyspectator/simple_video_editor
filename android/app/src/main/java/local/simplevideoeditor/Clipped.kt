package local.simplevideoeditor

import android.content.Context
import androidx.annotation.OptIn
import androidx.media3.common.C
import androidx.media3.common.Format
import androidx.media3.common.MediaItem
import androidx.media3.common.MimeTypes
import androidx.media3.common.util.ExperimentalApi
import androidx.media3.common.util.ParsableByteArray
import androidx.media3.common.util.UnstableApi
import androidx.media3.datasource.DefaultDataSource
import androidx.media3.exoplayer.drm.DrmSessionManagerProvider
import androidx.media3.exoplayer.source.ClippingMediaSource
import androidx.media3.exoplayer.source.MediaSource
import androidx.media3.exoplayer.source.ProgressiveMediaSource
import androidx.media3.exoplayer.upstream.LoadErrorHandlingPolicy
import androidx.media3.extractor.DefaultExtractorsFactory
import androidx.media3.extractor.Extractor
import androidx.media3.extractor.ExtractorOutput
import androidx.media3.extractor.ExtractorsFactory
import androidx.media3.extractor.ForwardingExtractor
import androidx.media3.extractor.ForwardingExtractorOutput
import androidx.media3.extractor.ForwardingSeekMap
import androidx.media3.extractor.ForwardingTrackOutput
import androidx.media3.extractor.SeekMap
import androidx.media3.extractor.SeekPoint
import androidx.media3.extractor.TrackOutput
import kotlin.math.max
import kotlin.math.min

/** Where a clip's sound really begins: an export starts reading it a little early and cuts it to the sample. */
class RunUp {
    @Volatile var from = C.TIME_UNSET
}

/**
 * Opens videos and clips so that every chosen frame is shown and the sound is in step with it. Corrects two things:
 *
 * iPhones, among others, store the last few frames before a key frame after it. The player takes a key frame past
 * the end of a clip as the end of everything, and would lose those frames. So past the end no frame is called key.
 *
 * Sound in most recordings begins with about 44 ms of nothing, which the player only takes into account when it
 * starts from the very beginning. So that is taken off every packet's time instead.
 *
 * An item's tag can ask for more. A [RunUp] also lets in the last packets before a clip, for an export to cut to size.
 * [Own] gives a clip of the reel its own speed: every time in the file is divided by it, so the player needn't know.
 * In a reel with music, clips that have no sound get silence, because the player's sound runs only along with a clip's.
 */
@OptIn(UnstableApi::class, ExperimentalApi::class)
class Clipped(context: Context) : MediaSource.Factory {
    private val files = DefaultDataSource.Factory(context)

    override fun createMediaSource(item: MediaItem): MediaSource {
        val clip = item.clippingConfiguration
        val end = clip.endPositionUs.takeIf { it != C.TIME_END_OF_SOURCE } ?: Long.MAX_VALUE
        val tag = item.localConfiguration?.tag
        val own = tag as? Own
        val pace = own?.pace ?: 1.0
        val readers = ExtractorsFactory {
            DefaultExtractorsFactory().createExtractors().map { Reader(it, clip.startPositionUs, end, tag as? RunUp, own, pace) }.toTypedArray()
        }
        val whole = ProgressiveMediaSource.Factory(files, readers).createMediaSource(item)
        if (clip.startPositionUs == 0L && end == Long.MAX_VALUE) return whole
        val part = ClippingMediaSource.Builder(whole).setEnableClippingInMediaPeriod(true)
        if (pace == 1.0) return part.setClippingConfiguration(clip).build()
        part.setStartPositionUs((clip.startPositionUs / pace).toLong())
        if (end != Long.MAX_VALUE) part.setEndPositionUs((end / pace).toLong())
        return part.build()
    }

    override fun getSupportedTypes() = intArrayOf(C.CONTENT_TYPE_OTHER)
    override fun setDrmSessionManagerProvider(provider: DrmSessionManagerProvider) = this
    override fun setLoadErrorHandlingPolicy(policy: LoadErrorHandlingPolicy) = this

    /** Speaks the file's own time to the file, and the player's time to the player. */
    private class Reader(reader: Extractor, private val start: Long, private val end: Long, private val runUp: RunUp?,
                         private val own: Own?, private val pace: Double) : ForwardingExtractor(reader) {
        private var quiet: Quiet? = null

        override fun seek(position: Long, timeUs: Long) {
            runUp?.from = C.TIME_UNSET
            quiet?.until = C.TIME_UNSET
            super.seek(position, (timeUs * pace).toLong())
        }

        override fun init(output: ExtractorOutput) = super.init(object : ForwardingExtractorOutput(output) {
            private var sound = false

            override fun track(id: Int, type: Int): TrackOutput = super.track(id, type).let {
                when (type) {
                    C.TRACK_TYPE_VIDEO -> Picture(it, end, pace) { time -> quiet?.reach(time) }
                    C.TRACK_TYPE_AUDIO -> { sound = true; Sound(it, start, runUp, own, pace) }
                    else -> it
                }
            }
            override fun endTracks() {
                if (own?.score != null && !sound && quiet == null) quiet = Quiet(super.track(QUIET, C.TRACK_TYPE_AUDIO), own, pace)
                super.endTracks()
            }
            override fun seekMap(map: SeekMap) = super.seekMap(if (pace == 1.0) map else Paced(map, pace))
        })
    }

    private class Paced(map: SeekMap, private val pace: Double) : ForwardingSeekMap(map) {
        override fun getDurationUs() = super.getDurationUs().let { if (it == C.TIME_UNSET) it else (it / pace).toLong() }
        override fun getSeekPoints(time: Long) = super.getSeekPoints((time * pace).toLong()).let { SeekMap.SeekPoints(paced(it.first), paced(it.second)) }
        private fun paced(p: SeekPoint) = SeekPoint((p.timeUs / pace).toLong(), p.position)
    }

    private class Picture(track: TrackOutput, private val end: Long, private val pace: Double, private val reached: (Long) -> Unit) : ForwardingTrackOutput(track) {
        override fun format(format: Format) = super.format(
            if (pace == 1.0 || format.frameRate <= 0) format else format.buildUpon().setFrameRate((format.frameRate * pace).toFloat()).build())

        override fun sampleMetadata(time: Long, flags: Int, size: Int, offset: Int, crypto: TrackOutput.CryptoData?) {
            super.sampleMetadata((time / pace).toLong(), if (time < end) flags else flags and C.BUFFER_FLAG_KEY_FRAME.inv(), size, offset, crypto)
            reached(time)
        }
    }

    /** Silence for as long as there are pictures. */
    private class Quiet(private val track: TrackOutput, own: Own, private val pace: Double) {
        var until = C.TIME_UNSET

        init {
            track.format(Format.Builder().setId(QUIET).setSampleMimeType(MimeTypes.AUDIO_RAW).setPcmEncoding(C.ENCODING_PCM_16BIT)
                .setSampleRate(RATE).setChannelCount(1).setCustomData(own).build())
        }

        fun reach(time: Long) {
            if (until == C.TIME_UNSET) until = time
            while (time > until) {
                val size = min((time - until) * RATE / C.MICROS_PER_SECOND, RATE.toLong()).toInt() * 2
                if (size == 0) break
                track.sampleData(ParsableByteArray(size), size)
                track.sampleMetadata((until / pace).toLong(), C.BUFFER_FLAG_KEY_FRAME, size, 0, null)
                until += size / 2 * C.MICROS_PER_SECOND / RATE
            }
        }
    }

    private class Sound(track: TrackOutput, private val start: Long, private val runUp: RunUp?, private val own: Own?, private val pace: Double) : ForwardingTrackOutput(track) {
        private var late = 0L

        override fun format(format: Format) {
            late = if (format.encoderDelay > 0 && format.sampleRate > 0) format.encoderDelay * C.MICROS_PER_SECOND / format.sampleRate else 0
            val new = format.buildUpon()
            if (late > 0) new.setEncoderDelay(0).setEncoderPadding(0)
            if (own != null) new.setCustomData(own)     // for [Voice]
            super.format(new.build())
        }

        override fun sampleMetadata(time: Long, flags: Int, size: Int, offset: Int, crypto: TrackOutput.CryptoData?) {
            val real = time - late
            if (real < start - if (runUp != null) EARLY else 0) return
            if (runUp?.from == C.TIME_UNSET) runUp.from = real
            super.sampleMetadata((max(real, start) / pace).toLong(), flags, size, offset, crypto)
        }
    }

    private companion object {
        const val EARLY = 100_000L      // enough for any decoder to get going
        const val QUIET = 1_000_000     // a track number that no file has
        const val RATE = 8_000
    }
}
