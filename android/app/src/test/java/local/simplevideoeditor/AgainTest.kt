package local.simplevideoeditor

import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

/** Tells a decoder that hands over an old picture once more from a recording in which nothing moves. */
class AgainTest {
    private fun look(n: Int) = ByteArray(100) { (n * it).toByte() }
    private fun check(new: Int, vararg before: Int) = again(before.map(::look), look(new))

    @Test fun aNewPicture() {
        assertFalse(check(1))
        assertFalse(check(2, 1))
        assertFalse(check(4, 1, 2, 3))
    }

    @Test fun nothingMoves() {
        assertFalse(check(1, 1))
        assertFalse(check(1, 1, 1, 1))
        assertFalse(check(2, 1, 2, 2))
    }

    @Test fun anOldOne() {
        assertTrue(check(1, 1, 2))
        assertTrue(check(3, 1, 2, 3, 4, 5))
    }
}
