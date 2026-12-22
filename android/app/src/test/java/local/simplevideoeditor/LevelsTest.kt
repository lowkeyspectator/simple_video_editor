package local.simplevideoeditor

import java.io.File
import java.io.RandomAccessFile
import java.nio.ByteBuffer
import kotlin.math.abs
import kotlin.math.sqrt
import kotlin.random.Random
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

/** How sound is turned into bars, and what files say about when it is heard. */
class LevelsTest {
    // Bars

    @Test fun theLoudestCountsAtEveryZoom() {
        val random = Random(7)
        val peaks = IntArray(2 * Levels.COUNT) { random.nextInt(32768) }
        val levels = Levels(peaks, Levels.COUNT)
        for (grain in 0..Levels.GRAINS) for (i in 0 until (Levels.COUNT shr grain)) {
            val from = Levels.COUNT + (i shl grain)
            val most = (from until from + (1 shl grain)).maxOf { peaks[it] }
            assertEquals("$i of grain $grain", sqrt(most / 32767f), levels.at(i, grain), 0.005f)
        }
    }

    private class Bar(val x: Float, val top: Float, val bottom: Float) { val tall get() = bottom - top }

    private fun Levels.bars(grain: Int, apart: Float, begin: Float, space: Float, from: Float, to: Float): List<Bar> {
        val lines = FloatArray(4 * (((to - from) / space).toInt() + 6))
        val n = bars(grain, apart, begin, space, from, to, 50f, 40f, lines)
        return (0 until n / 4).map { assertEquals(lines[4 * it], lines[4 * it + 2]); Bar(lines[4 * it], lines[4 * it + 1], lines[4 * it + 3]) }
    }

    @Test fun barsStandWhereTheSoundIs() {
        for (loud in listOf(0, 1, 799, 2000, 4095)) {
            val levels = Levels(IntArray(Levels.COUNT) { if (it == loud) 32767 else 0 })
            for (grain in 0..Levels.GRAINS) {
                val space = 5f
                val wide = space / (1 shl grain)
                val at = -300 + (loud + 0.5f) * wide        // where that moment is on screen
                val bars = levels.bars(grain, 1f, -300f, space, at - 100, at + 100)
                assertEquals("mirrored around the middle", 50f, (bars[0].top + bars[0].bottom) / 2, 0.001f)
                val bar = bars.single { it.tall > 0 }
                assertEquals(40f, bar.tall, 0.001f)
                assertTrue("grain $grain, $loud: ${bar.x} for $at", abs(bar.x - at) <= space / 2 + 0.01f)
            }
        }
    }

    @Test fun onlyWhatIsInSightIsDrawn() {
        val levels = Levels(IntArray(Levels.COUNT) { 100 })
        val bars = levels.bars(3, 1f, -1000f, 4f, 0f, 200f)
        assertTrue("${bars.size}", bars.size in 50..53)
        assertTrue(bars.first().x <= 2f && bars.last().x >= 198f)
        // Where the block has ended, there is nothing.
        assertEquals(10, levels.bars(3, 1f, -(512 - 9) * 4f, 4f, 0f, 200f).size)
        assertEquals(0, levels.bars(3, 1f, 300f, 4f, 0f, 200f).size)
    }

    /** Zooming in splits every bar in two. That begins with both exactly where the one was. */
    @Test fun pairsPartFromTheOneTheyComeFrom() {
        val random = Random(3)
        val levels = Levels(IntArray(Levels.COUNT) { random.nextInt(32768) })
        val one = levels.bars(5, 1f, 0f, 8f, 0f, 400f)
        val pairs = levels.bars(4, 0f, 0f, 4f, 0f, 400f)
        for ((i, bar) in one.withIndex()) for (half in pairs.drop(2 * i).take(2)) {
            assertEquals(bar.x, half.x, 0.01f)
            assertEquals(bar.tall, half.tall, 0.01f)
        }
        val own = levels.bars(4, 1f, 0f, 4f, 0f, 400f)
        val halfway = levels.bars(4, 0.5f, 0f, 4f, 0f, 400f)
        for (i in own.indices) assertEquals((pairs[i].x + own[i].x) / 2, halfway[i].x, 0.01f)
    }

    @Test fun blocksAndGrains() {
        assertEquals(0..0, Levels.blocks(Span(0.0, Levels.LENGTH)))
        assertEquals(1..1, Levels.blocks(Span(Levels.LENGTH, Levels.LENGTH + 0.1)))
        assertEquals(0..2, Levels.blocks(Span(5.0, 25.0)))
        assertEquals(3..3, Levels.blocks(Span(31.0, 31.0)))
        assertEquals(0, Levels.grain(8.0, 7f))
        assertEquals(1, Levels.grain(4.0, 7f))
        assertEquals(3, Levels.grain(1.0, 7f))
        assertEquals(Levels.GRAINS, Levels.grain(1e-9, 7f))
    }

    // When sound is heard

    private fun box(kind: String, vararg content: ByteArray): ByteArray {
        val all = content.fold(ByteArray(0), ByteArray::plus)
        return ByteBuffer.allocate(8 + all.size).putInt(8 + all.size).put(kind.toByteArray()).put(all).array()
    }
    private fun n(vararg v: Int): ByteArray = ByteBuffer.allocate(4 * v.size).apply { v.forEach(::putInt) }.array()
    private fun long(vararg v: Long): ByteArray = ByteBuffer.allocate(8 * v.size).apply { v.forEach(::putLong) }.array()

    private fun track(id: Int, kind: String, clock: Int, vararg edits: ByteArray) = box("trak",
        box("tkhd", n(7, 0, 0, id, 0, 53_000, 0, 0)), *edits.map { box("edts", box("elst", it)) }.toTypedArray(),
        box("mdia", box("mdhd", n(0, 0, 0, clock, 254_400, 0)), box("hdlr", n(0, 0), kind.toByteArray(), n(0, 0, 0, 0))))
    private val head = box("mvhd", n(0, 0, 0, 600, 53_000))
    private val picture = track(1, "vide", 600, n(0, 1, 600, 40, 1 shl 16))
    private val one = 1 shl 16

    private fun read(id: Int, vararg parts: ByteArray): Edits? {
        val file = File.createTempFile("edits", ".mp4")
        try {
            file.writeBytes(parts.fold(ByteArray(0), ByteArray::plus))
            return RandomAccessFile(file, "r").use { Edits.read(it.channel, id) }
        } finally { file.delete() }
    }
    private fun sound(edits: ByteArray?, vararg more: ByteArray) =
        read(2, box("ftyp", n(1, 2)), box("mdat", ByteArray(5000)), box("moov", head, picture, if (edits == null) track(2, "soun", 48_000) else track(2, "soun", 48_000, edits), *more))

    @Test fun leavesOutTheRunUp() {
        val edits = sound(n(0, 1, 12_000, 2112, one))!!
        assertEquals(listOf(Stretch(0, 44_000, 20_000_000)), edits.stretches)
        assertTrue(!edits.split)
        assertEquals("nothing is said", emptyList<Stretch>(), sound(null)!!.stretches)
        assertEquals("all of it", listOf(Stretch(0, 44_000)), sound(n(0, 1, 0, 2112, one))!!.stretches)
        assertEquals("long numbers", listOf(Stretch(0, 5_000_000_000_000, 20_000_000)),
            sound(n(1 shl 24, 1) + long(12_000, 5_000_000L * 48_000) + n(one))!!.stretches)
    }

    @Test fun soundMayBeginLaterOrLeaveSomethingOut() {
        assertEquals("a pause, then all but the run-up", listOf(Stretch(500_000, 44_000, 10_000_000)), sound(n(0, 2, 300, -1, one, 6000, 2112, one))!!.stretches)
        assertEquals("the middle is left out", listOf(Stretch(0, 1_000_000, 2_000_000), Stretch(2_000_000, 7_000_000, 3_000_000)),
            sound(n(0, 2, 1200, 48_000, one, 1800, 336_000, one))!!.stretches)
    }

    @Test fun piecesHaveTheirOwnClocks() {
        val pieces = box("mvex", box("trex", n(0, 2, 1, 1024, 0, 0)))
        assertEquals(listOf(Stretch(0, 44_000)), sound(n(0, 1, 0, 2112, one), pieces)!!.also { assertTrue(it.split) }.stretches)
        assertEquals("players leave out the rest", emptyList<Stretch>(), sound(n(0, 2, 300, -1, one, 6000, 2112, one), pieces)!!.stretches)
    }

    @Test fun findsItsTrack() {
        val movie = box("moov", head, track(1, "soun", 48_000, n(0, 1, 600, 480, one)), picture.also { ByteBuffer.wrap(it).putInt(8 + 8 + 12, 3) }, track(2, "soun", 48_000, n(0, 1, 600, 960, one)))
        assertEquals(20_000, read(2, movie)!!.stretches[0].from)
        assertEquals(10_000, read(1, movie)!!.stretches[0].from)
        assertEquals("the first with sound", 10_000, read(0, movie)!!.stretches[0].from)
        assertNull("only a picture", read(9, box("moov", head, picture)))
    }

    @Test fun readsHeadingsOfEveryLength() {
        val movie = box("moov", head, track(2, "soun", 48_000, n(0, 1, 600, 480, one)))
        assertNotNull(read(2, n(1) + "mdat".toByteArray() + long(16 + 100) + ByteArray(100), movie))
        // The last part may not say how long it is.
        assertNotNull(read(2, box("ftyp", n(1)), movie.also { ByteBuffer.wrap(it).putInt(0, 0) }))
        assertNull(read(2, ByteArray(0)))
        assertNull(read(2, "This isn't a video at all, whatever it is called.".toByteArray()))
        assertNull(read(2, n(0x1a45dfa3) + ByteArray(400)))
    }
}
