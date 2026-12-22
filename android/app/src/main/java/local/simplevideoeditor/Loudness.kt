package local.simplevideoeditor

import kotlin.math.abs
import kotlin.math.log10
import kotlin.math.max
import kotlin.math.min

/** Finds the moments when the sound rises well above what is normal around it: a cheer, a laugh, a shot. */
object Loudness {
    const val STEP = 0.25   // seconds each level covers

    fun level(power: Double) = (10 * log10(max(power, 1e-8))).toFloat()

    /** Louder than the surrounding minute by at least 5 dB, spaced out, and only the best of them. */
    fun peaks(levels: FloatArray, step: Double = STEP): List<Double> {
        if (levels.size <= 8) return emptyList()
        val last = levels.size - 1
        val smooth = FloatArray(levels.size) { i ->
            var sum = 0f
            val a = max(0, i - 1)
            val b = min(last, i + 2)
            for (j in a..b) sum += levels[j]
            sum / (b - a + 1)
        }
        // The usual level, looked up once every five seconds of sound.
        val hop = max(1, (5 / step).toInt())
        val reach = (45 / step).toInt()
        val usual = (0..last step hop).map { i ->
            val near = smooth.copyOfRange(max(0, i - reach), min(last, i + reach) + 1)
            near.sort()
            near[near.size / 2]
        }
        val rise = FloatArray(levels.size) { smooth[it] - usual[it / hop] }
        val most = max(3, min(60, (levels.size * step / 60 * 1.5).toInt()))
        val gap = (12 / step).toInt()
        val chosen = ArrayList<Int>()
        for (i in rise.indices.filter { rise[it] >= 5 }.sortedByDescending { rise[it] }) {
            if (chosen.size == most) break
            if (chosen.all { abs(it - i) >= gap }) chosen += i
        }
        return chosen.sorted().map { it * step }
    }
}
