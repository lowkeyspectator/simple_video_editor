package local.simplevideoeditor

import kotlin.random.Random
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

/** How what was read becomes figures and hills. */
class UsageNumbersTest {
    private val mb = 1_000_000L

    /** One reading a second, beginning at second 100. */
    private fun past(memory: List<Long>, processor: Float = 0.3f, free: Float? = null) =
        memory.foldIndexed(Past()) { i, all, bytes -> all.plus(Usage(bytes, processor, 0, free), 100_000L + 1000 * i) }

    @Test fun theProcessorsShareCountsAllCores() {
        assertEquals(0.125f, share(500, 1000, 4), 1e-6f)
        assertEquals(1f, share(8000, 1000, 8), 1e-6f)
        assertEquals("clocks don't agree to the millisecond", 1f, share(8100, 1000, 8), 0f)
        assertEquals(0f, share(0, 1000, 8), 0f)
        assertEquals("no time has passed", 0f, share(5, 0, 8), 0f)
    }

    @Test fun aFigureForTheGpuHoldsForTenSeconds() {
        val gpu = Held()
        assertNull(gpu.at(0))
        gpu.add(Float.NaN, 1000)
        assertNull("Android has said nothing yet", gpu.at(1000))
        gpu.add(63f, 2000)
        for (t in 3000L..12_000L step 1000) { gpu.add(Float.NaN, t); assertEquals("at $t", 63f, gpu.at(t)) }
        gpu.add(Float.NaN, 12_001)
        assertNull(gpu.at(12_001))
        gpu.add(0f, 13_000)
        assertEquals("nothing is free any more", 0f, gpu.at(13_000))
        gpu.add(40f, 14_000)
        assertEquals(40f, gpu.at(14_000))
        assertNull("asking has stopped", gpu.at(60_000))
    }

    @Test fun aMinuteIsKept() {
        val short = past(List(5) { 200 * mb })
        assertEquals(5, short.count)
        assertEquals(5, short.memory.size)
        assertEquals(104_000, short.at)
        val long = past(List(500) { 200 * mb }, free = 60f)
        assertEquals(500, long.count)
        // What is drawn reaches a little beyond both ends of the tile.
        for (hill in listOf(long.memory, long.processor, long.graphics)) assertEquals(Past.WIDE + 2, hill.size)
        assertEquals(200f * mb, long.memory.last(), 1f * mb)
        assertEquals(0.3f, long.processor.last(), 0.001f)
        assertEquals("it rises with the work", 0.4f, long.graphics.last(), 0.001f)
        val anew = long.anew()
        assertEquals("the hills go on from there", 500, anew.count)
        assertNull(anew.now)
        assertTrue(anew.memory.isEmpty() && anew.processor.isEmpty() && anew.graphics.isEmpty())
    }

    @Test fun withoutFiguresTheGpuHasNoHill() {
        var all = past(List(20) { 200 * mb })
        assertTrue(all.graphics.isEmpty())
        repeat(3) { all = all.plus(Usage(200 * mb, 0.3f, 0, 80f), 0) }
        assertEquals(3, all.graphics.size)
        assertTrue(all.plus(Usage(200 * mb, 0.3f, 0), 0).graphics.isEmpty())
    }

    @Test fun hillsHaveNoSpikes() {
        val random = Random(7)
        val hill = (0 until 60).fold(Past()) { all, i -> all.plus(Usage(200 * mb, if (i % 7 == 0) 1f else random.nextFloat() * 0.2f, 0), 0) }.processor
        assertTrue("it rises from the ground", hill.first() <= 0.31f)
        for ((a, b) in hill.zipWithNext()) assertTrue("$a to $b", b - a in -0.31f..0.31f)
    }

    /** How often the scale changes. Whatever happens, the hill has to fit. */
    private fun changes(memory: List<Long>): Int {
        var all = Past()
        val tops = memory.map { bytes ->
            all = all.plus(Usage(bytes, 0f, 0), 0)
            assertTrue("${bytes / mb} MB of ${all.top / mb}", bytes <= all.top * 0.9f && all.memory.max() <= all.top * 0.9f)
            assertTrue("${bytes / mb} MB are hardly seen under ${all.top / mb}", maxOf(all.memory.max(), bytes.toFloat()) >= all.top * 0.4f)
            all.top
        }
        return tops.zipWithNext().count { (a, b) -> a != b }
    }

    @Test fun theScaleOfTheMemoryRarelyChanges() {
        val random = Random(7)
        assertEquals("it wavers", 0, changes(List(600) { (200 + random.nextInt(60)) * mb }))
        assertTrue("it grows", changes(List(300) { (150 + 3 * it) * mb }) <= 6)
        assertEquals("it goes up at once, and down in two steps", 3, changes(List(600) { i -> (if (i in 100..300) 900 else 200) * mb }))
        assertEquals("nothing could be read", 0, changes(List(3) { 0 }))
    }
}
