package local.simplevideoeditor

import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

/** The same rules as in the Mac app, so a reel is as long and fades in the same places wherever it is made. */
class FinishTest {
    private fun same(expected: List<Double>, actual: List<Double>) {
        assertEquals("$actual", expected.size, actual.size)
        for ((e, a) in expected.zip(actual)) assertEquals("$actual", e, a, 1e-9)
    }

    @Test fun plainCutsChangeNothing() {
        val s = Seams(Fade.NONE, listOf(4.0, 2.0, 0.3))
        same(emptyList(), s.joins)
        same(listOf(0.0, 4.0, 6.0), s.starts)
        assertEquals(6.3, s.end, 1e-9)
        for (i in 0..2) for (t in listOf(0.0, 0.1, 0.3)) assertEquals(1.0, s.level(i, t), 0.0)
        assertEquals(0.0, Seams(Fade.CROSS, emptyList()).end, 0.0)
        assertEquals("nothing to fade into", 4.0, Seams(Fade.CROSS, listOf(4.0)).end, 0.0)
        assertEquals(1.0, Seams(Fade.BLACK, listOf(4.0)).level(0, 0.0), 0.0)
    }

    @Test fun crossfadesOverlap() {
        val s = Seams(Fade.CROSS, listOf(4.0, 4.0))
        same(listOf(0.5), s.joins)
        same(listOf(0.0, 3.5), s.starts)
        assertEquals(7.5, s.end, 1e-9)
        assertEquals(0.0, s.overlap(0), 0.0)
        assertEquals(0.5, s.overlap(1), 0.0)
    }

    @Test fun shortClipsAreStillSeenOnTheirOwn() {
        val lengths = listOf(4.0, 2.0, 0.3, 2.0, 2.0)
        val s = Seams(Fade.CROSS, lengths)
        same(listOf(0.5, 0.1, 0.1, 0.5), s.joins)
        same(listOf(0.0, 3.5, 5.4, 5.6, 7.1), s.starts)
        assertEquals(9.1, s.end, 1e-9)
        for (i in lengths.indices) assertEquals("clip $i", 1.0, s.level(i, lengths[i] / 2), 0.0)
        same(s.joins, Seams(Fade.BLACK, lengths).joins)
        assertEquals("black takes no time away", lengths.sum(), Seams(Fade.BLACK, lengths).end, 1e-9)
    }

    @Test fun oneClipFadesAsTheOtherAppears() {
        val s = Seams(Fade.CROSS, listOf(4.0, 4.0))
        for (t in listOf(3.5, 3.6, 3.75, 3.99, 4.0)) assertEquals("$t", 1.0, s.level(0, t) + s.level(1, t - 3.5), 1e-9)
        assertEquals(0.5, s.level(0, 3.75), 1e-9)
        assertEquals(1.0, s.level(0, 3.5), 1e-9)
        assertEquals(0.0, s.level(1, 0.0), 1e-9)
        assertEquals("the reel doesn't fade in", 1.0, s.level(0, 0.0), 0.0)
        assertEquals("or out", 1.0, s.level(1, 4.0), 0.0)
    }

    @Test fun whatLiesUnderACrossfade() {
        assertTrue(Seams(Fade.BLACK, listOf(4.0, 4.0)).tails { 0.04 }.isEmpty() && Seams(Fade.CROSS, listOf(4.0)).tails { 0.04 }.isEmpty())
        for (lengths in listOf(listOf(4.0, 4.0), listOf(4.0, 0.12, 0.1, 0.3, 2.0, 0.7, 0.05, 0.05, 1.0), List(9) { 0.1 }))
            for (frames in listOf(listOf(1 / 30.0), listOf(1 / 60.0, 0.1), listOf(0.5, 0.01, 1e9))) {
                val s = Seams(Fade.CROSS, lengths)
                fun frame(i: Int) = frames[i % frames.size]
                val tails = s.tails(::frame)
                assertEquals(lengths.size - 1, tails.size)
                var at = 0.0
                for ((i, t) in tails.withIndex()) {
                    assertEquals(i, t.clip)
                    assertTrue("a gap of ${t.gap}", t.gap == 0.0 || t.gap >= 0.1 - 1e-9)
                    assertTrue("from ${t.from}", t.from >= 0)
                    at += t.gap + lengths[i] - t.from
                    // It ends with the join, but for nearly half a frame.
                    val late = at - (s.starts[i + 1] + s.joins[i])
                    val wanted = minOf(frame(i) * 0.45, s.joins[i] / 2)
                    if (t.from > 0) assertEquals(wanted, late, 1e-9) else assertTrue("$late", late in -1e-9..wanted + 1e-9)
                    assertTrue("there before it is needed", t.from <= lengths[i] - s.joins[i] - minOf(lengths[i] / 7, 0.09))
                }
            }
    }

    @Test fun blackIsBlackForAMoment() {
        val s = Seams(Fade.BLACK, listOf(4.0, 4.0))
        same(listOf(0.0, 4.0), s.starts)
        assertEquals(8.0, s.end, 0.0)
        // Half a second in all: 0.21 to go dark, 0.08 of black, and 0.21 to come back.
        for (t in listOf(0.0, 1.0, 3.75)) assertEquals("$t", 1.0, s.level(0, t), 1e-9)
        assertEquals(0.5, s.level(0, 4 - 0.5 / 12 - 0.5 * 5 / 24), 1e-9)
        for (t in listOf(3.96, 3.99, 4.0)) assertEquals("$t", 0.0, s.level(0, t), 0.0)
        for (t in listOf(0.0, 0.02, 0.04)) assertEquals("$t", 0.0, s.level(1, t), 0.0)
        assertEquals(0.5, s.level(1, 0.5 / 12 + 0.5 * 5 / 24), 1e-9)
        for (t in listOf(0.25, 2.0, 4.0)) assertEquals("$t", 1.0, s.level(1, t), 1e-9)
    }

    @Test fun musicFadesOutAtTheEnd() {
        val long = Seams(Fade.NONE, listOf(4.0, 6.0))
        assertEquals(1.0, long.under(0.0), 0.0)
        assertEquals(1.0, long.under(8.0), 1e-9)
        assertEquals(0.5, long.under(9.0), 1e-9)
        assertEquals(0.0, long.under(10.0), 0.0)
        val short = Seams(Fade.NONE, listOf(3.0))
        assertEquals("never for more than a third of it", 1.0, short.under(2.0), 1e-9)
        assertEquals(0.5, short.under(2.5), 1e-9)
    }

    @Test fun saysWhatACopyCannotHold() {
        val music = Music("music-1.mp3", "Song")
        assertNull(Finish().extras(3))
        assertNull("one clip has nothing to fade into", Finish(Fade.CROSS).extras(1))
        assertEquals(Finish.Extras.FADES, Finish(Fade.BLACK).extras(2))
        assertEquals(Finish.Extras.MUSIC, Finish(music = music).extras(3))
        assertEquals(Finish.Extras.MUSIC, Finish(Fade.CROSS, music).extras(1))
        assertEquals(Finish.Extras.BOTH, Finish(Fade.CROSS, music).extras(2))
    }

    @Test fun musicIsAsLoudAsRecordedUnlessItSays() {
        assertEquals(1.0, Music("f", "t").loudness, 0.0)
        assertEquals(0.5, Music("f", "t", 0.5).loudness, 0.0)
        assertTrue(Music("f", "t", -1.0).loudness == 0.0 && Music("f", "t", 7.0).loudness == 1.0)
    }
}
