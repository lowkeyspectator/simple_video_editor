package local.simplevideoeditor

import android.content.ContentValues
import android.media.MediaFormat
import android.net.Uri
import android.os.Build
import android.provider.MediaStore
import androidx.core.net.toUri
import androidx.test.ext.junit.runners.AndroidJUnit4
import java.io.File
import java.time.LocalDate
import kotlin.math.abs
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.async
import kotlinx.coroutines.delay
import kotlinx.coroutines.runBlocking
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertTrue
import org.junit.Before
import org.junit.Test
import org.junit.runner.RunWith

/** The finished videos: right size, shape, speed, sound and place, whatever the clips are like. */
@RunWith(AndroidJUnit4::class)
class ExportTest {
    private val copies = File(Look.app.cacheDir, "copies").apply { mkdirs() }

    @Before fun bridge() = Bridge.build()

    private fun shot(name: String, start: Double, end: Double, speed: Double? = null, volume: Double? = null) = Look.asset(name).let {
        Shot(path = it.toUri().toString(), title = name, start = start, end = end, sourceDuration = 20.0, sourceSize = it.length(), speed = speed, volume = volume)
    }

    private fun render(shots: List<Shot>, choice: Choice): Uri = runBlocking {
        val clips = shots.map { s ->
            val facts = Media.facts(Look.app, s.path.toUri())
            Render.Clip(Piece(s.path.toUri(), s.start, s.end, s.title), s.pace, s.loudness, Source(Look.app, s.path.toUri()).use { it.sound }, facts.fps) to facts
        }
        val plan = Plan(clips.mapIndexed { i, (_, f) -> Cut(f, shots[i].duration, shots[i].pace) }, canEncode = Render::canEncode)
        val out = File.createTempFile("made", ".mp4", Look.app.cacheDir)
        Look.write(out) { Render.export(Look.app, clips.map { it.first }, plan.recipe(choice), it) {} }
        out.toUri()
    }

    private fun size(uri: Uri) = Media.facts(Look.app, uri).let { it.width to it.height }

    @Test fun framesAndSoundLineUp() {
        val file = render(listOf(shot("camera.mp4", 3.0, 5.0), shot("open.mp4", 8.0, 9.6), shot("camera.mp4", 12.0, 14.0)), Choice(lines = 480))
        assertEquals(854 to 480, size(file))
        val frames = Look.frames(file)
        assertEquals((90 until 150).toList(), frames.filter { it.time.seconds < 1.99 }.map { it.number })
        assertEquals((200 until 240).toList(), frames.filter { it.time.seconds in 1.995..3.59 }.map { it.number })
        assertEquals((360 until 420).toList(), frames.filter { it.time.seconds > 3.595 }.map { it.number })
        val tones = Look.tones(file)
        for (e in listOf(0.0, 1.0, 2.0, 3.0, 3.6, 4.6)) assertTrue("sound at $e in $tones", tones.any { abs(it - e) < 0.003 })
        assertEquals(6, tones.size)
        assertEquals(5.6, Look.length(file, "video/"), 0.05)
    }

    @Test fun manyClipsStayInStep() {
        // Each clip holds the start of one tone, exactly 0.3 s in. Any rounding that adds up would show by the end.
        val file = render((0 until 30).map { val at = it * 7 % 18 + 0.7; shot("camera.mp4", at, at + 0.7) }, Choice(lines = 480))
        val tones = Look.tones(file)
        assertEquals(30, tones.size)
        tones.forEachIndexed { i, t -> assertEquals("clip $i", i * 0.7 + 0.3, t, 0.003) }
        assertEquals(21.0, Look.length(file, "video/"), 0.05)
        assertEquals(21.0, Look.length(file, "audio/"), 0.05)
    }

    @Test fun soundStaysInStepAfterAnEndingAndASilentClip() {
        val file = render(listOf(shot("camera.mp4", 18.7, 20.0), shot("camera.mp4", 2.7, 4.0), shot("silent.mp4", 1.0, 1.7), shot("camera.mp4", 6.7, 7.4)), Choice(lines = 480))
        val tones = Look.tones(file)
        assertEquals(3, tones.size)
        tones.zip(listOf(0.3, 1.6, 3.6)).forEach { (heard, real) -> assertEquals(real, heard, 0.003) }
    }

    @Test fun speedChangesPictureAndSoundTogether() {
        val file = render(listOf(shot("camera.mp4", 2.0, 6.0, speed = 2.0), shot("camera.mp4", 10.0, 12.0, speed = 0.5)), Choice(lines = 480))
        assertEquals(6.0, Look.length(file, "video/"), 0.08)
        val frames = Look.frames(file)
        for (f in frames.filter { it.time.seconds < 1.95 }) assertEquals(60 + f.time.seconds * 60, f.number.toDouble(), 1.6)
        for (f in frames.filter { it.time.seconds > 2.05 }) assertEquals(300 + (f.time.seconds - 2) * 15, f.number.toDouble(), 1.1)
        // At twice the speed there would be twice as many, more than anyone asked for.
        assertEquals(60.0, frames.count { it.time.seconds < 2 }.toDouble(), 4.0)
        val tones = Look.tones(file)
        for (e in listOf(0.0, 0.5, 1.0, 1.5, 2.0, 4.0)) assertTrue("sound at $e in $tones", tones.any { abs(it - e) < 0.05 })
    }

    @Test fun volume() {
        val file = render(listOf(shot("camera.mp4", 3.0, 5.0, volume = 0.25), shot("camera.mp4", 8.0, 10.0, volume = 0.0), shot("camera.mp4", 12.0, 14.0)), Choice(lines = 480))
        assertEquals(6.0, Look.length(file, "audio/"), 0.08)
        val heard = Look.loudest(file, 0.5)
        val full = heard[8]
        assertEquals(0.25, heard[0] / full, 0.04)
        assertTrue("muted, but heard ${heard[4]}", heard[4] / full < 0.003)
    }

    @Test fun mixedFootage() {
        // A quiet mono clip first must not decide what the rest sounds like. Android 10's own decoder gets stuck on the
        // smallest: it wants more pictures before it gives the first than it is ever given.
        val mono = if (Build.VERSION.SDK_INT == 29) shot("upright.mp4", 3.0, 4.0) else shot("cheers.mp4", 20.0, 21.0)
        val file = render(listOf(mono, shot("upright.mp4", 1.0, 2.0), shot("silent.mp4", 1.0, 2.0), shot("camera.mp4", 5.0, 7.0)), Choice(lines = 480))
        assertEquals(5.0, Look.length(file, "video/"), 0.1)
        assertEquals(854 to 480, size(file))
        val sound = Look.track(file, "audio/")!!.format
        assertEquals(2, sound.getInteger(MediaFormat.KEY_CHANNEL_COUNT))
        assertEquals(48000, sound.getInteger(MediaFormat.KEY_SAMPLE_RATE))
        assertTrue(Look.tones(file).any { abs(it - 3.0) < 0.03 })
    }

    @Test fun shapesAndRates() {
        val clip = listOf(shot("camera.mp4", 3.0, 5.0))
        assertEquals(480 to 854, size(render(clip, Choice(lines = 480, shape = Shape.TALL))))
        assertEquals(480 to 480, size(render(clip, Choice(lines = 480, shape = Shape.SQUARE, fill = true))))
        assertEquals(480 to 600, size(render(clip, Choice(lines = 480, shape = Shape.PORTRAIT, compatible = true))).also { })
        val slower = render(clip, Choice(lines = 480, fps = 24, compatible = true))
        assertEquals(48.0, Look.frames(slower).size.toDouble(), 2.0)
        assertEquals("video/avc", Look.track(slower, "video/")!!.format.getString(MediaFormat.KEY_MIME))
        val tall = render(listOf(shot("upright.mp4", 1.0, 3.0)), Choice(lines = 480))
        assertEquals(480 to 854, size(tall))
        assertEquals((30 until 90).toList(), Look.frames(tall).map { it.number })
    }

    @Test fun noSoundAtAll() {
        val file = render(listOf(shot("silent.mp4", 1.0, 3.0), shot("camera.mp4", 5.0, 6.0, volume = 0.0)), Choice(lines = 480))
        assertEquals(null, Look.track(file, "audio/"))
        assertEquals(3.0, Look.length(file, "video/"), 0.05)
    }

    private fun gallery() = Look.app.contentResolver.query(MediaStore.setIncludePending(MediaStore.Video.Media.EXTERNAL_CONTENT_URI),
        arrayOf(MediaStore.Video.Media.DISPLAY_NAME, MediaStore.Video.Media.RELATIVE_PATH, MediaStore.Video.Media.IS_PENDING),
        "${MediaStore.Video.Media.OWNER_PACKAGE_NAME} = ?", arrayOf(Look.app.packageName), null)!!.use { c ->
        buildList { while (c.moveToNext()) add(Triple(c.getString(0), c.getString(1), c.getInt(2))) }
    }

    @Test fun savesToTheGallery() = runBlocking {
        val before = gallery().size
        val shots = listOf(shot("camera.mp4", 2.0, 4.0), shot("camera.mp4", 10.0, 12.0))
        val exporter = Exporter(Look.app, copies)
        val options = exporter.options(shots)
        assertTrue(options.original)
        assertEquals("every clip begins where it was cut", 0.0, options.early, 0.0)
        assertTrue(options.first.original)
        assertTrue(exporter.options(listOf(shots[0], shot("camera.mp4", 10.4, 12.0))).first.original)
        for (choice in listOf(Choice(), Choice(lines = 480))) {
            var last = 0f
            val done = exporter.export(shots, choice) { last = it }
            try {
                assertEquals(1f, last)
                assertTrue(done.name, done.name.startsWith("Highlights 20") && done.name.endsWith(".mp4"))
                assertEquals(before + 1, gallery().size)
                assertEquals("Movies/Highlights/", gallery().last().second)
                assertEquals(0, gallery().last().third)
                assertEquals(done.seconds, Look.length(done.uri, "video/"), 0.1)
                assertTrue(done.bytes > 1000)
                assertEquals(0.0, done.early, 0.001)
            } finally { Look.app.contentResolver.delete(done.uri, null, null) }
        }
    }

    /** Android runs out of names for videos of one day, and only says so when the film is finished. That must not be the end of it. */
    @Test fun moreInOneDayThanAndroidHasNamesFor() = runBlocking {
        val resolver = Look.app.contentResolver
        val all = ArrayList<Uri>()
        try {
            while (all.size < 50) all += runCatching {
                resolver.insert(MediaStore.Video.Media.EXTERNAL_CONTENT_URI, ContentValues().apply {
                    put(MediaStore.Video.Media.DISPLAY_NAME, "Highlights ${LocalDate.now()}.mp4")
                    put(MediaStore.Video.Media.MIME_TYPE, "video/mp4")
                    put(MediaStore.Video.Media.RELATIVE_PATH, "Movies/Highlights")
                })!!.also { uri -> resolver.openOutputStream(uri)!!.use { it.write(0) } }
            }.getOrNull() ?: break
            assertTrue("${all.size} names", all.size in 1..32)
            for (n in 1..2) {
                val done = Exporter(Look.app, copies).export(listOf(shot("camera.mp4", 2.0, 4.0)), Choice()) {}
                all += done.uri
                assertTrue(done.name, Regex("Highlights 20[0-9]{2}-[0-9]{2}-[0-9]{2} [0-9]{2}\\.[0-9]{2}\\.[0-9]{2}( \\(1\\))?\\.mp4").matches(done.name))
                assertEquals("everybody can see it", 0, gallery().first { it.first == done.name }.third)
                assertEquals(2.0, Look.length(done.uri, "video/"), 0.1)
            }
        } finally { for (uri in all) resolver.delete(uri, null, null) }
    }

    /** Some apps delete a video without telling Android. On Android 10 its list then keeps the name, and takes no other video under it. */
    @Test fun afterAnotherAppDeletedOne() = runBlocking {
        val all = ArrayList<Uri>()
        try {
            for (n in 1..2) {
                val done = Exporter(Look.app, copies).export(listOf(shot("camera.mp4", 2.0, 4.0)), Choice()) {}
                all += done.uri
                assertEquals("everybody can see it", 0, gallery().first { it.first == done.name }.third)
                assertEquals(2.0, Look.length(done.uri, "video/"), 0.1)
                val file = "find /sdcard/Movies/Highlights -name ${done.name.replace(' ', '?')}"
                assertTrue(done.name, done.name in Look.shell(file))
                Look.shell("$file -delete")
                assertEquals("", Look.shell(file))
            }
        } finally { for (uri in all) runCatching { Look.app.contentResolver.delete(uri, null, null) } } // Later versions notice by themselves that it is gone.
    }

    @Test fun phoneThatCannotCutExactly() = runBlocking {
        val shots = listOf(shot("camera.mp4", 2.0, 4.0), shot("camera.mp4", 10.0, 12.0))
        val exporter = Exporter(Look.app, copies)
        Maker.usable = { !it.isEncoder }
        try {
            val options = exporter.options(shots)
            assertTrue(options.original)
            assertEquals(0.467, options.early, 0.01)
            assertTrue("close enough to leave untouched", options.first.original)
            assertEquals("a clip would begin too early", 480, exporter.options(listOf(shots[0], shot("camera.mp4", 10.4, 12.0))).first.lines)
            val done = exporter.export(shots, Choice()) {}
            Look.app.contentResolver.delete(done.uri, null, null)
            assertEquals("it still says so when it is done", 0.467, done.early, 0.01)
        } finally { Maker.usable = { true } }
    }

    @Test fun cancellingLeavesNothing() = runBlocking {
        Look.asset("camera.mp4")
        val before = gallery()
        val files = Look.app.cacheDir.walk().toSet()
        val long = listOf(shot("camera.mp4", 0.0, 19.0))
        val many = List(30) { shot("camera.mp4", 1.0 + it * 0.4, 7.0 + it * 0.4) }       // nearly all of the time goes into the new frames between them
        for ((shots, choice) in listOf(long to Choice(lines = 480), many to Choice())) {
            val work = async(Dispatchers.Default) { Exporter(Look.app, copies).export(shots, choice) {} }
            delay(700)
            work.cancel()
            val began = System.nanoTime()
            try { work.await(); throw AssertionError("finished anyway") } catch (_: CancellationException) {}
            println("REEL cancelling $choice took ${(System.nanoTime() - began) / 1_000_000} ms")
            assertEquals(before, gallery())
            assertEquals(files, Look.app.cacheDir.walk().toSet())
        }
    }

    @Test fun missingFootageIsNamed() = runBlocking {
        val gone = shot("camera.mp4", 1.0, 2.0).copy(path = "file:///nowhere.mp4", title = "Lost over")
        val e = try { Exporter(Look.app, copies).options(listOf(shot("camera.mp4", 1.0, 2.0), gone)); null } catch (e: Trouble) { e }
        assertNotNull(e)
        assertTrue(e!!.message!!, "Lost over" in e.message!!)
    }

    @Test fun findsTheCheers() = runBlocking {
        val uri = Look.uri("cheers.mp4")
        val levels = Listen.levels(Look.app, uri, Look.asset("cheers.mp4").length())!!
        assertEquals(360.0, levels.size.toDouble(), 1.0)
        val peaks = Loudness.peaks(levels)
        assertEquals(3, peaks.size)
        peaks.zip(listOf(20.0, 45.0, 70.0)).forEach { (found, real) -> assertEquals(real, found, 1.6) }
        assertTrue(Listen.known(Look.app, uri, Look.asset("cheers.mp4").length())!!.contentEquals(levels))
        assertEquals(null, Listen.levels(Look.app, Look.uri("silent.mp4"), 1))
    }

    @Test fun stillPictures() = runBlocking {
        val frames = Frames(Look.app)
        val a = frames.at(Look.uri("camera.mp4"), 5.0, 90, exact = true)!!
        assertEquals(160 to 90, a.width to a.height)
        val tall = frames.at(Look.uri("upright.mp4"), 5.0, 160, exact = true)!!
        assertEquals(90 to 160, tall.width to tall.height)
        assertNotNull(frames.poster(Look.uri("camera.mp4"), 1, 20.0, 90))
        assertEquals(null, frames.at("file:///nowhere.mp4".toUri(), 1.0, 90))
        frames.rest()
    }
}
