package local.simplevideoeditor

import android.net.Uri
import androidx.core.net.toUri
import androidx.test.ext.junit.runners.AndroidJUnit4
import java.io.File
import java.io.FileOutputStream
import kotlin.math.abs
import kotlin.math.roundToInt
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test
import org.junit.runner.RunWith

/** Joining clips without re-encoding: every packet is unchanged, every join plays, and sound stays in step. */
@RunWith(AndroidJUnit4::class)
class SpliceTest {
    private fun piece(name: String, start: Double, end: Double) = Piece(Look.uri(name), start, end, name)

    private fun join(pieces: List<Piece>): Pair<Uri, List<Double>> {
        val out = File.createTempFile("joined", ".mp4", Look.app.cacheDir)
        val (length, starts) = Splice(Look.app).use { it.join(pieces, FileOutputStream(out)) }
        assertEquals(length, Look.length(out.toUri(), "video/"), 0.05)
        return out.toUri() to starts
    }

    /** The packets of the result that also exist in the source, ignoring the one byte that marks a cut in HEVC. */
    private fun assertCopied(result: Uri, vararg sources: String) {
        for (kind in listOf("video/", "audio/")) {
            val known = sources.flatMap { Look.track(Look.uri(it), kind)?.packets ?: emptyList() }.groupBy { it.bytes.size }
            val made = Look.track(result, kind)?.packets ?: continue
            for (p in made) {
                val same = known[p.bytes.size]?.any { k -> k.bytes.indices.count { k.bytes[it] != p.bytes[it] } <= if (p.key && kind == "video/") 1 else 0 }
                assertTrue("a $kind packet at ${p.time} was changed", same == true)
            }
        }
    }

    private fun checkJoin(name: String, fps: Int, vararg cuts: Pair<Double, Double>) {
        val pieces = cuts.map { piece(name, it.first, it.second) }
        val check = Splice(Look.app).use { it.check(pieces) }
        assertNull(check.problem)
        val (file, starts) = join(pieces)
        assertCopied(file, name)
        assertTrue("nothing to hide in the picture", Look.edits(file, "vide").all { it == 0L })
        for (system in listOf(false, true)) {
            val frames = Look.frames(file, system).filter { it.time >= -SLACK }
            assertTrue("frames come out in order", frames.zipWithNext().all { (a, b) -> b.time > a.time })
            // Which source frame should be on screen at each moment?
            var i = 0
            pieces.forEachIndexed { n, p ->
                val from = ((p.start - check.early[n]) * fps).roundToInt()
                val end = if (n + 1 < starts.size) starts[n + 1] else Double.MAX_VALUE
                val shown = ArrayList<Look.Frame>()
                while (i < frames.size && frames[i].time.seconds < end - 0.002) shown += frames[i++]
                assertEquals("clip $n begins with the right frame (system=$system)", from, shown.first().number)
                assertEquals("clip $n has every frame", shown.indices.map { from + it }, shown.map { it.number })
                assertTrue("clip $n reaches its end", shown.last().number >= (p.end * fps).roundToInt() - 1)
                assertTrue("clip $n doesn't run on", shown.last().number <= (p.end * fps).roundToInt() + 4)
                shown.forEachIndexed { k, f -> assertEquals(starts[n] + k.toDouble() / fps, f.time.seconds, 0.002) }
            }
            assertEquals(frames.size, i)
        }
        // A tone starts every whole second of the source. It has to be where that second's frame is.
        val tones = Look.tones(file)
        val expected = pieces.flatMapIndexed { n, p ->
            val from = p.start - check.early[n]
            val end = if (n + 1 < starts.size) starts[n + 1] else Double.MAX_VALUE
            (0..60).map { it.toDouble() }.filter { it >= from + 0.05 && it <= p.end - 0.08 }.map { starts[n] + it - from }.filter { it < end }
        }
        for (e in expected) assertTrue("sound at $e, heard ${tones.minByOrNull { abs(it - e) }}", tones.any { abs(it - e) < 0.016 })
    }

    @Test fun cameraClips() = checkJoin("camera.mp4", 30, 2.3 to 5.1, 10.0 to 12.5, 7.5 to 8.2, 15.9 to 20.0)
    @Test fun openHevcClips() = checkJoin("open.mp4", 25, 1.0 to 3.4, 8.2 to 11.0, 4.0 to 6.52, 13.0 to 16.0)
    @Test fun oneClip() = checkJoin("camera.mp4", 30, 6.7 to 9.3)
    @Test fun wholeVideo() = checkJoin("open.mp4", 25, 0.0 to 16.0)

    @Test fun splitClipsJoinWithoutRepeating() {
        val (file, starts) = join(listOf(piece("camera.mp4", 3.0, 4.5), piece("camera.mp4", 4.5, 6.0)))
        assertEquals(1, starts.size)
        assertEquals((85 until 180).toList(), Look.frames(file).map { it.number })     // from the key frame at 2.833 s
    }

    @Test fun manyClipsStayInStep() {
        // Forty short cuts: any rounding that adds up would show by the end.
        val cuts = (0 until 40).map { val a = 0.37 + (it * 7 % 38) * 0.5; a to a + 0.62 }.toTypedArray()
        val pieces = cuts.map { piece("camera.mp4", it.first, it.second) }
        val (file, starts) = join(pieces)
        assertEquals(Look.length(file, "video/"), Look.length(file, "audio/"), 0.025)
        val frames = Look.frames(file)
        val tones = Look.tones(file).filter { t -> starts.none { abs(it - t) < 0.025 } }   // half a tone may cling to a cut
        assertTrue("only ${tones.size} tones", tones.size > 20)
        for (t in tones) {
            // Whatever frame is on screen when a tone starts must be the first one of a second.
            val shown = frames.last { it.time.seconds <= t + 0.017 }
            assertTrue("tone at $t during frame ${shown.number}", shown.number % 30 <= 1 || shown.number % 30 == 29)
        }
    }

    @Test fun silenceFillsClipsWithoutSound() {
        val pieces = listOf(piece("silent.mp4", 1.0, 2.5), piece("camera.mp4", 5.0, 7.0), piece("silent.mp4", 3.0, 4.0))
        val check = Splice(Look.app).use { it.check(pieces) }
        assertNull(check.problem)
        val (file, starts) = join(pieces)
        assertEquals(Look.length(file, "video/"), Look.length(file, "audio/"), 0.03)
        val tones = Look.tones(file)
        val first = starts[1] + check.early[1]      // the source's fifth second
        assertTrue("$tones", tones.any { abs(it - first) < 0.016 } && tones.any { abs(it - first - 1) < 0.016 })
        assertTrue("silence stays silent: $tones", tones.none { it < starts[1] - 0.02 || it > starts[2] + 0.02 })
    }

    @Test fun saysWhyClipsCannotBeJoined() {
        fun why(vararg p: Piece) = Splice(Look.app).use { it.check(p.toList()) }.problem
        assertEquals(Splice.Problem.SHAPE, why(piece("camera.mp4", 1.0, 2.0), piece("upright.mp4", 1.0, 2.0)))
        assertEquals(Splice.Problem.PICTURE, why(piece("camera.mp4", 1.0, 2.0), piece("open.mp4", 1.0, 2.0)))
    }

    @Test fun safeCopyKeepsTheRightSeconds() {
        for ((name, fps) in listOf("camera.mp4" to 30, "open.mp4" to 25, "upright.mp4" to 30, "silent.mp4" to 30)) {
            val file = File.createTempFile("copy", ".mp4", Look.app.cacheDir)
            val copy = Splice(Look.app).use { it.copy(piece(name, 2.7, 4.4), file) }
            assertCopied(file.toUri(), name)
            assertTrue(copy.offset <= 2.7 && copy.offset + copy.duration >= 4.4 - 0.001)
            for (f in Look.frames(file.toUri())) assertEquals("$name frame ${f.number}", f.number.toDouble() / fps, f.time.seconds + copy.offset, 0.002)
            Media.facts(Look.app, file.toUri()).let { assertEquals(name == "upright.mp4", it.tall) }
        }
    }
}
