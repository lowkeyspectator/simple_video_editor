package local.simplevideoeditor

import android.graphics.ImageFormat
import android.media.ImageReader
import android.os.Handler
import android.os.HandlerThread
import androidx.annotation.OptIn
import androidx.core.net.toUri
import androidx.media3.common.util.UnstableApi
import androidx.media3.exoplayer.audio.AudioSink
import androidx.media3.exoplayer.audio.ForwardingAudioSink
import androidx.test.ext.junit.runners.AndroidJUnit4
import java.io.Closeable
import java.nio.ByteBuffer
import java.nio.ByteOrder
import kotlin.math.abs
import kotlin.math.max
import kotlin.math.min
import kotlin.math.pow
import kotlin.math.roundToInt
import kotlin.math.roundToLong
import kotlin.math.sqrt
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

/** "Play all" with music and fades has to sound and look like the finished video. */
@OptIn(UnstableApi::class)
@RunWith(AndroidJUnit4::class)
class PlayedTest : Finishing() {
    /** Notes down everything that goes to the loudspeaker, and what the player takes to be heard at the moment. */
    private class Tap(private val phone: AudioSink) : ForwardingAudioSink(phone) {
        private val pieces = ArrayList<Pair<Long, ShortArray>>()
        private var heard = 0L
        private var at = 0L

        /** Everything since the last jump, from the player's time [first] on. A hole or a repetition would show in [breaks]. */
        class Notes(val first: Long, val samples: ShortArray, val breaks: List<Double>)

        override fun handleBuffer(buffer: ByteBuffer, time: Long, count: Int): Boolean {
            val from = buffer.position()
            val copy = buffer.duplicate().order(ByteOrder.nativeOrder())
            val all = phone.handleBuffer(buffer, time, count)
            if (buffer.position() > from) {
                copy.limit(buffer.position())
                synchronized(this) { pieces += time to copy.asShortBuffer().let { b -> ShortArray(b.remaining()).also { b.get(it) } } }
            }
            return all
        }

        override fun getCurrentPositionUs(ended: Boolean): Long {
            val now = phone.getCurrentPositionUs(ended)
            if (now != AudioSink.CURRENT_POSITION_NOT_SET) synchronized(this) { heard = now; at = System.nanoTime() }
            return now
        }

        override fun flush() { synchronized(this) { pieces.clear(); heard = 0 }; phone.flush() }

        /** The player's time that can be heard now. */
        @Synchronized fun now(): Double? = if (heard == 0L) null else heard / 1e6 + (System.nanoTime() - at) / 1e9

        @Synchronized fun notes(): Notes {
            val all = ShortArray(pieces.sumOf { it.second.size })
            val breaks = ArrayList<Double>()
            var n = 0
            for ((time, part) in pieces) {
                val off = (time - pieces[0].first) / 1e6 - n / 2 / 48_000.0
                if (abs(off) > 1e-4) breaks += off
                part.copyInto(all, n)
                n += part.size
            }
            return Notes(pieces.firstOrNull()?.first ?: 0, all, breaks)
        }
    }

    /** A screen that reads the frame's number from the picture. */
    private class Eye : Closeable {
        private val thread = HandlerThread("eye").apply { start() }
        private val screen = ImageReader.newInstance(320, 180, ImageFormat.YUV_420_888, 6)
        val surface get() = screen.surface!!
        @Volatile var last = -1
        init {
            screen.setOnImageAvailableListener({ r ->
                r.acquireNextImage()?.use { image ->
                    val y = image.planes[0]
                    last = (0 until 16).fold(0) { number, bit ->
                        val px = image.cropRect.left + ((bit + 0.5) / 16 * image.cropRect.width()).toInt()
                        val py = image.cropRect.top + (0.12 * image.cropRect.height()).toInt()
                        number shl 1 or (if (y.buffer.get(py * y.rowStride + px * y.pixelStride).toInt() and 0xff > 126) 1 else 0)
                    }
                }
            }, Handler(thread.looper))
        }
        override fun close() { screen.close(); thread.quit() }
    }

    private lateinit var tap: Tap
    private val main = Eye()
    private val over = Eye()
    private val steps = ArrayList<Double>()     // the player's time less the place in the reel, measured again and again

    @After fun close() { Deck.around = { it }; main.close(); over.close() }

    private fun run(seconds: Long = 60, test: suspend (Deck) -> Unit) = runBlocking {
        withContext(Dispatchers.Main) {
            Deck.around = { Tap(it).also { tap = it } }
            val deck = Deck(Look.app) { throw AssertionError("The player failed", it) }
            deck.show(main.surface)
            deck.leaving.show(over.surface)
            val clock = CoroutineScope(Dispatchers.Main)
            clock.launch {
                while (true) {
                    deck.tick()
                    if (deck.playing) tap.now()?.let { steps += it - deck.time }
                    delay(8)
                }
            }
            try { withTimeout(seconds * 1000) { test(deck) } } finally { clock.cancel(); deck.release() }
        }
    }

    private suspend fun Deck.open(shots: List<Shot>, finish: Finish, at: Double = 0.0, play: Boolean = false) {
        val seams = Seams(finish.fade, shots.map { it.duration })
        val song = finish.music?.let { Song.find(Look.app, it, copies) }
        open(shots.mapIndexed { i, s -> Deck.Part(Piece(s.path.toUri(), s.start, s.end, s.title), seams.starts[i], s.pace, s.loudness) }, at, play, finish.fade, song)
        steps.clear()
        if (play) while (time <= at) delay(4)
    }

    private suspend fun Deck.until(t: Double, why: String) {
        val began = System.nanoTime()
        while (time < t && playing) { assertTrue("$why: still at $time", System.nanoTime() - began < 20e9); delay(4) }
    }

    /** Compares what was played since the last jump with the finished video. */
    private fun same(what: String, wanted: Look.Heard, least: Double, limit: Double = 0.12) {
        val notes = tap.notes()
        assertEquals("$what: holes or repetitions", emptyList<Double>(), notes.breaks)
        // Where in the reel it was, by the player's own clock.
        val begins = notes.first / 1e6 - steps.sorted()[steps.size / 2]
        val from = (begins * 48_000).roundToInt()
        val count = min(notes.samples.size / 2, (wanted.seconds * 48_000).toInt() - from)
        assertTrue("$what: only ${count / 48_000.0} s were played", count / 48_000.0 > least)
        fun off(shift: Int, step: Int): Double {
            var wrong = 0.0; var all = 0.0
            for (n in 960 until count - 960 step step) {
                val w = wanted.at(from + n + shift)
                wrong += (notes.samples[n * 2] / 32768.0 - w).pow(2); all += w * w
            }
            return sqrt(wrong / all)
        }
        val best = (-1440..1440).minBy { off(it, 31) }
        println("$what: from $begins, ${count / 48_000.0} s, ${best / 48.0} ms apart, off by ${off(best, 1)}")
        assertTrue("$what: ${best / 48.0} ms apart", abs(best) < 48 * 20)
        assertTrue("$what: off by ${off(best, 1)}", off(best, 1) < limit)
    }

    private val clips get() = listOf(shot("camera.mp4", 1.0, 4.15), shot("silent.mp4", 1.0, 3.0), shot("open.mp4", 7.8, 11.0, volume = 0.5))

    @Test fun soundsLikeTheFinishedVideo() {
        for ((fade, with) in listOf(Fade.NONE to true, Fade.BLACK to false, Fade.CROSS to true)) {
            val finish = Finish(fade, if (with) music else null)
            val wanted = Look.hear(render(clips, finish))
            val end = Seams(fade, clips.map { it.duration }).end
            run { deck ->
                deck.open(clips, finish, play = true)
                deck.until(end, "$fade")
                while (deck.playing) delay(4)
                assertEquals("$fade: the end", end, deck.time, 0.05)
                same("$fade in one go", wanted, end - 0.1)
            }
        }
    }

    @Test fun staysInStepThroughJumpsAndPauses() {
        val finish = Finish(Fade.CROSS, music)
        val wanted = Look.hear(render(clips, finish))
        run(100) { deck ->
            deck.open(clips, finish)
            delay(300)
            for (to in listOf(4.4, 0.8, 2.9, 6.3, 5.0)) {
                deck.seek(to)
                steps.clear()
                if (!deck.playing) deck.play()
                deck.until(to + 1, "from $to")
                same("from $to", wanted, 0.9)
            }
            // Pausing in the middle, and going on.
            deck.seek(1.0)
            deck.until(1.8, "before a pause")
            repeat(3) {
                deck.pause()
                delay(250)
                val at = deck.time
                delay(150)
                assertEquals("stands still", at, deck.time, 0.0)
                steps.clear()
                deck.play()
                deck.until(at + 1, "after pause $it")
            }
            same("through pauses", wanted, 3.5)
        }
    }

    @Test fun fasterWithItsMusic() = run { deck ->
        deck.open(clips, Finish(Fade.BLACK, music), play = true)
        deck.until(0.5, "starts")
        deck.go(2f)
        val began = System.nanoTime()
        val from = deck.time
        deck.until(5.0, "faster")
        val took = (System.nanoTime() - began) / 1e9
        assertEquals("twice as fast", (deck.time - from) / 2, took, 0.35)
        assertEquals("nothing missing", emptyList<Double>(), tap.notes().breaks)
    }

    /** Which frame of the footage belongs on screen at [t]: from the clip that is leaving, and the one that comes in. */
    private fun belongs(shots: List<Shot>, seams: Seams, t: Double, i: Int) = (shots[i].start + (t - seams.starts[i]) * shots[i].pace) * if ("open" in shots[i].title) 25 else 30

    @Test fun clipsReallyCross() {
        val shots = listOf(shot("camera.mp4", 1.0, 4.0), shot("upright.mp4", 1.0, 3.0), shot("camera.mp4", 5.0, 9.0, speed = 2.0), shot("camera.mp4", 12.0, 14.0))
        val seams = Seams(Fade.CROSS, shots.map { it.duration })
        run(100) { deck ->
            class Sight(val t: Double, val new: Int, val old: Int, val opacity: Float)
            var problems = ""
            // A busy computer gets a few tries.
            repeat(4) {
                deck.open(shots, Finish(Fade.CROSS), play = true)
                val seen = ArrayList<Sight>()
                while (deck.playing) { seen += Sight(deck.time, main.last, over.last, deck.leaving.opacity); delay(8) }
                problems = ""
                for (i in 1..3) {
                    val start = seams.starts[i]; val end = start + seams.overlap(i)
                    // On its side, a picture has its number somewhere else.
                    val old = if (i == 2) emptyList() else seen.filter { it.t in start - 0.02..end - 0.02 }.map { it.old - belongs(shots, seams, it.t, i - 1) }.sorted()
                    val covered = seen.filter { it.t in start - 0.02..end }
                    if (covered.any { it.opacity == 0f && it.t < end - 0.01 }) problems += " nothing at $start;"
                    if (old.isNotEmpty() && old[old.size / 2] !in -4.0..4.0) problems += " at $start the old picture is ${old[old.size / 2]} frames ahead;"
                    covered.zipWithNext { a, b -> if (b.opacity > a.opacity) problems += " it comes back at ${b.t};" }
                }
                val still = seen.filter { s -> (1..3).none { s.t in seams.starts[it] - 0.06..seams.starts[it] + seams.overlap(it) + 0.02 } }
                if (still.any { it.opacity > 0 }) problems += " something is left at ${still.first { it.opacity > 0 }.t};"
                println("crossing:$problems")
                if (problems.isEmpty()) return@run
            }
            throw AssertionError(problems)
        }
    }

    @Test fun stoppingInTheMiddleOfACrossfade() {
        val shots = listOf(shot("camera.mp4", 1.0, 4.0), shot("camera.mp4", 8.0, 10.0), shot("camera.mp4", 5.0, 9.0, speed = 2.0))
        val seams = Seams(Fade.CROSS, shots.map { it.duration })
        run(100) { deck ->
            deck.open(shots, Finish(Fade.CROSS))
            suspend fun both(t: Double, i: Int) {
                val wanted = listOf(belongs(shots, seams, t, i - 1), belongs(shots, seams, t, i)).map { (it - 0.02).roundToLong().toInt() }
                for (n in 0 until 100) { if (abs(over.last - wanted[0]) <= 1 && abs(main.last - wanted[1]) <= 1 && deck.leaving.opacity > 0) break; delay(20) }
                delay(100)
                assertEquals("the clip before at $t", wanted[0].toDouble(), over.last.toDouble(), 1.0)
                assertEquals("the clip at $t", wanted[1].toDouble(), main.last.toDouble(), 1.0)
                assertEquals("how much is left at $t", 1 - (t - seams.starts[i]) / seams.overlap(i), deck.leaving.opacity.toDouble(), 0.05)
            }
            for ((t, i) in listOf(2.75 to 1, 4.2 to 2, 2.6 to 1)) { deck.seek(t); both(t, i) }
            // One frame after the other.
            repeat(3) { deck.step(1); delay(400); both(deck.time, 1) }
            deck.seek(1.0)
            delay(300)
            assertEquals("nothing of it is left", 0f, deck.leaving.opacity, 0f)
            // Going on from there.
            deck.seek(2.7)
            both(2.7, 1)
            deck.play()
            while (deck.time < 2.8) delay(4)
            assertTrue("it fades on", deck.leaving.opacity in 0.05f..0.65f)
            while (deck.time < 3.1) delay(4)
            assertEquals("until it is gone", 0f, deck.leaving.opacity, 0f)
        }
    }
}
