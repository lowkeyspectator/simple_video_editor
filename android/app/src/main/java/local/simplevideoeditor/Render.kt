package local.simplevideoeditor

import android.content.Context
import android.media.metrics.LogSessionId
import androidx.annotation.OptIn
import androidx.media3.common.C
import androidx.media3.common.Effect
import androidx.media3.common.Format
import androidx.media3.common.MediaItem
import androidx.media3.common.Metadata
import androidx.media3.common.MimeTypes
import androidx.media3.common.SpeedParameters
import androidx.media3.common.audio.AudioProcessor
import androidx.media3.common.audio.BaseAudioProcessor
import androidx.media3.common.audio.ChannelMixingAudioProcessor
import androidx.media3.common.audio.ChannelMixingMatrix
import androidx.media3.common.audio.DefaultGainProvider
import androidx.media3.common.audio.GainProcessor
import androidx.media3.common.audio.SonicAudioProcessor
import androidx.media3.common.audio.SpeedProvider
import androidx.media3.common.util.Clock
import androidx.media3.common.util.ExperimentalApi
import androidx.media3.common.util.MediaFormatUtil
import androidx.media3.common.util.UnstableApi
import androidx.media3.container.Mp4OrientationData
import androidx.media3.datasource.DataSourceBitmapLoader
import androidx.media3.effect.Presentation
import androidx.media3.muxer.BufferInfo
import androidx.media3.muxer.Mp4Muxer
import androidx.media3.muxer.Muxer
import androidx.media3.muxer.SeekableMuxerOutput
import androidx.media3.transformer.AudioEncoderSettings
import androidx.media3.transformer.Codec
import androidx.media3.transformer.Composition
import androidx.media3.transformer.DefaultAssetLoaderFactory
import androidx.media3.transformer.DefaultCodec
import androidx.media3.transformer.DefaultDecoderFactory
import androidx.media3.transformer.DefaultEncoderFactory
import androidx.media3.transformer.EditedMediaItem
import androidx.media3.transformer.EditedMediaItemSequence
import androidx.media3.transformer.Effects
import androidx.media3.transformer.EncoderUtil
import androidx.media3.transformer.ExportException
import androidx.media3.transformer.ExportResult
import androidx.media3.transformer.ProgressHolder
import androidx.media3.transformer.Transformer
import androidx.media3.transformer.VideoEncoderSettings
import com.google.common.collect.ImmutableList
import java.io.FileDescriptor
import java.io.FileOutputStream
import java.nio.ByteBuffer
import kotlin.coroutines.resume
import kotlin.coroutines.resumeWithException
import kotlin.math.max
import kotlin.math.min
import kotlin.math.roundToLong
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.coroutineScope
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch
import kotlinx.coroutines.suspendCancellableCoroutine
import kotlinx.coroutines.withContext

/** Makes the reel at a chosen size, shape, speed and volume. The phone's video chip does the work. */
@OptIn(UnstableApi::class, ExperimentalApi::class)
object Render {
    class Clip(val piece: Piece, val pace: Double, val loudness: Double, val sound: Format?, val fps: Double)

    /** Lets tests put something between the library and the encoders. */
    internal var around: (Codec.EncoderFactory) -> Codec.EncoderFactory = { it }

    fun canEncode(width: Int, height: Int, hevc: Boolean): Boolean {
        val type = if (hevc) MimeTypes.VIDEO_H265 else MimeTypes.VIDEO_H264
        return EncoderUtil.getSupportedEncoders(type).any { EncoderUtil.isSizeSupported(it, type, max(width, height), min(width, height)) }
    }

    /** Other apps can take the video chip away for a moment, so when it lets this one down, a second try is worth it. */
    suspend fun export(context: Context, clips: List<Clip>, recipe: Recipe, file: FileDescriptor, progress: (Float) -> Unit) {
        var most = 0f
        fun further(p: Float) { if (p > most) { most = p; progress(p) } }
        try { once(context, clips, recipe, file, ::further) } catch (e: ExportException) {
            if (e.errorCode !in chip) throw e
            once(context, clips, recipe, file, ::further)
        }
        withContext(Dispatchers.IO) { Header.complete(file) }
    }

    private val chip = setOf(ExportException.ERROR_CODE_DECODER_INIT_FAILED, ExportException.ERROR_CODE_DECODING_FAILED,
        ExportException.ERROR_CODE_ENCODER_INIT_FAILED, ExportException.ERROR_CODE_ENCODING_FAILED, ExportException.ERROR_CODE_VIDEO_FRAME_PROCESSING_FAILED)

    private suspend fun once(context: Context, clips: List<Clip>, recipe: Recipe, file: FileDescriptor, progress: (Float) -> Unit): ExportResult =
        withContext(Dispatchers.Main.immediate) {
            val out = FileOutputStream(file)        // the library closes it, but not the file itself
            out.channel.truncate(0).position(0)
            val heard = clips.filter { it.sound != null && it.loudness > 0 }
            val rate = heard.mapNotNull { it.sound?.sampleRate }.distinct().singleOrNull()?.takeIf { it == 44_100 } ?: 48_000
            val items = clips.mapIndexed { i, c -> item(c, recipe, rate, silent = c !in heard, last = i == clips.lastIndex) }
            val sequence = if (heard.isEmpty()) EditedMediaItemSequence.withVideoFrom(items) else EditedMediaItemSequence.withAudioAndVideoFrom(items)
            val composition = Composition.Builder(sequence)
                // Bright HDR footage would look washed out on most screens and in most apps.
                .setHdrMode(Composition.HDR_MODE_TONE_MAP_HDR_TO_SDR_USING_OPEN_GL)
                .build()
            val encoders = DefaultEncoderFactory.Builder(context)
                .setRequestedVideoEncoderSettings(VideoEncoderSettings.Builder().setBitrate(recipe.bitrate).setiFrameIntervalSeconds(2f).build())
                .setRequestedAudioEncoderSettings(AudioEncoderSettings.Builder().setBitrate(Plan.SOUND_BITRATE).build())
                .build()
            val transformer = Transformer.Builder(context)
                .setVideoMimeType(if (recipe.hevc) MimeTypes.VIDEO_H265 else MimeTypes.VIDEO_H264)
                .setAudioMimeType(MimeTypes.AUDIO_AAC)
                .setEncoderFactory(around(Encoders(context, encoders)))
                .setMuxerFactory(Into(out, clips.sumOf { (it.piece.end - it.piece.start) / it.pace }))
                .setAssetLoaderFactory(DefaultAssetLoaderFactory(context, DefaultDecoderFactory.Builder(context).build(), Clock.DEFAULT,
                    Clipped(context), DataSourceBitmapLoader.Builder(context).build()))
                .setMaxDelayBetweenMuxerSamplesMs(60_000)
                .setUsePlatformDiagnostics(false)
                .build()
            coroutineScope {
                val watch = launch {
                    val holder = ProgressHolder()
                    while (true) {
                        delay(100)
                        if (transformer.getProgress(holder) == Transformer.PROGRESS_STATE_AVAILABLE) progress(holder.progress / 100f)
                    }
                }
                try {
                    suspendCancellableCoroutine { waiting ->
                        transformer.addListener(object : Transformer.Listener {
                            override fun onCompleted(composition: Composition, result: ExportResult) = waiting.resume(result)
                            override fun onError(composition: Composition, result: ExportResult, error: ExportException) = waiting.resumeWithException(error)
                        })
                        transformer.start(composition, "")      // the muxer already knows where to write
                    }
                } finally {
                    watch.cancel()
                    transformer.cancel()        // waits until nothing is being written any more
                }
            }
        }

    private fun item(c: Clip, r: Recipe, rate: Int, silent: Boolean, last: Boolean): EditedMediaItem {
        val runUp = RunUp()
        val media = MediaItem.Builder().setUri(c.piece.uri).setClippingConfiguration(clipping(c.piece)).setTag(runUp).build()
        val sound = ArrayList<AudioProcessor>()
        // Everything becomes stereo first, or a mono clip at the beginning would make the whole reel mono.
        sound += ChannelMixingAudioProcessor().apply { for (n in 1..8) putChannelMixingMatrix(stereo(n)) }
        sound += SonicAudioProcessor().apply { setOutputSampleRateHz(rate) }
        // Android 10's encoder keeps the last of what it is given to itself, so it is given a little more than is needed.
        if (!silent) sound += InStep(media.clippingConfiguration, c.pace, runUp, extra = if (last) RUN_UP + PACKET else 0)
        if (!silent && c.loudness < 1) sound += GainProcessor(DefaultGainProvider.Builder(c.loudness.toFloat()).build())
        val layout = if (r.crop) Presentation.LAYOUT_SCALE_TO_FIT_WITH_CROP else Presentation.LAYOUT_SCALE_TO_FIT
        val picture = listOf<Effect>(Presentation.createForWidthAndHeight(r.width, r.height, layout))
        val item = EditedMediaItem.Builder(media).setRemoveAudio(silent).setEffects(Effects(sound, picture))
        if (c.pace != 1.0) item.setSpeed(SpeedParameters(Constant(c.pace.toFloat()), true))
        // A clip at double speed would otherwise have twice the frames, and take twice the space.
        if (c.fps * c.pace > r.fps * 1.03) item.setFrameRate(r.fps)
        return item.build()
    }

    fun clipping(p: Piece) = MediaItem.ClippingConfiguration.Builder()
        .setStartPositionUs(max(0, p.start.micros - SLACK))
        .setEndPositionUs(p.end.micros - SLACK)
        .build()

    private fun stereo(channels: Int): ChannelMixingMatrix = when {
        channels <= 2 -> ChannelMixingMatrix.createForConstantGain(channels, 2)
        channels <= 6 -> ChannelMixingMatrix.createForConstantPower(channels, 2)
        // Front left, front right, centre, bass, then pairs at the back and sides.
        else -> ChannelMixingMatrix(channels, 2, FloatArray(channels * 2) { i ->
            val from = i / 2
            val side = i % 2
            when (from) {
                0, 1 -> if (from == side) 1f else 0f
                2, 3 -> 0.7f
                else -> if (from % 2 == side) 0.7f else 0f
            }
        })
    }

    /**
     * Gives a clip's sound its exact beginning and length. Sound is stored in packets of about 20 ms, so without this
     * every clip would be off by a few, and after thirty clips people's lips would no longer match their words.
     */
    private class InStep(clip: MediaItem.ClippingConfiguration, private val pace: Double, private val runUp: RunUp, private val extra: Long) : BaseAudioProcessor() {
        private val start = clip.startPositionUs
        private var length = ((clip.endPositionUs - start) / pace).toLong()
        private var skip = 0L           // bytes before the clip begins, or minus the silence it begins with
        private var left = UNKNOWN      // bytes of the clip still to come
        private var tail = 0L           // bytes of silence after it

        override fun onConfigure(format: AudioProcessor.AudioFormat) = format

        // This is how the library says that the footage ends a little before the clip does.
        override fun getDurationAfterProcessorApplied(duration: Long): Long {
            if (duration in 1 until length) length = duration
            return duration
        }

        override fun queueInput(input: ByteBuffer) {
            if (!input.hasRemaining()) return
            begin()
            if (skip < 0) return silence(-skip).also { skip = min(0, skip + CHUNK) }
            val unwanted = min(skip, input.remaining().toLong()).toInt()
            skip -= unwanted
            input.position(input.position() + unwanted)
            val wanted = min(left, input.remaining().toLong()).toInt()
            val rest = input.slice().order(input.order())
            input.position(input.limit())
            rest.limit(wanted)
            left -= wanted
            if (wanted > 0) replaceOutputBuffer(wanted).put(rest).flip()
        }

        override fun getOutput(): ByteBuffer {
            if (super.isEnded()) {
                if (left == 0L) { left = tail; tail = 0 }
                if (left > 0) silence(left)
            }
            return super.getOutput()
        }

        override fun isEnded() = super.isEnded() && left <= 0 && tail <= 0

        override fun onQueueEndOfStream() = begin()

        private fun begin() {
            if (left != UNKNOWN) return
            left = bytes(length)
            tail = extra * inputAudioFormat.bytesPerFrame
            if (runUp.from != C.TIME_UNSET) skip = bytes(((start - runUp.from) / pace).toLong())
        }

        private fun silence(wanted: Long) {
            val size = min(min(wanted, left), CHUNK).toInt()
            left -= size
            replaceOutputBuffer(size).apply { while (hasRemaining()) put(0) }.flip()
        }

        private fun bytes(time: Long) = (time * inputAudioFormat.sampleRate / 1e6).roundToLong() * inputAudioFormat.bytesPerFrame

        private companion object {
            const val UNKNOWN = -1L
            const val CHUNK = 16_384L
        }
    }

    private class Constant(private val speed: Float) : SpeedProvider {
        override fun getSpeed(timeUs: Long) = speed
        override fun getNextSpeedChangeTimeUs(timeUs: Long) = C.TIME_UNSET
    }

    /**
     * Takes Android's own sound encoder, which phones have besides any from their maker. Encoders begin with a moment of
     * nothing, and only when its length is known can sound be put exactly where the picture is.
     */
    private class Encoders(private val context: Context, private val usual: Codec.EncoderFactory) : Codec.EncoderFactory {
        override fun createForAudioEncoding(format: Format, session: LogSessionId?): Codec {
            if (EncoderUtil.getSupportedEncoders(MimeTypes.AUDIO_AAC).none { it.name == SOUND }) return usual.createForAudioEncoding(format, session)
            val wanted = format.buildUpon().setAverageBitrate(Plan.SOUND_BITRATE).build()
            return DefaultCodec(context, wanted, MediaFormatUtil.createMediaFormatFromFormat(wanted), SOUND, false, null)
        }

        override fun createForVideoEncoding(format: Format, session: LogSessionId?): Codec = usual.createForVideoEncoding(format, session)
        override fun isVideoFormatSupported(format: Format) = usual.isVideoFormatSupported(format)
        override fun audioNeedsEncoding() = usual.audioNeedsEncoding()
        override fun videoNeedsEncoding() = usual.videoNeedsEncoding()
    }

    private const val SOUND = "c2.android.aac.encoder"
    /** The samples of nothing that it begins with, and the samples in one packet. */
    private const val RUN_UP = 2048L
    private const val PACKET = 1024L

    /** Writes into a file that is already open, because the phone's gallery hands out files rather than paths. */
    private class Into(private val out: FileOutputStream, private val seconds: Double) : Muxer.Factory {
        override fun create(path: String): Muxer {
            val muxer = Mp4Muxer.Builder(SeekableMuxerOutput.of(out)).build()
            return object : Muxer by muxer {
                private var sound = -1
                private var late = C.TIME_UNSET
                private var rate = 0

                override fun addTrack(format: Format): Int {
                    if (MimeTypes.isVideo(format.sampleMimeType)) muxer.addMetadataEntry(Mp4OrientationData(format.rotationDegrees))
                    val track = muxer.addTrack(format)
                    if (MimeTypes.isAudio(format.sampleMimeType)) {
                        sound = track
                        rate = format.sampleRate
                    }
                    return track
                }

                // The first packet holds the run-up, so everything is moved until that ends at zero. The times that encoders
                // give can't be used as they are: Android 10 is a packet later than Android 17.
                override fun writeSampleData(track: Int, data: ByteBuffer, info: BufferInfo) {
                    if (track != sound) return muxer.writeSampleData(track, data, info)
                    if (late == C.TIME_UNSET) late = info.presentationTimeUs + RUN_UP * C.MICROS_PER_SECOND / rate
                    val time = info.presentationTimeUs - late
                    if (time < seconds.micros) muxer.writeSampleData(track, data, BufferInfo(time, info.size, info.flags))
                }

                // Clips can carry where they were filmed. That shouldn't travel along with something made to be shared.
                override fun addMetadataEntry(entry: Metadata.Entry) {}
            }
        }
        override fun getSupportedSampleMimeTypes(trackType: Int): ImmutableList<String> = when (trackType) {
            C.TRACK_TYPE_VIDEO -> Mp4Muxer.SUPPORTED_VIDEO_SAMPLE_MIME_TYPES
            C.TRACK_TYPE_AUDIO -> Mp4Muxer.SUPPORTED_AUDIO_SAMPLE_MIME_TYPES
            else -> ImmutableList.of()
        }
        override fun supportsWritingNegativeTimestampsInEditList() = true
    }
}
