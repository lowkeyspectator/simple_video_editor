package local.simplevideoeditor

import android.content.Context
import android.net.Uri
import android.util.Base64
import androidx.annotation.OptIn
import androidx.media3.common.C
import androidx.media3.common.ColorInfo
import androidx.media3.common.Format
import androidx.media3.common.MimeTypes
import androidx.media3.common.util.UnstableApi
import androidx.media3.container.Mp4OrientationData
import androidx.media3.container.NalUnitUtil
import androidx.media3.inspector.MediaExtractorCompat
import androidx.media3.muxer.BufferInfo
import androidx.media3.muxer.Mp4Muxer
import androidx.media3.muxer.SeekableMuxerOutput
import java.io.ByteArrayOutputStream
import java.io.Closeable
import java.io.File
import java.io.FileDescriptor
import java.io.FileOutputStream
import java.nio.ByteBuffer
import kotlin.math.abs
import kotlin.math.max
import kotlin.math.min
import kotlin.math.roundToLong

/** A stretch of a file, in that file's own time. */
data class Piece(val uri: Uri, val start: Double, val end: Double, val title: String)

/**
 * Joins stretches of video by copying their packets, so picture and sound stay exactly as recorded.
 *
 * A picture can only be cut in where a whole frame is stored (a key frame), which may be a little before the
 * chosen start. A file can ask players to hide that run-up, but some ignore it and Windows shows broken pictures,
 * so clips begin early by the amounts in [Check.early] instead, and the person is told before exporting.
 *
 * Clips from different recordings can be joined too, as long as one decoder can draw them all: see [Settings].
 */
@OptIn(UnstableApi::class)
class Splice(private val context: Context, private val alive: () -> Unit = {}) : Closeable {
    enum class Problem { SHAPE, PICTURE, SOUND, FORMAT }
    class Check(val problem: Problem?, val title: String = "", val early: List<Double> = emptyList(), val bytes: Long = 0)
    class Copy(val offset: Double, val duration: Double)

    private val open = object : LinkedHashMap<Uri, Source>(8, 0.75f, true) {
        override fun removeEldestEntry(eldest: Map.Entry<Uri, Source>) = (size > 4).also { if (it) eldest.value.close() }
    }
    private fun source(uri: Uri) = open[uri] ?: Source(context, uri).also { open[uri] = it }
    override fun close() { open.values.forEach(Source::close); open.clear() }

    /** Whether these can be joined untouched, and how early each clip would begin. */
    fun check(all: List<Piece>): Check {
        val pieces = merged(all)
        val first = source(pieces[0].uri)
        val picture = first.picture
        // The clip whose sound the others have to match; one without any is filled with silence.
        val sound = pieces.firstNotNullOfOrNull { source(it.uri).sound }
        var bytes = 0.0
        val early = pieces.mapIndexed { i, p ->
            val s = source(p.uri)
            val f = s.picture
            fun no(why: Problem) = Check(why, p.title)
            if (f.width != picture.width || f.height != picture.height || f.rotationDegrees != picture.rotationDegrees ||
                abs(f.pixelWidthHeightRatio - picture.pixelWidthHeightRatio) > 0.001) return no(Problem.SHAPE)
            if (f.sampleMimeType != picture.sampleMimeType || "vide" in s.mixed || !alike(f, picture)) return no(Problem.PICTURE)
            if (f.sampleMimeType !in Mp4Muxer.SUPPORTED_VIDEO_SAMPLE_MIME_TYPES) return no(Problem.FORMAT)
            if (sound != null) {
                val a = s.sound
                if (sound.sampleMimeType !in Mp4Muxer.SUPPORTED_AUDIO_SAMPLE_MIME_TYPES) return no(Problem.FORMAT)
                if (silence(sound) == null && (a == null || p.end.micros > s.soundEnd + LATE)) return no(Problem.SOUND)
                if (a != null && ("soun" in s.mixed || !sameSound(a, sound))) return no(Problem.SOUND)
            }
            val key = keyFrame(s, p.start.micros, clean = i > 0) ?: return no(Problem.PICTURE)
            bytes += (Media.size(context, p.uri) ?: 0) * ((p.end.micros - key).seconds / max(0.1, s.duration))
            max(0.0, (p.start.micros - key).seconds)
        }
        return Check(null, early = early, bytes = bytes.toLong())
    }

    /** Joins [all] into [file]. Returns how long the picture lasts and where each piece begins. */
    fun join(all: List<Piece>, file: FileDescriptor, progress: (Double) -> Unit = {}): Pair<Double, List<Double>> {
        val pieces = merged(all)
        val pictures = pieces.map { source(it.uri).picture }
        val sound = pieces.firstNotNullOfOrNull { source(it.uri).sound }
        val total = max(0.1, pieces.sumOf { it.end - it.start })
        val starts = ArrayList<Double>()
        val length = Writer(pictures, sound, FileOutputStream(file)).use { w ->
            for (p in pieces) {
                starts += w.at.seconds
                w.add(source(p.uri), p) { progress(min(1.0, it / total)) }
            }
            w.finish()
            w.at.seconds
        }
        Header.complete(file)
        return length to starts
    }

    /** Copies one stretch into its own file, from the key frame before it. */
    fun copy(piece: Piece, file: File): Copy {
        val s = source(piece.uri)
        val key = keyFrame(s, piece.start.micros) ?: throw Trouble(context.getString(R.string.no_video))
        Writer(listOf(s.picture), s.sound, FileOutputStream(file)).use { w ->
            w.add(s, piece) {}
            w.finish()
            return Copy(key.seconds, w.at.seconds)
        }
    }

    /** Clips that simply carry on where the last one stopped are one stretch, so nothing is repeated between them. */
    private fun merged(all: List<Piece>) = all.fold(ArrayList<Piece>()) { list, p ->
        val last = list.lastOrNull()
        if (last != null && last.uri == p.uri && abs(last.end - p.start) < 0.002) list[list.size - 1] = last.copy(end = p.end)
        else list += p
        list
    }

    /**
     * Goes to the key frame a stretch has to begin with. Null when the file can't be entered there: H.264 allows
     * key frames that still lean on earlier ones, which are only safe at the very beginning.
     */
    private fun keyFrame(s: Source, start: Long, clean: Boolean = false): Long? {
        val x = s.extractor
        x.seekTo(start + SLACK, MediaExtractorCompat.SEEK_TO_PREVIOUS_SYNC)
        while (x.sampleTrackIndex >= 0 && x.sampleTrackIndex != s.video) if (!x.advance()) return null
        if (x.sampleTrackIndex < 0) return null
        if (clean && s.picture.sampleMimeType == MimeTypes.VIDEO_H264) {
            val data = ByteBuffer.allocate(x.sampleSize.toInt())
            x.readSampleData(data, 0)
            if (units(data).none { kind(data.get(it), hevc = false) == 5 }) return null
        }
        return x.sampleTime
    }

    private class Packet(val data: ByteBuffer, val time: Long, val flags: Int)

    private inner class Writer(pictures: List<Format>, private val sound: Format?, out: FileOutputStream) : Closeable {
        /** Whether key pictures have to bring their recording's settings along, because the header can't hold them all. */
        private val bring = pictures.mapNotNull(::settings).let { all -> all.any { !it.fits || !it.lead.contentEquals(all[0].lead) } }
        private val needs = if (bring) Needs(pictures) else null
        private val picture = needs?.header ?: pictures[0]
        private val muxer = Mp4Muxer.Builder(SeekableMuxerOutput.of(out)).build()
        private val video = muxer.addTrack(picture)
        private val audio = sound?.let { muxer.addTrack(it) }
        private val quiet = sound?.let(::silence)
        private val hevc = picture.sampleMimeType == MimeTypes.VIDEO_H265 || picture.sampleMimeType == MimeTypes.VIDEO_DOLBY_VISION
        private val pool = ArrayDeque<ByteBuffer>()
        private var closed = false
        /** Where the next piece begins in the finished picture. */
        var at = 0L
            private set
        /** Where the next sound packet goes. Packets can't be cut, so this may differ from [at] by half a packet. */
        private var soundAt: Double? = null
        private var packetLength = sound?.let { 1024.0 * C.MICROS_PER_SECOND / max(1, it.sampleRate) } ?: 0.0

        init { muxer.addMetadataEntry(Mp4OrientationData(picture.rotationDegrees)) }

        fun add(s: Source, p: Piece, progress: (Double) -> Unit) {
            val origin = keyFrame(s, p.start.micros) ?: throw Trouble(context.getString(R.string.no_video))     // lands on [at]
            val x = s.extractor
            x.seekTo(p.start.micros + SLACK, MediaExtractorCompat.SEEK_TO_PREVIOUS_SYNC)
            val lead = needs?.lead(s.picture)

            var limit = p.end.micros - SLACK
            var top = Long.MIN_VALUE            // the latest frame written
            var second = Long.MIN_VALUE
            var opened = false
            var pictureDone = false
            var soundDone = s.audio < 0 || origin >= s.soundEnd
            val held = ArrayList<Packet>()      // frames that may turn out to lie after the end
            val waiting = ArrayDeque<Packet>()  // sound read before the end of the picture was known
            val track = if (s.audio >= 0) SoundTrack(s, origin) else null
            var last = at.seconds

            fun put(packet: Packet) {
                write(video, packet.data, at + packet.time - origin, packet.flags)
                if (packet.time > top) { second = top; top = packet.time } else if (packet.time > second) second = packet.time
                recycle(packet)
            }

            while (!(pictureDone && soundDone)) {
                val index = x.sampleTrackIndex
                if (index < 0) break
                val time = x.sampleTime
                if (index == s.video && !pictureDone) {
                    if (!opened && x.sampleFlags and C.BUFFER_FLAG_KEY_FRAME == 0) { if (!x.advance()) break; continue }
                    if (time >= origin) {       // earlier ones lean on footage that isn't here
                        val packet = read(x, time, lead)
                        if (!opened) {
                            opened = true
                            if (hevc && at > 0) freshStart(packet.data)
                        }
                        if (time < limit) {
                            // Whatever came before it in the file may be needed to draw it, and then
                            // everything up to those frames belongs too, or there would be a hole.
                            held.forEach { limit = max(limit, it.time); put(it) }
                            held.clear()
                            put(packet)
                        } else {
                            held += packet
                            if (held.size >= REORDER) pictureDone = true
                        }
                        val now = at.seconds + (min(time, limit) - origin).seconds
                        if (now > last + 0.1) { last = now; progress(now) }
                    }
                } else if (index == s.audio && !soundDone) {
                    val real = time - s.soundDelay
                    // Without this the search for more sound would go on to the end of the file.
                    if (real + packetLength * 1.25 >= s.soundEnd) soundDone = true
                    else if (real > limit + LATE) soundDone = pictureDone
                    waiting += read(x, real)
                    // Nothing after the chosen end is written until the true end of the picture is known.
                    while (waiting.isNotEmpty() && waiting.first().time < p.end.micros - LATE) track!!.put(waiting.removeFirst())
                }
                if (!x.advance()) break
            }
            if (top == Long.MIN_VALUE) throw Trouble(context.getString(R.string.no_video))

            // The last frame stays until the next one would have come, or until the chosen end.
            val frame = if (second > Long.MIN_VALUE) top - second else (C.MICROS_PER_SECOND / max(1f, s.picture.frameRate)).toLong()
            val next = held.minOfOrNull { it.time } ?: (top + frame)
            val finish = at + min(next, max(p.end.micros, top + frame)) - origin
            held.forEach(::recycle)
            if (audio != null) {
                if (track != null) while (waiting.isNotEmpty()) track.put(waiting.removeFirst(), finish)
                fill(finish)
            }
            waiting.forEach(::recycle)
            at = finish
            progress(at.seconds)
        }

        /** Lines one file's sound up with where it belongs in the finished video. */
        private inner class SoundTrack(s: Source, private val origin: Long) {
            private val begin = at
            private var shift: Double? = null
            private var previous = Long.MIN_VALUE
            private var spare: Packet? = null
            private val length = packetLength

            fun put(packet: Packet, finish: Long = Long.MAX_VALUE) {
                val step = if (previous == Long.MIN_VALUE) null else (packet.time - previous).toDouble()
                if (step != null && step > 0 && step < length * 8) packetLength = if (abs(step - packetLength) < 2) packetLength else step
                previous = packet.time
                val place = shift
                if (place == null) {
                    val cursor = soundAt
                    val wanted = if (cursor == null) origin.toDouble() else origin + (cursor - begin)
                    if (cursor == null) {
                        // The very beginning: one packet too many, which players hide, lets the decoder warm up.
                        if (packet.time + packetLength <= wanted) { spare?.let(::recycle); spare = packet; return }
                        if (packet.time > wanted + packetLength) fill(begin + packet.time - origin)     // the sound starts late
                        shift = soundAt?.let { it - packet.time } ?: (begin - origin.toDouble())
                        spare?.let { if (packet.time - it.time < packetLength * 1.5) send(it, it.time + shift!!) else recycle(it) }
                        spare = null
                    } else {
                        if (packet.time + packetLength / 2 <= wanted) return recycle(packet)
                        val hole = packet.time - wanted
                        if (hole > packetLength / 2) fill(begin + packet.time - origin)
                        shift = soundAt!! - packet.time
                    }
                } else if (step != null && step > length * 8) {
                    // The sound stops for a while in the recording.
                    fill((packet.time + place).roundToLong())
                    if (abs(packet.time + place - soundAt!!) < packetLength) shift = soundAt!! - packet.time
                }
                val target = packet.time + shift!!
                if (target + packetLength / 2 > finish) return recycle(packet)
                send(packet, target)
            }

            private fun send(packet: Packet, target: Double) {
                write(audio!!, packet.data, target.roundToLong(), C.BUFFER_FLAG_KEY_FRAME)
                soundAt = snap(target + packetLength)
                recycle(packet)
            }
        }

        /** Silence up to [until], in whole packets. */
        private fun fill(until: Long) {
            val length = 1024.0 * C.MICROS_PER_SECOND / sound!!.sampleRate
            var t = soundAt ?: at.toDouble()
            if (t + length / 2 > until) return
            val packet = quiet ?: run { soundAt = snap(until.toDouble()); return }
            while (t + length / 2 <= until) {
                write(audio!!, ByteBuffer.wrap(packet), t.roundToLong(), C.BUFFER_FLAG_KEY_FRAME)
                t = snap(t + length)
            }
            soundAt = t
        }

        /** Onto the exact time of a sound sample, so rounding can't add up over many clips. */
        private fun snap(t: Double): Double {
            val rate = sound!!.sampleRate.toDouble()
            return (t * rate / C.MICROS_PER_SECOND).roundToLong() * C.MICROS_PER_SECOND / rate
        }

        fun finish() {
            muxer.writeSampleData(video, ByteBuffer.allocateDirect(0), BufferInfo(at, 0, C.BUFFER_FLAG_END_OF_STREAM))
            closed = true
            muxer.close()
        }

        override fun close() { if (!closed) runCatching { muxer.close() } }

        private fun write(track: Int, data: ByteBuffer, time: Long, flags: Int) =
            muxer.writeSampleData(track, data, BufferInfo(time, data.remaining(), flags))

        /** The next packet. A key picture gets [lead] in front, so that it can be drawn whatever was played before. */
        private fun read(x: MediaExtractorCompat, time: Long, lead: ByteArray? = null): Packet {
            alive()
            val flags = x.sampleFlags and C.BUFFER_FLAG_KEY_FRAME
            val room = if (flags != 0 && lead != null) lead.size else 0
            val size = x.sampleSize.toInt() + room
            val i = pool.indexOfFirst { it.capacity() >= size }
            val buffer = if (i >= 0) pool.removeAt(i) else ByteBuffer.allocateDirect(max(size * 5 / 4, 4096))
            buffer.clear()
            x.readSampleData(buffer, room)
            if (room > 0) {
                // Some recordings mark where a picture begins. That has to stay in front, and always has the same length.
                val first = units(buffer).firstOrNull()
                val marked = first != null && kind(buffer.get(first), hevc) == if (hevc) 35 else 9
                val mark = if (marked) first!! + (if (hevc) 3 else 2) - room else 0
                for (n in 0 until mark) buffer.put(n, buffer.get(room + n))
                buffer.position(mark)
                buffer.put(lead!!).position(0)
            }
            return Packet(buffer, time, flags)
        }

        private fun recycle(packet: Packet) { if (pool.size < 48) pool.addLast(packet.data) }
    }

    companion object {
        /** No format lets a frame be stored more than this many places from where it is shown. */
        private const val REORDER = 17
        private const val LATE = 500_000L

        /** Whether one decoder can draw both, given that key pictures can bring their settings along. */
        private fun alike(a: Format, b: Format): Boolean {
            if (a.sampleMimeType != MimeTypes.VIDEO_H264 && a.sampleMimeType != MimeTypes.VIDEO_H265) return a.initializationDataEquals(b)
            val x = settings(a) ?: return false
            val y = settings(b) ?: return false
            return x.lead.contentEquals(y.lead) || x.same == y.same && colours(a) == colours(b)
        }

        /** How a recording's colours are meant. What it doesn't say is as usual for its size. */
        private fun colours(f: Format): List<Any?> {
            val c = f.colorInfo ?: ColorInfo.Builder().build()
            fun or(value: Int, usual: Int) = if (value == Format.NO_VALUE) usual else value
            return listOf(or(c.colorSpace, if (max(f.width, f.height) > 720) C.COLOR_SPACE_BT709 else C.COLOR_SPACE_BT601),
                or(c.colorRange, C.COLOR_RANGE_LIMITED), or(c.colorTransfer, C.COLOR_TRANSFER_SDR), c.hdrStaticInfo?.asList())
        }

        /** Whether packets of one can follow packets of the other. */
        private fun sameSound(a: Format, b: Format): Boolean {
            // AAC says all that matters in two bytes. Some encoders add that nothing more follows, others don't.
            fun aac(f: Format) = f.initializationData.singleOrNull()?.map { it.toInt() and 0xff }?.takeIf {
                it.size >= 2 && it[0] shr 3 == 2 && it[0] and 7 shl 1 or (it[1] shr 7) != 15 &&
                    (it.drop(2).all { b -> b == 0 } || it.size > 4 && it[2] == 0x56 && it[3] == 0xe5 && it[4] < 0x80)
            }?.take(2)
            return a.sampleMimeType == b.sampleMimeType && a.sampleRate == b.sampleRate && a.channelCount == b.channelCount &&
                (a.initializationDataEquals(b) || a.sampleMimeType == MimeTypes.AUDIO_AAC && aac(a) != null && aac(a) == aac(b))
        }

        /**
         * HEVC has two names for the same kind of key frame: one for the middle of a recording and one for right
         * after a cut. Using the second makes decoders forget what came before instead of mixing it in.
         */
        private fun freshStart(data: ByteBuffer) {
            for (i in units(data)) {
                val b = data.get(i)
                if (kind(b, hevc = true) == 21) data.put(i, (b.toInt() and 0x81 or (18 shl 1)).toByte())
            }
        }

        /** One packet of silence, for the sound formats phones and downloads use. */
        private fun silence(f: Format): ByteArray? = when {
            f.sampleMimeType != MimeTypes.AUDIO_AAC || f.codecs?.let { it != "mp4a.40.2" } == true -> null
            f.channelCount == 1 -> Base64.decode("AMgAgCOA", Base64.DEFAULT)
            f.channelCount == 2 -> Base64.decode("IQBJkAIZACOA", Base64.DEFAULT)
            else -> null
        }
    }
}

/**
 * What a decoder must know before it can draw a recording's pictures. A file keeps this in its header, which has room
 * for one recording only. So in a reel from several, every key picture brings its own along, and a decoder that comes
 * from another recording, or jumps back into one, always finds the right ones.
 */
@OptIn(UnstableApi::class)
private class Settings(f: Format) {
    private val hevc = f.sampleMimeType == MimeTypes.VIDEO_H265
    private val all = f.initializationData.flatMap { csd ->
        val at = units(ByteBuffer.wrap(csd)).toList()
        at.mapIndexed { i, from ->
            var to = if (i + 1 < at.size) at[i + 1] - 3 else csd.size
            while (csd[to - 1] == 0.toByte()) to--
            csd.copyOfRange(from, to)
        }
    }
    private fun of(kind: Int) = all.filter { kind(it[0], hevc) == kind }
    private val sets = (if (hevc) listOf(of(32), of(33), of(34)) else listOf(of(7), of(8))).onEach { require(it.isNotEmpty()) }

    /** All of them, ready to go in front of a picture. */
    val lead = marked(sets.flatten())
    /** Whether the library can write them all into a header. It takes one of each for H.264, and HEVC's in this order only. */
    val fits = if (hevc) all.take(2).map { kind(it[0], hevc) } == listOf(32, 33) else sets.all { it.size == 1 }
    /** What has to be the same for one decoder to draw two recordings: how finely colours are stored, and in what size. */
    val same: List<Any>
    /** How much the pictures ask of a decoder: the profile first for H.264, whose [level] can be raised in the header. */
    val demand: Int
    val level: Int
    /** How many pictures an HEVC decoder has to keep, and how many can come out of turn. */
    val room: Pair<Int, Int>

    init {
        if (hevc) {
            val sps = of(33)[0].let { NalUnitUtil.parseH265SpsNalUnit(it, 0, it.size, null) }
            val p = sps.profileTierLevel!!
            same = listOf(sps.bitDepthLumaMinus8, sps.bitDepthChromaMinus8, sps.chromaFormatIdc, sps.decodedWidth, sps.decodedHeight)
            level = p.generalLevelIdc
            demand = level * 512 + (if (p.generalTierFlag) 256 else 0) + p.generalProfileIdc
            room = Bits(of(33)[0]).run { find(vps = false); number() to number() }
        } else {
            val sps = of(7)[0].let { NalUnitUtil.parseSpsNalUnit(it, 0, it.size) }
            // Baseline, Main, Extended and High store colours the same way. The others are each a case of their own.
            same = listOf(sps.bitDepthLumaMinus8, sps.bitDepthChromaMinus8, sps.frameMbsOnlyFlag, if (sps.profileIdc in listOf(66, 77, 88, 100)) 0 else sps.profileIdc)
            level = sps.levelIdc
            demand = sps.profileIdc * 256 + level
            room = 0 to 0
        }
    }

    /** All of them, asking for as much as the most demanding recording does. */
    fun lead(level: Int, room: Pair<Int, Int>) = marked(raised(sets.flatten(), level, room))

    /** The same as a file's header. */
    fun header(level: Int, room: Pair<Int, Int>): List<ByteArray> {
        if (hevc) return listOf(marked(raised(sets[0].take(1) + sets[1] + sets[2], level, room) + all.filter { kind(it[0], hevc) !in 32..34 }))
        return listOf(marked(listOf(sets[0][0].copyOf().also { it[3] = level.toByte() })), marked(sets[1].take(1)))
    }

    /**
     * Android's own HEVC decoder can only change how many pictures it keeps once it has drawn one. If a recording asked
     * for another number than the header, everything up to its second key picture would be lost after a jump. So they
     * all ask for the same, which does no harm: these numbers only say how many could be needed at most.
     */
    private fun raised(units: List<ByteArray>, level: Int, room: Pair<Int, Int>) = if (!hevc) units else units.map { unit ->
        val vps = kind(unit[0], hevc) == 32
        val second = unit[0].toInt() and 1 != 0 || unit[1].toInt() and 0xf8 != 0        // for another eye, and laid out differently
        if (second || !vps && kind(unit[0], hevc) != 33) unit
        else Bits(unit).run { find(vps, level); raise(room.first); raise(room.second); unit() }
    }

    private fun marked(units: List<ByteArray>) = units.fold(ByteArray(0)) { sum, u -> sum + byteArrayOf(0, 0, 0, 1) + u }
}

/** The bits of a unit in a file's header, to read and change what it says. */
private class Bits(unit: ByteArray) {
    private val bits = StringBuilder()
    private var at = 0

    init {
        var zeros = 0
        for (b in unit) {
            // A 3 after two zeros is only there so that nothing looks like the start of a unit.
            if (zeros >= 2 && b == 3.toByte()) { zeros = 0; continue }
            zeros = if (b == 0.toByte()) zeros + 1 else 0
            bits.append((b.toInt() and 0xff or 0x100).toString(2), 1, 9)
        }
    }

    private fun take(n: Int) = bits.substring(at, at + n).toInt(2).also { at += n }

    /** A number as these units write it: as many zeros as it has bits after the first. */
    fun number(): Int { val zeros = bits.indexOf("1", at) - at; at += zeros; return take(zeros + 1) - 1 }

    fun raise(least: Int) {
        val from = at
        if (number() >= least) return
        val new = (least + 1).toString(2).let { "0".repeat(it.length - 1) + it }
        bits.replace(from, at, new)
        at = from + new.length
    }

    /** Goes to where an HEVC unit says how many pictures to keep, and raises its level on the way. */
    fun find(vps: Boolean, level: Int = 0) {
        at = if (vps) 28 else 20
        val layers = take(3)
        at += (if (vps) 17 else 1) + 88
        if (take(8) < level) bits.replace(at - 8, at, (level or 0x100).toString(2).substring(1))
        if (layers > 0) {
            val more = List(layers) { take(1) * 88 + take(1) * 8 }
            at += 2 * (8 - layers) + more.sum()
        }
        if (!vps) {
            number()
            if (number() == 3) at++         // how colours are stored
            repeat(2) { number() }          // width and height
            if (take(1) == 1) repeat(4) { number() }
            repeat(3) { number() }
        }
        if (take(1) == 1) repeat(layers * 3) { number() }       // the lower layers, which need no more than the last
    }

    fun unit(): ByteArray {
        bits.setLength(bits.lastIndexOf("1") + 1)               // the end is marked by a 1, and filled up with zeros
        while (bits.length % 8 != 0) bits.append('0')
        val out = ByteArrayOutputStream()
        var zeros = 0
        for (i in bits.indices step 8) {
            val b = bits.substring(i, i + 8).toInt(2)
            if (zeros >= 2 && b <= 3) { out.write(3); zeros = 0 }
            zeros = if (b == 0) zeros + 1 else 0
            out.write(b)
        }
        return out.toByteArray()
    }
}

/** Null when a file doesn't say, and for kinds of video that don't have them. */
@OptIn(UnstableApi::class)
private fun settings(f: Format): Settings? =
    if (f.sampleMimeType == MimeTypes.VIDEO_H264 || f.sampleMimeType == MimeTypes.VIDEO_H265) runCatching { Settings(f) }.getOrNull() else null

/** What a reel from several recordings tells players: they prepare for the most demanding one, and so for all of them. */
@OptIn(UnstableApi::class)
private class Needs(pictures: List<Format>) {
    private val all = pictures.map(::Settings)
    private val level = all.maxOf { it.level }
    private val room = all.maxOf { it.room.first } to all.maxOf { it.room.second }
    val header: Format = all.indices.maxBy { all[it].demand }.let { pictures[it].buildUpon().setInitializationData(all[it].header(level, room)).build() }
    fun lead(picture: Format) = Settings(picture).lead(level, room)
}

/** Where each unit of an H.264 or HEVC packet begins, just after its 00 00 01 mark. */
private fun units(data: ByteBuffer) = sequence {
    var i = data.position()
    val end = data.limit() - 3
    while (i < end) {
        if (data.get(i + 2).toInt() and 0xff > 1) i += 3
        else if (data.get(i).toInt() == 0 && data.get(i + 1).toInt() == 0 && data.get(i + 2).toInt() == 1) { yield(i + 3); i += 3 }
        else i++
    }
}

/** What a unit is for, from its first byte. */
private fun kind(first: Byte, hevc: Boolean) = if (hevc) first.toInt() shr 1 and 0x3f else first.toInt() and 0x1f
