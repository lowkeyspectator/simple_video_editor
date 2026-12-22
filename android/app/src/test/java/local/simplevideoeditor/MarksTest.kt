package local.simplevideoeditor

import kotlin.math.min
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

/** Choosing a clip: where it begins and ends, what the strip shows, and which loud moment comes next. */
class MarksTest {
    private fun same(start: Double, end: Double, got: Span) {
        assertEquals("start of $got", start, got.start, 1e-9)
        assertEquals("end of $got", end, got.end, 1e-9)
    }

    @Test fun startHere() {
        same(40.0, 48.0, Marks.startAt(40.0, null, 8.0))
        // A new start keeps the end.
        same(43.0, 48.0, Marks.startAt(43.0, Span(40.0, 48.0), 8.0))
        same(20.0, 48.0, Marks.startAt(20.0, Span(40.0, 48.0), 8.0))
        // After the end, or so close to it that nothing would be left, a new clip begins.
        same(50.0, 58.0, Marks.startAt(50.0, Span(40.0, 48.0), 8.0))
        same(47.95, 55.95, Marks.startAt(47.95, Span(40.0, 48.0), 8.0))
    }

    @Test fun endHere() {
        same(40.0, 48.0, Marks.endAt(48.0, null, 8.0))
        same(40.0, 45.0, Marks.endAt(45.0, Span(40.0, 48.0), 8.0))
        same(40.0, 90.0, Marks.endAt(90.0, Span(40.0, 48.0), 8.0))
        same(22.0, 30.0, Marks.endAt(30.0, Span(40.0, 48.0), 8.0))
        same(32.05, 40.05, Marks.endAt(40.05, Span(40.0, 48.0), 8.0))
    }

    @Test fun clipsStayInsideTheVideo() {
        // "Add last 8 seconds" after three seconds adds those three.
        same(0.0, 3.0, Marks.clamp(3.0 - 8, 3.0, 100.0))
        same(96.0, 100.0, Marks.clamp(96.0, 104.0, 100.0))
        same(0.0, 100.0, Marks.clamp(-5.0, 500.0, 100.0))
        // An edge dragged past the other one, or past the end of the video, still leaves something to see.
        same(50.0, 50.1, Marks.clamp(50.0, 45.0, 100.0))
        same(99.9, 100.0, Marks.clamp(130.0, 140.0, 100.0))
    }

    @Test fun loudMomentsAreMostlyWhatCameBefore() {
        val r = Marks.around(100.0, 8.0)
        assertEquals(8.0, r.length, 1e-9)
        assertTrue("$r", 100 - r.start > r.end - 100 && r.end > 102)
    }

    /** Presses "next loud moment" until there are none left. */
    private fun visit(moments: List<Double>, direction: Int, from: Double, quick: Double, duration: Double): List<Double> {
        val seen = ArrayList<Double>()
        var now: Span? = null
        while (seen.size <= moments.size) {
            val next = Marks.next(moments, direction, from, now, quick) ?: break
            seen += next
            now = Marks.around(next, quick).let { Marks.clamp(it.start, it.end, duration) }
        }
        return seen
    }

    @Test fun everyLoudMomentIsVisitedOnce() {
        val moments = listOf(3.0, 16.0, 30.0, 42.0, 200.0, 297.0)
        for (quick in Marks.quickLengths) {
            assertEquals("forward, $quick s at a time", moments, visit(moments, 1, 0.0, quick, 300.0))
            assertEquals("back, $quick s at a time", moments.reversed(), visit(moments, -1, 300.0, quick, 300.0))
        }
    }

    @Test fun loudMomentsAreLookedForFromHere() {
        val moments = listOf(20.0, 45.0, 70.0)
        assertEquals(45.0, Marks.next(moments, 1, 30.0, null, 8.0)!!, 0.0)
        assertEquals(20.0, Marks.next(moments, -1, 30.0, null, 8.0)!!, 0.0)
        assertNull(Marks.next(moments, 1, 80.0, null, 8.0))
        assertNull(Marks.next(moments, -1, 10.0, null, 8.0))
        assertNull(Marks.next(emptyList(), 1, 10.0, null, 8.0))
        // A clip of one's own counts from about where its moment would be, wherever the video is.
        assertEquals(45.0, Marks.next(moments, 1, 90.0, Span(20.0, 40.0), 8.0)!!, 0.0)
        assertEquals(20.0, Marks.next(moments, 1, 90.0, Span(0.0, 40.0), 8.0)!!, 0.0)
    }

    /** What the strip shows once a clip is chosen. */
    private fun view(clip: Span, duration: Double): Span {
        val span = Marks.zoom(Marks.fitStrip(clip.length), duration)
        val start = Marks.window((clip.start + clip.end) / 2, span, clip, duration)
        return Span(start, start + span)
    }

    @Test fun bothEdgesOfAClipAreInSight() {
        for (duration in listOf(0.5, 6.0, 45.0, 600.0, 7200.0)) for (wanted in listOf(0.1, 8.0, 90.0, 200.0, 3600.0)) for (place in listOf(0.0, 0.3, 1.0)) {
            val length = min(wanted, duration)
            val clip = Span((duration - length) * place, (duration - length) * place + length)
            val v = view(clip, duration)
            assertTrue("$v is inside a video of $duration s", v.start >= 0 && v.end <= duration + 1e-9)
            assertTrue("$v shows $clip of $duration s", v.start <= clip.start + 1e-9 && v.end >= clip.end - 1e-9)
        }
    }

    @Test fun thereIsRoomToMakeAClipLonger() {
        for (length in listOf(0.5, 8.0, 30.0, 90.0, 400.0)) {
            val clip = Span(1000.0, 1000 + length)
            val v = view(clip, 3600.0)
            assertTrue("$v around $clip", clip.start - v.start > length * 0.09 && v.end - clip.end > length * 0.09)
        }
    }

    @Test fun zoomingStopsAtOneSecondAndAtTheWholeVideo() {
        assertEquals(1.0, Marks.zoom(0.01, 600.0), 0.0)
        assertEquals(15.0, Marks.zoom(15.0, 600.0), 0.0)
        assertEquals(600.0, Marks.zoom(1e6, 600.0), 0.0)
        assertEquals(0.4, Marks.zoom(0.01, 0.4), 0.0)
        assertEquals(0.4, Marks.zoom(30.0, 0.4), 0.0)
    }

    @Test fun theStripMovesNoFurtherThanNeeded() {
        assertEquals("the clip is in sight already", 85.0, Marks.window(100.0, 30.0, Span(90.0, 98.0), 600.0), 1e-9)
        assertEquals(80.0, Marks.window(100.0, 30.0, Span(80.0, 88.0), 600.0), 1e-9)
        assertEquals(96.0, Marks.window(100.0, 30.0, Span(118.0, 126.0), 600.0), 1e-9)
        assertEquals("not past the end", 570.0, Marks.window(598.0, 30.0, Span(590.0, 600.0), 600.0), 1e-9)
        // A clip that is longer than the strip fills it.
        assertEquals(50.0, Marks.window(40.0, 30.0, Span(50.0, 200.0), 600.0), 1e-9)
        assertEquals(85.0, Marks.window(100.0, 30.0, Span(50.0, 200.0), 600.0), 1e-9)
        assertEquals(170.0, Marks.window(300.0, 30.0, Span(50.0, 200.0), 600.0), 1e-9)
    }
}
