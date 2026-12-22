package local.simplevideoeditor

import android.net.Uri
import androidx.core.net.toUri
import androidx.test.ext.junit.runners.AndroidJUnit4
import java.io.File
import kotlin.math.abs
import kotlin.math.hypot
import kotlin.math.max
import kotlin.math.min
import kotlin.math.pow
import kotlin.math.sqrt
import kotlinx.coroutines.runBlocking
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertThrows
import org.junit.Assert.assertTrue
import org.junit.Test
import org.junit.runner.RunWith

/** Music and fades in the finished video, measured against the footage. */
@RunWith(AndroidJUnit4::class)
class FinishedTest : Finishing() {
    @Test fun musicUnderSilentClips() {
        val heard = Look.hear(render(listOf(shot("camera.mp4", 0.0, 5.0, volume = 0.0), shot("silent.mp4", 0.0, 5.0)), Finish(music = music)))
        for ((from, to) in listOf(0.0 to 1.99, 3.01 to 4.99, 6.01 to 7.99)) assertNear("music at $from", want, heard.loudness(from, to), 0.02)
        for (from in listOf(2.05, 5.05)) assertTrue("nothing at $from", heard.loudness(from, from + 0.9) < 0.001)
        // Each time through takes exactly three seconds, so it begins again at 3, 6 and 9.
        for (at in listOf(3.0, 6.0)) assertTrue("begins at $at", heard.loudness(at - 0.03, at - 0.01) < 0.01 && heard.loudness(at + 0.01, at + 0.03) > want * 0.8)
        // It fades out over the last two seconds.
        assertEquals(want * 0.45, heard.loudness(9.05, 9.15), want * 0.03)
        assertTrue("silent at the end", heard.loudness(9.9, 9.99) < want * 0.06)
    }

    @Test fun musicUnderTheClipsOwnSound() {
        val clips = listOf(shot("camera.mp4", 1.0, 4.5), shot("camera.mp4", 8.5, 12.0, volume = 0.5))
        val alone = Look.hear(render(clips))
        val both = Look.hear(render(clips, Finish(music = music.copy(volume = null))))
        val tone = 0.5 / sqrt(2.0)
        for (at in listOf(0.0, 1.0, 3.0, 4.0)) assertNear("both at $at", hypot(alone.loudness(at, at + 0.06), if (at % 3 < 2) tone else 0.0), both.loudness(at, at + 0.06), 0.06)
        // The clips themselves are as loud as before.
        assertNear("clip where the music pauses", alone.loudness(2.0, 2.06), both.loudness(2.0, 2.06), 0.02)
        assertNear("its quiet part", alone.loudness(2.2, 2.9), both.loudness(2.2, 2.9), 0.2)
    }

    @Test fun mutedMusicIsLeftOut() {
        val file = render(listOf(shot("camera.mp4", 1.0, 3.0, volume = 0.0)), Finish(music = null))
        assertNull(Look.track(file, "audio/"))
        val quiet = runBlocking { Song.find(Look.app, music.copy(volume = 0.0), copies) }
        val out = File.createTempFile("made", ".mp4", Look.app.cacheDir)
        val clip = Render.Clip(Piece(Look.uri("silent.mp4"), 1.0, 3.0, "silent"), 1.0, 1.0, null, 30.0)
        runBlocking { Look.write(out) { Render.export(Look.app, listOf(clip), Recipe(854, 480, 30, false, true, 1_000_000), it, song = quiet) {} } }
        assertNull(Look.track(out.toUri(), "audio/"))
    }

    @Test fun fadesThroughBlack() {
        // A tone begins 0.15 s before the first clip ends, and another 0.1 s after the second one has begun.
        val clips = listOf(shot("camera.mp4", 1.0, 5.15), shot("camera.mp4", 7.9, 12.0))
        val cut = 4.15
        val times = DoubleArray(28) { 3.7 + it / 30.0 }
        val before = Look.light(render(clips), *times)
        val file = render(clips, Finish(Fade.BLACK))
        val after = Look.light(file, *times)
        fun level(t: Double) = ((abs(t - cut) - 0.5 / 12) / (0.5 * 5 / 12)).coerceIn(0.0, 1.0)
        for ((a, b) in before.zip(after)) {
            assertEquals("light at ${b.time}", a.mean * level(b.time.seconds), b.mean, 4.0)
            assertTrue("same picture at ${b.time}", b.off(a.at.map { it * level(b.time.seconds) }) < 6)
        }
        assertTrue("dark for a moment", after.count { it.mean < 1 } >= 2)
        val heard = Look.hear(file)
        val full = heard.loudness(2.0, 2.06)
        assertNear("the very beginning", full, heard.loudness(0.0, 0.06), 0.03)
        assertEquals("fading out", 0.385, heard.loudness(4.0, 4.06) / full, 0.03)
        assertEquals("fading in", 0.432, heard.loudness(4.25, 4.31) / full, 0.03)
    }

    /** Checks each picture of a crossfade between two clips that were also made one by one. */
    private fun assertCrossed(file: Uri, before: Uri, after: Uri, start: Double, join: Double, near: Double = 6.0) {
        val times = Look.frames(file).map { it.time.seconds }.filter { it in start - 0.2..start + join + 0.2 }
        assertTrue("$times", times.size in 18..30)
        val old = Look.light(before, *times.map { min(it, start + join - 0.03) }.toDoubleArray())
        val new = Look.light(after, *times.map { max(it - start, 0.0) }.toDoubleArray())
        for ((i, seen) in Look.light(file, *times.toDoubleArray()).withIndex()) {
            val part = ((times[i] - start) / join).coerceIn(0.0, 1.0)
            val mix = old[i].at.zip(new[i].at) { a, b -> a * (1 - part) + b * part }
            assertTrue("at ${times[i]} it is off by ${seen.off(mix)}", seen.off(mix) < near)
            if (part in 0.3..0.7) assertTrue("both are there at ${times[i]}", min(seen.off(old[i].at.map { it.toDouble() }), seen.off(new[i].at.map { it.toDouble() })) > 2 * seen.off(mix))
        }
    }

    @Test fun crossfades() {
        // There is a tone in both clips while they cross, at different moments.
        val a = shot("camera.mp4", 1.0, 5.15); val b = shot("open.mp4", 7.8, 12.0)
        val start = 3.65
        val file = render(listOf(a, b), Finish(Fade.CROSS))
        val before = render(listOf(a)); val after = render(listOf(b))
        assertEquals(7.85, Look.length(file, "video/"), 0.01)
        assertCrossed(file, before, after, start, 0.5)
        val heard = Look.hear(file); val old = Look.hear(before); val new = Look.hear(after)
        var off = 0.0; var all = 0.0
        for (n in 0 until (7.8 * 48_000).toInt()) {
            val t = n / 48_000.0
            val part = ((t - start) / 0.5).coerceIn(0.0, 1.0)
            val wanted = (if (part < 1) old.at(n) * (1 - part) else 0.0) + if (part > 0) new.at(n - (start * 48_000).toInt()) * part else 0.0
            off += (heard.at(n) - wanted).pow(2); all += wanted.pow(2)
        }
        assertTrue("the sound is off by ${sqrt(off / all)}", sqrt(off / all) < 0.1)
    }

    @Test fun crossfadeWithBarsAndCrop() {
        val a = shot("camera.mp4", 2.0, 6.0); val b = shot("upright.mp4", 2.0, 6.0)
        for (fill in listOf(false, true)) {
            val choice = Choice(lines = 480, shape = Shape.WIDE, fill = fill)
            val file = render(listOf(a, b), Finish(Fade.CROSS), choice)
            assertCrossed(file, render(listOf(a), choice = choice), render(listOf(b), choice = choice), 3.5, 0.5)
        }
    }

    /** Speeds, a clip without sound, one on its side, and one that is hardly there at all. */
    private val busy get() = listOf(shot("camera.mp4", 1.2, 3.2, speed = 0.5), shot("silent.mp4", 0.0, 2.0), shot("upright.mp4", 3.0, 3.3),
        shot("camera.mp4", 5.0, 9.0, speed = 2.0, volume = 0.0), shot("camera.mp4", 14.0, 16.0))

    @Test fun everythingAtOnceStaysInStep() {
        // A tone begins with each second of the footage.
        val belong = listOf(1.6, 3.6, 6.0, 8.3, 9.3)
        val tones = Look.tones(render(busy, Finish(Fade.NONE)))
        assertEquals("$tones", belong.size, tones.size)
        tones.zip(belong).forEach { (heard, real) -> assertEquals("$tones", real, heard, 0.003) }
        for (fade in Fade.entries) {
            val file = render(busy, Finish(fade, music))
            // The last clip is still where it belongs, and its second tone with it.
            val heard = Look.hear(file)
            val at = 4 + 2 + 0.3 + 2 + 1.0 - if (fade == Fade.CROSS) 0.5 + 0.1 + 0.1 + 0.5 else 0.0
            assertTrue("$fade", heard.loudness(at + 0.005, at + 0.055) > 2 * heard.loudness(at + 0.1, at + 0.2))
            val number = Look.jumps(file, listOf(at)).single()
            assertEquals("$fade", 15 * 30, number)
        }
    }

    @Test fun originalCannotHoldThem() = runBlocking {
        val exporter = Exporter(Look.app, copies)
        val one = listOf(shot("camera.mp4", 2.0, 4.0))
        val two = one + shot("camera.mp4", 10.0, 12.0)
        suspend fun original(shots: List<Shot>, finish: Finish) = exporter.options(shots, finish).original
        assertTrue(original(two, Finish()))
        assertTrue("one clip has nothing to fade to", original(one, Finish(Fade.CROSS)))
        for (finish in listOf(Finish(Fade.BLACK), Finish(Fade.CROSS), Finish(music = music), Finish(Fade.BLACK, music))) {
            val options = exporter.options(two, finish)
            assertFalse("$finish", options.original)
            assertEquals("$finish", 480, options.first.lines)
            assertThrows(Exception::class.java) { runBlocking { exporter.export(two, Choice(), finish) {} } }
        }
        val done = exporter.export(two, Choice(lines = 480), Finish(Fade.BLACK, music)) {}
        try {
            assertEquals(4.0, done.seconds, 0.0)
            assertTrue(Look.hear(done.uri).loudness(0.2, 0.9) > want * 0.9)
        } finally { Look.app.contentResolver.delete(done.uri, null, null) }
        Unit
    }

    @Test fun missingMusicIsNamed() = runBlocking {
        val exporter = Exporter(Look.app, copies)
        val finish = Finish(music = Music("music-${newId()}.m4a", "Lost song"))
        val clips = listOf(shot("camera.mp4", 2.0, 4.0))
        for (work in listOf<suspend () -> Unit>({ exporter.options(clips, finish) }, { exporter.export(clips, Choice(lines = 480), finish) {} })) {
            val e = try { work(); null } catch (e: Trouble) { e }
            assertTrue("${e?.message}", e?.message?.contains("Lost song") == true)
        }
    }
}
