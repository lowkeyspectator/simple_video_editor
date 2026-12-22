package local.simplevideoeditor

import java.io.EOFException
import java.nio.ByteBuffer
import java.nio.channels.FileChannel
import kotlin.math.ceil
import kotlin.math.floor
import kotlin.math.max
import kotlin.math.min
import kotlin.math.roundToInt
import kotlin.math.sqrt

/**
 * Ten seconds of sound, ready to be drawn: how loud each 1/400 s is, then every two of those together, every four and so on.
 * That way it takes no longer to draw a quarter of an hour than a second.
 */
class Levels(peaks: IntArray, from: Int = 0) {
    // A tree. The loudest of all is at 1, those of its two halves are at 2 and 3, and the finest begin at COUNT.
    private val all = ByteArray(2 * COUNT)

    init {
        // The square root lets speech show next to a cheer.
        for (i in 0 until COUNT) all[COUNT + i] = (sqrt(min(1f, peaks[from + i] / 32767f)) * 127).roundToInt().toByte()
        for (i in COUNT - 1 downTo 1) all[i] = max(all[2 * i].toInt(), all[2 * i + 1].toInt()).toByte()
    }

    /** From 0 to 1, for the [i]th piece when all of this is cut into pieces of 2^[grain] levels. */
    fun at(i: Int, grain: Int) = all[(COUNT shr grain) + i] / 127f

    /**
     * Adds the bars that touch [from] to [to], and one more on either side, to [lines], as x and y of the upper end and of the lower one. This block begins at [begin],
     * and every bar has a room of [space]. While [apart] grows to 1, each pair of bars parts from the single one that stood there before.
     */
    fun bars(grain: Int, apart: Float, begin: Float, space: Float, from: Float, to: Float, middle: Float, tall: Float, lines: FloatArray): Int {
        var n = 0
        val first = max(0, floor((from - begin) / space).toInt() - 1)
        val last = min(COUNT shr grain, ceil((to - begin) / space).toInt() + 1)
        for (i in first until min(last, first + lines.size / 4)) {
            val own = at(i, grain)
            val both = if (grain < GRAINS) at(i / 2, grain + 1) else own
            val x = begin + space * (i + 0.5f + (1 - apart) * if (i % 2 == 0) 0.5f else -0.5f)
            val half = tall / 2 * (both + (own - both) * apart)
            lines[n++] = x; lines[n++] = middle - half
            lines[n++] = x; lines[n++] = middle + half
        }
        return n
    }

    companion object {
        const val RATE = 400            // levels a second, enough for the closest zoom
        const val STEP = 1_000_000L / RATE
        const val GRAINS = 12
        const val COUNT = 1 shl GRAINS  // in one block
        const val LENGTH = COUNT.toDouble() / RATE

        /** The blocks that [view] touches. */
        fun blocks(view: Span): IntRange {
            val first = max(0, floor(view.start / LENGTH + 1e-9).toInt())
            return first..max(first, ceil(view.end / LENGTH - 1e-9).toInt() - 1)
        }

        /** How many levels go into one bar, as a power of two, for bars at least [least] apart when a level is [wide]. */
        fun grain(wide: Double, least: Float): Int {
            var n = 0
            while (n < GRAINS && wide * (1 shl n) < least) n++
            return n
        }
    }
}

/** A part of a recording: what is heard at [at] was recorded at [from]. All in millionths of a second. */
data class Stretch(val at: Long, val from: Long, val length: Long = FOREVER) {
    companion object { const val FOREVER = Long.MAX_VALUE / 4 }
}

/**
 * What an MP4 file says about when its sound is heard. Nearly every one leaves out the first moment, which encoders need as a run-up,
 * and some begin later than the picture, or leave out more. Android's reader hands over the packets with hardly a word about it,
 * and what it does say isn't the same in every version.
 *
 * [split]: the file consists of many small pieces, each with its own clock. [stretches] is empty when nothing is said.
 */
class Edits(val stretches: List<Stretch>, val split: Boolean) {
    /** A part of the file, and where in it the content lies. Only headings are read, because the tables of a long video are large. */
    private class Box(private val file: FileChannel, val kind: String, val from: Long, val to: Long) {
        fun boxes(): Sequence<Box> = sequence {
            var at = from
            while (at + 8 <= to) {
                val head = bytes(at - from, min(16, to - at).toInt())
                val short = head.getInt(0).toLong() and 0xffffffffL
                val begin = if (short == 1L) 16 else 8
                val size = when { short == 0L -> to - at; short > 1 -> short; head.limit() == 16 -> head.getLong(8); else -> 0 }
                if (size < begin || size > to - at) break
                yield(Box(file, String(head.array(), 4, 4, Charsets.ISO_8859_1), at + begin, at + size))
                at += size
            }
        }

        fun find(vararg path: String): Box? = path.fold(this as Box?) { box, kind -> box?.boxes()?.firstOrNull { it.kind == kind } }

        fun bytes(at: Long, size: Int): ByteBuffer {
            val b = ByteBuffer.allocate(size)
            while (b.hasRemaining()) if (file.read(b, from + at + b.position()) < 0) throw EOFException()
            return b.flip() as ByteBuffer
        }

        val long get() = bytes(0, 1).get(0).toInt() == 1
        /** What comes after two dates: the number of a track, or how many units a second has. */
        val number get() = bytes(if (long) 20 else 12, 4).getInt(0)
    }

    companion object {
        /** For the track with this [id], or the first with sound. Null if it isn't such a file. */
        fun read(file: FileChannel, id: Int = 0, from: Long = 0, to: Long = file.size()): Edits? {
            val movie = Box(file, "", from, to).find("moov") ?: return null
            val tracks = movie.boxes().filter { it.kind == "trak" }.toList()
            val track = tracks.firstOrNull { id > 0 && it.find("tkhd")?.number == id }
                ?: tracks.firstOrNull { t -> t.find("mdia", "hdlr")?.let { String(it.bytes(8, 4).array()) } == "soun" } ?: return null
            val split = movie.find("mvex") != null
            val list = track.find("edts", "elst") ?: return Edits(emptyList(), split)
            val clock = movie.find("mvhd")?.number ?: return null
            val own = track.find("mdia", "mdhd")?.number ?: return null

            val long = list.long
            val size = if (long) 20 else 12
            val count = list.bytes(4, 4).getInt(0)
            if (count !in 0..(list.to - list.from - 8) / size || clock <= 0 || own <= 0) return null
            val b = list.bytes(8, count * size)
            fun micros(n: Long, clock: Int) = Math.round(n * 1e6 / clock)
            var at = 0L
            val stretches = ArrayList<Stretch>()
            for (i in 0 until count) {
                b.position(i * size)
                val length = if (long) b.getLong() else b.getInt().toLong() and 0xffffffffL
                val start = if (long) b.getLong() else b.getInt().toLong()
                // A length of nothing means all of it, and a start before the beginning a pause.
                if (start >= 0) stretches += Stretch(micros(at, clock), micros(start, own), if (count == 1 && length == 0L) Stretch.FOREVER else micros(length, clock))
                at += length
            }
            // In a file of pieces, players only take note of one that is about all of it.
            return Edits(if (!split) stretches else if (count == 1) stretches.map { it.copy(length = Stretch.FOREVER) } else emptyList(), split)
        }
    }
}
