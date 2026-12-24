package local.simplevideoeditor

import kotlin.math.max
import kotlin.math.min
import kotlinx.serialization.Serializable

/** Music under the whole reel. The file is the app's own copy, kept beside the footage copies. */
@Serializable
data class Music(
    val file: String,
    val title: String,
    val volume: Double? = null,     // missing means as recorded
) {
    val loudness get() = (volume ?: 1.0).coerceIn(0.0, 1.0)
}

/**
 * How one clip gives way to the next, and the word for it in the list.
 *
 * A crossfade shows two clips at once, so they overlap and the reel gets shorter by each overlap. Keeping the length
 * would need footage from outside the trim: moments someone chose to cut, or that don't exist when a whole video is
 * used. So each clip keeps its own length and begins where its fade in begins. A fade through black has no overlap
 * and never changes the length.
 */
enum class Fade(val key: String?) { NONE(null), BLACK("black"), CROSS("crossfade") }

/** What is added to the clips as a whole. */
@Serializable
data class Finish(val fade: Fade = Fade.NONE, val music: Music? = null) {
    enum class Extras { MUSIC, FADES, BOTH }

    /** What an untouched copy of this many clips couldn't hold. */
    fun extras(clips: Int): Extras? {
        val fades = fade != Fade.NONE && clips > 1
        return if (music != null) if (fades) Extras.BOTH else Extras.MUSIC else if (fades) Extras.FADES else null
    }
}

/** Where clips that last this long begin in the reel, and what happens where they meet. */
class Seams(val fade: Fade, private val lengths: List<Double>) {
    /** Seconds each join takes. Never more than a third of a clip, so even a very short one is seen on its own between two fades. */
    val joins = if (fade == Fade.NONE) emptyList() else lengths.zipWithNext { a, b -> min(0.5, min(a, b) / 3) }
    val starts: List<Double>
    /** Where the last clip ends. */
    val end: Double

    init {
        var t = 0.0
        starts = lengths.mapIndexed { i, length -> (t - overlap(i)).also { t = it + length } }
        end = t
    }

    /** For how long clip [i] shares the screen with the one before it. */
    fun overlap(i: Int) = if (fade == Fade.CROSS) joins.getOrElse(i - 1) { 0.0 } else 0.0

    /** How much of clip [i] can be seen and heard [t] seconds after it began. The very first start and the very last end don't fade. */
    fun level(i: Int, t: Double) = min(ramp(t, joins.getOrNull(i - 1)), ramp(lengths[i] - t, joins.getOrNull(i)))

    /** The same for the reel as a whole at [t], where the next clip counts as soon as it begins. */
    fun level(t: Double) = starts.indexOfLast { it <= t }.coerceAtLeast(0).let { level(it, t - starts[it]) }

    /** Through black, each clip has half of the time, and is dark for a moment, so at least one frame is fully black. */
    private fun ramp(t: Double, join: Double?): Double = when {
        join == null || join <= 0 -> 1.0
        fade == Fade.BLACK -> (t - join / 12) / (join * 5 / 12)
        else -> t / join
    }.coerceIn(0.0, 1.0)

    /** The end of clip [clip], from [from] seconds after it began, with [gap] seconds of nothing before it. */
    class Tail(val clip: Int, val gap: Double, val from: Double)

    /**
     * What lies under a reel with crossfades while the next clip comes in: the last moment of the clip before. It begins
     * a little earlier than needed, so it is sure to be there. The export takes the picture that is nearest in time. So
     * everything here is nearly half of a clip's [frame] late, and the nearest is the one that would be on screen.
     */
    fun tails(frame: (Int) -> Double): List<Tail> {
        if (fade != Fade.CROSS) return emptyList()
        var at = 0.0
        return joins.mapIndexed { i, join ->
            val seam = starts[i + 1] + min(frame(i) * 0.45, join / 2)
            val begin = if (seam - EARLY - at < EARLY) at else seam - EARLY
            Tail(i, begin - at, max(0.0, lengths[i] - join - (seam - begin))).also { at = begin + lengths[i] - it.from }
        }
    }

    /** How much of the music can be heard at [t]. It fades out at the end of the reel. */
    fun under(t: Double) = ((end - t) / min(2.0, end / 3)).coerceIn(0.0, 1.0)

    private companion object {
        const val EARLY = 0.1
    }
}
