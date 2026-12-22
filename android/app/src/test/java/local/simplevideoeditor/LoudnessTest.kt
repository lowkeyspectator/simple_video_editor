package local.simplevideoeditor

import kotlin.math.abs
import kotlin.math.sin
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Test

class LoudnessTest {
    /** Minutes of ordinary sound, with noise at some of the seconds. */
    private fun sound(seconds: Int, vararg noise: Int, usual: Float = -40f, loud: Float = -15f) = FloatArray(seconds * 4) { i ->
        if (noise.any { i / 4 in it..it + 1 }) loud else usual + sin(i.toFloat()) * 1.5f
    }

    private fun check(expected: List<Int>, found: List<Double>) =
        assertTrue("$found", found.size == expected.size && expected.zip(found).all { (a, b) -> abs(a - b) <= 2 })

    @Test fun findsTheCheersAndNothingElse() = check(listOf(60, 150, 290), Loudness.peaks(sound(300, 60, 150, 290)))

    @Test fun findsThemAtTheVeryBeginningAndEnd() = check(listOf(0, 118), Loudness.peaks(sound(120, 0, 118)))

    @Test fun steadySoundHasNoMoments() {
        assertTrue(Loudness.peaks(FloatArray(2000) { -30f }).isEmpty())
        assertTrue("silence", Loudness.peaks(FloatArray(2000) { Loudness.level(0.0) }).isEmpty())
        assertTrue("no sound at all", Loudness.peaks(FloatArray(0)).isEmpty())
        assertTrue("too short to tell", Loudness.peaks(floatArrayOf(-40f, -40f, -10f, -40f)).isEmpty())
    }

    @Test fun loudMeansLouderThanAroundIt() {
        // A quiet talk, then a noisy hall. A cheer in the hall counts, the hall itself doesn't.
        val levels = sound(300, 60, usual = -50f, loud = -35f) + sound(300, 200, usual = -20f, loud = -8f)
        check(listOf(60, 500), Loudness.peaks(levels).filter { it < 250 || it > 350 })
    }

    @Test fun oneCheerIsOneMoment() {
        val found = Loudness.peaks(sound(300, 100, 103, 106, 109, 200))
        assertEquals("$found", 2, found.size)
        assertTrue("$found", found.zipWithNext().all { (a, b) -> b - a >= 12 })
    }

    @Test fun onlyTheBestOfALongMatch() {
        // Something every 20 seconds for an hour: far too much to look through.
        val levels = sound(3600, *IntArray(170) { 20 + it * 20 })
        for (best in listOf(1000, 2000, 3000)) for (i in 0..7) levels[best * 4 + i] = -5f
        val found = Loudness.peaks(levels)
        assertTrue("${found.size}", found.size in 30..60)
        assertTrue("in order", found == found.sorted())
        for (best in listOf(1000, 2000, 3000)) assertTrue("the loudest are among them", found.any { abs(it - best) <= 2 })
    }

    @Test fun levels() {
        assertEquals(0f, Loudness.level(1.0), 1e-4f)
        assertEquals(-20f, Loudness.level(0.01), 1e-4f)
        assertEquals("silence is a number too", -80f, Loudness.level(0.0), 1e-4f)
    }
}
