package local.simplevideoeditor

import androidx.annotation.OptIn
import androidx.media3.common.C
import androidx.media3.common.Format
import androidx.media3.common.MimeTypes
import androidx.media3.common.util.UnstableApi
import androidx.media3.exoplayer.audio.AudioSink
import androidx.test.ext.junit.runners.AndroidJUnit4
import java.lang.reflect.Proxy
import java.nio.ByteBuffer
import java.nio.ByteOrder
import kotlin.math.PI
import kotlin.math.abs
import kotlin.math.max
import kotlin.math.min
import kotlin.math.sin
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test
import org.junit.runner.RunWith

/** The reel's sound: every clip at its own speed and volume, in the right order, however slowly the phone takes it. */
@OptIn(UnstableApi::class)
@RunWith(AndroidJUnit4::class)
class VoiceTest {
    /** Stands in for the loudspeaker. Takes at most [gulp] bytes at a time, and nothing at all every other time. */
    private class Phone(private val gulp: Int) {
        val events = ArrayList<String>()
        val sound = ArrayList<Short>()
        val times = ArrayList<Pair<Long, Int>>()      // when a buffer belongs, and how much had come before it
        var current: ByteBuffer? = null
        var busy = false
        var ended = false

        val sink = Proxy.newProxyInstance(AudioSink::class.java.classLoader, arrayOf(AudioSink::class.java)) { _, method, args ->
            when (method.name) {
                "handleBuffer" -> take(args[0] as ByteBuffer, args[1] as Long)
                "configure" -> { events += "configure at ${sound.size}"; null }
                "handleDiscontinuity" -> { events += "change at ${sound.size}"; null }
                "playToEndOfStream" -> { ended = true; null }
                "flush" -> { events += "flush"; current = null; ended = false; null }
                "isEnded" -> ended
                "hasPendingData" -> false
                "getCurrentPositionUs" -> 0L
                else -> null
            }
        } as AudioSink

        private fun take(b: ByteBuffer, time: Long): Boolean {
            assertTrue("the same buffer until it is empty", current == null || current === b)
            assertEquals(ByteOrder.LITTLE_ENDIAN, b.order())
            busy = !busy
            if (busy) return false
            if (current == null) times += time to sound.size
            current = b
            repeat(min(gulp, b.remaining()) / 2) { sound += b.short }
            if (b.hasRemaining()) return false
            current = null
            return true
        }
    }

    private val rate = 48_000
    private fun format(own: Own?) = Format.Builder().setSampleMimeType(MimeTypes.AUDIO_RAW).setPcmEncoding(C.ENCODING_PCM_16BIT)
        .setSampleRate(rate).setChannelCount(1).setCustomData(own).build()

    /** Plays [seconds] of a 500 Hz tone that belongs at [at], the way the player hands over decoded packets. */
    private fun Voice.clip(own: Own?, at: Double, seconds: Double) {
        handleDiscontinuity()
        val pace = own?.pace ?: 1.0
        val total = (seconds * rate).toInt()
        var first = true
        for (from in 0 until total step 1024) {
            val n = min(1024, total - from)
            val b = ByteBuffer.allocateDirect(n * 2).order(ByteOrder.nativeOrder())
            repeat(n) { b.putShort((sin((from + it) * 2 * PI * 500 / rate) * 20_000).toInt().toShort()) }
            b.flip()
            if (first) configure(AudioSink.AudioSinkConfig.Builder(format(own)).build())
            first = false
            val time = ((at + from.toDouble() / rate / pace) * 1e6).toLong()
            var tries = 0
            while (!handleBuffer(b, time, 1)) assertTrue("gets stuck", ++tries < 10_000)
        }
    }

    private fun Voice.finish() {
        var tries = 0
        while (!isEnded) { playToEndOfStream(); assertTrue("never ends", ++tries < 10_000) }
    }

    private fun pitch(s: List<Short>): Double = s.zipWithNext().count { (a, b) -> a < 0 && b >= 0 } * rate.toDouble() / s.size
    private fun peak(s: List<Short>) = s.maxOf { abs(it.toInt()) }

    @Test fun everyClipKeepsItsSpeedAndVolume() {
        for (gulp in listOf(300, 1 shl 20)) {
            val phone = Phone(gulp)
            val v = Voice(phone.sink)
            v.clip(Own(1.0, 1.0), 100.0, 1.0)
            v.clip(Own(2.0, 1.0), 101.0, 1.0)
            v.clip(Own(0.5, 0.5), 101.5, 0.4)
            v.clip(null, 102.3, 0.5)
            v.finish()
            // 1 s as it is, 1 s in half a second, 0.4 s in 0.8 s, 0.5 s as it is.
            val joins = phone.events.filter { it.startsWith("configure") }.map { it.substringAfterLast(' ').toInt() }
            val expected = listOf(0.0, 1.0, 1.5, 2.3).map { (it * rate).toInt() }
            joins.zip(expected).forEach { (a, b) -> assertEquals("clips begin at $joins", b.toDouble(), a.toDouble(), rate * 0.012) }
            assertEquals(2.8 * rate, phone.sound.size.toDouble(), rate * 0.025)
            // The clip before is out in full before the next is announced.
            assertEquals(phone.events.map { it.substringBefore(' ') }, List(4) { listOf("change", "configure") }.flatten())
            for ((n, volume) in listOf(20_000, 20_000, 10_000, 20_000).withIndex()) {
                val part = phone.sound.subList(joins[n] + 2000, (joins.getOrNull(n + 1) ?: phone.sound.size) - 2000)
                assertEquals("clip $n keeps its pitch", 500.0, pitch(part), 12.0)
                assertEquals("clip $n is as loud as chosen", volume.toDouble(), peak(part).toDouble(), volume * 0.06)
            }
            // Every buffer says when it belongs. Within a clip that has to agree with the sound before it.
            for (n in 0 until 4) {
                val own = phone.times.filter { it.second >= joins[n] && it.second < (joins.getOrNull(n + 1) ?: Int.MAX_VALUE) }
                assertEquals(100.0 + listOf(0.0, 1.0, 1.5, 2.3)[n], own.first().first / 1e6, 0.001)
                for ((time, before) in own) assertEquals((time - own.first().first) / 1e6, (before - own.first().second).toDouble() / rate, 0.001)
            }
        }
    }

    @Test fun jumpingForgetsWhatWasLeft() {
        val phone = Phone(1 shl 20)
        val v = Voice(phone.sink)
        v.clip(Own(2.0, 1.0), 10.0, 0.5)
        v.flush()
        phone.sound.clear(); phone.times.clear()
        // After a jump within a clip the player goes on without describing the sound again.
        val b = ByteBuffer.allocateDirect(48_000).order(ByteOrder.nativeOrder())
        repeat(24_000) { b.putShort((sin(it * 2 * PI * 500 / rate) * 20_000).toInt().toShort()) }
        b.flip()
        while (!v.handleBuffer(b, 30_000_000, 1)) Unit
        assertFalse(v.isEnded)
        v.finish()
        assertEquals(30_000_000, phone.times.first().first)
        assertEquals(12_000.0, phone.sound.size.toDouble(), 500.0)
        // A gap in the recording moves the rest along with it.
        v.flush()
        phone.times.clear()
        for (at in listOf(40.0, 40.05, 41.0)) {
            val c = ByteBuffer.allocateDirect(9600).order(ByteOrder.nativeOrder())
            while (!v.handleBuffer(c, (at * 1e6).toLong(), 1)) Unit
        }
        v.finish()
        assertTrue("${phone.times}", phone.times.any { it.first >= 40_990_000 } && max(0L, phone.times.last().first) < 41_060_000)
    }
}
