package local.simplevideoeditor

import android.os.SystemClock
import androidx.annotation.OptIn
import androidx.core.net.toUri
import androidx.media3.common.C
import androidx.media3.common.Format
import androidx.media3.common.MimeTypes
import androidx.media3.common.util.UnstableApi
import androidx.media3.exoplayer.audio.AudioSink
import androidx.test.ext.junit.runners.AndroidJUnit4
import java.io.File
import java.lang.reflect.Proxy
import java.nio.ByteBuffer
import java.nio.ByteOrder
import kotlin.math.abs
import kotlin.math.ceil
import kotlin.math.min
import kotlin.math.roundToInt
import kotlin.math.roundToLong
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test
import org.junit.runner.RunWith

/** The reel's sound with music and fades while it plays: every sample in its place, whatever the clips and the phone do. */
@OptIn(UnstableApi::class)
@RunWith(AndroidJUnit4::class)
class BlendTest {
    /** Stands in for the loudspeaker. Takes at most [gulp] bytes at a time, and nothing at all every other time. */
    private class Phone(private val gulp: Int) {
        val events = ArrayList<String>()
        val sound = ArrayList<Short>()
        var first = C.TIME_UNSET
        private var current: ByteBuffer? = null
        private var busy = false
        private var ended = false

        val sink = Proxy.newProxyInstance(AudioSink::class.java.classLoader, arrayOf(AudioSink::class.java)) { _, method, args ->
            when (method.name) {
                "handleBuffer" -> take(args[0] as ByteBuffer, args[1] as Long)
                "configure" -> { events += "configure ${(args[0] as AudioSink.AudioSinkConfig).format.let { "${it.sampleRate} ${it.channelCount}" }}"; null }
                "handleDiscontinuity" -> { events += "change"; null }
                "playToEndOfStream" -> { ended = true; null }
                "flush" -> { sound.clear(); first = C.TIME_UNSET; current = null; ended = false; null }
                "isEnded" -> ended
                "hasPendingData" -> false
                "getCurrentPositionUs" -> 0L
                else -> null
            }
        } as AudioSink

        private fun take(b: ByteBuffer, time: Long): Boolean {
            busy = !busy
            if (busy) return false
            if (first == C.TIME_UNSET) first = time
            if (current == null) assertEquals("without a break", first + sound.size / 2 * 1e6 / 48_000, time.toDouble(), 30.0)
            current = b
            assertTrue("it goes on for ever", sound.size < 48_000 * 2 * 60)
            repeat(min(gulp, b.remaining()) / 2) { sound += b.short }
            if (b.hasRemaining()) return false
            current = null
            return true
        }
    }

    /** A recording whose sound says where in it one is: it climbs to 8000 again and again. */
    private class Tape(val rate: Int, seconds: Double) {
        val samples = ShortArray((seconds * rate).toInt()) { (it % 8000).toShort() }
        val uri = Look.wav("tape$rate.wav", rate, samples).toUri()
    }

    /** Plays a reel the way the player does: packets of 1024 samples, on times that run on from clip to clip. */
    private inner class Show(val tape: Tape, val clips: List<Pair<Double, Double>>, val fade: Fade, song: Song?, gulp: Int = 1 shl 20) {
        val seams = Seams(fade, clips.map { it.second - it.first })
        val score = Score(clips.map { Voiced(Piece(tape.uri, it.first, it.second, ""), 1.0, 1.0) }, seams, song)
        val phone = Phone(gulp)
        val voice = Voice(Blend(Look.app, phone.sink))
        private val start = 1_000_000_000_000L

        fun offset(i: Int) = start + seams.starts[i].micros - from(i)
        private fun from(i: Int) = Render.clipping(score.clips[i].piece).startPositionUs
        fun time(t: Double) = start + t.micros

        init { jump(0.0) }

        fun jump(t: Double) {
            voice.flush()
            voice.begin(time(t))
        }

        /** The first packet from this place in clip [i] on, in samples from the beginning of the recording. */
        private fun packet(i: Int, skip: Double) = ceil((from(i) / 1e6 + skip) * tape.rate / 1024 - 1e-9).toInt() * 1024
        /** Where in the reel the clip's sound comes in again after a jump to [t]. */
        fun sounds(i: Int, t: Double) = packet(i, t - seams.starts[i]) / 48_000.0 - from(i) / 1e6 + seams.starts[i]

        private fun until(what: String, done: () -> Boolean) {
            val limit = SystemClock.elapsedRealtime() + 5_000
            while (!done()) { assertTrue(what, SystemClock.elapsedRealtime() < limit); Thread.sleep(0, 100_000) }
        }

        /** The sound of clip [i], from [skip] seconds after its beginning, and up to [end] in the recording. */
        fun clip(i: Int, skip: Double = 0.0, end: Double = clips[i].second - seams.overlap(i + 1), again: Boolean = false) {
            if (!again) voice.setOutputStreamOffsetUs(offset(i))
            if (i > 0 && !again) voice.handleDiscontinuity()
            var described = again
            var n = packet(i, skip)
            while (n < end * tape.rate) {
                val count = min(1024, tape.samples.size - n)
                val b = ByteBuffer.allocateDirect(count * 2).order(ByteOrder.nativeOrder())
                repeat(count) { b.putShort(tape.samples[n + it]) }
                b.flip()
                if (!described) voice.configure(AudioSink.AudioSinkConfig.Builder(Format.Builder().setSampleMimeType(MimeTypes.AUDIO_RAW)
                    .setPcmEncoding(C.ENCODING_PCM_16BIT).setSampleRate(tape.rate).setChannelCount(1).setCustomData(Own(1.0, 1.0, score, i, from(i))).build()).build())
                described = true
                until("gets stuck") { voice.handleBuffer(b, offset(i) + (n * 1e6 / tape.rate).toLong(), 1) }
                n += count
            }
        }

        fun finish() = until("never ends") { voice.playToEndOfStream(); voice.isEnded }

        /** What clip [i] has to say at the place [p]. Its sound comes in packets, so a little is missing where it begins. */
        private fun said(i: Int, p: Int, whole: Boolean): Double {
            val n = (from(i) * 0.048).roundToInt() + p - (seams.starts[i] * 48_000).roundToInt()
            return if (n < (clips[i].second * 48_000).toInt() && (whole || n >= packet(i, 0.0))) tape.samples[n].toDouble() else 0.0
        }

        /** Compares everything that was heard, from [from] on, with what should be. */
        fun check(what: String, music: Double, from: Double = 0.0, silent: ClosedFloatingPointRange<Double>? = null, slack: Double = 30.0) {
            val first = (from * 48_000).roundToInt()
            assertEquals("$what: length", (seams.end * 48_000).roundToInt() - first, phone.sound.size / 2)
            assertEquals("$what: when it begins", time(from).toDouble(), phone.first.toDouble(), 30.0)
            val wanted = DoubleArray(phone.sound.size / 2) { k ->
                val p = first + k
                val t = p / 48_000.0
                val i = seams.starts.indexOfLast { (it * 48_000).roundToLong() <= p }
                val mine = if (silent != null && t in silent) 0.0 else said(i, p, false) * seams.level(i, t - seams.starts[i])
                val old = if (i > 0 && t < seams.starts[i] + seams.overlap(i)) said(i - 1, p, true) * seams.level(i - 1, t - seams.starts[i - 1]) else 0.0
                mine + old + music * seams.under(t)
            }
            // Times are in whole microseconds, so it may be a sample early or late.
            for (k in wanted.indices) for (side in 0..1) {
                val heard = phone.sound[k * 2 + side].toDouble()
                val off = (k - 1..k + 1).minOf { abs((wanted.getOrNull(it) ?: wanted[k]) - heard) }
                if (off > slack) throw AssertionError("$what: at ${from + k / 48_000.0} it is $heard and should be ${wanted[k]}")
            }
        }
    }

    private val tape = Tape(48_000, 12.0)
    private fun song() = Song(Look.wav("song.wav", 48_000, ShortArray(48_000 * 3) { 6000 }).toUri(), 0.5, 48_000)

    @Test fun everySampleInItsPlace() {
        val clips = listOf(0.5 to 3.0, 4.2 to 6.0, 7.0 to 7.3, 2.0 to 5.5)
        for (fade in Fade.entries) for (song in listOf(null, song())) for (gulp in listOf(1000, 1 shl 20)) {
            if (fade == Fade.NONE && song == null) continue
            val show = Show(tape, clips, fade, song, gulp)
            for (i in clips.indices) show.clip(i)
            show.finish()
            show.check("$fade", if (song == null) 0.0 else 3000.0)
            assertEquals("described once", listOf("configure 48000 2"), show.phone.events)
        }
    }

    @Test fun jumping() {
        val show = Show(tape, listOf(0.5 to 3.0, 4.2 to 6.0), Fade.CROSS, song())
        show.clip(0); show.clip(1)
        for (at in listOf(3.1, 1.0, 2.2)) {
            show.jump(at)
            val i = if (at >= show.seams.starts[1]) 1 else 0
            // The player only describes a clip again when it is another one.
            show.clip(i, skip = at - show.seams.starts[i])
            if (i == 0) show.clip(1)
            show.finish()
            show.check("from $at", 3000.0, from = at, silent = at..show.sounds(i, at) - 1e-6)
        }
        // On from another place in the same clip.
        show.jump(3.5)
        show.clip(1, skip = 3.5 - show.seams.starts[1], again = true)
        show.finish()
        show.check("on", 3000.0, from = 3.5, silent = 3.5..show.sounds(1, 3.5) - 1e-6)
    }

    @Test fun musicGoesOnWhereAClipHasNoSound() {
        val show = Show(tape, listOf(0.5 to 3.5, 4.2 to 6.0), Fade.BLACK, song())
        show.clip(0, end = 1.0)
        val had = show.phone.sound.size / 2
        assertTrue(show.voice.hasPendingData() || had > 20_000)
        show.voice.keep(show.time(0.2))
        assertEquals("there is still enough to play", had, show.phone.sound.size / 2)
        Thread.sleep(100)
        var t = 0.2
        while (t < 2.9) {
            repeat(4) { show.voice.keep(show.time(t)) }
            assertTrue("never runs out at $t", show.phone.sound.size / 2 / 48_000.0 > min(t + 0.05, 2.95))
            t += 0.03
        }
        assertEquals("no further than the clip", 3.0, show.phone.sound.size / 2 / 48_000.0, 1e-4)
        show.clip(1)
        show.finish()
        show.check("with a hole", 3000.0, silent = show.sounds(0, 0.5)..3.0)
    }

    @Test fun goesOnWithoutMusicThatIsNotThere() {
        val lost = Song(File(Look.app.cacheDir, "nowhere.mp3").toUri(), 1.0, 44_100)
        val show = Show(tape, listOf(0.5 to 3.0, 4.2 to 6.0), Fade.CROSS, lost)
        val begun = SystemClock.elapsedRealtime()
        show.clip(0); show.clip(1); show.finish()
        assertTrue(SystemClock.elapsedRealtime() - begun < 3_000)
        show.check("without", 0.0)
    }

    @Test fun anythingElseGoesStraightThrough() {
        val plain = Phone(1 shl 20)
        val voice = Voice(Blend(Look.app, plain.sink))
        for (own in listOf(null, Own(1.0, 1.0))) {
            voice.configure(AudioSink.AudioSinkConfig.Builder(Format.Builder().setSampleMimeType(MimeTypes.AUDIO_RAW).setPcmEncoding(C.ENCODING_PCM_16BIT)
                .setSampleRate(44_100).setChannelCount(1).setCustomData(own).build()).build())
            voice.handleDiscontinuity()
        }
        assertEquals(listOf("configure 44100 1", "change", "configure 44100 1", "change"), plain.events)
        assertFalse(voice.hasPendingData())
        assertTrue(abs(plain.sound.size) == 0)
    }
}
