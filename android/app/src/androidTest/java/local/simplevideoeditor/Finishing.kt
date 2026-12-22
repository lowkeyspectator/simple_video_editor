package local.simplevideoeditor

import android.net.Uri
import androidx.core.net.toUri
import java.io.File
import kotlin.math.sqrt
import kotlinx.coroutines.runBlocking
import org.junit.After
import org.junit.Assert.assertEquals
import org.junit.Before

/** What the tests of music and fades have in common. "music.m4a" is a tone for two seconds, then nothing for one. */
abstract class Finishing {
    protected val copies = File(Look.app.cacheDir, "copies").apply { mkdirs() }
    protected val music = Music("music-${newId()}.m4a", "Test tone", 0.5)
    /** As loud as the tone is at half its volume. */
    protected val want = 0.5 / sqrt(2.0) * 0.5

    @Before fun prepare() {
        Bridge.build()
        Look.asset("music.m4a").copyTo(File(copies, music.file))
    }

    @After fun tidy() { File(copies, music.file).delete() }

    protected fun shot(name: String, start: Double, end: Double, speed: Double? = null, volume: Double? = null) = Look.asset(name).let {
        Shot(path = it.toUri().toString(), title = name, start = start, end = end, sourceDuration = 20.0, sourceSize = it.length(), speed = speed, volume = volume)
    }

    protected fun render(shots: List<Shot>, finish: Finish = Finish(), choice: Choice = Choice(lines = 480)): Uri = runBlocking {
        val clips = shots.map { s ->
            val facts = Media.facts(Look.app, s.path.toUri())
            Render.Clip(Piece(s.path.toUri(), s.start, s.end, s.title), s.pace, s.loudness, Source(Look.app, s.path.toUri()).use { it.sound }, facts.fps) to facts
        }
        val plan = Plan(clips.mapIndexed { i, (_, f) -> Cut(f, shots[i].duration, shots[i].pace) }, finish.fade, Render::canEncode)
        val out = File.createTempFile("made", ".mp4", Look.app.cacheDir)
        val song = finish.music?.let { Song.find(Look.app, it, copies) }
        Look.write(out) { Render.export(Look.app, clips.map { it.first }, plan.recipe(choice), it, finish.fade, song) {} }
        assertEquals("picture", plan.seconds, Look.length(out.toUri(), "video/"), 0.03)
        if (song != null) assertEquals("sound", plan.seconds, Look.length(out.toUri(), "audio/"), 0.03)
        out.toUri()
    }

    protected fun assertNear(what: String, wanted: Double, got: Double, part: Double = 0.05) = assertEquals(what, wanted, got, wanted * part)
}
