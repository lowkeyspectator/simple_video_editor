package local.simplevideoeditor

import kotlin.math.PI
import kotlin.math.abs
import kotlin.math.sin
import org.junit.Assert.assertArrayEquals
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Test

class RatesTest {
    /** A tone in the left channel and half as much of it in the right one, for as long as anyone asks. */
    private fun tone(pitch: Double, rate: Int) = { from: Long, to: Long ->
        ShortArray(((to - from) * 2).toInt()) { i -> (16_000 * sin(2 * PI * pitch * (from + i / 2) / rate) / (1 + i % 2)).toInt().toShort() }
    }

    @Test fun toneStaysTheSameTone() {
        for ((from, to) in listOf(44_100 to 48_000, 48_000 to 44_100, 22_050 to 48_000, 16_000 to 48_000, 96_000 to 48_000, 11_025 to 44_100)) {
            val got = Rates(from, to).turn(12_345, 5_000, tone(1000.0, from))
            for (n in 0 until 5_000) for (side in 0..1) {
                assertEquals("$from to $to, $n", 16_000 * sin(2 * PI * 1000 * (12_345 + n) / to) / (1 + side), got[n * 2 + side].toDouble(), 12.0)
            }
        }
    }

    @Test fun whatDoesNotFitIsLeftOut() {
        // Otherwise it would come back as a tone that was never there.
        val got = Rates(96_000, 48_000).turn(0, 5_000, tone(33_000.0, 96_000))
        assertTrue(got.maxOf { abs(it.toInt()) } < 20)
    }

    @Test fun piecesFitTogether() {
        val rates = Rates(44_100, 48_000)
        val sound = tone(777.0, 44_100)
        assertArrayEquals(rates.turn(0, 9_000, sound), rates.turn(0, 4_321, sound) + rates.turn(4_321, 4_679, sound))
    }

    @Test fun sameRateChangesNothing() {
        val sound = tone(3_000.0, 48_000)
        assertArrayEquals(sound(500, 900), Rates(48_000, 48_000).turn(500, 400, sound))
    }
}
