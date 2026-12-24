package local.simplevideoeditor

import android.content.Context
import android.graphics.Matrix
import android.media.MediaCodecInfo
import android.media.MediaCodecInfo.EncoderCapabilities.BITRATE_MODE_VBR
import android.media.metrics.LogSessionId
import android.opengl.GLES20
import androidx.annotation.OptIn
import androidx.media3.common.C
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
import androidx.media3.effect.MatrixTransformation
import androidx.media3.effect.Presentation
import androidx.media3.effect.RgbMatrix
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
import androidx.media3.transformer.EncoderSelector
import androidx.media3.transformer.EncoderUtil
import androidx.media3.transformer.ExportException
import androidx.media3.transformer.ExportResult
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
import kotlin.math.roundToInt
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
    class Clip(val piece: Piece, val pace: Double, val loudness: Double, val sound: Format?, val fps: Double) {
        val length get() = (piece.end - piece.start) / pace
        val heard get() = sound != null && loudness > 0
        /** The clip from [from] to [to] seconds after it began. */
        fun part(from: Double, to: Double) = Clip(piece.copy(start = piece.start + from * pace, end = if (to < length) piece.start + to * pace else piece.end),
            pace, loudness, sound, fps)
    }

    /** Lets tests put something between the library and the encoders. */
    internal var around: (Codec.EncoderFactory) -> Codec.EncoderFactory = { it }

    /** What the phone has for making videos. The library asks for a bitrate that may vary, which not every encoder offers. */
    private val coders by lazy {
        listOf(MimeTypes.VIDEO_H264, MimeTypes.VIDEO_H265).flatMap { type ->
            EncoderUtil.getSupportedEncoders(type).filter { !it.isAlias && EncoderUtil.isBitrateModeSupported(it, type, BITRATE_MODE_VBR) }
                .map { c -> Coder(c.name, type == MimeTypes.VIDEO_H265, c.isHardwareAccelerated) { w, h -> fits(c, type, w, h) } }
        }
    }

    /** Whether the library would really have [c] make this size, give or take the few lines that it rounds to when a chip only does multiples of 16. */
    private fun fits(c: MediaCodecInfo, type: String, width: Int, height: Int): Boolean {
        val able = c.getCapabilitiesForType(type).videoCapabilities!!
        fun near(side: Int, step: Int) = (side.toDouble() / step).roundToInt() * step
        val w = near(width, able.widthAlignment)
        val h = near(height, able.heightAlignment)
        // Some chips can do 1080p or 4K and don't say so. Then the library believes the phone's camera, but it does that with Android's own encoders too.
        return if (c.isHardwareAccelerated) EncoderUtil.isSizeSupported(c, type, w, h) else able.isSizeSupported(w, h)
    }

    /** What makes a video of this size this way, if that is a good idea at all: see [best]. */
    internal fun coder(width: Int, height: Int, hevc: Boolean) = coders.best(width, height, hevc)
    fun canEncode(width: Int, height: Int, hevc: Boolean) = coder(width, height, hevc) != null

    /** Has the library take the very encoder that was counted on, where it would choose by its own rules. */
    private fun chosen(r: Recipe) = EncoderSelector { type ->
        val one = coder(r.width, r.height, hevc = type == MimeTypes.VIDEO_H265)
        ImmutableList.copyOf(EncoderUtil.getSupportedEncoders(type).filter { it.name == one?.name }.ifEmpty { EncoderSelector.DEFAULT.selectEncoderInfos(type) })
    }

    /** Other apps can take the video chip away for a moment, so when it lets this one down, a second try is worth it. */
    suspend fun export(context: Context, clips: List<Clip>, recipe: Recipe, file: FileDescriptor, fade: Fade = Fade.NONE, song: Song? = null, progress: (Float) -> Unit) {
        var most = 0f
        fun further(p: Float) { if (p > most) { most = p; progress(p) } }
        val crew = Crew(recipe.width, recipe.height)
        crew.log {
            val made = try { once(context, clips, recipe, file, fade, song, crew, ::further) } catch (e: ExportException) {
                if (e.errorCode !in chip) throw e
                crew.again(e)
                once(context, clips, recipe, file, fade, song, crew, ::further)
            }
            crew.made(max(made.width, made.height), min(made.width, made.height))
            withContext(Dispatchers.IO) { Header.complete(file) }
        }
    }

    private val chip = setOf(ExportException.ERROR_CODE_DECODER_INIT_FAILED, ExportException.ERROR_CODE_DECODING_FAILED,
        ExportException.ERROR_CODE_ENCODER_INIT_FAILED, ExportException.ERROR_CODE_ENCODING_FAILED, ExportException.ERROR_CODE_VIDEO_FRAME_PROCESSING_FAILED)

    private suspend fun once(context: Context, clips: List<Clip>, recipe: Recipe, file: FileDescriptor, fade: Fade, song: Song?,
                             crew: Crew, progress: (Float) -> Unit): ExportResult =
        withContext(Dispatchers.Main.immediate) {
            val out = FileOutputStream(file)        // the library closes it, but not the file itself
            out.channel.truncate(0).position(0)
            val music = song?.takeIf { it.loudness > 0 }
            val rates = clips.filter { it.heard }.map { it.sound!!.sampleRate } + listOfNotNull(music?.rate)
            val rate = rates.distinct().singleOrNull()?.takeIf { it == 44_100 } ?: 48_000
            val seams = Seams(fade, clips.map { it.length })
            val mix = if (rates.isEmpty() || music == null && seams.joins.isEmpty()) null
                else Mix(context, Score(clips.map { Voiced(it.piece, it.pace, if (it.heard) it.loudness else 0.0) }, seams, music), rate, patient = true)
            // Where clips cross, one ends here as soon as the next begins. The rest of its picture comes from a second
            // sequence below, and the rest of its sound from the mix.
            val tails = seams.tails { 1 / min(clips[it].fps * clips[it].pace, recipe.fps.toDouble()) }
            val drawn = Drawn(crew)
            val items = clips.mapIndexed { i, c ->
                item(if (i < tails.size) c.part(0.0, c.length - seams.joins[i]) else c, recipe, rate, drawn, last = i == clips.lastIndex, opaque = tails.isNotEmpty())
            }
            val reel = if (rates.isEmpty()) EditedMediaItemSequence.withVideoFrom(items) else EditedMediaItemSequence.withAudioAndVideoFrom(items)
            val below = EditedMediaItemSequence.Builder(setOf(C.TRACK_TYPE_VIDEO))
            for (t in tails) {
                if (t.gap > 0) below.addGap(t.gap.micros)
                below.addItem(item(clips[t.clip].part(t.from, clips[t.clip].length), recipe, rate, drawn, last = false, opaque = true))
            }
            val composition = Composition.Builder(if (tails.isEmpty()) listOf(reel) else listOf(reel, below.build()))
                // Bright HDR footage would look washed out on most screens and in most apps.
                .setHdrMode(Composition.HDR_MODE_TONE_MAP_HDR_TO_SDR_USING_OPEN_GL)
                .setEffects(Effects(listOfNotNull(mix?.let(::Mixed)), if (fade == Fade.BLACK) listOf(Dips(seams)) else emptyList()))
                .apply { if (tails.isNotEmpty()) setVideoCompositorSettings(Crossing(seams)) }
                .build()
            val encoders = DefaultEncoderFactory.Builder(context)
                .setVideoEncoderSelector(chosen(recipe))
                .setRequestedVideoEncoderSettings(VideoEncoderSettings.Builder().setBitrate(recipe.bitrate).setiFrameIntervalSeconds(2f).build())
                .setRequestedAudioEncoderSettings(AudioEncoderSettings.Builder().setBitrate(Plan.SOUND_BITRATE).build())
                .build()
            val into = Into(out, seams.end)
            // Not every phone's video chip can read two large clips at once. The slower way is always there.
            val decoders = DefaultDecoderFactory.Builder(context).setEnableDecoderFallback(tails.isNotEmpty())
                .setListener { name, _ -> crew.decodes(name) }.build()
            val transformer = Transformer.Builder(context)
                .setVideoMimeType(if (recipe.hevc) MimeTypes.VIDEO_H265 else MimeTypes.VIDEO_H264)
                .setAudioMimeType(MimeTypes.AUDIO_AAC)
                .setEncoderFactory(around(Encoders(context, encoders, crew)))
                .setMuxerFactory(into)
                .setAssetLoaderFactory(DefaultAssetLoaderFactory(context, decoders, Clock.DEFAULT,
                    Clipped(context), DataSourceBitmapLoader.Builder(context).build()))
                .setMaxDelayBetweenMuxerSamplesMs(60_000)
                .setUsePlatformDiagnostics(false)
                .build()
            coroutineScope {
                val watch = launch {
                    while (true) {
                        delay(100)
                        progress((into.written.seconds / seams.end).toFloat().coerceAtMost(1f))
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
                    mix?.close()
                }
            }
        }

    private fun item(c: Clip, r: Recipe, rate: Int, drawn: Drawn, last: Boolean, opaque: Boolean): EditedMediaItem {
        val runUp = RunUp()
        val media = MediaItem.Builder().setUri(c.piece.uri).setClippingConfiguration(clipping(c.piece)).setTag(runUp).build()
        val sound = ArrayList<AudioProcessor>()
        // Everything becomes stereo first, or a mono clip at the beginning would make the whole reel mono.
        sound += ChannelMixingAudioProcessor().apply { for (n in 1..8) putChannelMixingMatrix(stereo(n)) }
        sound += SonicAudioProcessor().apply { setOutputSampleRateHz(rate) }
        // Android 10's encoder keeps the last of what it is given to itself, so it is given a little more than is needed.
        sound += InStep(media.clippingConfiguration, c.pace, runUp, extra = if (last) RUN_UP + PACKET else 0)
        if (c.heard && c.loudness < 1) sound += GainProcessor(DefaultGainProvider.Builder(c.loudness.toFloat()).build())
        val layout = if (r.crop) Presentation.LAYOUT_SCALE_TO_FIT_WITH_CROP else Presentation.LAYOUT_SCALE_TO_FIT
        val picture = listOfNotNull(Presentation.createForWidthAndHeight(r.width, r.height, layout), drawn, Crossing.Opaque.takeIf { opaque })
        val item = EditedMediaItem.Builder(media).setRemoveAudio(!c.heard).setEffects(Effects(sound, picture))
        if (c.pace != 1.0) item.setSpeed(SpeedParameters(Constant(c.pace.toFloat()), true))
        // A clip at double speed would otherwise have twice the frames, and take twice the space.
        if (c.fps * c.pace > r.fps * 1.03) item.setFrameRate(r.fps)
        return item.build()
    }

    fun clipping(p: Piece) = MediaItem.ClippingConfiguration.Builder()
        .setStartPositionUs(max(0, p.start.micros - SLACK))
        .setEndPositionUs(p.end.micros - SLACK)
        .build()

    fun stereo(channels: Int): ChannelMixingMatrix = when {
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
            replaceOutputBuffer(size).put(ByteArray(size)).flip()
        }

        private fun bytes(time: Long) = (time * inputAudioFormat.sampleRate / 1e6).roundToLong() * inputAudioFormat.bytesPerFrame

        private companion object {
            const val UNKNOWN = -1L
            const val CHUNK = 16_384L
        }
    }

    /** Adds the music and the fades to the sound of the clips. */
    private class Mixed(private val mix: Mix) : BaseAudioProcessor() {
        private var at = 0L

        override fun onConfigure(format: AudioProcessor.AudioFormat) = format
        override fun onFlush(metadata: AudioProcessor.StreamMetadata) { at = 0 }

        override fun queueInput(input: ByteBuffer) {
            if (!input.hasRemaining()) return
            val count = input.remaining() / inputAudioFormat.bytesPerFrame
            val sound = replaceOutputBuffer(input.remaining()).put(input)
            sound.flip()
            mix.add(sound, at)
            at += count
        }
    }

    /** Darkens the picture where one clip gives way to the next. */
    private class Dips(private val seams: Seams) : RgbMatrix {
        override fun getMatrix(time: Long, hdr: Boolean): FloatArray {
            val light = seams.level(time.seconds).toFloat()
            return FloatArray(16) { if (it == 15) 1f else if (it % 5 == 0) light else 0f }
        }
    }

    /** Changes nothing about the picture. Asks OpenGL who draws it, which can only be asked while it is being drawn. */
    private class Drawn(private val crew: Crew) : MatrixTransformation {
        private val same = Matrix()
        private var known = false

        override fun getMatrix(time: Long): Matrix {
            if (!known) GLES20.glGetString(GLES20.GL_RENDERER)?.let { known = true; crew.draws(it) }
            return same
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
    private class Encoders(private val context: Context, private val usual: Codec.EncoderFactory, private val crew: Crew) : Codec.EncoderFactory {
        override fun createForAudioEncoding(format: Format, session: LogSessionId?): Codec {
            if (EncoderUtil.getSupportedEncoders(MimeTypes.AUDIO_AAC).none { it.name == SOUND }) return usual.createForAudioEncoding(format, session)
            val wanted = format.buildUpon().setAverageBitrate(Plan.SOUND_BITRATE).build()
            return DefaultCodec(context, wanted, MediaFormatUtil.createMediaFormatFromFormat(wanted), SOUND, false, null)
        }

        override fun createForVideoEncoding(format: Format, session: LogSessionId?): Codec = usual.createForVideoEncoding(format, session).also { crew.encodes(it.name) }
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
        /** How far the picture has got. */
        @Volatile var written = 0L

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
                    if (track != sound) {
                        written = max(written, info.presentationTimeUs)
                        return muxer.writeSampleData(track, data, info)
                    }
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
