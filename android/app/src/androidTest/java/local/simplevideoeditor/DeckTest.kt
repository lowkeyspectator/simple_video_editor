package local.simplevideoeditor

import android.graphics.ImageFormat
import android.media.ImageReader
import android.os.Handler
import android.os.HandlerThread
import androidx.test.ext.junit.runners.AndroidJUnit4
import kotlin.math.abs
import kotlin.math.ceil
import kotlin.math.roundToInt
import kotlin.random.Random
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.cancel
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch
import kotlinx.coroutines.runBlocking
import kotlinx.coroutines.withContext
import kotlinx.coroutines.withTimeout
import org.junit.After
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Test
import org.junit.runner.RunWith

/** What the player really puts on screen. */
@RunWith(AndroidJUnit4::class)
class DeckTest {
    private val thread = HandlerThread("screen").apply { start() }
    private val screen = ImageReader.newInstance(320, 180, ImageFormat.YUV_420_888, 6)
    private val seen = ArrayList<Int>()
    private val last get() = synchronized(seen) { seen.lastOrNull() }

    init {
        screen.setOnImageAvailableListener({ r ->
            r.acquireNextImage()?.use { image ->
                val y = image.planes[0]
                var number = 0
                for (bit in 0 until 16) {
                    val px = image.cropRect.left + ((bit + 0.5) / 16 * image.cropRect.width()).toInt()
                    val py = image.cropRect.top + (0.12 * image.cropRect.height()).toInt()
                    number = number shl 1 or (if (y.buffer.get(py * y.rowStride + px * y.pixelStride).toInt() and 0xff > 126) 1 else 0)
                }
                synchronized(seen) { seen += number }
            }
        }, Handler(thread.looper))
    }

    @After fun close() { screen.close(); thread.quit() }

    private fun run(test: suspend (Deck) -> Unit) = runBlocking {
        withContext(Dispatchers.Main) {
            val deck = Deck(Look.app) { throw AssertionError("The player failed", it) }
            deck.show(screen.surface)
            val clock = CoroutineScope(Dispatchers.Main)
            clock.launch { while (true) { deck.tick(); delay(8) } }
            try { withTimeout(40_000) { test(deck) } } finally { clock.cancel(); deck.release() }
        }
    }

    private suspend fun shows(frame: Int, why: String) {
        for (i in 0 until 150) { if (last == frame) break; delay(20) }
        assertEquals(why, frame, last)
        delay(60)
        assertEquals("$why, and stays", frame, last)
    }

    @Test fun opensAndMovesToTheFrame() = run { deck ->
        for ((name, fps) in listOf("camera.mp4" to 30, "open.mp4" to 25)) {
            deck.open(Look.uri(name), if (fps == 30) 20.0 else 16.0, fps.toDouble(), 16 / 9f, at = 5.0)
            shows(5 * fps, "$name opens at five seconds")
            assertTrue(deck.visible)
            assertEquals(5.0, deck.moment, 0.001)
            var frame = 5 * fps
            for (n in listOf(1, 1, 1, -1, -1, -1, -1, 10, -25, 60, -1, 1)) {
                deck.step(n)
                frame += n
                shows(frame, "$name after moving $n frames")
                assertEquals(frame.toDouble() / fps, deck.moment, 0.001)
                assertEquals(frame.toDouble() / fps, deck.time, 0.001)
            }
            for (t in listOf(0.0, 3.333, 7.777, 12.34, 9.96)) {
                deck.seek(t)
                shows(ceil(t * fps - 0.03).toInt(), "$name at $t")
            }
            // Holding the button: steps come faster than frames can be shown.
            val from = (deck.moment * fps).roundToInt()
            repeat(20) { deck.step(1); delay(10) }
            shows(from + 20, "$name after twenty quick steps")
        }
    }

    @Test fun marksTheFrameOnScreenWhilePlaying() = run { deck ->
        deck.open(Look.uri("camera.mp4"), 20.0, 30.0, 16 / 9f, at = 2.0, play = true)
        delay(1500)
        assertTrue(deck.playing)
        repeat(8) {
            delay(170)
            val marked = deck.moment * 30
            // The test's screen gets frames up to 50 ms before a real one would show them.
            assertTrue("marked $marked while $last was next", last!! - marked in -0.01..3.01)
            assertEquals(deck.moment, deck.time, 0.12)
        }
        deck.pause()
        delay(200)
        assertEquals(last!!.toDouble(), deck.moment * 30, 0.01)
        assertEquals(deck.moment, deck.time, 0.0001)
    }

    @Test fun stopsAtTheEndOfAClip() = run { deck ->
        deck.open(Look.uri("camera.mp4"), 20.0, 30.0, 16 / 9f)
        shows(0, "opens at the start")
        deck.play(4.0, 5.5)
        delay(300)
        assertTrue(deck.playing)
        while (deck.playing) delay(20)
        shows(164, "the last frame of the clip")
        assertTrue("ran on to ${seen.max()}", seen.max() <= 168)
        // At the very end, play starts over.
        deck.seek(20.0)
        shows(599, "the last frame of the video")
        deck.play()
        delay(500)
        assertTrue("playing ${deck.playing} at ${deck.time}", deck.playing && deck.time in 0.05..2.0)
    }

    @Test fun draggingShowsTheLatestPlace() = run { deck ->
        deck.open(Look.uri("open.mp4"), 16.0, 25.0, 16 / 9f)
        shows(0, "opens at the start")
        deck.scrub(true)
        for (i in 0 until 60) { deck.seek(1 + i * 0.2, slack = 0.5); delay(16) }
        delay(200)
        assertTrue("shows frames on the way: $seen", synchronized(seen) { seen.distinct().size } > 6)
        deck.scrub(false)
        deck.seek(12.8)
        shows(320, "exact once let go")
        assertEquals(12.8, deck.time, 0.001)
    }

    private fun reel(vararg clips: Triple<Double, Double, Double>): List<Deck.Part> {
        var at = 0.0
        return clips.map { (a, b, pace) -> Deck.Part(Piece(Look.uri("camera.mp4"), a, b, ""), at, pace, 1.0).also { at = it.end } }
    }

    @Test fun reelPlaysEachClipInFull() = run { deck ->
        val parts = reel(Triple(2.3, 3.5, 1.0), Triple(10.2, 11.0, 1.0), Triple(5.0, 6.0, 2.0), Triple(15.5, 16.0, 1.0))
        deck.open(parts)
        shows(69, "the first clip's own start")
        assertEquals(3.0, deck.duration, 1e-6)
        val began = System.nanoTime()
        deck.play()
        val stops = ArrayList<Double>()
        while (deck.playing) { stops += deck.time; delay(8) }
        val took = (System.nanoTime() - began) / 1e9
        println("reel took $took, frames ${seen.size}")
        assertTrue("time only moves forward", stops.zipWithNext().all { (a, b) -> b >= a - 0.02 })
        val allowed = (69..104) + (306..329) + (150..179) + (465..479)
        val strange = seen.filter { it !in allowed }
        assertTrue("frames from outside the clips: $strange", strange.isEmpty())
        for ((a, b) in listOf(69 to 104, 306 to 329, 150 to 179, 465 to 479)) {
            val some = seen.filter { it in a..b }
            assertTrue("clip from $a begins with ${some.firstOrNull()}", some.first() - a <= 2)
            assertTrue("clip to $b ends with ${some.lastOrNull()}", b - some.last() <= 3)
        }
        assertTrue("took $took s", took < 6)
        // Going to a place in the reel lands in the right clip.
        deck.seek(1.2 + 0.4)
        shows(318, "the middle of the second clip")
        assertEquals(1, deck.index)
        deck.seek(2.0 + 0.25)
        shows(165, "the middle of the fast clip")
        assertEquals(2, deck.index)
        deck.step(-1)
        delay(300)
        assertEquals(2, deck.index)
    }

    /** Clips of every kind next to each other: with and without sound, other shapes, formats, speeds and volumes. */
    @Test fun reelNeverGetsStuck() = run { deck ->
        val chance = Random(7)
        repeat(12) { round ->
            var at = 0.0
            val parts = List(5) {
                val name = listOf("camera.mp4", "camera.mp4", "silent.mp4", "open.mp4", "upright.mp4").random(chance)
                val from = chance.nextDouble(0.0, 4.0)
                val pace = listOf(0.5, 1.0, 1.0, 1.5, 2.0).random(chance)
                val p = Piece(Look.uri(name), from, from + chance.nextDouble(0.2, 0.6) * pace, name)
                Deck.Part(p, at, pace, listOf(1.0, 1.0, 0.5, 0.0).random(chance)).also { at = it.end }
            }
            val what = "reel $round, " + parts.joinToString { "${it.piece.title} ${it.pace}× ${it.loudness}" }
            deck.open(parts)
            while (!deck.visible) delay(5)
            val began = System.nanoTime()
            deck.play()
            val clips = ArrayList<Int>()
            var last = 0.0
            while (deck.playing) {
                if (clips.lastOrNull() != deck.index) clips += deck.index
                assertTrue("$what jumps back from $last to ${deck.time}", deck.time >= last - 0.03)
                last = deck.time
                assertTrue("$what stops at ${deck.time} of ${deck.duration}", System.nanoTime() - began < (deck.duration + 4) * 1e9)
                delay(8)
            }
            val took = (System.nanoTime() - began) / 1e9
            println("$what lasts ${deck.duration}, took $took")
            assertEquals(what, listOf(0, 1, 2, 3, 4), clips)
            assertTrue("$what took $took instead of ${deck.duration}", took - deck.duration in -0.1..1.0)
        }
    }

    @Test fun carriesOnAfterARest() = run { deck ->
        deck.open(Look.uri("camera.mp4"), 20.0, 30.0, 16 / 9f, at = 8.0)
        shows(240, "opens")
        deck.rest()
        delay(200)
        assertEquals(8.0, deck.time, 0.001)
        deck.wake()
        deck.step(1)
        shows(241, "goes on from the same frame")
    }
}
