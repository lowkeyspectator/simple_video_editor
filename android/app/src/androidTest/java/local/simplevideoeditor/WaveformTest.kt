package local.simplevideoeditor

import android.media.MediaCodec
import android.media.MediaMuxer
import android.net.Uri
import android.util.Log
import androidx.annotation.OptIn
import androidx.compose.runtime.MonotonicFrameClock
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue
import androidx.compose.runtime.snapshots.Snapshot
import androidx.compose.ui.geometry.Size
import androidx.compose.ui.graphics.Canvas
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.ImageBitmap
import androidx.compose.ui.graphics.drawscope.CanvasDrawScope
import androidx.compose.ui.graphics.toPixelMap
import androidx.compose.ui.unit.Density
import androidx.compose.ui.unit.LayoutDirection
import androidx.core.net.toUri
import androidx.media3.common.util.MediaFormatUtil
import androidx.media3.common.util.UnstableApi
import androidx.media3.muxer.BufferInfo
import androidx.media3.muxer.FragmentedMp4Muxer
import androidx.test.ext.junit.runners.AndroidJUnit4
import java.io.File
import java.nio.ByteBuffer
import kotlin.math.abs
import kotlin.math.roundToInt
import kotlinx.coroutines.cancelAndJoin
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.first
import kotlinx.coroutines.flow.toList
import kotlinx.coroutines.launch
import kotlinx.coroutines.runBlocking
import kotlinx.coroutines.withTimeout
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Test
import org.junit.runner.RunWith

/** The sound under the trim strip: in step with the frames to within a few milliseconds, whatever the file looks like. */
@OptIn(UnstableApi::class)
@RunWith(AndroidJUnit4::class)
class WaveformTest {
    private fun hear(uri: Uri, blocks: IntRange, waves: Waves = Waves(Look.app)): Map<Int, Levels> =
        runBlocking { withTimeout(30_000) { waves.levels(uri, blocks).toList() } }.also { waves.rest() }.toMap()

    private fun blocks(uri: Uri) = Levels.blocks(Span(0.0, Look.length(uri, "video/")))

    /** When each tone begins, as the picture of the sound shows it: as loud as [Look.tones] takes for one. */
    private fun onsets(blocks: Map<Int, Levels>): List<Double> {
        val found = ArrayList<Double>()
        var loud = -1000
        for (n in blocks.keys.sorted()) for (i in 0 until Levels.COUNT) if (blocks[n]!!.at(i, 0) > 0.52f) {
            val at = n * Levels.COUNT + i
            if (at - loud > Levels.RATE / 10) found += at.toDouble() / Levels.RATE
            loud = at
        }
        return found
    }

    private fun assertInStep(name: String, expected: List<Double>, found: List<Double>) {
        Log.i("WaveformTest", "$name: ${found.zip(expected) { f, e -> ((f - e) * 10_000).roundToInt() / 10.0 }} ms off")
        assertEquals("$name: $expected and $found", expected.size, found.size)
        for ((e, f) in expected.zip(found)) assertTrue("$name: $f instead of $e", abs(f - e) <= 0.004)
    }

    @Test fun tonesAreWhereTheyAreHeard() {
        for (name in listOf("camera.mp4", "upright.mp4", "open.mp4", "simple.mp4", "simple-hevc.mp4", "deep.mp4", "cheers.mp4")) {
            val uri = Look.uri(name)
            val found = onsets(hear(uri, blocks(uri)))
            assertInStep(name, Look.tones(uri), found)
            // Every second of these begins with one, and so with its first frame.
            if (name != "cheers.mp4") assertInStep("$name, seconds", List(found.size) { it.toDouble() }, found)
        }
    }

    /** Beginning to listen in the middle must not change what is heard there. */
    @Test fun anyPartAloneIsTheSame() {
        for (name in listOf("camera.mp4", "cheers.mp4")) {
            val uri = Look.uri(name)
            val all = hear(uri, blocks(uri))
            assertEquals(blocks(uri).toList(), all.keys.toList())
            for ((n, whole) in all) {
                val alone = hear(uri, n..n)[n]!!
                for (i in 0 until Levels.COUNT) assertEquals("$name, block $n at $i", whole.at(i, 0), alone.at(i, 0), 0.02f)
            }
        }
    }

    @Test fun nothingForSilentVideos() {
        assertEquals(emptyMap<Int, Levels>(), hear(Look.uri("silent.mp4"), 0..0))
        assertEquals("nor for what isn't there", emptyMap<Int, Levels>(), hear(File("/nowhere.mp4").toUri(), 0..0))
    }

    @Test fun afterTheEndThereIsSilence() {
        val uri = Look.uri("upright.mp4")
        val blocks = hear(uri, 0..3)
        assertEquals(setOf(0, 1, 2, 3), blocks.keys)
        assertTrue(blocks[0]!!.at(0, Levels.GRAINS) > 0.5f)
        for (n in 1..3) assertEquals(0f, blocks[n]!!.at(0, Levels.GRAINS))
    }

    /** The safe copies that clips are trimmed in begin with a run-up to a key frame, and their sound with a part of a packet. */
    @Test fun copiesAreInStepToo() {
        for ((name, start) in listOf("camera.mp4" to 3.37, "simple-hevc.mp4" to 2.7, "upright.mp4" to 1.9)) {
            val file = File.createTempFile("copy", ".mp4", Look.app.cacheDir)
            try {
                val length = Look.length(Look.uri(name), "video/")
                val copy = Splice(Look.app).use { it.copy(Piece(Look.uri(name), start, length, name), file) }
                val seconds = (0..60).map { it - copy.offset }.filter { it > 0.01 && it < copy.duration - 0.3 }
                val found = onsets(hear(file.toUri(), blocks(file.toUri())))
                // A copy may begin within a tone.
                assertInStep("$name from $start", seconds, found.filter { it > 0.01 && it < copy.duration - 0.3 })
            } finally { file.delete() }
        }
    }

    // What files say about their sound

    private fun numbers(vararg n: Int): ByteArray = ByteBuffer.allocate(4 * n.size).apply { n.forEach(::putInt) }.array()
    private fun box(kind: String, content: ByteArray) = numbers(8 + content.size) + kind.toByteArray() + content
    private fun boxes(b: ByteArray): List<Pair<String, ByteArray>> = buildList {
        var at = 0
        while (at < b.size) { val n = ByteBuffer.wrap(b).getInt(at); add(String(b, at + 4, 4) to b.copyOfRange(at + 8, at + n)); at += n }
    }

    /** The same video, whose sound comes with other instructions: how long, from where in the recording. */
    private fun told(name: String, vararg edits: Pair<Int, Int>, check: (Uri) -> Unit) {
        val old = Look.asset(name).readBytes()
        // Its header is the last part, so nothing else has to move.
        var at = 0
        while (String(old, at + 4, 4) != "moov") at += ByteBuffer.wrap(old).let { b -> if (b.getInt(at) == 1) b.getLong(at + 8).toInt() else b.getInt(at) }
        val list = numbers(0, edits.size) + edits.map { numbers(it.first, it.second, 1 shl 16) }.fold(ByteArray(0), ByteArray::plus)
        val movie = boxes(old.copyOfRange(at + 8, old.size)).map { (kind, content) ->
            if (kind != "trak" || boxes(content).none { (k, c) -> k == "mdia" && boxes(c).any { it.first == "hdlr" && String(it.second, 8, 4) == "soun" } }) box(kind, content)
            else box(kind, boxes(content).filter { it.first != "edts" || edits.isNotEmpty() }
                .map { (k, c) -> if (k == "edts") box(k, box("elst", list)) else box(k, c) }.fold(ByteArray(0), ByteArray::plus))
        }.fold(ByteArray(0), ByteArray::plus)
        val file = File.createTempFile("told", ".mp4", Look.app.cacheDir)
        try {
            file.writeBytes(old.copyOf(at) + box("moov", movie))
            check(file.toUri())
        } finally { file.delete() }
    }

    @Test fun followsWhatTheFileSays() {
        val second = 48_000
        val delay = 2112
        // The player leaves out the packets before a part, so its decoder has to get going within the [cold] first tones.
        fun check(name: String, uri: Uri, expected: List<Double>, cold: Int = 0, clock: Boolean = true) {
            val found = onsets(hear(uri, blocks(uri)))
            assertInStep(name, expected, found)
            if (clock) assertInStep("$name, to the player", Look.tones(uri).take(found.size).drop(cold), found.drop(cold))
            // Also from the middle.
            assertInStep("$name, second half", expected.filter { it >= Levels.LENGTH }, onsets(hear(uri, 1..1)))
        }
        told("camera.mp4", 20 * second to delay) { check("as recorded", it, List(20) { n -> n.toDouble() }) }
        told("camera.mp4") { check("nothing said", it, List(20) { n -> n + 0.044 }) }
        told("camera.mp4", 19 * second to delay + 14_400) { check("a little more left out", it, List(19) { n -> n + 0.7 }) }
        told("camera.mp4", 12 * second to delay + 7 * second + 4800) { check("a lot left out", it, List(12) { n -> n + 0.9 }) }
        told("camera.mp4", 14_400 to -1, 19 * second to delay) { check("begins later", it, List(19) { n -> n + 0.3 }, cold = 1) }
        told("camera.mp4", 5 * second to delay, 11 * second to delay + 15 * second / 2) {
            check("the middle left out", it, List(5) { n -> n.toDouble() } + List(11) { n -> n + 5.5 }, clock = false)
        }
    }

    /** Some recorders write a video in pieces, so that nothing is lost if they are stopped in the middle. */
    @Test fun videosInPieces() {
        val file = File.createTempFile("pieces", ".mp4", Look.app.cacheDir)
        try {
            file.outputStream().use { out ->
                val muxer = FragmentedMp4Muxer.Builder(out).build()
                val tracks = listOf("video/", "audio/").map { Look.track(Look.uri("camera.mp4"), it)!! }
                val ids = tracks.map { muxer.addTrack(MediaFormatUtil.createFormatFromMediaFormat(it.format)) }
                for ((i, p) in tracks.flatMapIndexed { i, t -> t.packets.map { i to it } }.sortedBy { it.second.time })
                    muxer.writeSampleData(ids[i], ByteBuffer.allocateDirect(p.bytes.size).apply { put(p.bytes); flip() }, BufferInfo(maxOf(0, p.time), p.bytes.size, if (p.key) 1 else 0))
                muxer.close()
            }
            val uri = file.toUri()
            val found = onsets(hear(uri, 0..1))
            assertTrue("$found", found.size >= 19)
            assertInStep("in pieces", Look.tones(uri), found)
            assertInStep("the second half", found.filter { it >= Levels.LENGTH }, onsets(hear(uri, 1..1)))
        } finally { file.delete() }
    }

    /** After twenty minutes, even the smallest mistake would have become a large one. */
    @Test fun longVideosAreInStepToTheEnd() {
        val sound = Look.track(Look.uri("camera.mp4"), "audio/")!!
        val packets = sound.packets.take(750).map { p -> ByteBuffer.allocateDirect(p.bytes.size).apply { put(p.bytes) } }     // 16 seconds, to the sample
        val file = File.createTempFile("long", ".mp4", Look.app.cacheDir)
        try {
            Look.write(file) { fd ->
                val muxer = MediaMuxer(fd, MediaMuxer.OutputFormat.MUXER_OUTPUT_MPEG_4)
                val track = muxer.addTrack(sound.format)
                muxer.start()
                val info = MediaCodec.BufferInfo()
                for (n in 0 until 75 * 750) packets[n % 750].let { info.set(0, it.capacity(), n * 1024 * 1_000_000L / 48_000, MediaCodec.BUFFER_FLAG_KEY_FRAME); muxer.writeSampleData(track, it, info) }
                muxer.stop()
                muxer.release()
            }
            val first = onsets(hear(file.toUri(), 0..0)).first()
            for (n in listOf(1, 60, 116)) {
                val found = onsets(hear(file.toUri(), n..n))
                val begin = n * Levels.LENGTH
                val seconds = (0..1200).map { it + first }.filter { it >= begin && it < begin + Levels.LENGTH }
                // One of them may have begun just before.
                assertInStep("after $begin s", seconds, found.filter { it > begin + 0.01 || seconds.first() < begin + 0.01 })
            }
        } finally { file.delete() }
    }

    // Working

    @Test fun comesPieceByPieceAndCanBeStopped() = runBlocking {
        val uri = Look.uri("cheers.mp4")
        val waves = Waves(Look.app)
        val begun = System.nanoTime()
        assertEquals(0, waves.levels(uri, 0..8).first().first)
        val first = (System.nanoTime() - begun) / 1_000_000
        val got = ArrayList<Int>()
        val job = launch { waves.levels(uri, 0..8).collect { got += it.first; if (it.first == 3) delay(60_000) } }
        withTimeout(10_000) { while (3 !in got) delay(5) }
        job.cancelAndJoin()
        // The next one doesn't have to wait for the one that isn't wanted any more.
        val again = System.nanoTime()
        assertEquals(setOf(0, 1), withTimeout(10_000) { waves.levels(Look.uri("camera.mp4"), 0..1).toList() }.map { it.first }.toSet())
        val next = (System.nanoTime() - again) / 1_000_000
        waves.rest()
        val all = System.nanoTime()
        assertEquals((0..8).toSet(), withTimeout(10_000) { waves.levels(uri, 0..8).toList() }.map { it.first }.toSet())
        Log.i("WaveformTest", "the first after $first ms, another video after $next ms, the rest after ${(System.nanoTime() - all) / 1_000_000} ms")
        waves.rest()
    }

    /** Moving back and forth in one open file, which has to be read again because little is kept. */
    @Test fun keepsWithinItsLimit() = runBlocking {
        val uri = Look.uri("cheers.mp4")
        val waves = Waves(Look.app, limit = 1)
        val all = waves.levels(uri, 0..8).toList().toMap()
        assertEquals((0..8).toSet(), all.keys)
        assertEquals(1, waves.kept)
        for (n in listOf(4, 0, 8, 1, 0)) {
            val again = waves.levels(uri, n..n).toList().single().second
            for (i in 0 until Levels.COUNT) assertEquals("block $n at $i", all[n]!!.at(i, 0), again.at(i, 0), 0.02f)
        }
        waves.rest()
    }

    private object Frames60 : MonotonicFrameClock {
        override suspend fun <R> withFrameNanos(onFrame: (Long) -> R): R { delay(16); return onFrame(System.nanoTime()) }
    }

    @Test fun listensOnlyToWhatIsShown() = runBlocking(Frames60) {
        val waves = Waves(Look.app)
        val wave = Waveform(waves, Look.uri("cheers.mp4"))
        var view by mutableStateOf(Span(30.0, 36.0))
        val job = launch { wave.follow(90.0, { view }) { 5 } }
        suspend fun until(kept: Int) { withTimeout(10_000) { while (waves.kept < kept) delay(20) }; delay(500); assertEquals(kept, waves.kept) }
        until(2)        // 20 to 41 seconds
        view = Span(60.0, 66.0); Snapshot.sendApplyNotifications()
        until(4)        // and 51 to 72
        view = Span(31.0, 37.0); Snapshot.sendApplyNotifications()
        until(4)
        // While a finger moves on and on, only the place where it stops counts.
        for (i in 0..15) { view = Span(80.0 - 5 * i, 84.0 - 5 * i); Snapshot.sendApplyNotifications(); delay(16) }
        until(6)        // from 3 to 11 seconds
        job.cancelAndJoin()
    }

    /** The loud bars stand at the seconds, at every zoom. */
    @Test fun drawsSoundWhereItIsHeard() = runBlocking(Frames60) {
        val wide = 1200f
        for ((name, view) in listOf("camera.mp4" to Span(2.0, 6.0), "camera.mp4" to Span(9.5, 11.5), "upright.mp4" to Span(0.6, 7.7), "camera.mp4" to Span(0.0, 20.0))) {
            val waves = Waves(Look.app)
            val wave = Waveform(waves, Look.uri(name))
            val density = Density(2f)
            val least = with(density) { Waveform.LEAST.toPx() }
            val job = launch { wave.follow(20.0, { view }) { Levels.grain(wide / (view.length * Levels.RATE), least) } }
            withTimeout(20_000) { while (waves.kept < Levels.blocks(view).count()) delay(20) }
            delay(600)      // until the bars have risen
            val image = ImageBitmap(wide.toInt(), 112)
            CanvasDrawScope().draw(density, LayoutDirection.Ltr, Canvas(image), Size(wide, 112f)) {
                drawRect(Color.Black)
                wave.run { draw(view, 0f, wide, 112f, 1f) }
            }
            job.cancelAndJoin()
            val pixels = image.toPixelMap()
            // Loud where a bar reaches far up.
            val high = 112 - 8 - 20 - 14
            val loud = (0 until wide.toInt()).filter { pixels[it, high].red > 0.5f }
            val begins = loud.filter { x -> (1..12).none { x - it in loud } }
            val each = wide / view.length.toFloat()
            val seconds = (0..20).filter { it >= view.start && it < view.end }.map { (it - view.start) * each }
            assertEquals("$name $view: $begins for $seconds", seconds.size, begins.size)
            for ((x, second) in begins.zip(seconds)) assertTrue("$name $view: $x instead of $second", abs(x - second) <= 2 * least)
        }
    }
}
