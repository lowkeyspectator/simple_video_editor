package local.simplevideoeditor

import kotlin.math.PI
import kotlin.math.ceil
import kotlin.math.cos
import kotlin.math.max
import kotlin.math.min
import kotlin.math.roundToInt
import kotlin.math.sin

/** Turns sound from one number of samples a second into another. Each new one is worked out from the old ones around its place. */
class Rates(private val from: Int, private val to: Int) {
    private val common = generateSequence(from to to) { (a, b) -> b to a % b }.first { it.second == 0 }.first
    private val up = to / common
    private val down = from / common
    /** How many samples it needs on both sides. */
    private val reach = if (from == to) 0 else ceil(16.0 * max(1.0, from.toDouble() / to)).toInt()

    /** For every place between two samples, how much each of those around counts. Together they always make one. */
    private val shares = FloatArray(if (from == to) 0 else up * reach * 2).also { all ->
        val finest = min(1.0, to.toDouble() / from)       // what the new rate can't hold has to go
        if (from != to) for (place in 0 until up) {
            val some = DoubleArray(reach * 2) {
                val d = it - reach + 1 - place.toDouble() / up
                val x = PI * d * finest
                (if (d == 0.0) 1.0 else sin(x) / x) * (0.42 + 0.5 * cos(PI * d / reach) + 0.08 * cos(2 * PI * d / reach))
            }
            val sum = some.sum()
            for (k in some.indices) all[place * reach * 2 + k] = (some[k] / sum).toFloat()
        }
    }

    /** The old sample just before new sample [n]. */
    private fun before(n: Long) = Math.floorDiv(n * down, up.toLong())

    /** The [count] new samples from [start] on, in two channels. [cut] gives the old ones from one place to another. */
    fun turn(start: Long, count: Int, cut: (Long, Long) -> ShortArray): ShortArray {
        if (from == to) return cut(start, start + count)
        val first = before(start) - reach + 1
        val old = cut(first, before(start + count - 1) + reach + 1)
        val out = ShortArray(count * 2)
        for (n in 0 until count) {
            var i = ((before(start + n) - reach + 1 - first) * 2).toInt()
            val at = Math.floorMod((start + n) * down, up.toLong()).toInt() * reach * 2
            var left = 0f
            var right = 0f
            for (k in at until at + reach * 2) {
                left += shares[k] * old[i++]
                right += shares[k] * old[i++]
            }
            out[n * 2] = left.toSound()
            out[n * 2 + 1] = right.toSound()
        }
        return out
    }
}

/** A sample of 16 bits. What is too loud for that stays as loud as it can be. */
fun Float.toSound() = roundToInt().coerceIn(-32768, 32767).toShort()
