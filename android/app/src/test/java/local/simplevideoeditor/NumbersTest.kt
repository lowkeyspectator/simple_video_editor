package local.simplevideoeditor

import java.nio.ByteBuffer
import kotlin.random.Random
import org.junit.Assert.assertArrayEquals
import org.junit.Assert.assertEquals
import org.junit.Assert.assertThrows
import org.junit.Assert.assertTrue
import org.junit.Test

/** New numbers for the settings of HEVC recordings, without changing anything else about them. */
class NumbersTest {
    private fun bytes(hex: String) = hex.chunked(2).map { it.toInt(16).toByte() }.toByteArray()
    private fun units(vararg hex: String) = hex.map { listOf(bytes(it)) }

    private val apple = units("40010c01ffff016000000300b0000003000003003c15c090",
        "420101016000000300b0000003000003003ca00a080c162057b91655350101010080", "4401c02cbc14c9")
    private val android = units("40010c01ffff014000000300a0000003000003003c1b0240",
        "420101014000000300a0000003000003003ca00a080c1fe71b924224b9a808080884", "4401c018c309303324")
    private val x265 = units("40010c01ffff01600000030090000003000003007b959809",
        "42010101600000030090000003000003007ba002348011a77796566924caf016a020202080000003008000001e04", "4401c172b46240")
    private val all = listOf(apple, android, x265)

    /** The bits of a unit, without the bytes that only keep zeros apart. */
    private fun bits(unit: ByteArray): String {
        val plain = ArrayList<Byte>()
        for ((i, b) in unit.withIndex()) if (!(b == 3.toByte() && i >= 2 && unit[i - 1] == 0.toByte() && unit[i - 2] == 0.toByte())) plain += b
        return plain.joinToString("") { (it.toInt() and 0xff or 0x100).toString(2).substring(1) }
    }

    private fun assertNoMarkInside(unit: ByteArray) {
        for (i in 0..unit.size - 3) assertTrue("a mark at $i", unit[i] != 0.toByte() || unit[i + 1] != 0.toByte() || unit[i + 2] > 3 || unit[i + 2] < 0 || unit[i + 2] == 3.toByte())
    }

    @Test fun everyRecordingGetsItsOwn() {
        val numbers = Numbers.of(all)
        val new = all.mapIndexed { i, sets -> sets.map { numbers[i].raised(it[0], 150, 6 to 3) } }
        for ((i, sets) in new.withIndex()) {
            assertEquals(i, Bits(sets[0]).number(32))
            assertEquals(i, Bits(sets[1]).number(33))
            assertEquals(if (i == 0) 0 else 14 + i, Bits(sets[2]).number(34))
            assertEquals(6 to 3, Bits(sets[1]).room())
            sets.forEach(::assertNoMarkInside)
        }
        // The settings belong to each other by the same numbers.
        assertEquals(listOf("0000", "0001", "0010"), new.map { bits(it[1]).substring(16, 20) })
        assertEquals(listOf("1", "010", "011"), new.mapIndexed { i, s -> bits(s[2]).substring(if (i == 0) 17 else 25).take(if (i == 0) 1 else 3) })
        // Going back to the old numbers, limits and level leaves the very same bytes.
        for ((i, sets) in new.withIndex()) if (i > 0) {
            val back = Numbers(mapOf(i to 0), mapOf(i to 0), mapOf(14 + i to 0))
            assertArrayEquals(all[i][2][0], back.raised(sets[2], 0, 0 to 0))
        }
    }

    @Test fun nothingChangesWithoutNeed() {
        for (sets in all) {
            val n = Numbers.of(listOf(sets))[0]
            for (unit in sets) assertArrayEquals(unit[0], n.raised(unit[0], 0, 0 to 0))
        }
    }

    @Test fun slicesNameTheNewNumber() {
        val random = Random(7)
        repeat(20_000) { round ->
            val key = random.nextBoolean()
            val old = listOf(0, 0, 0, 1, 2, 5)[random.nextInt(6)]
            val new = when (old) { 0 -> 15 + random.nextInt(16); 1, 2 -> 31 + random.nextInt(32); else -> 63 }
            fun number(n: Int) = (n + 1).toString(2).let { "0".repeat(it.length - 1) + it }
            val flags = random.nextInt(4).let { if (key) (it or 4).toString(2).substring(1) else (it shr 1).toString() }
            // Many zeros, so that there are many places where they have to be kept apart.
            var rest = ""
            val size = 40 + 8 * random.nextInt(12)
            while (rest.length < size) rest += if (random.nextInt(3) == 0) random.nextInt(256).or(256).toString(2).substring(1) else "0".repeat(random.nextInt(1, 20))
            fun unit(n: Int): ByteArray {
                var b = flags + number(n) + rest
                b = b.take(b.length / 8 * 8 - 8) + "10000000"
                val head = byteArrayOf(((if (key) 19 else 1) shl 1).toByte(), 1)
                val out = ArrayList<Byte>(head.toList())
                var zeros = 0
                for (x in b.chunked(8).map { it.toInt(2) }) {
                    if (zeros == 2 && x <= 3) { out += 3; zeros = 0 }
                    out += x.toByte()
                    zeros = if (x == 0) zeros + 1 else 0
                }
                return out.toByteArray()
            }
            val mark = byteArrayOf(0, 0, 0, 1)
            val packet = mark + unit(old) + byteArrayOf(0, 0, 1) + unit(old)
            val to = ByteBuffer.allocate(packet.size + 16)
            Numbers(emptyMap(), emptyMap(), mapOf(old to new)).copy(ByteBuffer.wrap(packet), to) { it }
            assertArrayEquals("round $round", mark + unit(new) + byteArrayOf(0, 0, 1) + unit(new), to.array().copyOf(to.position()))
        }
    }

    @Test fun settingsInsideTheRecordingChangeToo() {
        val numbers = Numbers.of(all)[2]
        fun packet(sets: List<ByteArray>, slice: String) = byteArrayOf(0) + (sets + bytes(slice)).fold(ByteArray(0)) { sum, u -> sum + byteArrayOf(0, 0, 1) + u }
        val to = ByteBuffer.allocate(1000)
        // The slice begins with a 1 (the first of its picture) and a 0. Then number 0, a single 1, becomes 16: 000010001.
        numbers.copy(ByteBuffer.wrap(packet(x265.map { it[0] }, "2601af0912")), to) { numbers.raised(it, 150, 6 to 3) }
        assertArrayEquals(packet(x265.map { numbers.raised(it[0], 150, 6 to 3) }, "2601822f0912"), to.array().copyOf(to.position()))
    }

    @Test fun thereAreOnlySoMany() {
        fun kinds(n: Int) = List(n) { all[it % 3] }
        val numbers = Numbers.of(kinds(16))
        assertEquals(16, numbers.map { Bits(it.raised(bytes("4401c02cbc14c9"), 0, 0 to 0)).number(34) }.toSet().size)
        assertThrows(IllegalArgumentException::class.java) { Numbers.of(kinds(17)) }
    }
}
