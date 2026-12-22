package local.simplevideoeditor

import android.net.Uri
import androidx.annotation.OptIn
import androidx.core.net.toUri
import androidx.media3.common.util.UnstableApi
import androidx.test.ext.junit.runners.AndroidJUnit4
import java.io.File
import kotlinx.coroutines.runBlocking
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Before
import org.junit.Test
import org.junit.runner.RunWith

/** Sound has to sit exactly where the picture is on every Android version, however the encoder counts. */
@OptIn(UnstableApi::class)
@RunWith(AndroidJUnit4::class)
class SoundTest {
    @Before fun bridge() = Bridge.build()

    private fun render(vararg pieces: Triple<String, Double, Double>): Uri = runBlocking {
        val clips = pieces.map { (name, start, end) ->
            val uri = Look.uri(name)
            Render.Clip(Piece(uri, start, end, name), 1.0, 1.0, Source(Look.app, uri).use { it.sound }, Media.facts(Look.app, uri).fps)
        }
        val out = File.createTempFile("sound", ".mp4", Look.app.cacheDir)
        Look.write(out) { Render.export(Look.app, clips, Recipe(320, 180, 30, crop = false, hevc = false, bitrate = 500_000), it) {} }
        out.toUri()
    }

    @Test fun tonesLandWhereTheyBelong() {
        for (name in listOf("camera.mp4", "upright.mp4")) {      // 48 and 44.1 kHz
            val file = render(Triple(name, 2.0, 5.3), Triple(name, 1.5, 3.5))
            assertTrue("sound for Apple's players", Look.rolls(file))
            val tones = Look.tones(file)
            val real = listOf(0.0, 1.0, 2.0, 3.0, 3.8, 4.8)
            assertEquals("$tones", real.size, tones.size)
            tones.zip(real).forEach { (heard, belongs) -> assertEquals(belongs, heard, 0.001) }
        }
    }

    @Test fun lastSoundIsKept() {
        for (name in listOf("camera.mp4", "upright.mp4")) {
            val file = render(Triple(name, 2.0, 5.03))      // ends in the middle of a tone
            val loud = Look.loudest(file, 0.001)
            val last = loud.indexOfLast { it > 9000 }
            assertTrue("the last loud moment is at $last ms", last in 3028..3031)
            // No more than what is left of the last packet.
            assertTrue("${loud.size} ms", loud.size in 3030..3053)
        }
    }
}
