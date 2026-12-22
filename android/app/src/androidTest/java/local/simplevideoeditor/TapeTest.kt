package local.simplevideoeditor

import androidx.core.net.toUri
import androidx.test.ext.junit.runners.AndroidJUnit4
import java.io.File
import kotlin.math.PI
import kotlin.math.abs
import kotlin.math.atan2
import kotlin.math.cos
import kotlin.math.sin
import org.junit.Assert.assertArrayEquals
import org.junit.Assert.assertEquals
import org.junit.Assert.assertThrows
import org.junit.Assert.assertTrue
import org.junit.Test
import org.junit.runner.RunWith

/** Reading sound from any moment of a file. "music.m4a" is a tone of 441 Hz for two seconds, then nothing for one. */
@RunWith(AndroidJUnit4::class)
class TapeTest {
    private fun tape(name: String, endless: Boolean = false) = Tape(Look.app, Look.uri(name), endless)

    private fun same(what: String, a: ShortArray, b: ShortArray, slack: Int = 120) {
        assertEquals(a.size, b.size)
        val worst = a.indices.maxByOrNull { abs(a[it] - b[it]) } ?: return
        assertTrue("$what: ${a[worst]} and ${b[worst]} at ${worst / 2} of ${a.size / 2}", abs(a[worst] - b[worst]) <= slack)
    }

    @Test fun beginsWhereTheSoundBegins() = tape("music.m4a").use { t ->
        assertEquals(44_100, t.rate)
        assertEquals(0.0, t.begins, 0.0)
        val sound = t.cut(0, 44_100L * 4)
        for (side in 0..1) {
            // How far it is off, in samples.
            fun along(wave: (Double) -> Double) = (10_000 until 80_000).sumOf { sound[it * 2 + side] * wave(2 * PI * it / 100) }
            assertEquals(0.0, atan2(along(::cos), along(::sin)) / (2 * PI) * 100, 0.02)
        }
        assertEquals(88_200, (0 until 44_100 * 4).last { abs(sound[it * 2].toInt()) > 2_000 }, 60)
        assertEquals(132_300 / 44_100.0, t.length(), 0.0)
    }

    private fun assertEquals(wanted: Int, got: Int, slack: Int) = assertEquals(wanted.toDouble(), got.toDouble(), slack.toDouble())

    @Test fun everyMomentIsTheSameHoweverItIsReached() = tape("camera.mp4").use { through ->
        val all = through.cut(0, 48_000L * 12)
        tape("camera.mp4").use { jumping ->
            for (at in listOf(7.0, 1.5, 11.0, 0.0, 3.99, 3.9, 6.123456)) {
                val from = (at * 48_000).toLong()
                same("from $at", all.copyOfRange((from * 2).toInt(), (from * 2).toInt() + 40_000), jumping.cut(from, from + 20_000))
            }
        }
    }

    @Test fun startsOverWithoutAGap() {
        val once = tape("music.m4a").use { it.cut(0, 44_100L * 3) }
        tape("music.m4a", endless = true).use { t ->
            same("on and on", once + once + once.copyOf(88_200), t.cut(0, 44_100L * 7))
            // Far into it, and a little back again, as the player would.
            for (at in listOf(60.0, 59.99, 5.999, 6.0, 0.0, 8.5)) {
                val from = (at * 44_100).toLong()
                same("at $at", ShortArray(20_000) { once[(((from + it / 2) % (44_100 * 3)) * 2).toInt() + it % 2] }, t.cut(from, from + 10_000))
            }
        }
        // It may not know yet how long the file is.
        tape("music.m4a", endless = true).use { t -> same("at once", once.copyOfRange(44_100, 64_100), t.cut(44_100L * 30 + 22_050, 44_100L * 30 + 32_050)) }
    }

    @Test fun soundThatIsNotPacked() {
        val samples = ShortArray(60_000) { (it * 7 % 20_011 - 10_000).toShort() }
        Tape(Look.app, Look.wav("left.wav", 22_050, samples).toUri(), endless = true).use { t ->
            assertEquals(22_050, t.rate)
            for (at in listOf(0, 41_234, 1_000, 59_990, 185_000)) {
                assertArrayEquals("at $at", ShortArray(4_000) { samples[(at + it / 2) % 60_000] }, t.cut(at.toLong(), at + 2_000L))
            }
        }
        val both = Tape(Look.app, Look.wav("both.wav", 48_000, samples, channels = 2).toUri())
        both.use { t ->
            assertArrayEquals(samples.copyOfRange(20_000, 30_000), t.cut(10_000, 15_000))
            assertEquals(30_000 / 48_000.0, t.length(), 0.0)
            // There is nothing before the beginning or after the end.
            assertArrayEquals(ShortArray(20) + samples.copyOf(20), t.cut(-10, 10))
            assertArrayEquals(samples.copyOfRange(59_980, 60_000) + ShortArray(20), t.cut(29_990, 30_010))
            assertArrayEquals(ShortArray(20), t.cut(90_000, 90_010))
        }
    }

    @Test fun soundOfAVideoCanBeMusic() = tape("upright.mp4").use { t ->
        val sound = t.cut(0, 44_100L * 4)
        val loud = (0 until 44_100 * 4).filter { abs(sound[it * 2].toInt()) > 9_000 }
        for (second in 0..3) assertEquals(second * 44_100, loud.first { it > second * 44_100 - 2_000 }, 150)
        assertEquals(8.0, t.length(), 0.05)
    }

    @Test fun whatIsNotSoundIsRefused() {
        assertThrows(Exception::class.java) { tape("silent.mp4").close() }
        val nothing = File(Look.app.cacheDir, "nothing.m4a").apply { writeText("This is not music. ".repeat(500)) }
        assertThrows(Exception::class.java) { Tape(Look.app, nothing.toUri()).close() }
        assertThrows(Exception::class.java) { Tape(Look.app, Look.wav("empty.wav", 48_000, ShortArray(0)).toUri()).close() }
        assertThrows(Exception::class.java) { Tape(Look.app, File(Look.app.cacheDir, "gone.m4a").toUri()).close() }
    }
}
