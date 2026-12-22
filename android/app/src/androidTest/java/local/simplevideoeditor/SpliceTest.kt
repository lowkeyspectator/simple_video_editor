package local.simplevideoeditor

import android.media.MediaFormat
import android.net.Uri
import androidx.core.net.toUri
import androidx.test.ext.junit.runners.AndroidJUnit4
import java.io.File
import kotlin.math.abs
import kotlin.math.roundToInt
import org.junit.After
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Before
import org.junit.Test
import org.junit.runner.RunWith

/**
 * Joining clips without re-encoding anything, as on a phone that can't make pictures which go with the recording (the
 * others have [PatchTest]): every packet is unchanged, every join plays, and sound stays in step.
 */
@RunWith(AndroidJUnit4::class)
class SpliceTest {
    @Before fun noCodecs() { Maker.usable = { false } }
    @After fun allCodecsAgain() { Maker.usable = { true } }

    private fun piece(name: String, start: Double, end: Double) = Piece(Look.uri(name), start, end, name)

    private fun join(pieces: List<Piece>): Pair<Uri, List<Double>> {
        val out = File.createTempFile("joined", ".mp4", Look.app.cacheDir)
        val (length, starts) = Look.write(out) { file -> Splice(Look.app).use { it.join(pieces, file) } }
        assertEquals(length, Look.length(out.toUri(), "video/"), 0.05)
        return out.toUri() to starts
    }

    /**
     * The result's packets all come from the sources, ignoring the one byte that marks a cut in HEVC. When the sources
     * have different picture settings, every key picture has its own in front, and otherwise none has.
     */
    private fun assertCopied(result: Uri, vararg sources: String) {
        for (kind in listOf("video/", "audio/")) {
            val tracks = sources.mapNotNull { Look.track(Look.uri(it), kind) }
            val track = Look.track(result, kind) ?: continue
            if (kind == "video/" && tracks.any { t -> t.format.getByteBuffer("csd-0") != tracks[0].format.getByteBuffer("csd-0") }) {
                val hevc = track.format.getString(MediaFormat.KEY_MIME) == "video/hevc"
                val known = tracks.flatMap { t -> t.packets.map { Look.essence(it.bytes, hevc) } }.toSet()
                val header = Look.settings(track.format.getByteBuffer("csd-0")!!.let { b -> ByteArray(b.remaining()).also(b.duplicate()::get) }, hevc).map { it.asList() }
                for (p in track.packets) {
                    val settings = Look.settings(p.bytes, hevc)
                    assertEquals("only key pictures bring their settings, at ${p.time}", p.key, settings.isNotEmpty())
                    // Apple's HEVC decoder only knows those in the header.
                    if (hevc) assertTrue("the settings at ${p.time} are in the header too", header.containsAll(settings.map { it.asList() }))
                    assertTrue("a picture at ${p.time} was changed", Look.essence(p.bytes, hevc) in known)
                }
                if (hevc) {
                    val numbers = header.map { val b = it.toByteArray(); val k = kind(b[0], true); k to Bits(b).number(k) }
                    assertEquals("every recording has its own numbers", numbers.distinct(), numbers)
                    assertEquals(3 * tracks.size, numbers.size)
                }
                continue
            }
            val known = tracks.flatMap { it.packets }.groupBy { it.bytes.size }
            for (p in track.packets) {
                val same = known[p.bytes.size]?.any { k -> k.bytes.indices.count { k.bytes[it] != p.bytes[it] } <= if (p.key && kind == "video/") 1 else 0 }
                assertTrue("a $kind packet at ${p.time} was changed", same == true)
            }
        }
    }

    private val rates = mapOf("camera.mp4" to 30, "simple.mp4" to 25, "open.mp4" to 25, "simple-hevc.mp4" to 30, "apple-encoder.mp4" to 30, "android-encoder.mp4" to 25)

    private fun checkJoin(name: String, vararg cuts: Pair<Double, Double>) { checkJoin(cuts.map { piece(name, it.first, it.second) }) }

    /** Returns the file, and the frames of each clip in it. */
    private fun checkJoin(pieces: List<Piece>): Pair<Uri, List<List<Look.Frame>>> {
        val check = Splice(Look.app).use { it.check(pieces) }
        assertNull(check.problem)
        val (file, starts) = join(pieces)
        assertCopied(file, *pieces.map { it.title }.distinct().toTypedArray())
        assertEquals(1, Look.descriptions(file, "vide"))
        assertTrue("nothing to hide in the picture", Look.edits(file, "vide").all { it == 0L })
        assertTrue("sound for Apple's players", Look.rolls(file))
        Look.track(file, "video/")!!.let { t ->
            // Without this Apple's players can't jump to the pictures just before some key pictures.
            if (t.format.getString(MediaFormat.KEY_MIME) == "video/hevc") assertEquals("the kinds of key pictures", t.packets.withIndex().filter { it.value.key }.map { (i, p) ->
                i + 1 to Look.units(p.bytes).map { kind(it[0], hevc = true) }.first { it < 32 }
            }, Look.keys(file))
        }
        val first = pieces.mapIndexed { n, p -> ((p.start - check.early[n]) * rates[p.title]!!).roundToInt() }
        val clips = ArrayList<List<Look.Frame>>()
        for (system in listOf(false, true)) {
            val frames = Look.frames(file, system).filter { it.time >= -SLACK }
            assertTrue("frames come out in order", frames.zipWithNext().all { (a, b) -> b.time > a.time })
            // Which source frame should be on screen at each moment?
            var i = 0
            clips.clear()
            pieces.forEachIndexed { n, p ->
                val fps = rates[p.title]!!
                val end = if (n + 1 < starts.size) starts[n + 1] else Double.MAX_VALUE
                val shown = ArrayList<Look.Frame>()
                while (i < frames.size && frames[i].time.seconds < end - 0.002) shown += frames[i++]
                assertEquals("clip $n begins with the right frame (system=$system)", first[n], shown.first().number)
                assertEquals("clip $n has every frame", shown.indices.map { first[n] + it }, shown.map { it.number })
                assertTrue("clip $n reaches its end", shown.last().number >= (p.end * fps).roundToInt() - 1)
                assertTrue("clip $n doesn't run on", shown.last().number <= (p.end * fps).roundToInt() + 4)
                shown.forEachIndexed { k, f -> assertEquals(starts[n] + k.toDouble() / fps, f.time.seconds, 0.002) }
                clips += shown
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
        return file to clips
    }

    @Test fun cameraClips() = checkJoin("camera.mp4", 2.3 to 5.1, 10.0 to 12.5, 7.5 to 8.2, 15.9 to 20.0)
    @Test fun openHevcClips() = checkJoin("open.mp4", 1.0 to 3.4, 8.2 to 11.0, 4.0 to 6.52, 13.0 to 16.0)
    @Test fun oneClip() = checkJoin("camera.mp4", 6.7 to 9.3)
    @Test fun wholeVideo() = checkJoin("open.mp4", 0.0 to 16.0)

    /** Two recordings with different picture settings take turns, and one decoder then jumps between them, as players do. */
    private fun checkMix(a: String, b: String, vararg cuts: Pair<Double, Double> = arrayOf(2.0 to 4.4, 1.7 to 4.6, 5.0 to 7.5, 0.0 to 2.0)): Uri {
        val (file, clips) = checkJoin(cuts.mapIndexed { i, (start, end) -> piece(if (i % 2 == 0) a else b, start, end) })
        // Where to go in which clip.
        val spots = listOf(1 to 0.5, 0 to 0.6, 3 to 0.95, 2 to 0.1, 1 to 0.0, 1 to 0.2, 0 to 0.0, 2 to 0.9, 3 to 0.0, 3 to 0.4, 0 to 0.8)
            .map { (n, part) -> clips[n].let { it[(it.size * part).toInt()] } }
        assertEquals(spots.map { it.number }, Look.jumps(file, spots.map { it.time.seconds }))
        // Whichever recording a decoder begins with, its settings have to count at once.
        for (s in spots) assertEquals("the first jump, to ${s.time}", listOf(s.number), Look.jumps(file, listOf(s.time.seconds)))
        return file
    }

    @Test fun clipsFromTwoCameras() {
        // The header has to announce the more demanding recording, though it comes second.
        val header = Look.track(checkMix("simple.mp4", "camera.mp4"), "video/")!!.format.getByteBuffer("csd-0")!!
        assertEquals(100, header.get(5).toInt())
        checkMix("camera.mp4", "simple.mp4")
    }

    @Test fun clipsFromTwoHevcCameras() {
        checkMix("open.mp4", "simple-hevc.mp4")
        checkMix("simple-hevc.mp4", "open.mp4")
    }

    @Test fun clipsFromTwoMakersHevcCameras() {
        val cuts = arrayOf(1.0 to 2.6, 0.5 to 2.5, 2.9 to 3.8, 3.3 to 4.0)
        checkMix("apple-encoder.mp4", "android-encoder.mp4", *cuts)
        checkMix("android-encoder.mp4", "apple-encoder.mp4", *cuts)
    }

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
        assertEquals("ten bits", Splice.Problem.PICTURE, why(piece("open.mp4", 1.0, 2.0), piece("deep.mp4", 0.0, 1.0)))
        assertEquals("already joined by another app", Splice.Problem.PICTURE, why(piece("two-settings.mp4", 0.0, 1.0)))
        assertNull(why(piece("deep.mp4", 0.0, 1.0)))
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
