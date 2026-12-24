package local.simplevideoeditor

import android.content.Context
import android.graphics.ImageFormat
import android.media.Image
import android.media.ImageReader
import android.media.MediaCodec
import android.media.MediaCodecList
import android.media.MediaExtractor
import android.media.MediaFormat
import android.net.Uri
import android.os.Build
import android.os.ParcelFileDescriptor
import android.view.Surface
import androidx.annotation.OptIn
import androidx.core.net.toUri
import androidx.media3.common.C
import androidx.media3.common.util.UnstableApi
import androidx.media3.inspector.MediaExtractorCompat
import androidx.media3.muxer.BufferInfo
import androidx.media3.muxer.Mp4Muxer
import androidx.media3.muxer.SeekableMuxerOutput
import androidx.test.platform.app.InstrumentationRegistry
import java.io.Closeable
import java.io.File
import java.io.FileDescriptor
import java.io.FileOutputStream
import java.io.RandomAccessFile
import java.nio.ByteBuffer
import java.nio.ByteOrder
import kotlin.math.abs
import kotlin.math.pow
import kotlin.math.roundToInt
import kotlin.math.sqrt
import org.junit.Assert.assertEquals

/** Decodes a file as a player would and reports what it finds: the number on each frame, and when tones begin. */
@OptIn(UnstableApi::class)
object Look {
    val app: Context get() = InstrumentationRegistry.getInstrumentation().targetContext

    /** Does something that only a computer may, and gives what it says. There is no way to write a space within a word. */
    fun shell(command: String): String =
        ParcelFileDescriptor.AutoCloseInputStream(InstrumentationRegistry.getInstrumentation().uiAutomation.executeShellCommand(command)).bufferedReader().use { it.readText() }

    /** A test video from the assets, as a file. */
    fun asset(name: String): File = File(app.cacheDir, name).also { f ->
        val assets = InstrumentationRegistry.getInstrumentation().context.assets
        if (f.length() != assets.openFd(name).use { it.length }) assets.open(name).use { i -> f.outputStream().use(i::copyTo) }
    }

    /** Opens a file as the phone's gallery does: for writing and reading, and empty. */
    inline fun <T> write(file: File, make: (FileDescriptor) -> T): T = RandomAccessFile(file, "rw").use { it.setLength(0); make(it.fd) }

    class Packet(val time: Long, val key: Boolean, val bytes: ByteArray)
    class Track(val format: MediaFormat, val packets: List<Packet>)
    data class Frame(val time: Long, val number: Int) { override fun toString() = "$number@$time" }
    /** How light a picture is, from 0 to 255, in 32 x 18 places. */
    class Light(val time: Long, val at: IntArray) {
        val mean get() = at.average()
        /** The columns in this part of the width, from 0 to 1. */
        fun mean(from: Double, to: Double) = at.filterIndexed { i, _ -> (i % 32 + 0.5) / 32 in from..to }.average()
        fun off(other: List<Double>) = at.indices.map { abs(at[it] - other[it]) }.average()
        fun off(other: Light) = off(other.at.map { it.toDouble() })
    }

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

    private fun decoder(t: Track, screen: Surface? = null): MediaCodec {
        val format = MediaFormat(t.format)
        val type = format.getString(MediaFormat.KEY_MIME)!!
        // Android's own decoders are the same on every device, unlike the maker's.
        val codec = MediaCodec.createByCodecName(MediaCodecList(MediaCodecList.REGULAR_CODECS).codecInfos.first {
            !it.isEncoder && it.isSoftwareOnly && it.supportedTypes.any { t -> t.equals(type, true) }
        }.name)
        // The run-up is accounted for below, so the decoder must not cut it off as well.
        format.setInteger(MediaFormat.KEY_ENCODER_DELAY, 0)
        format.setInteger(MediaFormat.KEY_ENCODER_PADDING, 0)
        codec.configure(format, screen, null, 0)
        codec.start()
        return codec
    }

    /** Feeds [packets] to the decoder. [output] gives back every buffer it gets, and says whether to go on. */
    private fun run(codec: MediaCodec, packets: List<Packet>, output: (Int, MediaCodec.BufferInfo) -> Boolean) {
        val info = MediaCodec.BufferInfo()
        var next = 0
        var idle = 0
        while (true) {
            if (next <= packets.size) {
                val i = codec.dequeueInputBuffer(2000)
                if (i >= 0) {
                    if (next == packets.size) codec.queueInputBuffer(i, 0, 0, 0, MediaCodec.BUFFER_FLAG_END_OF_STREAM)
                    else packets[next].let { p ->
                        codec.getInputBuffer(i)!!.put(p.bytes)
                        codec.queueInputBuffer(i, 0, p.bytes.size, p.time, 0)
                    }
                    next++
                }
            }
            val o = codec.dequeueOutputBuffer(info, 2000)
            if (o >= 0) {
                idle = 0
                if (!output(o, info) || info.flags and MediaCodec.BUFFER_FLAG_END_OF_STREAM != 0) return
            } else if (next > packets.size && ++idle > 1500) error("The decoder stopped")
        }
    }

    /**
     * Shows a file's pictures one by one, the way a player does. Android 10's emulator sometimes hands out decoded
     * pictures before they are filled in, but never to a screen.
     */
    private class Viewer(private val t: Track) : Closeable {
        private val turn = if (t.format.containsKey(MediaFormat.KEY_ROTATION)) t.format.getInteger(MediaFormat.KEY_ROTATION) else 0
        private val reader = ImageReader.newInstance(t.format.getInteger(MediaFormat.KEY_WIDTH), t.format.getInteger(MediaFormat.KEY_HEIGHT), ImageFormat.YUV_420_888, 3)
        private val codec = decoder(t, reader.surface)
        private var used = false

        fun show(packets: List<Packet>, seen: (Frame) -> Boolean) = look(packets) { time, image -> seen(Frame(time, number(image))) }

        fun look(packets: List<Packet>, seen: (Long, Image) -> Boolean) {
            if (used) codec.flush()
            used = true
            run(codec, packets) { i, info ->
                val nothing = info.size == 0 && info.flags and MediaCodec.BUFFER_FLAG_END_OF_STREAM != 0
                codec.releaseOutputBuffer(i, !nothing)
                nothing || next().use { seen(info.presentationTimeUs, it) }
            }
        }

        fun light(image: Image): IntArray {
            val crop = image.cropRect
            val y = image.planes[0]
            val sum = IntArray(32 * 18)
            val n = IntArray(32 * 18)
            for (py in 0 until crop.height() step 2) for (px in 0 until crop.width() step 2) {
                val i = py * 18 / crop.height() * 32 + px * 32 / crop.width()
                sum[i] += y.buffer.get((py + crop.top) * y.rowStride + (px + crop.left) * y.pixelStride).toInt() and 0xff
                n[i]++
            }
            return IntArray(sum.size) { ((sum[it].toDouble() / n[it] - 16) * 255 / 219).roundToInt().coerceIn(0, 255) }
        }

        private fun next(): Image {
            repeat(2000) { reader.acquireNextImage()?.let { return it }; Thread.sleep(1) }
            error("A picture went missing")
        }

        private fun number(image: Image): Int {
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
            return number
        }

        override fun close() { codec.release(); reader.close() }
    }

    /** Every frame that would be shown, in the order the decoder gives them. */
    fun frames(uri: Uri, system: Boolean = false): List<Frame> {
        val t = track(uri, "video/", system)!!
        return sure {
            val found = ArrayList<Frame>()
            Viewer(t).use { it.show(t.packets) { f -> found.add(f) } }
            found.filter { it.time > -SLACK }
        }
    }

    /**
     * Android 10's virtual phone now and then hands over an old picture in place of a new one, also from untouched
     * recordings. So there it looks until it has seen the same twice.
     */
    private fun <T> sure(look: () -> List<T>): List<T> {
        var seen = look()
        if (Build.VERSION.SDK_INT == 29) repeat(5) { val again = look(); if (again == seen) return seen; seen = again }
        return seen
    }

    /**
     * Jumps to each of the [times] in turn with one decoder, as a player does, and gives the number of the frame it finds
     * there, or -1. On Android 10 a frame counts once it was seen twice. Its own H.264 decoder starts over when a clip from
     * another camera begins. It works ahead, and if a jump empties it just then, it shows nothing up to the next key
     * picture, also where both are untouched copies. So there that only counts if it is always so.
     */
    fun jumps(uri: Uri, times: List<Double>): List<Int> {
        val t = track(uri, "video/")!!
        fun look() = Viewer(t).use { viewer ->
            times.map { time ->
                val wanted = t.packets.filter { it.time <= time.micros + SLACK }.maxOf { it.time }
                val from = t.packets.indexOfLast { it.key && it.time <= wanted }
                var number = -1
                viewer.show(t.packets.drop(from)) { f -> if (f.time == wanted) number = f.number; f.time < wanted }
                number
            }
        }
        if (Build.VERSION.SDK_INT != 29) return look()
        val cameras = if (t.format.getString(MediaFormat.KEY_MIME) != "video/avc") 1
            else t.packets.filter { it.key }.flatMap { p -> settings(p.bytes, hevc = false).filter { kind(it[0], hevc = false) == 7 }.map { it.asList() } }.distinct().size
        val looks = ArrayList<List<Int>>()
        fun seen(i: Int) = looks.map { it[i] }.filter { it >= 0 || cameras < 2 }.groupingBy { it }.eachCount().entries.firstOrNull { it.value > 1 }?.key
        do looks += look() while (looks.size < 12 && times.indices.any { seen(it) == null })
        val lost = times.indices.associateWith { i -> looks.count { it[i] < 0 } }.filterValues { it > 0 }
        if (lost.isNotEmpty()) println("REEL ${uri.lastPathSegment}: ${looks.size} times ${times.size} jumps, nothing after " + lost.entries.joinToString { (i, n) -> "$n to ${times[i]} from ${times.getOrNull(i - 1)}" })
        return times.indices.map { seen(it) ?: looks.last()[it] }
    }

    /** The units of a packet or of what a file says about its picture, without the marks between them. */
    fun units(bytes: ByteArray): List<ByteArray> {
        val at = units(ByteBuffer.wrap(bytes)).toList()
        return at.mapIndexed { i, from -> bytes.copyOfRange(from, if (i + 1 < at.size) at[i + 1] - 3 else bytes.size).dropLastWhile { it == 0.toByte() }.toByteArray() }
    }

    fun settings(bytes: ByteArray, hevc: Boolean) = units(bytes).filter { kind(it[0], hevc) in if (hevc) 32..34 else 7..8 }

    /**
     * What a packet holds besides what a decoder has to know about its recording. In HEVC every slice says by which number
     * to find that, right at its beginning, and key pictures can be marked as the first after a cut. Neither counts here.
     */
    fun essence(bytes: ByteArray, hevc: Boolean): List<Any> = units(bytes).filter { kind(it[0], hevc) !in if (hevc) 32..34 else 7..8 }.map { unit ->
        val kind = kind(unit[0], hevc)
        if (!hevc || kind >= 32) return@map unit.asList()
        // The first bytes without the threes that keep zeros apart, as many as the number takes and a few more.
        val bits = StringBuilder()
        var at = 2
        var zeros = 0
        fun next() {
            var b = unit[at++].toInt() and 0xff
            if (zeros == 2 && b == 3) { zeros = 0; b = unit[at++].toInt() and 0xff }
            zeros = if (b == 0) zeros + 1 else 0
            bits.append((b or 256).toString(2).substring(1))
        }
        repeat(3) { next() }
        val flags = if (kind in 16..23) 2 else 1
        val size = 2 * (bits.indexOf("1", flags) - flags) + 1
        while (bits.length < 32 + size) next()
        listOf(if (kind == 21) 18 else kind, bits.removeRange(flags, flags + size).toString(), unit.drop(at))
    }

    /** The pictures that are on screen at these [times]. */
    fun light(uri: Uri, vararg times: Double): List<Light> {
        val t = track(uri, "video/")!!
        val shown = t.packets.map { it.time }.sorted()
        val wanted = times.map { time -> shown.last { it <= time.micros + SLACK } }
        val found = sure {
            val all = HashMap<Long, List<Int>>()
            Viewer(t).use { viewer -> viewer.look(t.packets) { time, image -> if (time in wanted) all[time] = viewer.light(image).toList(); true } }
            wanted.map { all.getValue(it) }
        }
        return wanted.mapIndexed { i, time -> Light(time, found[i].toIntArray()) }
    }

    /** When each tone begins, in seconds on the same clock as the frames. */
    fun tones(uri: Uri): List<Double> {
        val t = track(uri, "audio/")!!
        val delay = if (t.format.containsKey(MediaFormat.KEY_ENCODER_DELAY)) t.format.getInteger(MediaFormat.KEY_ENCODER_DELAY) else 0
        val begin = t.packets[0].time.seconds - delay.toDouble() / t.format.getInteger(MediaFormat.KEY_SAMPLE_RATE)
        return onsets(t).map { it + begin }
    }

    private fun hear(t: Track, output: (MediaCodec, Int, MediaCodec.BufferInfo) -> Unit) {
        val codec = decoder(t)
        run(codec, t.packets) { i, info ->
            if (info.size > 0) output(codec, i, info)
            codec.releaseOutputBuffer(i, false)
            true
        }
        codec.release()
    }

    /** When each tone begins, counted from the first packet. */
    fun onsets(t: Track): List<Double> {
        var rate = t.format.getInteger(MediaFormat.KEY_SAMPLE_RATE)
        var channels = t.format.getInteger(MediaFormat.KEY_CHANNEL_COUNT)
        val pcm = ArrayList<ShortArray>()
        hear(t) { codec, i, info ->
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

    /** A file with sound that isn't packed. */
    fun wav(name: String, rate: Int, samples: ShortArray, channels: Int = 1) = File(Look.app.cacheDir, name).also { f ->
        val size = samples.size * 2
        f.writeBytes(ByteBuffer.allocate(44 + size).order(ByteOrder.LITTLE_ENDIAN).apply {
            put("RIFF".toByteArray()); putInt(36 + size); put("WAVEfmt ".toByteArray()); putInt(16)
            putShort(1); putShort(channels.toShort()); putInt(rate); putInt(rate * channels * 2); putShort((channels * 2).toShort()); putShort(16)
            put("data".toByteArray()); putInt(size); samples.forEach { putShort(it) }
        }.array())
    }

    /** The sound of a file from the same moment on as its picture, one channel of it. */
    class Heard(val rate: Int, private val samples: ShortArray) {
        val seconds get() = samples.size.toDouble() / rate
        /** How high the sound's curve is at a sample, from -1 to 1. */
        fun at(n: Int) = samples.getOrElse(n) { 0 } / 32768.0
        /** As loud as it is on average, where 1 is as loud as can be. */
        fun loudness(from: Double, to: Double): Double {
            val part = samples.copyOfRange((from * rate).toInt(), (to * rate).toInt())
            return sqrt(part.sumOf { (it / 32768.0).pow(2) } / part.size)
        }
    }

    fun hear(uri: Uri): Heard {
        val t = track(uri, "audio/")!!
        val rate = t.format.getInteger(MediaFormat.KEY_SAMPLE_RATE)
        val delay = if (t.format.containsKey(MediaFormat.KEY_ENCODER_DELAY)) t.format.getInteger(MediaFormat.KEY_ENCODER_DELAY) else 0
        val all = ArrayList<ShortArray>()
        hear(t) { codec, i, info ->
            val channels = codec.outputFormat.getInteger(MediaFormat.KEY_CHANNEL_COUNT)
            val b = codec.getOutputBuffer(i)!!.asShortBuffer()
            all += ShortArray(info.size / 2 / channels) { b.get(it * channels) }
        }
        val samples = ShortArray(all.sumOf { it.size })
        var n = 0
        for (part in all) { part.copyInto(samples, n); n += part.size }
        return Heard(rate, samples.copyOfRange(delay, samples.size))
    }

    /** The highest sample in every [step] seconds. */
    fun loudest(uri: Uri, step: Double): List<Double> {
        val t = track(uri, "audio/")!!
        val rate = t.format.getInteger(MediaFormat.KEY_SAMPLE_RATE)
        val delay = if (t.format.containsKey(MediaFormat.KEY_ENCODER_DELAY)) t.format.getInteger(MediaFormat.KEY_ENCODER_DELAY) else 0
        val top = HashMap<Int, Int>()
        var n = -delay
        hear(t) { codec, i, info ->
            val channels = codec.outputFormat.getInteger(MediaFormat.KEY_CHANNEL_COUNT)
            val b = codec.getOutputBuffer(i)!!.asShortBuffer()
            repeat(info.size / 2 / channels) {
                repeat(channels) { val v = abs(b.get().toInt()); if (n >= 0) top.merge((n / (rate * step)).toInt(), v, ::maxOf) }
                n++
            }
        }
        return top.toSortedMap().values.map { it.toDouble() }
    }

    /** What is inside a box of a track ("vide" or "soun"). */
    private fun box(uri: Uri, kind: String, vararg path: String): ByteBuffer? {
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
        val found = path.fold(track as Box?) { box, type -> box?.find(type) } ?: return null
        return ByteBuffer.wrap(b.array(), found.from, found.to - found.from).slice()
    }

    /** Where the file tells players to begin showing a track, in the track's own units. */
    fun edits(uri: Uri, kind: String): List<Long> {
        val list = box(uri, kind, "edts", "elst") ?: return emptyList()
        val long = list.get(0).toInt() == 1
        return List(list.getInt(4)) { val i = 8 + it * if (long) 20 else 12; if (long) list.getLong(i + 8) else list.getInt(i + 4).toLong() }
    }

    /** Whether the file says that sound needs the packet before it, without which Apple's players begin it 44 ms early. */
    fun rolls(uri: Uri) = listOf("sgpd", "sbgp").all { box(uri, "soun", "mdia", "minf", "stbl", it) != null } && edits(uri, "soun").size == 1

    /** Which pictures of an HEVC file its header calls key pictures, from 1, and of what kind. */
    fun keys(uri: Uri): List<Pair<Int, Int>> {
        fun table(name: String) = box(uri, "vide", "mdia", "minf", "stbl", name)!!
        val about = table("sgpd")
        val kinds = List(about.getInt(12)) { about.get(16 + it).toInt() }
        val groups = table("sbgp")
        val all = List(groups.getInt(8)) { groups.getInt(12 + 8 * it) to groups.getInt(16 + 8 * it) }.flatMap { (n, group) -> List(n) { group } }
        val places = table("stss").let { b -> List(b.getInt(4)) { b.getInt(8 + 4 * it) } }
        assertEquals(places, all.indices.filter { all[it] != 0 }.map { it + 1 })
        return places.map { it to kinds[all[it - 1] - 1] }
    }

    /** How many kinds of packets the file says a track has. Players only cope with one. */
    fun descriptions(uri: Uri, kind: String) = box(uri, kind, "mdia", "minf", "stbl", "stsd")!!.getInt(4)

    /** A copy of a test video with other times, without some of its marks for key pictures, or with [more] than it should have. */
    fun changed(name: String, new: String, time: (video: Boolean, Long) -> Long = { _, t -> t }, more: (Long) -> Boolean = { false }, key: (Long) -> Boolean = { true }): Uri {
        val file = File(app.cacheDir, new)
        write(file) { out ->
            val muxer = Mp4Muxer.Builder(SeekableMuxerOutput.of(FileOutputStream(out))).build()
            Source(app, uri(name)).use { s ->
                val tracks = mapOf(s.video to muxer.addTrack(s.picture), s.audio to s.sound?.let { muxer.addTrack(it) })
                val x = s.extractor
                while (x.sampleTrackIndex >= 0) {
                    val data = ByteBuffer.allocateDirect(x.sampleSize.toInt())
                    x.readSampleData(data, 0)
                    val video = x.sampleTrackIndex == s.video
                    val flags = if (video && more(x.sampleTime)) C.BUFFER_FLAG_KEY_FRAME else if (video && !key(x.sampleTime)) 0 else x.sampleFlags and C.BUFFER_FLAG_KEY_FRAME
                    muxer.writeSampleData(tracks[x.sampleTrackIndex]!!, data, BufferInfo(time(video, x.sampleTime), data.remaining(), flags))
                    if (!x.advance()) break
                }
            }
            muxer.close()
        }
        return file.toUri()
    }

    fun length(uri: Uri, kind: String) = track(uri, kind)!!.format.getLong(MediaFormat.KEY_DURATION).seconds
    fun uri(name: String) = asset(name).toUri()
}
