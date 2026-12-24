package local.simplevideoeditor

import kotlin.math.max
import kotlin.math.min
import kotlin.math.roundToInt
import kotlinx.serialization.Serializable

/** The shape of the finished picture. */
enum class Shape(val ratio: Double?) { AUTO(null), WIDE(16 / 9.0), TALL(9 / 16.0), SQUARE(1.0), PORTRAIT(4 / 5.0) }

/** What was picked in the export sheet. [lines] is the shorter side of the picture; 0 copies the footage untouched. */
@Serializable
data class Choice(
    val lines: Int = 0,
    val fps: Int = 0,                   // 0 is the footage's own
    val shape: Shape = Shape.AUTO,
    val fill: Boolean = false,          // crop to fill the shape instead of adding black bars
    val compatible: Boolean = false,    // H.264 plays everywhere; HEVC is smaller
) {
    val original get() = lines == 0
}

/** The finished picture, worked out from a [Choice]. */
data class Recipe(val width: Int, val height: Int, val fps: Int, val crop: Boolean, val hevc: Boolean, val bitrate: Int)

/** The footage behind one clip, as far as exporting is concerned. */
data class Cut(val facts: Facts, val seconds: Double, val pace: Double = 1.0)

/** Decides which exports make sense for the footage, and how good each has to be. */
class Plan(private val cuts: List<Cut>, fade: Fade = Fade.NONE, private val canEncode: (width: Int, height: Int, hevc: Boolean) -> Boolean = { _, _, _ -> true }) {
    val seams = Seams(fade, cuts.map { it.seconds })
    /** How long the reel is. */
    val seconds = seams.end
    val hdr = cuts.any { it.facts.hdr }
    /** The shorter side of the sharpest footage. */
    val lines = cuts.maxOf { min(it.facts.width, it.facts.height) }
    val fps = cuts.maxOf { it.facts.fps }.roundToInt()

    /** The shape most of the reel has. */
    val ratio: Double = run {
        val tall = cuts.filter { it.facts.tall }.sumOf { it.seconds }
        val side = cuts.filter { it.facts.tall == tall > cuts.sumOf { c -> c.seconds } / 2 }
        side.groupBy { (it.facts.width.toDouble() / it.facts.height * 50).roundToInt() }
            .maxBy { (_, same) -> same.sumOf { it.seconds } }.value[0].facts.let { it.width.toDouble() / it.height }
    }

    val heights = HEIGHTS.filter { h ->
        h <= max(1080, lines) && canvas(ratio, h).let { (w, t) -> canEncode(w, t, true) || canEncode(w, t, false) }
    }
    /** Going above the footage's own rate only repeats frames. */
    val rates = RATES.filter { it < fps - 1 }

    /** Closest to the footage without being smaller, for when it can't be kept untouched. */
    val closest = heights.lastOrNull { it >= min(lines, 2160) - 8 } ?: heights.firstOrNull() ?: 480

    fun recipe(c: Choice): Recipe {
        val shape = c.shape.ratio ?: ratio
        val (w, h) = canvas(shape, c.lines)
        val fps = if (c.fps in 1..<this.fps) c.fps else min(60, this.fps)
        val hevc = !c.compatible && canEncode(w, h, true) || !canEncode(w, h, false)
        val base = MEGABITS.first { it.first <= c.lines || it == MEGABITS.last() }.second
        var megabits = if (fps > 32) base * 1.5 else base
        megabits *= w * h / (c.lines * c.lines * 16 / 9.0)
        // Footage that was already squeezed hard doesn't get better with more, only bigger.
        val had = cuts.maxOf { it.facts.bitrate } / 1e6
        if (had > 0) megabits = min(megabits, max(megabits / 4, had * 2))
        if (!hevc) megabits *= 1.4
        return Recipe(w, h, fps, c.fill && c.shape != Shape.AUTO, hevc, (megabits * 1e6).roundToInt())
    }

    /** Whether the phone can make such a picture both ways, so that [Choice.compatible] decides. */
    fun both(c: Choice) = canvas(c.shape.ratio ?: ratio, c.lines).let { (w, h) -> canEncode(w, h, true) && canEncode(w, h, false) }

    fun bytes(r: Recipe) = (seconds * (r.bitrate + SOUND_BITRATE) / 8).toLong()

    companion object {
        val HEIGHTS = listOf(2160, 1440, 1080, 720, 480)
        val RATES = listOf(24, 25, 30, 50)
        const val SOUND_BITRATE = 192_000
        // What HEVC needs at 30 frames a second to look like the footage.
        private val MEGABITS = listOf(2160 to 28.0, 1440 to 14.0, 1080 to 8.0, 720 to 3.5, 480 to 1.5)

        /** "1080p" is the shorter side, as long as the longer one stays within 16:9 of it. */
        fun canvas(ratio: Double, lines: Int): Pair<Int, Int> {
            fun even(v: Double) = (v / 2).roundToInt() * 2
            val long = lines * 16 / 9.0
            val r = if (ratio >= 1) ratio else 1 / ratio
            val short = min(lines.toDouble(), long / r)
            val a = even(short * r)
            val b = even(short)
            return if (ratio >= 1) a to b else b to a
        }
    }
}

