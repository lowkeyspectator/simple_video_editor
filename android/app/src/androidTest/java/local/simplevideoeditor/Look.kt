package local.simplevideoeditor

import android.content.Context
import android.media.MediaCodec
import android.media.MediaCodecList
import android.media.MediaExtractor
import android.media.MediaFormat
import android.net.Uri
import androidx.annotation.OptIn
import androidx.core.net.toUri
import androidx.media3.common.util.UnstableApi
import androidx.media3.inspector.MediaExtractorCompat
import androidx.test.platform.app.InstrumentationRegistry
import java.io.File
import java.nio.ByteBuffer
import kotlin.math.abs

/** Decodes a file as a player would and reports what it finds: the number on each frame, and when tones begin. */
@OptIn(UnstableApi::class)
object Look {
    val app: Context get() = InstrumentationRegistry.getInstrumentation().targetContext

    /** A test video from the assets, as a file. */
    fun asset(name: String): File = File(app.cacheDir, name).also { f ->
        val assets = InstrumentationRegistry.getInstrumentation().context.assets
        if (f.length() != assets.openFd(name).use { it.length }) assets.open(name).use { i -> f.outputStream().use(i::copyTo) }
    }

    class Packet(val time: Long, val key: Boolean, val bytes: ByteArray)
    class Track(val format: MediaFormat, val packets: List<Packet>)
    class Frame(val time: Long, val number: Int) { override fun toString() = "$number@$time" }

    /** [system] reads with Android's own reader, which apps such as Photos use; otherwise with the player's. */
    fun track(uri: Uri, kind: String, system: Boolean = false): Track? {
        val list = ArrayList<Packet>()
        var buffer = ByteBuffer.allocateDirect(4 shl 20)
        fun take(time: Long, flags: Int, size: Int) {
            buffer.position(0); buffer.limit(size)
            list += Packet(time, flags and 1 != 0, ByteArray(size).also { buffer.get(it) })
            buffer.clear()
        }
        if (system) {
            val x = MediaExtractor()
            x.setDataSource(app, uri, null)
            val i = (0 until x.trackCount).firstOrNull { x.getTrackFormat(it).getString(MediaFormat.KEY_MIME)!!.startsWith(kind) } ?: return null
            x.selectTrack(i)
            val format = x.getTrackFormat(i)
            while (true) { val n = x.readSampleData(buffer, 0); if (n < 0) break; take(x.sampleTime, x.sampleFlags, n); x.advance() }
            x.release()
            return Track(format, list)
        }
        val x = MediaExtractorCompat(app)
        x.setDataSource(uri, 0)
        val i = (0 until x.trackCount).firstOrNull { x.getTrackFormat(it).getString(MediaFormat.KEY_MIME)!!.startsWith(kind) } ?: return null
        x.selectTrack(i)
        val format = x.getTrackFormat(i)
        while (x.sampleTrackIndex >= 0) { val n = x.readSampleData(buffer, 0); take(x.sampleTime, x.sampleFlags, n); if (!x.advance()) break }
        x.release()
        return Track(format, list)
    }

    private fun decode(t: Track, output: (MediaCodec, Int, MediaCodec.BufferInfo) -> Unit) {
        val format = MediaFormat(t.format)
        val type = format.getString(MediaFormat.KEY_MIME)!!
        // Android's own decoders are the same on every device, unlike the maker's.
        val codec = MediaCodec.createByCodecName(MediaCodecList(MediaCodecList.REGULAR_CODECS).codecInfos.first {
            !it.isEncoder && it.isSoftwareOnly && it.supportedTypes.any { t -> t.equals(type, true) }
        }.name)
        // The run-up is accounted for below, so the decoder must not cut it off as well.
        format.setInteger(MediaFormat.KEY_ENCODER_DELAY, 0)
        format.setInteger(MediaFormat.KEY_ENCODER_PADDING, 0)
        codec.configure(format, null, null, 0)
        codec.start()
        val info = MediaCodec.BufferInfo()
        var next = 0
        var idle = 0
        while (true) {
            if (next <= t.packets.size) {
                val i = codec.dequeueInputBuffer(2000)
                if (i >= 0) {
                    if (next == t.packets.size) codec.queueInputBuffer(i, 0, 0, 0, MediaCodec.BUFFER_FLAG_END_OF_STREAM)
                    else t.packets[next].let { p ->
                        codec.getInputBuffer(i)!!.put(p.bytes)
                        codec.queueInputBuffer(i, 0, p.bytes.size, p.time, 0)
                    }
                    next++
                }
            }
            val o = codec.dequeueOutputBuffer(info, 2000)
            if (o >= 0) {
                idle = 0
                if (info.size > 0) output(codec, o, info)
                codec.releaseOutputBuffer(o, false)
                if (info.flags and MediaCodec.BUFFER_FLAG_END_OF_STREAM != 0) break
            } else if (next > t.packets.size && ++idle > 1500) error("The decoder stopped")
        }
        codec.release()
    }

    /** Every frame that would be shown, in the order the decoder gives them. */
    fun frames(uri: Uri, system: Boolean = false): List<Frame> {
        val t = track(uri, "video/", system)!!
        val turn = if (t.format.containsKey(MediaFormat.KEY_ROTATION)) t.format.getInteger(MediaFormat.KEY_ROTATION) else 0
        val found = ArrayList<Frame>()
        decode(t) { codec, i, info ->
            val image = codec.getOutputImage(i)!!
            val crop = image.cropRect
            val y = image.planes[0]
            val w = crop.width(); val h = crop.height()
            fun light(px: Int, py: Int) = y.buffer.get((py + crop.top) * y.rowStride + (px + crop.left) * y.pixelStride).toInt() and 0xff
            var number = 0
            for (bit in 0 until 16) {
                val across = (bit + 0.5) / 16; val down = 0.12
                val v = when (turn) {
                    90 -> light((down * w).toInt(), ((1 - across) * h).toInt())
                    180 -> light(((1 - across) * w).toInt(), ((1 - down) * h).toInt())
                    270 -> light(((1 - down) * w).toInt(), (across * h).toInt())
                    else -> light((across * w).toInt(), (down * h).toInt())
                }
                number = number shl 1 or (if (v > 126) 1 else 0)
            }
            image.close()
            found += Frame(info.presentationTimeUs, number)
        }
        return found.filter { it.time > -SLACK }
    }

    /** When each tone begins, in seconds on the same clock as the frames. */
    fun tones(uri: Uri): List<Double> {
        val t = track(uri, "audio/")!!
        val delay = if (t.format.containsKey(MediaFormat.KEY_ENCODER_DELAY)) t.format.getInteger(MediaFormat.KEY_ENCODER_DELAY) else 0
        val begin = t.packets[0].time.seconds - delay.toDouble() / t.format.getInteger(MediaFormat.KEY_SAMPLE_RATE)
        return onsets(t).map { it + begin }
    }

    /** When each tone begins, counted from the first packet. */
    fun onsets(t: Track): List<Double> {
        var rate = t.format.getInteger(MediaFormat.KEY_SAMPLE_RATE)
        var channels = t.format.getInteger(MediaFormat.KEY_CHANNEL_COUNT)
        val pcm = ArrayList<ShortArray>()
        decode(t) { codec, i, info ->
            codec.outputFormat.let { rate = it.getInteger(MediaFormat.KEY_SAMPLE_RATE); channels = it.getInteger(MediaFormat.KEY_CHANNEL_COUNT) }
            val b = codec.getOutputBuffer(i)!!.asShortBuffer()
            pcm += ShortArray(info.size / 2).also { b.get(it) }
        }
        val found = ArrayList<Double>()
        var quietSince = Int.MIN_VALUE / 2
        var n = 0
        for (part in pcm) for (j in part.indices step channels) {
            if (abs(part[j].toInt()) > 9000) {
                if (n - quietSince > rate / 10) found += n.toDouble() / rate
                quietSince = n
            }
            n++
        }
        return found
    }

    /** The highest sample in every [step] seconds. */
    fun loudest(uri: Uri, step: Double): List<Double> {
        val t = track(uri, "audio/")!!
        val rate = t.format.getInteger(MediaFormat.KEY_SAMPLE_RATE)
        val delay = if (t.format.containsKey(MediaFormat.KEY_ENCODER_DELAY)) t.format.getInteger(MediaFormat.KEY_ENCODER_DELAY) else 0
        val top = HashMap<Int, Int>()
        var n = -delay
        decode(t) { codec, i, info ->
            val channels = codec.outputFormat.getInteger(MediaFormat.KEY_CHANNEL_COUNT)
            val b = codec.getOutputBuffer(i)!!.asShortBuffer()
            repeat(info.size / 2 / channels) {
                repeat(channels) { val v = abs(b.get().toInt()); if (n >= 0) top.merge((n / (rate * step)).toInt(), v, ::maxOf) }
                n++
            }
        }
        return top.toSortedMap().values.map { it.toDouble() }
    }

    /** Where the file tells players to begin showing a track ("vide" or "soun"), in the track's own units. */
    fun edits(uri: Uri, kind: String): List<Long> {
        val b = ByteBuffer.wrap(app.contentResolver.openInputStream(uri)!!.use { it.readBytes() })
        class Box(val type: String, val from: Int, val to: Int) {
            val boxes get() = buildList {
                var i = from
                while (i + 8 <= to) {
                    val size = b.getInt(i).toLong() and 0xffffffff
                    val long = size == 1L
                    val end = if (long) i + b.getLong(i + 8) else if (size == 0L) to.toLong() else i + size
                    add(Box(String(b.array(), i + 4, 4), i + if (long) 16 else 8, end.toInt()))
                    i = end.toInt()
                }
            }
            fun find(type: String) = boxes.firstOrNull { it.type == type }
        }
        val track = Box("", 0, b.limit()).find("moov")!!.boxes.first { t ->
            t.type == "trak" && String(b.array(), t.find("mdia")!!.find("hdlr")!!.from + 8, 4) == kind
        }
        val list = track.find("edts")?.find("elst") ?: return emptyList()
        val long = b.get(list.from).toInt() == 1
        return List(b.getInt(list.from + 4)) { val i = list.from + 8 + it * if (long) 20 else 12; if (long) b.getLong(i + 8) else b.getInt(i + 4).toLong() }
    }

    fun length(uri: Uri, kind: String) = track(uri, kind)!!.format.getLong(MediaFormat.KEY_DURATION).seconds
    fun uri(name: String) = asset(name).toUri()
}
