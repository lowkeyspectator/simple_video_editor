package local.simplevideoeditor

import android.content.Context
import android.graphics.ImageFormat
import android.hardware.HardwareBuffer
import android.media.Image
import android.media.ImageReader
import android.media.ImageWriter
import android.media.MediaCodec
import android.media.MediaCodecInfo
import android.media.MediaCodecInfo.CodecCapabilities.COLOR_FormatSurface
import android.media.MediaCodecInfo.CodecCapabilities.COLOR_FormatYUV420Flexible
import android.media.MediaCodecInfo.CodecProfileLevel.AVCProfileBaseline
import android.media.MediaCodecInfo.CodecProfileLevel.AVCProfileHigh
import android.media.MediaCodecInfo.CodecProfileLevel.AVCProfileMain
import android.media.MediaCodecInfo.EncoderCapabilities.BITRATE_MODE_VBR
import android.media.MediaCodecList
import android.media.MediaFormat
import android.os.Build
import android.view.Surface
import androidx.annotation.OptIn
import androidx.media3.common.C
import androidx.media3.common.ColorInfo
import androidx.media3.common.Format
import androidx.media3.common.MimeTypes
import androidx.media3.common.util.MediaFormatUtil
import androidx.media3.common.util.UnstableApi
import androidx.media3.inspector.MediaExtractorCompat
import androidx.media3.transformer.EncoderUtil
import java.io.Closeable
import java.io.File
import java.io.IOException
import java.io.RandomAccessFile
import java.nio.ByteBuffer
import kotlin.coroutines.cancellation.CancellationException
import kotlin.math.abs
import kotlin.math.ceil
import kotlin.math.log
import kotlin.math.log10
import kotlin.math.max
import kotlin.math.min
import kotlin.math.pow
import kotlin.math.roundToInt

/** No more than this is made again, in millionths of a second. It would take long, and little of the recording would be left. */
private const val LONGEST = 15 * C.MICROS_PER_SECOND
/** Copying isn't worth it for fewer pictures than this. */
private const val FEW = 5
/** Screen recordings have no new pictures while nothing moves. This is longer than the usual time between two. */
private const val STILL = 100_000L

/** A few pictures of a clip that can't be copied, as far as a quick look tells. Times are the recording's own. */
@OptIn(UnstableApi::class)
internal class Gap private constructor(
    /** The key picture that decoding has to begin with. */
    val from: Long,
    /** When they begin. */
    val start: Long,
    /** The key picture after them, which the clip can be copied from. Null if they are its last. */
    val next: Long?,
    /** How many seconds have to be made again. */
    val seconds: Double,
) {
    companion object {
        /**
         * What comes before a clip's first key picture. Null when it begins with one anyway, and when there is none near
         * enough. In H.264 only those count that let go of everything before them. The others lean on pictures that will
         * have been replaced.
         */
        fun of(s: Source, p: Piece): Gap? {
            val start = p.start.micros
            val end = p.end.micros - SLACK
            val from = key(s, start + SLACK, later = false)?.takeIf { it < start - SLACK } ?: return null
            val next = key(s, start + SLACK, later = true)?.takeIf { it < end - (FEW - 1) * frame(s) }
            val length = (next ?: end) - start
            return if (length > LONGEST) null else Gap(from, start, next, length.seconds)
        }

        /** That, and a clip's last few pictures, if they lean on one after its end. Everything in between can be copied. */
        fun both(s: Source, p: Piece): Pair<Gap?, Gap?> {
            val first = of(s, p)
            if (first != null && first.next == null) return first to null
            val end = p.end.micros - SLACK
            val from = key(s, end, later = false) ?: return first to null
            val all = order(s, from, end).filter { it >= (first?.next ?: p.start.micros) - SLACK }
            /** When the first picture is shown that is missing if only [n] packets are copied. */
            fun missing(n: Int) = all.drop(n).filter { it < end }.minOrNull()
            // The first packet that isn't wanted ends it. Nothing that is copied may be shown after something that is missing.
            val most = all.indexOfFirst { it >= end }
            if (most < 0 || missing(most) == null) return first to null
            val start = (most downTo 1).firstOrNull { all.take(it).max() < missing(it)!! }?.let(::missing) ?: return first to null
            // Hardly any would be left in between.
            if (first != null && start - first.next!! < (FEW - 0.5) * frame(s)) return Gap(first.from, first.start, null, (end - first.start).seconds) to null
            return first to Gap(from, start, null, (end - start).seconds)
        }

        /** How long a picture usually stays. */
        private fun frame(s: Source) = C.MICROS_PER_SECOND / s.picture.frameRate.let { if (it > 0) it else 30f }

        /** The last key picture before a moment that lets go of everything before it, or the first one after. */
        fun key(s: Source, near: Long, later: Boolean): Long? {
            val x = s.extractor
            var at = near
            repeat(64) {
                x.seekTo(at, if (later) MediaExtractorCompat.SEEK_TO_NEXT_SYNC else MediaExtractorCompat.SEEK_TO_PREVIOUS_SYNC)
                while (x.sampleTrackIndex != s.video) if (x.sampleTrackIndex < 0 || !x.advance()) return null
                val time = x.sampleTime
                // Where there is none that way, the extractor finds one the other way.
                if (abs(time - near) > LONGEST || if (later) time < at else time > at) return null
                if (fresh(x, s.picture)) return time
                at = if (later) time + 1 else time - 1
            }
            return null
        }
    }
}

/**
 * When the pictures from a key picture on are shown, in the order in which they are stored. Goes on until all of those before
 * [end] have come, or somewhat more than [most].
 */
@OptIn(UnstableApi::class)
private fun order(s: Source, from: Long, end: Long, most: Int = Int.MAX_VALUE): List<Long> {
    val x = s.extractor
    x.seekTo(from, MediaExtractorCompat.SEEK_TO_PREVIOUS_SYNC)
    val all = ArrayList<Long>()
    var late = 0        // how many in a row come after the end
    while (x.sampleTrackIndex >= 0 && late < Splice.REORDER && all.size - Splice.REORDER < most) {
        if (x.sampleTrackIndex == s.video) { all += x.sampleTime; late = if (x.sampleTime < end) 0 else late + 1 }
        if (!x.advance()) break
    }
    return all
}

/** Whether the current packet is a picture that doesn't lean on any before it, and neither do those after it. */
@OptIn(UnstableApi::class)
internal fun fresh(x: MediaExtractorCompat, f: Format): Boolean {
    val data = ByteBuffer.allocate(x.sampleSize.toInt())
    x.readSampleData(data, 0)
    val hevc = f.sampleMimeType == MimeTypes.VIDEO_H265
    val first = units(data).map { kind(data.get(it), hevc) }.firstOrNull { if (hevc) it < 32 else it in 1..5 } ?: return false
    return if (hevc) first in 16..21 else first == 5
}

/**
 * The first or the last pictures of a clip, made again so that it can begin and end anywhere.
 *
 * A copy can only begin with a key picture, and clips rarely do. So the pictures from the start of a clip up to the next
 * key picture are decoded and encoded once more, and only from there on is everything copied. Many recordings also store
 * some pictures after a later one that they lean on. Where that one lies behind the end of the clip, they are made again
 * too. The new pictures have the recording's own times, size and colours. None of them leans on a later one, so they are
 * stored in the order they are shown.
 */
@OptIn(UnstableApi::class)
internal class Patch(
    /** The recording's, but with what a decoder has to know about the new pictures. */
    val format: Format,
    val pictures: List<Picture>,
    /** The key picture that the clip can be copied from. Null if it ends before, and then [after] is when the next picture would come. */
    val next: Long?,
    val after: Long?,
    /** How much the least alike of them differs from the recording's, in decibels. */
    val alike: Double,
    private val pile: Pile?,
) : Closeable {
    class Picture(val time: Long, val key: Boolean, val place: Long, val size: Int)

    /** When they begin. */
    val start get() = pictures.firstOrNull()?.time ?: next!!
    private var taken = 0

    /** Each of them once, one after another. Null when there is none before [until]. */
    fun take(until: Long) = pictures.getOrNull(taken)?.takeIf { it.time <= until }?.also { taken++ }

    /** Reads a picture the way the extractor does: units that each begin with 00 00 00 01. */
    fun read(p: Picture, to: ByteBuffer) = pile!!.read(p, to)

    override fun close() { pile?.close() }
}

/** New pictures wait on the disk, because those of 4K footage would fill the memory. The file has no name, so nothing can stay behind. */
internal class Pile(context: Context) : Closeable {
    private val file = File.createTempFile("new", null, context.cacheDir).let { try { RandomAccessFile(it, "rw") } finally { it.delete() } }
    private var end = 0L

    /** Returns where it is. */
    fun add(data: ByteBuffer): Long {
        val place = end
        while (data.hasRemaining()) end += file.channel.write(data, end)
        return place
    }

    fun read(p: Patch.Picture, to: ByteBuffer) {
        to.clear()
        to.limit(p.size)
        while (to.hasRemaining()) check(file.channel.read(to, p.place + to.position()) > 0)
        to.flip()
    }

    override fun close() = file.close()
}

/**
 * A decoder and an encoder of this phone that are known to do well with a kind of recording. Encoders often do something
 * else than they are asked for, or go wrong without saying so. So each pair is tried on a few pictures first, and
 * everything it makes is looked at the way a player would.
 */
@OptIn(UnstableApi::class)
internal class Maker private constructor(val decoder: String, val encoder: String, private val wish: MediaFormat) {
    /** What a decoder has to know about the new pictures. It is always the same, because a reel's header is written before most of them are made. */
    private var settings = emptyList<ByteArray>()
    fun format(f: Format): Format = f.buildUpon().setInitializationData(settings).build()
    /** A codec has stopped in the middle of its work. Waiting for it again with every clip would take too long. */
    private var stuck = false

    /** What new pictures take at most, in bits a second. */
    val bitrate get() = wish.getInteger(MediaFormat.KEY_BIT_RATE)

    /** Makes the first or the last pictures of a clip. Null when it doesn't work out this time. */
    fun make(context: Context, s: Source, p: Piece, gap: Gap, alive: () -> Unit, progress: (Double) -> Unit = {}): Patch? {
        val format = format(s.picture)
        // Another app can take the video chip away for a moment, so a second try is worth it.
        repeat(2) { n ->
            if (stuck) return null
            try {
                val part = part(s, gap.from, gap.start, gap.next, p.end.micros - SLACK)
                if (part.times.isEmpty()) return Patch(format, emptyList(), gap.next, null, Double.MAX_VALUE, null)
                val patch = attempt(context, s, part, alive, progress, wary = n == 0)
                if (patch.format.initializationDataEquals(format)) return patch
                patch.close()
            } catch (e: Exception) {
                if (e is CancellationException) throw e
                if (e is Stuck) stuck = true
            }
        }
        return null
    }

    /** Which pictures to make again. */
    private class Part(
        /** The key picture to begin decoding with, and how many packets that takes. */
        val from: Long, val count: Int,
        /** When they are shown in the recording, in order. */
        val times: List<Long>,
        /** When they are shown in the clip. That is the same, but the first may have been on the screen for a while already. */
        val shown: List<Long>,
        val next: Long?, val after: Long?,
    )

    /**
     * Makes the pictures and looks at them. Throws when anything about them isn't as it should be. While it is [wary], that is
     * also so when the decoder seems to hand over an old picture again. The recording may be like that, but then a second
     * try finds the same.
     */
    private fun attempt(context: Context, s: Source, part: Part, alive: () -> Unit, progress: (Double) -> Unit = {}, wary: Boolean = false): Patch {
        val f = s.picture
        val times = part.shown.map { it - part.shown[0] }
        val pile = Pile(context)
        try {
            val made = ArrayList<Patch.Picture>()
            val looks = ArrayList<ByteArray>()
            val own = Settings(f)
            val settings = Encoder(encoder, wish, { Settings(f.buildUpon().setInitializationData(it).build()).like(own) }, alive) { data, time, key ->
                val n = made.size
                check(n < times.size && abs(time - times[n]) < SLACK && (key || n > 0)) { "a picture came out of turn" }
                val size = data.remaining()
                made += Patch.Picture(part.shown[n], key, pile.add(data), size)
            }.use { e ->
                val x = s.extractor
                x.seekTo(part.from, MediaExtractorCompat.SEEK_TO_PREVIOUS_SYNC)
                var read = 0
                decode(decoder, f, part.times, alive, { data ->
                    while (x.sampleTrackIndex >= 0 && x.sampleTrackIndex != s.video) if (!x.advance()) break
                    if (read == part.count || x.sampleTrackIndex < 0) null
                    else { read++; x.readSampleData(data, 0); x.sampleTime.also { x.advance() } }
                }) { image ->
                    val look = glance(image)
                    check(!wary || !again(looks, look)) { "an old picture came again" }
                    looks += look
                    e.add(image, times[looks.size - 1])
                    progress(0.7 * looks.size / times.size)
                }
                e.finish()
            }
            check(made.size == times.size) { "${made.size} pictures instead of ${times.size}" }
            val format = f.buildUpon().setInitializationData(settings).build()

            var fed = 0
            var seen = 0
            var alike = Double.MAX_VALUE
            decode(decoder, format.buildUpon().setMaxInputSize(made.maxOf { it.size }).build(), times, alive,
                { data -> made.getOrNull(fed)?.let { pile.read(it, data); times[fed++] } }) { image ->
                alike = min(alike, likeness(looks[seen++], glance(image)))
                progress(0.7 + 0.3 * seen / times.size)
            }
            check(alike > 30) { "they look different: $alike dB" }
            return Patch(format, made, part.next, part.after, alike, pile)
        } catch (e: Throwable) { pile.close(); throw e }
    }

    companion object {
        /** Lets tests pretend that this phone doesn't have some of its codecs. */
        var usable: (MediaCodecInfo) -> Boolean = { true }
            set(value) { synchronized(known) { field = value; known.clear(); failed.clear() } }
        /** How long a codec may do nothing at all, in billionths of a second. */
        var patience = 4_000_000_000
        /** By what matters about a recording, because finding out takes a moment. Null when nothing does well. */
        private val known = HashMap<List<Any?>, Maker?>()
        /** What nothing did well with once. The phone may just have had too much to do, so only the second reel counts. */
        private val failed = HashSet<List<Any?>>()

        /**
         * Null when this phone can't make pictures that go with this recording. Tries it with some of those after [from], but
         * only once for each kind of recording in a reel. What it was [vain] for is noted there.
         */
        fun of(context: Context, s: Source, from: Long, vain: MutableSet<List<Any?>> = HashSet(), alive: () -> Unit): Maker? {
            val f = s.picture
            val type = f.sampleMimeType.takeIf { it == MimeTypes.VIDEO_H264 || it == MimeTypes.VIDEO_H265 } ?: return null
            val own = Settings.of(f)?.takeIf { it.plain && !ColorInfo.isTransferHdr(f.colorInfo) } ?: return null
            // On average there can be very few pictures a second, but where something moves there are as many as usual.
            val fps = if (f.frameRate > 0) max(24, f.frameRate.roundToInt()) else 30
            // Enough that nobody can tell the new pictures from those after them. In steps, so that recordings of one camera are the same.
            val had = (Media.size(context, s.uri) ?: 0) * 8 / max(0.1, s.duration)
            val rate = min(150e6, 1.2.pow(ceil(log(max(had * 3, f.width * f.height * 6.0), 1.2)))).toInt()
            val key = listOf(type, f.width, f.height, own.lead.asList(), f.colorInfo, fps, rate)
            synchronized(known) {
                if (key in vain) return null
                if (key in known && known[key]?.stuck != true) return known[key]
                var found: Maker? = null
                var busy = false
                val gone = HashSet<String>()        // codecs that stopped
                val began = System.nanoTime()
                for (way in ways(type, own)) {
                    if (way.decoder.name in gone || way.encoder.name in gone) continue
                    try {
                        found = Maker(way.decoder.name, way.encoder.name, wish(type, way, own.profile, fps, rate, f.colorInfo)).also { m ->
                            m.settings = m.attempt(context, s, part(s, from, from, null, Long.MAX_VALUE, most = 6), alive).use { it.format.initializationData }
                        }
                        break
                    } catch (e: Exception) {
                        if (e is CancellationException) throw e
                        if (e is Stuck) gone += listOf(way.decoder.name, way.encoder.name)
                        if (e is IOException || e is MediaCodec.CodecException && (e.isTransient || e.isRecoverable ||
                                e.errorCode == MediaCodec.CodecException.ERROR_INSUFFICIENT_RESOURCE || e.errorCode == MediaCodec.CodecException.ERROR_RECLAIMED)) busy = true
                    }
                    // Somebody is waiting for this.
                    if (System.nanoTime() - began > 2 * patience) break
                }
                if (found == null) vain += key
                // Another app may just have the video chip. Next time will tell.
                if (found != null || !busy && !failed.add(key)) known[key] = found
                return found
            }
        }

        /** Which codecs to take, how large the pictures are for the encoder, and whether it gets them through a surface. */
        private class Way(val decoder: MediaCodecInfo, val encoder: MediaCodecInfo, val size: Pair<Int, Int>, val surface: Boolean)

        /** What to try: chips first, and the phone's own codecs before Android's, which are slower but the same everywhere. */
        private fun ways(type: String, own: Settings): List<Way> {
            val all = MediaCodecList(MediaCodecList.REGULAR_CODECS).codecInfos.filter { c -> !c.isAlias && c.supportedTypes.any { it.equals(type, true) } && usable(c) }
            return own.sizes().flatMap { size ->
                val (encoders, decoders) = all.filter { EncoderUtil.isSizeSupported(it, type, size.first, size.second) }.partition { it.isEncoder }
                pairs(decoders, encoders, { it.isHardwareAccelerated }, { it.isSoftwareOnly }).flatMap { (d, e) -> listOf(Way(d, e, size, false), Way(d, e, size, true)) }
            }.distinctBy { listOf(it.decoder.name, it.encoder.name, it.size, it.surface) }
                .sortedWith(compareBy({ !it.encoder.isHardwareAccelerated }, { it.encoder.isSoftwareOnly }, { it.surface }))
        }

        private fun wish(type: String, way: Way, profile: Int?, fps: Int, rate: Int, colors: ColorInfo?): MediaFormat {
            val able = way.encoder.getCapabilitiesForType(type)
            return MediaFormat.createVideoFormat(type, way.size.first, way.size.second).apply {
                setInteger(MediaFormat.KEY_COLOR_FORMAT, if (way.surface) COLOR_FormatSurface else COLOR_FormatYUV420Flexible)
                setInteger(MediaFormat.KEY_BIT_RATE, able.videoCapabilities!!.bitrateRange.clamp(rate))
                if (able.encoderCapabilities!!.isBitrateModeSupported(BITRATE_MODE_VBR)) setInteger(MediaFormat.KEY_BITRATE_MODE, BITRATE_MODE_VBR)
                // Packed like the recording, or more simply. Phones want to hear a level with that, but it doesn't matter.
                for ((n, name) in listOf(100 to AVCProfileHigh, 77 to AVCProfileMain, 66 to AVCProfileBaseline)) if (profile != null && n <= profile) {
                    val level = EncoderUtil.findHighestSupportedEncodingLevel(way.encoder, type, name)
                    if (level == EncoderUtil.LEVEL_UNSET) continue
                    setInteger(MediaFormat.KEY_PROFILE, name)
                    setInteger(MediaFormat.KEY_LEVEL, level)
                    break
                }
                setInteger(MediaFormat.KEY_FRAME_RATE, fps)
                setInteger(MediaFormat.KEY_I_FRAME_INTERVAL, 2)
                setInteger(MediaFormat.KEY_MAX_B_FRAMES, 0)
                // As fast as it can.
                setInteger(MediaFormat.KEY_PRIORITY, 1)
                setInteger(MediaFormat.KEY_OPERATING_RATE, 1000)
                MediaFormatUtil.maybeSetColorInfo(this, colors)
            }
        }

        /** Finds the pictures from [start] up to [next], or else up to [end], but not more than [most]. */
        private fun part(s: Source, from: Long, start: Long, next: Long?, end: Long, most: Int = Int.MAX_VALUE): Part {
            val until = next ?: end
            val all = order(s, from, until, most)
            val before = all.filter { it < until }.sorted()
            var times = before.filter { it >= start - SLACK }.take(most)
            var shown = times
            // Nothing may have moved for a while when the clip begins. Then it begins with the picture that is on the screen.
            val still = if ((times.firstOrNull() ?: next ?: Long.MAX_VALUE) - start > STILL) before.lastOrNull { it < start - SLACK } else null
            if (still != null) { times = listOf(still) + times; shown = listOf(start) + shown }
            return Part(from, all.indexOfLast { times.isNotEmpty() && it <= times.last() } + 1, times, shown, next,
                if (next == null) all.filter { it >= until }.minOrNull() else null)
        }
    }
}

/**
 * Encodes pictures one after another. [take] gets each of them, without anything else that the encoder adds. [agree] says
 * how what the encoder tells about them goes together with the recording.
 */
@OptIn(UnstableApi::class)
private class Encoder(
    name: String, wish: MediaFormat, private val agree: (List<ByteArray>) -> Terms, private val alive: () -> Unit, private val take: (ByteBuffer, Long, Boolean) -> Unit,
) : Closeable {
    private val width = wish.getInteger(MediaFormat.KEY_WIDTH)
    private val height = wish.getInteger(MediaFormat.KEY_HEIGHT)
    private val hevc = wish.getString(MediaFormat.KEY_MIME) == MimeTypes.VIDEO_H265
    private val codec = MediaCodec.createByCodecName(name)
    private var slides: Slides? = null
    private val info = MediaCodec.BufferInfo()
    private var terms: Terms? = null
    private var buffer = ByteBuffer.allocateDirect(1 shl 20)
    private var waiting = 0             // pictures that it hasn't given back yet
    private var since = 0               // how many there were after the last key picture
    private var id = 0                  // and that one's number
    private var ended = false

    init {
        try {
            codec.configure(wish, null, null, MediaCodec.CONFIGURE_FLAG_ENCODE)
            if (wish.getInteger(MediaFormat.KEY_COLOR_FORMAT) == COLOR_FormatSurface) slides = Slides(codec.createInputSurface(), width, height)
            codec.start()
        } catch (e: Exception) { close(); throw e }
    }

    fun add(image: Image, time: Long) {
        slides?.let {
            // A surface that is full would hold up everything, and then nothing gets out of the encoder either.
            wait { waiting < 4 }
            it.add(time, alive) { empty -> copy(image, empty, width, height) }
        } ?: input { i ->
            val size = codec.getInputBuffer(i)!!.capacity()
            copy(image, codec.getInputImage(i)!!, width, height)
            codec.queueInputBuffer(i, 0, size, time, 0)
        }
        waiting++
    }

    /** Returns what a decoder has to know about the pictures. */
    fun finish(): List<ByteArray> {
        if (slides != null) codec.signalEndOfInputStream() else input { codec.queueInputBuffer(it, 0, 0, 0, MediaCodec.BUFFER_FLAG_END_OF_STREAM) }
        wait { ended }
        return terms!!.settings
    }

    private fun input(use: (Int) -> Unit) {
        var i = -1
        wait { i = codec.dequeueInputBuffer(0); i >= 0 }
        use(i)
    }

    /** Takes what comes out until something has happened. */
    private fun wait(done: () -> Boolean) {
        val watch = Watch()
        while (output(0)) Unit
        while (!done()) if (output(2000)) watch.moved() else watch.still()
    }

    private fun output(wait: Long): Boolean {
        alive()
        val o = codec.dequeueOutputBuffer(info, wait)
        if (o == MediaCodec.INFO_OUTPUT_FORMAT_CHANGED) terms = agree(MediaFormatUtil.createFormatFromMediaFormat(codec.outputFormat).initializationData)
        if (o < 0) return o != MediaCodec.INFO_TRY_AGAIN_LATER
        if (info.size > 0 && info.flags and MediaCodec.BUFFER_FLAG_CODEC_CONFIG == 0) {
            val data = codec.getOutputBuffer(o)!!
            data.clear()
            data.position(info.offset)
            data.limit(info.offset + info.size)
            slices(data)
            take(buffer, info.presentationTimeUs, since == 0)
            waiting--
        }
        codec.releaseOutputBuffer(o, false)
        if (info.flags and MediaCodec.BUFFER_FLAG_END_OF_STREAM != 0) ended = true
        return true
    }

    /** Only the parts that are pictures. The others say again what is in the header, or fill up the time. */
    private fun slices(data: ByteBuffer) {
        val at = units(data).toList()
        val parts = at.withIndex().filter { (_, from) -> kind(data.get(from), hevc) in if (hevc) 0..31 else 1..5 }
        since = if (kind(data.get(parts[0].value), hevc) in if (hevc) 16..21 else 5..5) 0 else since + 1
        if (since == 0) id = 1000 + keys++ % 1000
        val size = data.remaining() * 3 / 2 + at.size * 64
        if (buffer.capacity() < size) buffer = ByteBuffer.allocateDirect(size)
        buffer.clear()
        for ((n, from) in parts) {
            var to = if (n + 1 < at.size) at[n + 1] - 3 else data.limit()
            while (data.get(to - 1) == 0.toByte()) to--
            buffer.putInt(1)
            terms!!.slices?.copy(data, from, to, since, id, buffer) ?: buffer.put(data.duplicate().apply { limit(to); position(from) })
        }
        buffer.flip()
    }

    override fun close() {
        codec.release()
        slides?.close()
    }

    private companion object { var keys = 0 }       // how many key pictures there have been, so that neighbours never have the same number
}

/** Hands pictures to an encoder through its surface. They are made here, because not every encoder says how large they have to be. */
private class Slides(private val surface: Surface, width: Int, height: Int) : Closeable {
    private val full = ImageReader.newInstance(width, height, ImageFormat.YUV_420_888, 2, HardwareBuffer.USAGE_CPU_READ_OFTEN or HardwareBuffer.USAGE_VIDEO_ENCODE)
    private val empty = ImageWriter.newInstance(full.surface, 1, ImageFormat.YUV_420_888)
    private val out = ImageWriter.newInstance(surface, 2, ImageFormat.YUV_420_888)

    fun add(time: Long, alive: () -> Unit, draw: (Image) -> Unit) {
        empty.queueInputImage(empty.dequeueInputImage().also(draw))
        val image = full.next(alive)
        check(image.planes.size == 3)       // On Android's emulators, others only see what was drawn once somebody has looked.
        image.timestamp = time * 1000
        out.queueInputImage(image)
    }

    override fun close() {
        listOf(out, empty, full).forEach { it.close() }
        surface.release()
    }
}

/**
 * Decodes packets and shows the pictures of these [times], all of which have to come, in this order. [fill] puts in the
 * next packet and returns its time, or null at the end.
 */
@OptIn(UnstableApi::class)
private fun decode(name: String, f: Format, times: List<Long>, alive: () -> Unit, fill: (ByteBuffer) -> Long?, show: (Image) -> Unit) {
    val format = MediaFormatUtil.createMediaFormatFromFormat(f)
    format.setInteger(MediaFormat.KEY_ROTATION, 0)
    if (Build.VERSION.SDK_INT >= 31) format.setInteger(MediaFormat.KEY_ALLOW_FRAME_DROP, 0)
    // What comes before the edited beginning of a recording has times below zero, which some codecs don't expect.
    val zero = times[0] - 2 * LONGEST
    // Android 10 sometimes hands out pictures before they are complete, but not this way.
    ImageReader.newInstance(f.width, f.height, ImageFormat.YUV_420_888, 2).use { screen ->
        val codec = MediaCodec.createByCodecName(name)
        try {
            codec.configure(format, screen.surface, null, 0)
            codec.start()
            val info = MediaCodec.BufferInfo()
            var fed = false
            var seen = 0
            val watch = Watch()
            while (true) {
                alive()
                var moved = false
                if (!fed) {
                    val i = codec.dequeueInputBuffer(0)
                    if (i >= 0) {
                        val data = codec.getInputBuffer(i)!!
                        val time = fill(data)
                        fed = time == null
                        codec.queueInputBuffer(i, 0, if (fed) 0 else data.limit(), (time ?: zero) - zero, if (fed) MediaCodec.BUFFER_FLAG_END_OF_STREAM else 0)
                        moved = true
                    }
                }
                val o = codec.dequeueOutputBuffer(info, if (moved) 0 else 2000)
                if (o >= 0) {
                    moved = true
                    val over = info.flags and MediaCodec.BUFFER_FLAG_END_OF_STREAM != 0
                    val time = info.presentationTimeUs + zero
                    val wanted = !(over && info.size == 0) && time > times[seen] - SLACK
                    codec.releaseOutputBuffer(o, wanted)
                    if (wanted) {
                        check(time < times[seen] + SLACK) { "the decoder left out a picture" }
                        screen.next(alive).use(show)
                        if (++seen == times.size) return
                    }
                    check(!over) { "only $seen of ${times.size} pictures were decoded" }
                }
                if (moved) watch.moved() else watch.still()
            }
        } finally { codec.release() }
    }
}

private fun ImageReader.next(alive: () -> Unit): Image {
    val watch = Watch()
    while (true) { acquireNextImage()?.let { return it }; alive(); watch.still(); Thread.sleep(1) }
}

/** Notices when a codec has stopped without saying so. */
private class Watch {
    private var since = System.nanoTime()
    fun moved() { since = System.nanoTime() }
    fun still() { if (System.nanoTime() - since > Maker.patience) throw Stuck() }
}
private class Stuck : IllegalStateException("a codec stopped")

/** Copies a picture value by value, so its colours can't change. Beyond its edges the last ones are repeated. */
private fun copy(from: Image, to: Image, width: Int, height: Int) {
    val crop = from.cropRect
    for (n in 0..2) {
        val part = if (n == 0) 1 else 2
        val a = from.planes[n]
        val b = to.planes[n]
        val w = (crop.width() + part - 1) / part
        val h = (crop.height() + part - 1) / part
        val wide = (width + part - 1) / part
        val row = ByteArray((w - 1) * a.pixelStride + 1)
        val line = ByteArray((wide - 1) * b.pixelStride + 1)
        val source = a.buffer
        val target = b.buffer
        for (y in 0 until (height + part - 1) / part) {
            source.position((crop.top / part + min(y, h - 1)) * a.rowStride + crop.left / part * a.pixelStride)
            source.get(row)
            // The two colours often share their rows, taking turns.
            if (b.pixelStride > 1) { target.position(y * b.rowStride); target.get(line) }
            if (a.pixelStride == 1 && b.pixelStride == 1) System.arraycopy(row, 0, line, 0, min(w, wide))
            else for (i in 0 until min(w, wide)) line[i * b.pixelStride] = row[i * a.pixelStride]
            for (i in w until wide) line[i * b.pixelStride] = row[(w - 1) * a.pixelStride]
            target.position(y * b.rowStride)
            target.put(line)
        }
    }
}

/** Some thousand values from all over a picture. */
private fun glance(image: Image): ByteArray {
    val crop = image.cropRect
    val found = ByteArray(3 * 64 * 36)
    var i = 0
    for (n in 0..2) {
        val part = if (n == 0) 1 else 2
        val p = image.planes[n]
        val b = p.buffer
        for (y in 0 until 36) for (x in 0 until 64) {
            val down = (crop.top + (2 * y + 1) * crop.height() / 72) / part
            val across = (crop.left + (2 * x + 1) * crop.width() / 128) / part
            found[i++] = b.get(down * p.rowStride + across * p.pixelStride)
        }
    }
    return found
}

/**
 * Whether a picture is exactly one of those before it, though not the last. No camera takes the same picture twice, but Android
 * 10's virtual phone now and then hands over what was in a buffer before, once in some ten thousand pictures.
 */
internal fun again(before: List<ByteArray>, new: ByteArray) = before.size > 1 && !new.contentEquals(before.last()) && before.any { it.contentEquals(new) }

/** How little two pictures differ, in decibels. Beyond 40 nobody sees a difference. */
private fun likeness(a: ByteArray, b: ByteArray): Double {
    var sum = 0L
    for (i in a.indices) { val d = (a[i].toInt() and 0xff) - (b[i].toInt() and 0xff); sum += d * d }
    return 10 * log10(255.0 * 255.0 * a.size / max(1L, sum))
}
