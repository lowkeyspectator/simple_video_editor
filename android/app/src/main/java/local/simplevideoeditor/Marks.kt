package local.simplevideoeditor

import kotlin.math.max
import kotlin.math.min

/** The part of a video being chosen, in seconds. */
data class Span(val start: Double, val end: Double) {
    val length get() = end - start
    operator fun contains(t: Double) = t in start..end
}

/** The rules for choosing a clip. Kept apart from the screen so they can be tested. */
object Marks {
    val jumps = listOf(0.1, 0.25, 0.5, 1.0, 2.0, 5.0, 10.0)
    val quickLengths = listOf(3.0, 5.0, 8.0, 10.0, 15.0, 20.0, 30.0, 60.0)
    val rates = listOf(0.25f, 0.5f, 0.75f, 1f, 1.25f, 1.5f, 2f)
    val paces = listOf(0.25, 0.5, 0.75, 1.0, 1.5, 2.0, 4.0)
    val levels = listOf(0.0, 0.25, 0.5, 0.75, 1.0)
    const val SHORTEST = 0.1

    /** Inside the video, and never empty. */
    fun clamp(a: Double, b: Double, duration: Double): Span {
        val lo = min(max(0.0, a), max(0.0, duration - SHORTEST))
        return Span(lo, max(lo + SHORTEST, min(b, duration)))
    }

    fun startAt(t: Double, now: Span?, quick: Double): Span =
        Span(t, now?.end?.takeIf { it > t + SHORTEST } ?: (t + quick))

    fun endAt(t: Double, now: Span?, quick: Double): Span =
        Span(now?.start?.takeIf { it < t - SHORTEST } ?: (t - quick), t)

    /** Most of the clip leads up to the noise: the cheer comes after the thing worth seeing. */
    fun around(moment: Double, quick: Double) = Span(moment - quick * 0.65, moment + quick * 0.35)

    /** The next moment to visit. Compared with the moment itself, not the start of its clip, so repeated presses move on. */
    fun next(moments: List<Double>, direction: Int, at: Double, now: Span?, quick: Double): Double? {
        val here = when {
            now == null -> at
            // So close to the beginning of the video that less than usual fits in front of it.
            now.start <= 0 -> min(quick * 0.65, now.end - quick * 0.35)
            else -> now.start + quick * 0.65
        }
        return if (direction > 0) moments.firstOrNull { it > here + 1 } else moments.lastOrNull { it < here - 1 }
    }

    /** A close-up that leaves some room around the clip. */
    fun fitStrip(length: Double) = max(10.0, min(length * 1.8, max(30.0, length * 1.2)))

    /** From one second up to the whole video. */
    fun zoom(span: Double, duration: Double) = span.coerceIn(min(1.0, duration), duration)

    /** Which seconds a strip of [span] seconds shows, keeping the clip in view when it fits. */
    fun window(center: Double, span: Double, range: Span, duration: Double): Double {
        var start = center - span / 2
        start = if (range.length <= span) min(range.start, max(start, range.end - span))
            else min(range.end - span, max(start, range.start))
        return start.coerceIn(0.0, max(0.0, duration - span))
    }
}
