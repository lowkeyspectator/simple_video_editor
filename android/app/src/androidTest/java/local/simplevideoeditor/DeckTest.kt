package local.simplevideoeditor

import android.graphics.ImageFormat
import android.media.ImageReader
import android.media.MediaCodec
import android.media.MediaCodecList
import android.media.MediaMuxer
import android.net.Uri
import android.os.Build
import android.os.Handler
import android.os.HandlerThread
import androidx.core.net.toUri
import androidx.test.ext.junit.runners.AndroidJUnit4
import java.io.File
import java.nio.ByteBuffer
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

    /** Android 10's own HEVC decoder gives blank or wrong pictures now and then, even without a player. Chips don't. */
    private val hevc = Build.VERSION.SDK_INT > 29 || MediaCodecList(MediaCodecList.REGULAR_CODECS).codecInfos.any {
        !it.isEncoder && it.isHardwareAccelerated && "video/hevc" in it.supportedTypes
    }
    private val videos = listOfNotNull("camera.mp4" to 30, if (hevc) "open.mp4" to 25 else null)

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

    private fun run(seconds: Long = 40, test: suspend (Deck) -> Unit) = runBlocking {
        withContext(Dispatchers.Main) {
            val deck = Deck(Look.app) { throw AssertionError("The player failed", it) }
            deck.show(screen.surface)
            val clock = CoroutineScope(Dispatchers.Main)
            clock.launch { while (true) { deck.tick(); delay(8) } }
            try { withTimeout(seconds * 1000) { test(deck) } } finally { clock.cancel(); deck.release() }
        }
    }

    private suspend fun shows(frame: Int, why: String) {
        for (i in 0 until 150) { if (last == frame) break; delay(20) }
        assertEquals(why, frame, last)
        delay(60)
        assertEquals("$why, and stays", frame, last)
    }

    /** Waits until time runs on past [from], and says how long that took. */
    private suspend fun Deck.runsOn(from: Double, why: String): Double {
        val began = System.nanoTime()
        while (time <= from + 0.02) {
            assertTrue("$why: still at $time, playing $playing", System.nanoTime() - began < 15e9)
            delay(4)
        }
        return (System.nanoTime() - began) / 1e9
    }

    /** Time has to run at the speed of [rate], with the picture that belongs to it. A busy computer gets a few tries. */
    private suspend fun Deck.inStep(fps: Double, rate: Float, why: String) {
        var found = ""
        repeat(6) {
            val from = time
            val began = System.nanoTime()
            val off = List(15) { delay(20); last!! / fps - time }.sorted()[7]
            val speed = (time - from) / ((System.nanoTime() - began) / 1e9) / rate
            // The test's screen gets frames up to 50 ms before a real one would show them. At double speed on Android 17, it is 95 to 175 ms in all.
            if (speed in 0.85..1.15 && off in -0.03 - 1 / fps..0.05 + 1 / fps + 0.05 * rate) return
            found += " speed $speed, picture ${(off * 1000).roundToInt()} ms ahead;"
        }
        throw AssertionError("$why is out of step:$found")
    }

    @Test fun opensAndMovesToTheFrame() = run { deck ->
        for ((name, fps) in videos) {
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
        for ((name, fps) in videos) {
            deck.open(Look.uri(name), 16.0, fps.toDouble(), 16 / 9f)
            shows(0, "$name opens at the start")
            synchronized(seen) { seen.clear() }
            deck.scrub(true)
            val began = System.nanoTime()
            var i = 0
            // A finger doesn't wait for the pictures, but they have to come all the same.
            while (synchronized(seen) { seen.distinct().size } < 7) {
                assertTrue("$name shows too few pictures on the way: ${synchronized(seen) { seen.toString() }}", System.nanoTime() - began < 10e9)
                deck.seek(1 + (i++ % 60) * 0.2, slack = 0.5)
                delay(16)
            }
            deck.scrub(false)
            deck.seek(12.8)
            shows((12.8 * fps).roundToInt(), "$name is exact once let go")
            assertEquals(12.8, deck.time, 0.001)
        }
    }

    /** Jumps in the middle of playing, at every speed and volume, with and without sound. */
    @Test fun jumpsWhilePlaying() = run(90) { deck ->
        val chance = Random(3)
        val waits = ArrayList<Double>()
        for ((name, fps) in videos.take(1) + ("silent.mp4" to 30) + videos.drop(1)) {
            val length = Look.length(Look.uri(name), "video/")
            deck.open(Look.uri(name), length, fps.toDouble(), 16 / 9f, play = true)
            deck.runsOn(0.0, "$name opens")
            repeat(36 / (videos.size + 1)) {
                val rate = Marks.rates.random(chance)
                val loud = Marks.levels.random(chance)
                val to = chance.nextDouble(0.0, length - 2.5)
                // Some jumps come right after each other, as when somebody taps on the timeline.
                repeat(chance.nextInt(3)) { deck.seek(chance.nextDouble(0.0, length - 2.5)); delay(chance.nextLong(0, 120)) }
                deck.go(rate)
                deck.adjust(1.0, loud)
                deck.seek(to)
                val what = "$name to $to at $rate×, volume $loud"
                waits += deck.runsOn(to, what)
                assertTrue("$what: landed at ${deck.time}", deck.time < to + 0.5)
                deck.inStep(fps.toDouble(), rate, what)
            }
        }
        waits.sort()
        println("jumps while playing: half took under ${waits[waits.size / 2]} s, the slowest ${waits.last()} s")
    }

    /** Six seconds of a recording whose picture or sound begins late, or whose sound stops for a while. */
    private fun uneven(picture: Double, sound: Double, silent: ClosedRange<Double>): Uri {
        val file = File(Look.app.cacheDir, "uneven-$picture-$sound-$silent.mp4")
        val muxer = MediaMuxer(file.path, MediaMuxer.OutputFormat.MUXER_OUTPUT_MPEG_4)
        val tracks = listOf("video/" to picture, "audio/" to sound).map { (kind, late) ->
            val t = Look.track(Look.uri("camera.mp4"), kind)!!
            val packets = t.packets.filter { it.time < 6_000_000 && (kind == "video/" || it.time.seconds !in silent) }
            Triple(muxer.addTrack(t.format), (late * 1e6).toLong(), packets)
        }
        muxer.start()
        val info = MediaCodec.BufferInfo()
        for ((track, late, packets) in tracks) for (p in packets) {
            info.set(0, p.bytes.size, p.time + late, if (p.key) MediaCodec.BUFFER_FLAG_KEY_FRAME else 0)
            muxer.writeSampleData(track, ByteBuffer.wrap(p.bytes), info)
        }
        muxer.stop()
        muxer.release()
        return file.toUri()
    }

    /** The player tells the time by the sound. Where there is none, it still has to go on frame by frame. */
    @Test fun missingSoundSkipsNoPictures() = run(60) { deck ->
        val none = 9.0..9.0
        for ((picture, sound, silent) in listOf(Triple(0.0, 1.5, none), Triple(0.0, 0.0, 1.0..2.2), Triple(0.5, 0.0, none), Triple(0.0, 0.0, none))) {
            val what = "picture from $picture, sound from $sound but not in $silent"
            deck.open(uneven(picture, sound, silent), 6.0, 30.0, 16 / 9f)
            shows(0, "$what: opens")
            synchronized(seen) { seen.clear(); seen += 0 }
            var before = deck.time
            deck.play()
            while (deck.time == before) delay(4)        // the first picture may come later than the first sound
            before = deck.time
            while (deck.time < 3) {
                assertTrue("$what: from $before to ${deck.time}", deck.time - before in -0.03..0.6)
                before = deck.time
                delay(8)
            }
            val all = synchronized(seen) { seen.toList() }
            val skipped = all.zipWithNext { a, b -> b - a }.max()
            println("$what: at most $skipped frames at once")
            assertTrue("$what: $skipped frames at once in $all", skipped < 20)
            assertEquals("$what: the picture at ${deck.time}", deck.time, last!! / 30.0 + picture, 0.2)
            // Jumping to where there is no sound is no different.
            for (to in listOf(0.7, 1.4)) {
                deck.seek(to)
                deck.runsOn(to, what)
                assertTrue("$what: lands at ${deck.time} instead of $to", deck.time < to + 0.4)
            }
            deck.pause()
        }
    }

    /** Another speed or volume in the middle of playing mustn't jump, stop or repeat anything. */
    @Test fun changesSpeedWithoutLosingThePlace() = run(60) { deck ->
        for (name in listOf("camera.mp4", "silent.mp4")) {
            deck.open(Look.uri(name), Look.length(Look.uri(name), "video/"), 30.0, 16 / 9f, play = true)
            deck.runsOn(0.0, name)
            for ((rate, loud) in listOf(2f to 1.0, 0.25f to 0.5, 1f to 0.0, 0.5f to 1.0, 1.5f to 0.25)) {
                val what = "$name at $rate×, volume $loud"
                deck.go(rate)
                deck.adjust(1.0, loud)
                val began = System.nanoTime()
                var before = deck.time
                var most = 0.0
                while (System.nanoTime() - began < 6e8) {
                    delay(8)
                    most = maxOf(most, deck.time - before)
                    assertTrue("$what: from $before to ${deck.time}", deck.time - before in -0.03..0.6)
                    before = deck.time
                }
                deck.inStep(30.0, rate, what)
            }
            // Pausing and stepping are exact at any speed.
            deck.pause()
            delay(200)
            val at = (deck.moment * 30).roundToInt()
            assertEquals("$name: the picture after a pause", at, last)
            for ((n, to) in listOf(1 to at + 1, -1 to at, -3 to at - 3)) { deck.step(n); shows(to, "$name: a step of $n") }
            deck.play()
            deck.runsOn((at - 3) / 30.0, "$name plays on")
            deck.inStep(30.0, 1.5f, "$name plays on")
        }
    }

    /** Before its screen is there, or without any, a video still opens, jumps and plays. */
    @Test fun worksWithoutAScreen() = run(60) { deck ->
        deck.show(null)
        deck.open(Look.uri("camera.mp4"), 20.0, 30.0, 16 / 9f, play = true)
        deck.runsOn(0.0, "opens")
        for (to in listOf(12.0, 3.0, 17.5, 8.0)) {
            deck.seek(to)
            assertEquals(to, deck.moment, 1e-6)
            deck.runsOn(to, "jumps to $to")
        }
        deck.show(screen.surface)
        deck.inStep(30.0, 1f, "the screen comes later")
        deck.pause()
        deck.seek(5.0)
        shows(150, "exact again")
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
        // Leaving the app right after a jump mustn't undo the jump.
        deck.seek(3.0)
        deck.rest()
        delay(600)
        assertEquals(3.0, deck.time, 0.001)
        assertEquals(3.0, deck.moment, 0.001)
        deck.wake()
        shows(90, "the jump is made after all")
        // Nor does it matter whether it was playing.
        deck.play()
        deck.runsOn(3.0, "plays")
        delay(300)
        deck.rest()
        delay(200)
        val at = deck.time
        deck.wake()
        shows((at * 30).roundToInt(), "the frame it was left at")
        assertEquals(at, deck.time, 0.001)
        assertTrue("stays paused", !deck.playing)
    }
}
