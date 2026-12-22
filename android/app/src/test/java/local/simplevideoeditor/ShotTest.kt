package local.simplevideoeditor

import java.time.LocalDateTime
import java.util.Locale
import java.util.TimeZone
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNotEquals
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

class ShotTest {
    private fun shot(start: Double, end: Double, speed: Double? = null, volume: Double? = null) =
        Shot(path = "content://videos/1", title = "Final", start = start, end = end, sourceDuration = 100.0, sourceSize = 1000, speed = speed, volume = volume)

    @Test fun speedChangesHowLongAClipLasts() {
        assertEquals(8.0, shot(10.0, 18.0).duration, 1e-9)
        assertEquals(16.0, shot(10.0, 18.0, speed = 0.5).duration, 1e-9)
        assertEquals(4.0, shot(10.0, 18.0, speed = 2.0).duration, 1e-9)
        assertEquals("the footage stays the same", 8.0, shot(10.0, 18.0, speed = 2.0).length, 1e-9)
        // A damaged list must not stop the reel or make it last forever.
        assertEquals(80.0, shot(10.0, 18.0, speed = 0.0).duration, 1e-9)
        assertEquals(0.0, shot(18.0, 10.0).duration, 0.0)
    }

    @Test fun volumeStaysWithinReason() {
        assertEquals(1.0, shot(0.0, 1.0).loudness, 0.0)
        assertEquals(0.25, shot(0.0, 1.0, volume = 0.25).loudness, 0.0)
        assertEquals(0.0, shot(0.0, 1.0, volume = -3.0).loudness, 0.0)
        assertEquals(1.0, shot(0.0, 1.0, volume = 7.0).loudness, 0.0)
    }

    @Test fun onlyChangedClipsNeedReencoding() {
        assertFalse(shot(0.0, 4.0).adjusted)
        assertFalse(shot(0.0, 4.0, speed = 1.0, volume = 1.0).adjusted)
        assertTrue(shot(0.0, 4.0, speed = 0.5).adjusted)
        assertTrue(shot(0.0, 4.0, volume = 0.0).adjusted)
    }

    @Test fun aCopyServesAClipForAsLongAsItHoldsAllOfIt() {
        val s = shot(12.0, 20.0)
        val copy = SafeCopy("a.mp4", offset = 10.0, duration = 12.0)
        assertTrue(copy.covers(s))
        // Frames don't fall on whole numbers, so a sliver less is still all of it.
        assertTrue(SafeCopy("a.mp4", 12.02, 7.95).covers(s))
        assertFalse("begins too late", SafeCopy("a.mp4", 12.2, 10.0).covers(s))
        assertFalse("ends too early", SafeCopy("a.mp4", 10.0, 9.8).covers(s))
        assertFalse("made longer than the copy", copy.covers(s.copy(end = 22.5)))
        // After splitting a clip, one copy serves both halves.
        assertTrue(copy.covers(s.copy(end = 15.0)) && copy.covers(s.copy(id = newId(), start = 15.0)))
    }

    @Test fun everyClipHasItsOwnName() = assertNotEquals(shot(0.0, 1.0).id, shot(0.0, 1.0).id)

    @Test fun clocks() {
        assertEquals("0:00", clock(0.0))
        assertEquals("0:09", clock(9.4))
        assertEquals("1:00", clock(59.5))
        assertEquals("39:37", clock(2377.0))
        assertEquals("1:00:00", clock(3599.6))
        assertEquals("1:02:05", clock(3725.0))
        assertEquals("0:03.4", clock(3.4, tenths = true))
        assertEquals("not 0.2, which is what the computer makes of it", "0:00.3", clock(0.1 + 0.2, tenths = true))
        assertEquals("0:00.3", clock(0.3, tenths = true))
        assertEquals("a clock never runs ahead", "0:59.9", clock(59.99, tenths = true))
        assertEquals("0:00", clock(-4.0))
        assertEquals("–", clock(Double.NaN))
        assertEquals("–", clock(Double.POSITIVE_INFINITY))
    }

    private fun title(file: String, recorded: LocalDateTime? = null) = VideoName(file, recorded, Locale.UK).title

    @Test fun downloadedVideos() {
        val n = VideoName("Final⧸Replay [dQw4w9WgXcQ] 1080p [clip 39m37s-1h7m0s].mp4")
        assertEquals("Final/Replay", n.title)
        assertEquals("dQw4w9WgXcQ", n.videoId)
        assertEquals(2377.0, n.clipStart!!, 0.0)
        assertEquals("39:37 – 1:07:00", n.clipLabel)
        assertEquals("Party in 2160", title("Party in 2160 1080p60.mp4"))
        val plain = VideoName("Dad's 50th birthday.final.mov")
        assertEquals("Dad's 50th birthday.final", plain.title)
        assertNull(plain.videoId)
        assertNull(plain.clipLabel)
    }

    @Test fun camerasNameVideosAfterTheTime() {
        for (name in listOf("20260704_183012.mp4", "VID_20260704_183012.mp4", "VID_20260704_183012_842.mp4", "MOV_20260704_183012.mov", "20260704_183012~2.mp4"))
            assertEquals(name, "4 Jul 2026, 18:30", title(name))
        // Not every number is a time.
        assertEquals("VID_20261399_250000", title("VID_20261399_250000.mp4"))
        assertEquals("VID-20260704-WA0012", title("VID-20260704-WA0012.mp4"))
        assertEquals("IMG_4711", title("IMG_4711.MOV"))
    }

    @Test fun pixelPhonesUseGreenwichTime() {
        val zone = TimeZone.getDefault()
        try {
            TimeZone.setDefault(TimeZone.getTimeZone("America/New_York"))
            assertEquals("4 Jul 2026, 14:30", title("PXL_20260704_183012345.mp4"))
            assertEquals("the evening before", "31 Dec 2025, 20:15", title("PXL_20260101_011500000.TS.mp4"))
            assertEquals("4 Jul 2026, 18:30", title("VID_20260704_183012.mp4"))
        } finally { TimeZone.setDefault(zone) }
    }

    @Test fun namelessVideosGetTheirDate() {
        val then = LocalDateTime.of(2026, 7, 4, 18, 30)
        assertEquals("4 Jul 2026, 18:30", title("1000012345.mp4", then))
        assertEquals("1000012345", title("1000012345.mp4"))
        assertEquals("a real name is better than a date", "Party", title("Party.mp4", then))
        assertEquals(".mp4", title(".mp4"))
    }
}
