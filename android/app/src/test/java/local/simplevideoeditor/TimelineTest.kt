package local.simplevideoeditor

import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Test

class TimelineTest {
    @Test fun framesInView() {
        assertEquals(0..9, frames(Span(0.0, 60.0), 60.0, 6.0))
        assertEquals("what is only partly there counts", 1..3, frames(Span(7.0, 20.0), 60.0, 6.0))
        assertEquals("the last one may be cut off", 0..10, frames(Span(0.0, 61.0), 61.0, 6.0))
    }

    @Test fun viewSwingsPastTheEnds() {
        assertEquals(0..9, frames(Span(-0.4, 60.7), 60.0, 6.0))
        assertTrue(frames(Span(70.0, 80.0), 60.0, 6.0).isEmpty())
    }

    @Test fun closedVideoHasNoFrames() {
        // From minus infinity to nothing took so long that the app stopped responding.
        assertTrue(frames(Span(-0.01, 8.0), 0.0, 0.0).isEmpty())
        assertTrue(frames(Span(0.0, 8.0), 0.0, 0.0).isEmpty())
        assertTrue(frames(Span(3.0, 8.0), 0.0, 0.0).isEmpty())
    }
}
