package local.simplevideoeditor

import android.media.MediaCodec
import android.media.MediaExtractor
import android.media.MediaFormat
import android.media.MediaMuxer
import android.net.Uri
import androidx.annotation.OptIn
import androidx.core.net.toUri
import androidx.media3.common.util.UnstableApi
import androidx.test.ext.junit.runners.AndroidJUnit4
import java.io.File
import java.nio.ByteBuffer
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

    private fun render(vararg pieces: Triple<String, Double, Double>) = render(*pieces.map { Look.uri(it.first) to (it.second to it.third) }.toTypedArray())

    private fun render(vararg pieces: Pair<Uri, Pair<Double, Double>>): Uri = runBlocking {
        val clips = pieces.map { (uri, time) ->
            Render.Clip(Piece(uri, time.first, time.second, "clip"), 1.0, 1.0, Source(Look.app, uri).use { it.sound }, Media.facts(Look.app, uri).fps)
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

    /** The same recording, but its sound stops after [seconds]. */
    private fun shortened(name: String, seconds: Double): Uri {
        val out = File.createTempFile("short", ".mp4", Look.app.cacheDir)
        val muxer = MediaMuxer(out.path, MediaMuxer.OutputFormat.MUXER_OUTPUT_MPEG_4)
        val file = MediaExtractor().apply { setDataSource(Look.asset(name).path) }
        val tracks = List(file.trackCount) { file.selectTrack(it); muxer.addTrack(file.getTrackFormat(it)) }
        muxer.start()
        val sound = (0 until file.trackCount).first { file.getTrackFormat(it).getString(MediaFormat.KEY_MIME)!!.startsWith("audio/") }
        val packet = ByteBuffer.allocateDirect(1_000_000)
        val info = MediaCodec.BufferInfo()
        while (file.sampleTrackIndex >= 0) {
            info.set(0, file.readSampleData(packet, 0), file.sampleTime, if (file.sampleFlags and MediaExtractor.SAMPLE_FLAG_SYNC != 0) MediaCodec.BUFFER_FLAG_KEY_FRAME else 0)
            if (file.sampleTrackIndex != sound || file.sampleTime < seconds.micros) muxer.writeSampleData(tracks[file.sampleTrackIndex], packet, info)
            file.advance()
        }
        muxer.stop(); muxer.release(); file.release()
        return out.toUri()
    }

    @Test fun soundThatEndsEarly() {
        val file = render(shortened("camera.mp4", 5.0) to (4.0 to 8.0), Look.uri("camera.mp4") to (1.5 to 3.5))
        // The next clip's tones are where they belong.
        val tones = Look.tones(file)
        tones.takeLast(2).zip(listOf(4.5, 5.5)).forEach { (heard, belongs) -> assertEquals("$tones", belongs, heard, 0.001) }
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
