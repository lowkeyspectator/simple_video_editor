package local.simplevideoeditor

import android.content.Context
import kotlin.math.ceil
import kotlin.math.max
import kotlin.math.min
import kotlin.math.roundToInt

/** Guesses how long an export still takes, from how fast it has been lately. */
class TimeLeft {
    private class At(val time: Double, val progress: Double)

    private var began = At(0.0, 0.0)
    private var last: At? = null
    /** What the speed is worked out from. Its times are on a clock that nearly stops while nothing moves. */
    private val past = ArrayDeque<At>()
    private var counted = 0.0
    private var movedAt = 0.0
    private var higherSince: Double? = null
    private var holdUntil = 0.0

    /** Seconds to go, or null while it is too early to tell. It is calmer than the raw guess, so that the words don't flicker. */
    var seconds: Double? = null
        private set

    /** [progress] goes from 0 to 1. [now] is in seconds, on a clock that nobody can set. */
    fun add(progress: Double, now: Double) {
        val before = last
        last = At(now, progress)
        // After a new start or a sleep the old speed says nothing.
        if (before == null || progress < before.progress - 1e-6 || now - before.time !in 0.0..SLEPT) return begin(At(now, progress))
        val passed = now - before.time
        val full = (movedAt + PAUSE - before.time).coerceIn(0.0, passed)
        counted += full + (passed - full) * PAUSED
        val moved = progress > before.progress
        val gap = now - movedAt
        if (moved) movedAt = now
        if (progress <= past.first().progress) {
            // Getting ready takes a while, and says nothing about the speed.
            past[0] = At(counted, progress)
            movedAt = now
            return
        }
        past.addLast(At(counted, progress))
        while (past.size > 2 && counted - past[1].time >= WINDOW && progress - past[1].progress >= ENOUGH) past.removeFirst()
        val speed = (progress - past.first().progress) / (counted - past.first().time)
        val raw = max(1 - progress, 0.0) / speed
        val calm = seconds
        when {
            calm == null -> if (now - began.time >= 2 && progress - began.progress >= ENOUGH) seconds = raw
            progress >= 1 -> seconds = 0.0
            moved -> seconds = follow(calm, raw, min(gap, STILL), now)
            now - movedAt > STILL -> {
                // It stands still: the time left grows, slowly.
                seconds = calm + min(passed, now - movedAt - STILL) / 2
                higherSince = null
                holdUntil = now + SURE
            }
        }
    }

    /** Counts down, comes down soon when the guess is lower, and goes up only when the guess has been clearly higher for a while. */
    private fun follow(calm: Double, raw: Double, gone: Double, now: Double): Double {
        if (raw > calm * 1.25 + 3) {
            val since = higherSince ?: now.also { higherSince = it }
            if (now - since < SURE) return calm
            higherSince = null
            holdUntil = now + SURE
            return raw
        }
        higherSince = null
        return when {
            now < holdUntil -> calm
            raw < calm -> max(raw, min(calm - gone, calm + (raw - calm) / 4))
            else -> max(calm - gone / 2, 0.0)
        }
    }

    private fun begin(at: At) {
        began = at
        past.clear()
        past.addLast(At(0.0, at.progress))
        counted = 0.0
        movedAt = at.time
        higherSince = null
        holdUntil = 0.0
        seconds = null
    }

    private companion object {
        const val WINDOW = 20.0
        /** The least movement that tells a speed. A long export needs more than the window for it. */
        const val ENOUGH = 0.01 - 1e-9
        const val SLEPT = 3.0
        /** A pause longer than this hardly counts towards the speed, and how much of it still does. */
        const val PAUSE = 3.0
        const val PAUSED = 0.1
        const val STILL = 5.0
        const val SURE = 5.0
    }
}

/** What to say about the time left, before it is put into words. */
internal sealed interface Wait {
    data object Unknown : Wait
    data object Almost : Wait
    data class Seconds(val seconds: Int) : Wait
    data class Minutes(val minutes: Int) : Wait
    data class Hours(val hours: Int, val minutes: Int) : Wait
}

internal fun waiting(seconds: Double?): Wait {
    if (seconds == null || seconds > 24 * 60 * 60) return Wait.Unknown
    if (seconds < 5) return Wait.Almost
    if (seconds <= 50) return Wait.Seconds(ceil(seconds / 10).toInt() * 10)
    val minutes = max((seconds / 60).roundToInt(), 1)
    return if (minutes < 60) Wait.Minutes(minutes) else Wait.Hours(minutes / 60, minutes % 60)
}

/** The same in words, such as "About 2 minutes left". */
fun Context.timeLeft(seconds: Double?): String = when (val wait = waiting(seconds)) {
    Wait.Unknown -> getString(R.string.time_unknown)
    Wait.Almost -> getString(R.string.time_almost)
    is Wait.Seconds -> getString(R.string.time_seconds, wait.seconds)
    is Wait.Minutes -> resources.getQuantityString(R.plurals.time_minutes, wait.minutes, wait.minutes)
    is Wait.Hours -> if (wait.minutes == 0) getString(R.string.time_hours, wait.hours) else getString(R.string.time_hours_minutes, wait.hours, wait.minutes)
}
