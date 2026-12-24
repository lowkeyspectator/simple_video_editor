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
import androidx.media3.inspector.MediaExtractorCompat
import androidx.media3.muxer.BufferInfo
import androidx.media3.muxer.Mp4Muxer
import androidx.media3.muxer.SeekableMuxerOutput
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
 * A copy can only begin where a whole frame is stored (a key frame), which may be a little before or after the chosen
 * start. So the few frames from the start to the next key frame are made again ([Patch]), and so are the last ones where
 * they lean on a frame after the end. A file could also ask players to hide some, but some ignore that and Windows shows
 * broken pictures. Where the phone can't make them, clips begin early by the amounts in [Check.early], and the person is
 * told before exporting. They may then also end up to about three frames late.
 *
 * Clips from different recordings can be joined too, as long as one decoder can draw them all: see [Settings].
 */
@OptIn(UnstableApi::class)
class Splice(private val context: Context, private val alive: () -> Unit = {}) : Closeable {
    enum class Problem { SHAPE, PICTURE, SOUND, FORMAT }
    class Check(val problem: Problem?, val title: String = "", val early: List<Double> = emptyList(), val bytes: Long = 0)
    /** What became of a reel: how long the picture lasts, where each piece begins, and by how much one begins sooner than chosen. */
    data class Joined(val seconds: Double, val starts: List<Double>, val early: Double)
    class Copy(val offset: Double, val duration: Double)

    private val open = object : LinkedHashMap<Uri, Source>(8, 0.75f, true) {
        override fun removeEldestEntry(eldest: Map.Entry<Uri, Source>) = (size > 4).also { if (it) eldest.value.close() }
    }
    /** Kept for longer, so that a reel from many files doesn't open them again and again. */
    private val pictures = HashMap<Uri, Format>()
    /** What this phone couldn't make frames for just now. */
    private val vain = HashSet<List<Any?>>()
    private fun source(uri: Uri) = open[uri] ?: Source(context, uri).also { open[uri] = it; pictures[uri] = it.picture }
    override fun close() { open.values.forEach(Source::close); open.clear() }

    /** Whether these can be joined untouched, and how early each clip would begin. */
    fun check(all: List<Piece>): Check {
        val pieces = merged(all)
        val first = source(pieces[0].uri)
        val picture = first.picture
        // The clip whose sound the others have to match; one without any is filled with silence.
        val sound = pieces.firstNotNullOfOrNull { source(it.uri).sound }
        for (p in pieces) {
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
        }
        // There are only so many different recordings that HEVC can tell apart.
        if (runCatching { needs(formats(pieces)) }.isFailure) return Check(Problem.PICTURE, pieces.last().title)
        val mends = mends(pieces, ends = false)
        var bytes = 0.0
        val early = pieces.mapIndexed { i, p ->
            val s = source(p.uri)
            val gap = mends[i]?.first
            val copied = if (gap != null) gap.next ?: p.end.micros else keyFrame(s, p.start.micros, clean = i > 0) ?: return Check(Problem.PICTURE, p.title)
            bytes += (Media.size(context, p.uri) ?: 0) * ((p.end.micros - copied).seconds / max(0.1, s.duration)) + if (gap != null) gap.seconds * mends[i]!!.maker.bitrate / 8 else 0.0
            if (gap != null) 0.0 else max(0.0, (p.start.micros - copied).seconds)
        }
        return Check(null, early = early, bytes = bytes.toLong())
    }

    /** What to do about the frames of a stretch that can't be copied: the [first] ones, the [last] ones, or both. */
    private class Mend(val first: Gap?, val last: Gap?, val maker: Maker, val format: Format)

    /**
     * How each stretch can begin with the chosen frame, and with [ends] also end with it. Null where a copy does that anyway,
     * and where this phone can't make frames that go with the others. Then it begins with the key frame before.
     */
    private fun mends(pieces: List<Piece>, ends: Boolean): List<Mend?> {
        val mends = pieces.map { p ->
            alive()
            val s = source(p.uri)
            val (first, last) = if (ends) Gap.both(s, p) else Gap.of(s, p) to null
            val maker = Maker.of(context, s, (first ?: last ?: return@map null).from, vain, alive) ?: return@map null
            Mend(first, last, maker, maker.format(s.picture)).takeIf { alike(it.format, s.picture) }
        }
        // New frames count as another recording. If that makes too many of them, the beginnings matter more.
        fun fit(m: List<Mend?>) = runCatching { needs(formats(pieces, m)) }.isSuccess
        return if (fit(mends)) mends else if (ends) mends(pieces, ends = false) else pieces.map { null }
    }

    private fun formats(pieces: List<Piece>, mends: List<Mend?> = emptyList()) = pieces.map { pictures[it.uri] ?: source(it.uri).picture } + mends.mapNotNull { it?.format }

    /** Joins [all] into [file]. */
    fun join(all: List<Piece>, file: FileDescriptor, progress: (Double) -> Unit = {}): Joined {
        val pieces = merged(all)
        val crew = source(pieces[0].uri).picture.let { Crew(it.width, it.height) }
        return crew.log { join(pieces, file, crew, progress) }
    }

    private fun join(pieces: List<Piece>, file: FileDescriptor, crew: Crew, progress: (Double) -> Unit): Joined {
        val mends = mends(pieces, ends = true)
        crew.joins(mends.mapNotNull { it?.maker })
        val sound = pieces.firstNotNullOfOrNull { source(it.uri).sound }
        // Copying is quick. Making frames isn't, and getting ready for it takes a moment too.
        fun work(gap: Gap?) = if (gap == null) 0.0 else gap.seconds * 30 + 15
        val total = max(0.1, pieces.sumOf { it.end - it.start } + mends.sumOf { work(it?.first) + work(it?.last) })
        var done = 0.0
        var shown = 0.0
        fun further(more: Double) { val now = min(1.0, (done + more) / total); if (now > shown) { shown = now; progress(now) } }
        val starts = ArrayList<Double>()
        var early = 0.0
        Writer(formats(pieces, mends), sound, FileOutputStream(file)).use { w ->
            for ((i, p) in pieces.withIndex()) {
                val s = source(p.uri)
                val mend = mends[i]
                fun make(gap: Gap?): Patch? {
                    if (mend == null || gap == null) return null
                    return mend.maker.make(context, s, p, gap, alive) { part -> further(part * work(gap)) }.also { done += work(gap) }
                }
                starts += w.at.seconds
                make(mend?.first).use { first ->
                    make(mend?.last).use { last -> early = max(early, (p.start.micros - w.add(s, p, first, last, ::further)).seconds) }
                }
                done += p.end - p.start
            }
            w.finish()
            Header.complete(file, w.keys)
            return Joined(w.at.seconds, starts, early)
        }
    }

    /** Copies one stretch into its own file, from the key frame before it. */
    fun copy(piece: Piece, file: File): Copy {
        val s = source(piece.uri)
        val key = keyFrame(s, piece.start.micros) ?: throw Trouble(context.getString(R.string.no_video))
        Writer(listOf(s.picture), s.sound, FileOutputStream(file)).use { w ->
            w.add(s, piece)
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
        if (clean && s.picture.sampleMimeType == MimeTypes.VIDEO_H264 && !fresh(x, s.picture)) return null
        return x.sampleTime
    }

    private class Packet(val data: ByteBuffer, val time: Long, val flags: Int)

    private inner class Writer(pictures: List<Format>, private val sound: Format?, out: FileOutputStream) : Closeable {
        private val needs = needs(pictures)
        private val picture = needs?.header ?: pictures[0]
        private val muxer = Mp4Muxer.Builder(SeekableMuxerOutput.of(out)).build()
        private val video = muxer.addTrack(picture)
        private val audio = sound?.let { muxer.addTrack(it) }
        private val quiet = sound?.let(::silence)
        private val hevc = picture.sampleMimeType == MimeTypes.VIDEO_H265 || picture.sampleMimeType == MimeTypes.VIDEO_DOLBY_VISION
        private val pool = ArrayDeque<ByteBuffer>()
        private var closed = false
        /** For HEVC, the kind of every key picture written. */
        val keys = ArrayList<Int>()
        /** Where the next piece begins in the finished picture. */
        var at = 0L
            private set
        /** Where the next sound packet goes. Packets can't be cut, so this may differ from [at] by half a packet. */
        private var soundAt: Double? = null
        private var packetLength = sound?.let { 1024.0 * C.MICROS_PER_SECOND / max(1, it.sampleRate) } ?: 0.0

        init { muxer.addMetadataEntry(Mp4OrientationData(picture.rotationDegrees)) }

        /**
         * Adds a stretch. Its first and its last frames are in [first] and [last] if they can't be copied. Returns when it
         * begins, in its file's own time.
         */
        fun add(s: Source, p: Piece, first: Patch? = null, last: Patch? = null, progress: (Double) -> Unit = {}): Long {
            // This picture lands on [at]. When new frames were promised and didn't come, even an older key frame will do.
            val origin = first?.start ?: keyFrame(s, p.start.micros, clean = at > 0) ?: Gap.key(s, p.start.micros + SLACK, later = false)
                ?: throw Trouble(context.getString(R.string.export_failed))
            // From here on the recording's own frames are copied.
            val from = if (first == null) origin else first.next ?: Long.MAX_VALUE
            val x = s.extractor
            x.seekTo(if (first == null) origin else p.start.micros + SLACK, MediaExtractorCompat.SEEK_TO_PREVIOUS_SYNC)
            val lead = needs?.lead(s.picture)
            val change = needs?.change(s.picture)

            var limit = (last?.start ?: p.end.micros) - SLACK
            var top = Long.MIN_VALUE            // the latest frame written
            var second = Long.MIN_VALUE
            var opened = false
            var pictureDone = from == Long.MAX_VALUE
            var soundDone = s.audio < 0 || origin >= s.soundEnd
            val held = ArrayList<Packet>()      // frames that may turn out to lie after the end
            val waiting = ArrayDeque<Packet>()  // sound read before the end of the picture was known
            val track = if (s.audio >= 0) SoundTrack(s, origin) else null
            var told = 0.0

            fun put(packet: Packet) {
                if (hevc && packet.flags != 0) keys += units(packet.data).map { kind(packet.data.get(it), hevc = true) }.first { it < 32 }
                write(video, packet.data, at + packet.time - origin, packet.flags)
                if (packet.time > top) { second = top; top = packet.time } else if (packet.time > second) second = packet.time
                recycle(packet)
            }

            val new = (first ?: last)?.format
            val newLead = new?.let { needs?.lead(it) }
            val newChange = new?.let { needs?.change(it) }
            /** Writes the new frames up to this time, so that they are stored next to their sound. */
            fun putNew(patch: Patch?, until: Long = Long.MAX_VALUE) {
                while (true) {
                    val picture = patch?.take(until) ?: return
                    alive()
                    val packet = ready(buffer(picture.size).also { patch.read(picture, it) }, picture.time, if (picture.key) C.BUFFER_FLAG_KEY_FRAME else 0, newLead, newChange)
                    if (hevc && picture.key && (at > 0 || top > Long.MIN_VALUE)) freshStart(packet.data)
                    put(packet)
                }
            }

            while (!(pictureDone && soundDone)) {
                val index = x.sampleTrackIndex
                if (index < 0) break
                val time = x.sampleTime
                if (index == s.video && !pictureDone) {
                    if (!opened && (x.sampleFlags and C.BUFFER_FLAG_KEY_FRAME == 0 || time < from)) { if (!x.advance()) break; continue }
                    if (last != null && time >= limit) pictureDone = true       // the rest is new
                    else if (time >= from) {    // earlier ones lean on footage that isn't here
                        val packet = read(x, time, lead, change)
                        if (!opened) {
                            opened = true
                            putNew(first)
                            if (hevc && (at > 0 || top > Long.MIN_VALUE)) freshStart(packet.data)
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
                        val now = (min(time, limit) - origin).seconds
                        if (now > told + 0.1) { told = now; progress(now) }
                    }
                } else if (index == s.audio && !soundDone) {
                    val real = time - s.soundDelay
                    putNew(first, real)
                    // Without this the search for more sound would go on to the end of the file.
                    if (real + packetLength * 1.25 >= s.soundEnd) soundDone = true
                    else if (real > max(limit, p.end.micros) + LATE) soundDone = pictureDone
                    waiting += read(x, real)
                    // Nothing after the chosen end is written until the true end of the picture is known.
                    while (waiting.isNotEmpty() && waiting.first().time < p.end.micros - LATE) track!!.put(waiting.removeFirst())
                }
                if (!x.advance()) break
            }
            putNew(first)
            putNew(last)
            if (top == Long.MIN_VALUE) throw Trouble(context.getString(R.string.no_video))

            // The last frame stays until the next one would have come, or until the chosen end.
            val frame = if (second > Long.MIN_VALUE) top - second else (C.MICROS_PER_SECOND / max(1f, s.picture.frameRate)).toLong()
            val next = held.minOfOrNull { it.time } ?: last?.after ?: first?.after ?: (top + frame)
            val finish = at + min(next, max(p.end.micros, top + frame)) - origin
            held.forEach(::recycle)
            if (audio != null) {
                if (track != null) while (waiting.isNotEmpty()) track.put(waiting.removeFirst(), finish)
                fill(finish)
            }
            waiting.forEach(::recycle)
            at = finish
            return origin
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

        private fun read(x: MediaExtractorCompat, time: Long, lead: ByteArray? = null, change: ((ByteBuffer, ByteBuffer) -> Unit)? = null): Packet {
            alive()
            return ready(buffer(x.sampleSize.toInt()).also { x.readSampleData(it, 0) }, time, x.sampleFlags and C.BUFFER_FLAG_KEY_FRAME, lead, change)
        }

        /** A packet as it has to be here. A key picture gets [lead] in front, so that it can be drawn whatever was played before. */
        private fun ready(from: ByteBuffer, time: Long, flags: Int, lead: ByteArray?, change: ((ByteBuffer, ByteBuffer) -> Unit)?): Packet {
            val first = if (flags != 0) lead else null
            if (first == null && change == null) return Packet(from, time, flags)
            // Every slice can get a few bytes longer, and there are never many of them.
            val to = buffer(from.remaining() + (first?.size ?: 0) + 4096)
            if (first != null) {
                // Some recordings mark where a picture begins. That has to stay in front, and always has the same length.
                val unit = units(from).firstOrNull()
                if (unit != null && kind(from.get(unit), hevc) == if (hevc) 35 else 9) repeat(unit + if (hevc) 3 else 2) { to.put(from.get()) }
                to.put(first)
            }
            if (change != null) change(from, to) else to.put(from)
            to.flip()
            if (pool.size < 48) pool.addLast(from)
            return Packet(to, time, flags)
        }

        private fun buffer(size: Int): ByteBuffer {
            val i = pool.indexOfFirst { it.capacity() >= size }
            return (if (i >= 0) pool.removeAt(i) else ByteBuffer.allocateDirect(max(size * 5 / 4, 4096))).also { it.clear() }
        }

        private fun recycle(packet: Packet) { if (pool.size < 48) pool.addLast(packet.data) }
    }

    companion object {
        /** No format lets a frame be stored more than this many places from where it is shown. */
        internal const val REORDER = 17
        private const val LATE = 500_000L

        /** What to do when a header can't simply be that of the first recording. Null when it can. */
        private fun needs(pictures: List<Format>): Needs? {
            val all = pictures.mapNotNull(Settings::of)
            return if (all.any { !it.fits || !it.lead.contentEquals(all[0].lead) }) Needs(pictures) else null
        }

        /** Whether one decoder can draw both, given that key pictures can bring their settings along. */
        private fun alike(a: Format, b: Format): Boolean {
            if (a.sampleMimeType != MimeTypes.VIDEO_H264 && a.sampleMimeType != MimeTypes.VIDEO_H265) return a.initializationDataEquals(b)
            val x = Settings.of(a) ?: return false
            val y = Settings.of(b) ?: return false
            return x.lead.contentEquals(y.lead) || x.same == y.same && x.plain && y.plain && colours(a) == colours(b)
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
