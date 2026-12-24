package local.simplevideoeditor

import android.media.MediaCodecInfo
import android.media.MediaCodecList
import android.media.MediaFormat
import android.media.metrics.LogSessionId
import android.net.Uri
import android.opengl.GLES20
import android.os.Process
import android.util.Log
import androidx.annotation.OptIn
import androidx.compose.runtime.snapshots.Snapshot
import androidx.core.net.toUri
import androidx.media3.common.Format
import androidx.media3.common.util.GlUtil
import androidx.media3.common.util.UnstableApi
import androidx.media3.transformer.Codec
import androidx.media3.transformer.ExportException
import androidx.test.ext.junit.runners.AndroidJUnit4
import java.io.File
import kotlin.coroutines.cancellation.CancellationException
import kotlinx.coroutines.job
import kotlinx.coroutines.runBlocking
import org.junit.After
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertNull
import org.junit.Assert.assertThrows
import org.junit.Assert.assertTrue
import org.junit.Before
import org.junit.Test
import org.junit.runner.RunWith

/** What the app says about who does the work, on the screen and in the log, against what the phone says itself. */
@OptIn(UnstableApi::class)
@RunWith(AndroidJUnit4::class)
class HardwareTest {
    private val copies = File(Look.app.cacheDir, "copies").apply { mkdirs() }
    private val usual = Render.around

    @Before fun prepare() = Bridge.build()
    @After fun tidy() { Render.around = usual }

    private fun shot(name: String, start: Double, end: Double) = Look.asset(name).let {
        Shot(path = it.toUri().toString(), title = name, start = start, end = end, sourceDuration = 20.0, sourceSize = it.length())
    }

    /** What an export left behind: each change of [Hardware] while it ran, its line in the log, and the kind and size of its picture. */
    private class Said(val graphics: List<Worker?>, val video: List<Worker?>, val line: String, val format: MediaFormat?) {
        private val parts = Regex("(\\d+x\\d+) (.+?) ([\\d.]+) s, graphics (.+), decoder (.+), encoder (.+?)(, second try after .+)?").matchEntire(line)!!.groupValues
        val size = parts[1]
        val end = parts[2]
        val seconds = parts[3].toDouble()
        val drawer = parts[4]
        val decoder = parts[5]
        val encoder = parts[6]
        val note = parts[7]
    }

    private fun export(shots: List<Shot>, choice: Choice, finish: Finish = Finish(), fails: Class<out Throwable>? = null): Said {
        // From the export before. Nobody should see that any more.
        Hardware.graphics = Worker.PROCESSOR
        Hardware.video = Worker.CHIP
        // The log forgets its oldest lines, so they can't be counted. This one shows where to read on.
        val mark = "mark ${System.nanoTime()}"
        Log.i("Export", mark)
        await { mark in log() }
        val graphics = ArrayList<Worker?>()
        val video = ArrayList<Worker?>()
        fun look() = synchronized(graphics) {
            if (graphics.isEmpty() || graphics.last() != Hardware.graphics) graphics += Hardware.graphics
            if (video.isEmpty() || video.last() != Hardware.video) video += Hardware.video
        }
        look()
        val watch = Snapshot.registerGlobalWriteObserver { look() }
        var format: MediaFormat? = null
        try {
            fun go() = runBlocking {
                val job = coroutineContext.job
                Exporter(Look.app, copies).export(shots, choice, finish) { if (fails == CancellationException::class.java) job.cancel() }
            }
            if (fails != null) assertThrows(fails) { go() }
            else go().uri.let { format = Look.track(it, "video/")?.format; Look.app.contentResolver.delete(it, null, null) }
        } finally { watch.dispose() }
        fun said() = log().takeLastWhile { it != mark }
        await { said().isNotEmpty() }
        Thread.sleep(200)
        val lines = said()
        assertEquals("$lines", 1, lines.size)
        return Said(graphics, video, lines[0], format)
    }

    /** The log is written by somebody else, who may need a moment. */
    private fun await(what: () -> Boolean) {
        val end = System.nanoTime() + 5_000_000_000
        while (!what() && System.nanoTime() < end) Thread.sleep(50)
    }

    /** What this app has said lately. */
    private fun log() = ProcessBuilder("logcat", "-d", "-v", "raw", "--pid=${Process.myPid()}", "-s", "Export:I").start()
        .inputStream.bufferedReader().use { r -> r.readLines().filter { !it.startsWith("---------") } }

    private fun codec(name: String): MediaCodecInfo = MediaCodecList(MediaCodecList.REGULAR_CODECS).codecInfos.first { it.name == name }

    /** Every codec in the log is a real one, with the right word behind it. Returns whether all of them are chips. */
    private fun assertCodec(what: String, encoder: Boolean): Worker = what.split(" and ").map {
        val (name, word) = Regex("(\\S+) \\((chip|processor)\\)").matchEntire(it)!!.destructured
        val info = codec(name)
        assertEquals(what, encoder, info.isEncoder)
        assertEquals(what, info.isHardwareAccelerated, word == "chip")
        if (info.isHardwareAccelerated) Worker.CHIP else Worker.PROCESSOR
    }.max()

    private fun renderer(): String {
        val display = GlUtil.getDefaultEglDisplay()
        val context = GlUtil.createEglContext(display)
        val surface = GlUtil.createFocusedPlaceholderEglSurface(context, display)
        return try { GLES20.glGetString(GLES20.GL_RENDERER) } finally { GlUtil.destroyEglSurface(display, surface); GlUtil.destroyEglContext(display, context) }
    }

    /** One that was made anew: drawn, and encoded by the very encoder that the choice between them had found. */
    private fun assertMade(said: Said, width: Int, height: Int, hevc: Boolean) {
        assertEquals("${width}x$height", said.size)
        assertEquals("done in", said.end)
        assertTrue("${said.seconds} s", said.seconds in 0.1..300.0)
        val soft = listOf("swiftshader", "llvmpipe").any { it in renderer().lowercase() }
        assertEquals("${renderer()} (${if (soft) "processor" else "chip"})", said.drawer)
        assertEquals("on the screen", listOf(Worker.PROCESSOR, null, if (soft) Worker.PROCESSOR else Worker.CHIP), said.graphics)
        assertCodec(said.decoder, encoder = false)
        assertEquals("on the screen", listOf(Worker.CHIP, null, assertCodec(said.encoder, encoder = true)), said.video)
        assertEquals(Render.coder(width, height, hevc)!!.name, said.encoder.substringBefore(" "))
        val made = said.format!!
        assertEquals(if (hevc) "video/hevc" else "video/avc", made.getString(MediaFormat.KEY_MIME))
        assertEquals(width to height, made.getInteger(MediaFormat.KEY_WIDTH) to made.getInteger(MediaFormat.KEY_HEIGHT))
    }

    @Test fun atAChosenSize() {
        val clips = listOf(shot("simple.mp4", 1.0, 4.0), shot("camera.mp4", 2.0, 4.0))
        assertMade(export(clips, Choice(480)), 854, 480, Render.canEncode(854, 480, true))
        // Small enough for Android's own HEVC encoder, which takes over where there is no chip at all.
        assertMade(export(clips, Choice(480, shape = Shape.SQUARE)), 480, 480, Render.canEncode(480, 480, true))
        assertMade(export(clips, Choice(480, shape = Shape.SQUARE, compatible = true)), 480, 480, !Render.canEncode(480, 480, false))
    }

    /** Footage is read by a chip wherever the phone has one that can. */
    @Test fun readsWithAChipIfThereIsOne() {
        for (name in listOf("simple.mp4", "simple-hevc.mp4")) {
            val said = export(listOf(shot(name, 1.0, 2.5)), Choice(480))
            assertMade(said, 854, 480, Render.canEncode(854, 480, true))
            val type = Look.track(Look.asset(name).toUri(), "video/")!!.format.getString(MediaFormat.KEY_MIME)!!
            val chips = MediaCodecList(MediaCodecList.REGULAR_CODECS).codecInfos.filter { c ->
                !c.isEncoder && c.isHardwareAccelerated && type in c.supportedTypes && c.getCapabilitiesForType(type).videoCapabilities!!.isSizeSupported(320, 180)
            }
            assertEquals("$name: ${said.decoder}", if (chips.isEmpty()) Worker.PROCESSOR else Worker.CHIP, assertCodec(said.decoder, encoder = false))
        }
    }

    @Test fun withACrossfade() {
        val clips = listOf(shot("simple.mp4", 1.0, 4.0), shot("camera.mp4", 2.0, 5.0))
        assertMade(export(clips, Choice(480), Finish(Fade.CROSS)), 854, 480, Render.canEncode(854, 480, true))
    }

    @Test fun untouched() {
        val said = export(listOf(shot("camera.mp4", 0.0, 20.0)), Choice())
        assertEquals("done in", said.end)
        assertEquals(listOf("none", "none", "none"), listOf(said.drawer, said.decoder, said.encoder))
        assertEquals(listOf(Worker.PROCESSOR, null, Worker.NOBODY), said.graphics)
        assertEquals(listOf(Worker.CHIP, null, Worker.NOBODY), said.video)
        assertEquals("${said.format!!.getInteger(MediaFormat.KEY_WIDTH)}x${said.format.getInteger(MediaFormat.KEY_HEIGHT)}", said.size)
    }

    @Test fun untouchedWithCutsBetweenKeyFrames() {
        val said = export(listOf(shot("camera.mp4", 1.4, 3.3), shot("camera.mp4", 8.5, 10.1), shot("camera.mp4", 12.7, 14.0)), Choice())
        assertEquals("done in", said.end)
        assertEquals("none", said.drawer)
        assertEquals(listOf(Worker.PROCESSOR, null, Worker.NOBODY), said.graphics)
        assertCodec(said.decoder, encoder = false)
        assertCodec(said.encoder, encoder = true)
        // Only the log speaks of the few pictures at the cuts.
        assertEquals(listOf(Worker.CHIP, null, Worker.NOBODY), said.video)
    }

    /** Lets the first encoders of an export down, as when another app has the chip. */
    private class Failing(private val usual: Codec.EncoderFactory, private val times: Int) : Codec.EncoderFactory {
        private var failed = 0
        override fun createForAudioEncoding(format: Format, session: LogSessionId?): Codec = usual.createForAudioEncoding(format, session)
        override fun createForVideoEncoding(format: Format, session: LogSessionId?): Codec {
            val codec = usual.createForVideoEncoding(format, session)
            if (failed++ >= times) return codec
            codec.release()
            throw ExportException.createForCodec(IllegalStateException("taken away"), ExportException.ERROR_CODE_ENCODER_INIT_FAILED,
                ExportException.CodecInfo("test", true, false, codec.name))
        }
        override fun isVideoFormatSupported(format: Format) = usual.isVideoFormatSupported(format)
        override fun audioNeedsEncoding() = usual.audioNeedsEncoding()
        override fun videoNeedsEncoding() = usual.videoNeedsEncoding()
    }

    private fun fail(times: Int) {
        val before = Render.around
        var one: Codec.EncoderFactory? = null       // the second try gets the same, which has counted the first
        Render.around = { usual -> one ?: Failing(before(usual), times).also { one = it } }
    }

    @Test fun aSecondTry() {
        fail(1)
        val said = export(listOf(shot("simple.mp4", 1.0, 3.0)), Choice(480))
        assertMade(said, 854, 480, Render.canEncode(854, 480, true))
        assertTrue(said.note, said.note.startsWith(", second try after ERROR_CODE_"))
    }

    @Test fun evenAFailureIsInTheLog() {
        fail(2)
        val said = export(listOf(shot("simple.mp4", 1.0, 3.0)), Choice(480), fails = Trouble::class.java)
        val code = said.end.removePrefix("failed with ").removeSuffix(" after")
        assertTrue(said.line, Regex("ERROR_CODE_[A-Z_]+").matches(code))
        assertEquals(", second try after $code", said.note)
        assertNull(said.format)
    }

    @Test fun soIsOneThatWasStopped() {
        for (choice in listOf(Choice(480), Choice())) {
            val said = export(listOf(shot("camera.mp4", 1.4, 9.3), shot("camera.mp4", 12.7, 19.0)), choice, fails = CancellationException::class.java)
            assertEquals("cancelled after", said.end)
            assertCodec(said.encoder, encoder = true)
        }
    }

    @Test fun nothingIsKnownBeforeAnExportHasBegun() {
        Hardware.graphics = Worker.CHIP
        Hardware.video = Worker.CHIP
        val gone = Shot(path = Uri.fromFile(File(Look.app.cacheDir, "gone.mp4")).toString(), title = "gone", start = 0.0, end = 1.0, sourceDuration = 1.0, sourceSize = 1)
        assertThrows(Missing::class.java) { runBlocking { Exporter(Look.app, copies).export(listOf(gone), Choice(480)) {} } }
        assertNull(Hardware.graphics)
        assertNull(Hardware.video)
    }

    /** Every size that is offered is one that the encoder can really do. */
    @Test fun whatIsOfferedCanBeMade() {
        for (lines in Plan.HEIGHTS) for (shape in Shape.entries) for (hevc in listOf(true, false)) {
            val (w, h) = Plan.canvas(shape.ratio ?: (16 / 9.0), lines)
            val coder = Render.coder(w, h, hevc) ?: continue
            assertNotNull(codec(coder.name))
            if (!coder.chip) assertTrue("$w x $h by ${coder.name}", codec(coder.name).getCapabilitiesForType(if (hevc) "video/hevc" else "video/avc").videoCapabilities!!
                .isSizeSupported(maxOf(w, h), minOf(w, h)))
        }
        assertTrue("1080p", Render.canEncode(1920, 1080, true) || Render.canEncode(1920, 1080, false))
    }
}
