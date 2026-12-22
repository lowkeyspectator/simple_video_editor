package local.simplevideoeditor

import kotlin.math.max
import kotlin.math.min
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

/** Which exports are offered, and what comes out of them. */
class PlanTest {
    private fun cut(width: Int, height: Int, fps: Double = 30.0, seconds: Double = 10.0, megabits: Double = 40.0) =
        Cut(Facts(100.0, width, height, fps, hdr = false, hasSound = true, bitrate = megabits * 1e6), seconds)

    private fun size(plan: Plan, shape: Shape, lines: Int = 1080) = plan.recipe(Choice(lines, shape = shape)).let { it.width to it.height }

    @Test fun nothingIsChangedUnlessAsked() {
        assertTrue(Choice().original)
        assertFalse(Choice(1080).original)
    }

    @Test fun shapes() {
        val upright = Plan(listOf(cut(1080, 1920)))
        assertEquals(1080 to 1920, size(upright, Shape.AUTO))
        assertEquals(1920 to 1080, size(upright, Shape.WIDE))
        assertEquals(1080 to 1080, size(upright, Shape.SQUARE))
        assertEquals(1080 to 1350, size(upright, Shape.PORTRAIT))
        assertEquals(1080 to 1920, size(upright, Shape.TALL))
        assertEquals(720 to 1280, size(upright, Shape.AUTO, 720))
        // Wider than usual: as wide as other videos, and lower.
        val cinema = size(Plan(listOf(cut(2560, 1080))), Shape.AUTO)
        assertEquals(1920, cinema.first)
        assertEquals(810.0, cinema.second.toDouble(), 2.0)
    }

    @Test fun sidesAreEvenAndKeepTheShape() {
        for (ratio in listOf(0.42, 9 / 16.0, 0.75, 1.0, 4 / 3.0, 1.5, 16 / 9.0, 1.9, 2.39)) for (lines in Plan.HEIGHTS) {
            val (w, h) = Plan.canvas(ratio, lines)
            assertTrue("$w x $h", w % 2 == 0 && h % 2 == 0 && min(w, h) <= lines && max(w, h) <= lines * 16 / 9 + 1)
            assertEquals("$w x $h", ratio, w.toDouble() / h, ratio * 0.006)
        }
    }

    @Test fun mostOfTheReelDecidesTheShape() {
        assertEquals(16 / 9.0, Plan(listOf(cut(1080, 1920, seconds = 10.0), cut(1920, 1080, seconds = 20.0))).ratio, 1e-6)
        assertEquals(9 / 16.0, Plan(listOf(cut(1080, 1920, seconds = 20.0), cut(1920, 1080, seconds = 10.0))).ratio, 1e-6)
        assertEquals(4 / 3.0, Plan(listOf(cut(1920, 1080, seconds = 5.0), cut(640, 480, seconds = 4.0), cut(1440, 1080, seconds = 4.0))).ratio, 1e-6)
    }

    @Test fun sizesFollowTheFootage() {
        assertEquals(listOf(2160, 1440, 1080, 720, 480), Plan(listOf(cut(1280, 720), cut(3840, 2160))).heights)
        assertEquals(listOf(1080, 720, 480), Plan(listOf(cut(1920, 1080))).heights)
        assertEquals("1080p is what most places expect", listOf(1080, 720, 480), Plan(listOf(cut(640, 360))).heights)
        // Not every phone can make 4K.
        val small = Plan(listOf(cut(3840, 2160))) { w, h, _ -> w * h <= 1920 * 1080 }
        assertEquals(listOf(1080, 720, 480), small.heights)
        assertEquals(1080, small.closest)
    }

    @Test fun startsAtTheSizeOfTheFootage() {
        for ((lines, expected) in listOf(360 to 480, 480 to 480, 720 to 720, 1000 to 1080, 1072 to 1080, 1080 to 1080, 1088 to 1080, 2160 to 2160, 4320 to 2160))
            assertEquals("$lines", expected, Plan(listOf(cut(lines * 16 / 9, lines))).closest)
    }

    @Test fun framesAreNeverMadeUp() {
        assertEquals(listOf(24, 25, 30, 50), Plan(listOf(cut(1920, 1080, 59.94))).rates)
        assertEquals(listOf(24, 25), Plan(listOf(cut(1920, 1080, 29.97))).rates)
        assertEquals(emptyList<Int>(), Plan(listOf(cut(1920, 1080, 25.0))).rates)
        val slow = Plan(listOf(cut(1920, 1080, 30.0)))
        assertEquals(30, slow.recipe(Choice(1080)).fps)
        assertEquals(24, slow.recipe(Choice(1080, fps = 24)).fps)
        assertEquals("the choice was made for other footage", 30, slow.recipe(Choice(1080, fps = 50)).fps)
        assertEquals("slow motion plays at a rate every screen can show", 60, Plan(listOf(cut(1920, 1080, 240.0))).recipe(Choice(1080)).fps)
        assertEquals("the smoothest clip counts", 60, Plan(listOf(cut(1920, 1080, 30.0), cut(1920, 1080, 60.0))).recipe(Choice(1080)).fps)
    }

    @Test fun cropsOnlyToAShapeThatWasChosen() {
        val p = Plan(listOf(cut(1080, 1920)))
        assertTrue(p.recipe(Choice(1080, shape = Shape.SQUARE, fill = true)).crop)
        assertFalse(p.recipe(Choice(1080, shape = Shape.SQUARE)).crop)
        assertFalse(p.recipe(Choice(1080, fill = true)).crop)
    }

    @Test fun olderDevicesGetWhatTheyCanPlay() {
        val p = Plan(listOf(cut(1920, 1080)))
        val small = p.recipe(Choice(1080))
        val compatible = p.recipe(Choice(1080, compatible = true))
        assertTrue(small.hevc && !compatible.hevc)
        assertTrue("which takes more room to look as good", compatible.bitrate > small.bitrate)
        assertFalse("this phone can't make HEVC", Plan(listOf(cut(1920, 1080))) { _, _, hevc -> !hevc }.recipe(Choice(1080)).hevc)
        assertTrue("this phone can make nothing else", Plan(listOf(cut(3840, 2160))) { _, _, hevc -> hevc }.recipe(Choice(2160, compatible = true)).hevc)
    }

    @Test fun olderDevicesAreOnlyAChoiceIfItChangesSomething() {
        assertTrue(Plan(listOf(cut(1920, 1080))).both(Choice(1080)))
        assertFalse("this phone can't make HEVC", Plan(listOf(cut(1920, 1080))) { _, _, hevc -> !hevc }.both(Choice(1080)))
        val large = Plan(listOf(cut(3840, 2160))) { w, _, hevc -> hevc || w <= 1920 }
        assertFalse("nor H.264 this large", large.both(Choice(2160)))
        assertTrue(large.both(Choice(1080)))
    }

    @Test fun filesAreAsBigAsTheyNeedToBe() {
        fun bitrate(c: Cut, lines: Int, shape: Shape = Shape.AUTO) = Plan(listOf(c)).recipe(Choice(lines, shape = shape)).bitrate
        val good = cut(1920, 1080)
        assertEquals(8e6, bitrate(good, 1080).toDouble(), 1.0)
        assertTrue("smaller pictures, smaller files", Plan.HEIGHTS.map { bitrate(cut(3840, 2160), it) }.zipWithNext().all { (a, b) -> a > b })
        assertTrue("twice the frames need more, not twice as much", bitrate(cut(1920, 1080, 60.0), 1080) in 9_000_000..15_000_000)
        assertEquals("a square is a smaller picture", 8e6 * 9 / 16, bitrate(good, 1080, Shape.SQUARE).toDouble(), 1.0)
        // Footage that was squeezed before doesn't look better in a bigger file.
        assertEquals(6e6, bitrate(cut(1920, 1080, megabits = 3.0), 1080).toDouble(), 1.0)
        assertEquals("but isn't ruined either", 2e6, bitrate(cut(1920, 1080, megabits = 0.2), 1080).toDouble(), 1.0)
        assertEquals("nothing is known about the footage", 8e6, bitrate(cut(1920, 1080, megabits = 0.0), 1080).toDouble(), 1.0)
    }

    @Test fun saysHowBigTheFileWillBe() {
        val p = Plan(listOf(cut(1920, 1080, seconds = 45.0), cut(1920, 1080, seconds = 15.0)))
        assertEquals(60.0, p.seconds, 1e-9)
        assertEquals("a minute at 8 megabits, and its sound", 61.4e6, p.bytes(p.recipe(Choice(1080))).toDouble(), 0.1e6)
    }
}
