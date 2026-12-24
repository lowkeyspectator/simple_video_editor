package local.simplevideoeditor

import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

/** Who does the work, on phones that exist only here. */
class ChipsTest {
    /** An encoder that goes up to this size. */
    private fun coder(name: String, width: Int, height: Int) = Coder(name, "hevc" in name, "chip" in name) { w, h -> w <= width && h <= height }

    /** The way Android's own really are: good enough for 1080p, and with HEVC only for tiny pictures. */
    private val own = listOf(coder("own avc", 2048, 1088), coder("own hevc", 512, 512))
    private val large = listOf(coder("chip avc", 4096, 2176), coder("chip hevc", 4096, 2176))

    private fun List<Coder>.name(width: Int, height: Int, hevc: Boolean) = best(width, height, hevc)?.name
    private fun List<Coder>.plan(width: Int = 3840, height: Int = 2160) =
        Plan(listOf(Cut(Facts(100.0, width, height, 30.0, hdr = false, hasSound = true, bitrate = 40e6), 10.0))) { w, h, hevc -> best(w, h, hevc) != null }

    private val sizes = Plan.HEIGHTS.map { Plan.canvas(16 / 9.0, it) }

    @Test fun chipsForBoth() {
        // Whatever the order of the phone's list is.
        for (phone in listOf(large + own, own + large, own + large.reversed())) {
            for ((w, h) in sizes) for (hevc in listOf(true, false)) {
                val wanted = if (hevc) "chip hevc" else "chip avc"
                assertEquals("$w x $h", wanted, phone.name(w, h, hevc))
                assertEquals("$h x $w", wanted, phone.name(h, w, hevc))
            }
            assertEquals(Plan.HEIGHTS, phone.plan().heights)
            for (lines in Plan.HEIGHTS) {
                assertTrue(phone.plan().recipe(Choice(lines)).hevc)
                assertFalse(phone.plan().recipe(Choice(lines, compatible = true)).hevc)
                assertTrue("there is a choice at $lines", phone.plan().both(Choice(lines)))
            }
        }
    }

    /** The chip makes H.264. The processor could make HEVC, but slowly and with a hot phone. */
    @Test fun aChipForH264Only() {
        val chip = coder("chip avc", 4096, 2176)
        for (phone in listOf(own + chip, listOf(coder("own hevc", 4096, 4096), coder("own avc", 4096, 4096), chip))) {
            for ((w, h) in sizes + (480 to 480)) for ((a, b) in listOf(w to h, h to w)) {
                assertNull("$a x $b", phone.name(a, b, hevc = true))
                assertEquals("$a x $b", "chip avc", phone.name(a, b, hevc = false))
            }
            for (footage in listOf(phone.plan(), phone.plan(2160, 3840))) {
                assertEquals(Plan.HEIGHTS, footage.heights)
                for (lines in Plan.HEIGHTS) for (shape in Shape.entries) {
                    assertFalse("$lines $shape", footage.recipe(Choice(lines, shape = shape)).hevc)
                    assertFalse("nothing to choose at $lines $shape", footage.both(Choice(lines, shape = shape)))
                }
            }
        }
    }

    @Test fun aChipThatEndsAt1080p() {
        val phone = listOf(coder("own avc", 4096, 2176), coder("chip avc", 1920, 1088), coder("chip hevc", 1920, 1088), coder("own hevc", 4096, 2176))
        for (hevc in listOf(true, false)) {
            assertNull("only the processor goes further", phone.name(2560, 1440, hevc))
            assertNull(phone.name(2160, 3840, hevc))
            assertEquals(if (hevc) "chip hevc" else "chip avc", phone.name(1080, 1920, hevc))
        }
        for (footage in listOf(phone.plan(), phone.plan(2160, 3840))) {
            assertEquals(listOf(1080, 720, 480), footage.heights)
            assertEquals(1080, footage.closest)
        }
        // Where no chip can do the size at all, HEVC by the processor is better than nothing. Android's own is far too small for that.
        val other = listOf(coder("chip avc", 1920, 1088), coder("own hevc", 4096, 2176))
        assertEquals("own hevc", other.name(3840, 2160, hevc = true))
        assertNull(other.name(1920, 1080, hevc = true))
    }

    @Test fun oneChipGoesFurtherThanTheOther() {
        val phone = own + coder("chip avc", 1920, 1088) + coder("chip hevc", 4096, 2176)
        assertEquals(Plan.HEIGHTS, phone.plan().heights)
        assertFalse("4K is only there in HEVC", phone.plan().both(Choice(2160)))
        assertTrue(phone.plan().recipe(Choice(2160, compatible = true)).hevc)
        assertTrue(phone.plan().both(Choice(1080)))
        // The other way round, with a chip for HEVC that ends early.
        val other = own + coder("chip avc", 4096, 2176) + coder("chip hevc", 1920, 1088)
        assertFalse(other.plan().recipe(Choice(2160)).hevc)
        assertTrue(other.plan().recipe(Choice(1080)).hevc)
    }

    /** The first chip that is large enough, not just the first one. */
    @Test fun severalChips() {
        val phone = own + coder("small chip avc", 1280, 720) + coder("large chip avc", 4096, 2176)
        assertEquals("small chip avc", phone.name(1280, 720, hevc = false))
        assertEquals("large chip avc", phone.name(1080, 1920, hevc = false))
    }

    /** Every emulator. There the processor has to do it. */
    @Test fun noChips() {
        assertEquals("own avc", own.name(1920, 1080, hevc = false))
        assertNull(own.name(1920, 1080, hevc = true))
        assertEquals("own hevc", own.name(480, 480, hevc = true))
        val footage = own.plan()
        assertEquals(listOf(1080, 720, 480), footage.heights)
        assertFalse(footage.recipe(Choice(1080)).hevc)
        assertFalse(footage.both(Choice(1080)))
        assertTrue(footage.recipe(Choice(480, shape = Shape.SQUARE)).hevc)
        assertTrue(footage.both(Choice(480, shape = Shape.SQUARE)))
        assertNull(emptyList<Coder>().best(1920, 1080, hevc = false))
    }

    @Test fun chipsAreTriedFirst() {
        val names = listOf("chip", "own", "other")
        val some = names.indices.flatMap { n -> combinations(names, n + 1) } + listOf(emptyList())
        for (decoders in some) for (encoders in some) {
            val found = pairs(decoders, encoders, { it == "chip" }, { it == "own" })
            val what = "$decoders $encoders: $found"
            assertEquals(what, found.distinct(), found)
            // What was tried before there was a rule for chips.
            val plain = "own".takeIf { it in decoders }
            for ((d, e) in listOf(decoders.firstOrNull() to encoders.firstOrNull(), plain to encoders.firstOrNull(), plain to encoders.firstOrNull { it == "own" }))
                if (d != null && e != null) assertTrue(what, d to e in found)
            if (decoders.isEmpty() || encoders.isEmpty()) { assertTrue(what, found.isEmpty()); continue }
            if ("chip" in decoders) assertEquals(what, "chip", found[0].first)
            if ("chip" in encoders) assertEquals(what, "chip", found[0].second)
        }
        // On a phone that lists its chips first, as nearly all do, nothing has changed.
        assertEquals(listOf("chip" to "chip", "own" to "chip", "own" to "own"), pairs(listOf("chip", "own"), listOf("chip", "own"), { it == "chip" }, { it == "own" }))
    }

    /** Every way to put [n] of them in a row. */
    private fun combinations(all: List<String>, n: Int): List<List<String>> =
        if (n == 0) listOf(emptyList()) else all.flatMap { a -> combinations(all - a, n - 1).map { listOf(a) + it } }

    @Test fun whoDraws() {
        val chips = listOf("Adreno (TM) 740", "Mali-G715", "PowerVR B-Series BXM-8-256", "Samsung Xclipse 940", "Android Emulator OpenGL ES Translator (Apple M5)",
            "ANGLE (Qualcomm, Vulkan 1.3.128 (Adreno (TM) 750 (0x43051401)), Qualcomm Technologies Inc. Adreno Vulkan Driver-512.762.12)")
        val programs = listOf("Google SwiftShader", "Android Emulator OpenGL ES Translator (Google SwiftShader)", "llvmpipe (LLVM 15.0.7, 256 bits)", "softpipe",
            "ANGLE (Google, Vulkan 1.3.0 (SwiftShader Device (LLVM 10.0.0) (0x0000C0DE)), SwiftShader driver-5.0.0)", "Android PixelFlinger 1.4")
        for (name in chips) assertEquals(name, Worker.CHIP, drawer(name))
        for (name in programs) assertEquals(name, Worker.PROCESSOR, drawer(name))
    }
}
