package local.simplevideoeditor

import java.io.File
import java.io.RandomAccessFile
import java.nio.ByteBuffer
import org.junit.Assert.assertArrayEquals
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Test

/** What is added to finished videos for Apple's players, without moving anything else. */
class HeaderTest {
    private fun box(kind: String, vararg content: ByteArray): ByteArray {
        val all = content.fold(ByteArray(0), ByteArray::plus)
        return ByteBuffer.allocate(8 + all.size).putInt(8 + all.size).put(kind.toByteArray()).put(all).array()
    }
    private fun n(vararg v: Int): ByteArray = ByteBuffer.allocate(4 * v.size).apply { v.forEach(::putInt) }.array()

    private fun track(kind: String, format: String, packets: Int, edit: Boolean) = box("trak",
        box("tkhd", n(0, 0, 0, 1, 0, 53_000, 0, 0)), if (edit) box("edts", box("elst", n(0, 1, 53_000, 1152, 1 shl 16))) else ByteArray(0),
        box("mdia", box("mdhd", n(0, 0, 0, 48_000, 254_400, 0)), box("hdlr", n(0, 0), kind.toByteArray(), n(0, 0, 0, 0)),
            box("minf", box("smhd", n(0, 0)), box("stbl",
                box("stsd", n(0, 1), box(format, n(0, 1, 2, 3))), box("stsz", n(0, 0, packets), n(*IntArray(packets) { 9 + it })), box("stco", n(0, 1, 4711))))))

    private val movie = n(0, 0, 0, 10_000, 53_000)
    private fun header(edit: Boolean) = box("moov", box("mvhd", movie), track("vide", "avc1", 7, false), track("soun", "mp4a", 5, edit))
    private val roll = byteArrayOf(0, 0, 0, 26) + "sgpd".toByteArray() + n(1 shl 24, 0x726f6c6c, 2, 1) + byteArrayOf(-1, -1) +
        byteArrayOf(0, 0, 0, 28) + "sbgp".toByteArray() + n(0, 0x726f6c6c, 1, 5, 1)

    /** Completes a file of these parts, and gives back its own parts. */
    private fun complete(vararg parts: ByteArray, keys: List<Int> = emptyList()): List<Pair<String, ByteArray>> {
        val file = File.createTempFile("header", ".mp4")
        try {
            file.writeBytes(parts.fold(ByteArray(0), ByteArray::plus))
            // Once more must change nothing.
            repeat(2) { RandomAccessFile(file, "rw").use { Header.complete(it.channel, it.channel, keys) } }
            return split(file.readBytes())
        } finally { file.delete() }
    }

    private fun split(b: ByteArray): List<Pair<String, ByteArray>> = buildList {
        var at = 0
        while (at < b.size) {
            val size = ByteBuffer.wrap(b).getInt(at)
            assertTrue("$size at $at of ${b.size}", size >= 8 && at + size <= b.size)
            add(String(b, at + 4, 4) to b.copyOfRange(at + 8, at + size))
            at += size
        }
    }

    private fun inside(b: ByteArray, vararg path: String): ByteArray = path.fold(b) { c, kind -> split(c).last { it.first == kind }.second }

    private fun check(moov: ByteArray, edit: List<Int>) {
        val parts = split(moov)
        assertEquals(listOf("mvhd", "trak", "trak"), parts.map { it.first })
        assertArrayEquals(movie, parts[0].second)
        assertArrayEquals("the picture stays as it is", split(track("vide", "avc1", 7, false))[0].second, parts[1].second)
        val sound = parts[2].second
        assertEquals(listOf("tkhd", "edts", "mdia"), split(sound).map { it.first })
        assertArrayEquals(n(*edit.toIntArray()), inside(sound, "edts", "elst"))
        val table = inside(sound, "mdia", "minf", "stbl")
        assertArrayEquals(inside(track("soun", "mp4a", 5, false), "trak", "mdia", "minf", "stbl") + roll, table)
        assertEquals(listOf("mdhd", "hdlr", "minf"), split(inside(sound, "mdia")).map { it.first })
    }

    private val name = box("ftyp", "isom".toByteArray())
    private val data = box("mdat", ByteArray(5000) { it.toByte() })

    @Test fun usesTheRoomBehindIt() {
        val room = box("free", ByteArray(300))
        val whole = name + header(true) + room + data
        val done = complete(name, header(true), room, data)
        assertEquals(listOf("ftyp", "moov", "free", "mdat"), done.map { it.first })
        check(done[1].second, listOf(0, 1, 53_000, 1152, 1 shl 16))
        assertEquals("nothing else moved", whole.size, done.sumOf { it.second.size + 8 })
        assertArrayEquals(data, box("mdat", done[3].second))
    }

    @Test fun growsAtTheEnd() {
        val done = complete(name, data, header(false))
        assertEquals(listOf("ftyp", "mdat", "moov"), done.map { it.first })
        // The sound had no edit list, so it gets a plain one.
        check(done[2].second, listOf(0, 1, 53_000, 0, 1 shl 16))
        assertArrayEquals(data, box("mdat", done[1].second))
    }

    @Test fun movesWhereThereIsNoRoom() {
        for (between in listOf(ByteArray(0), box("free", ByteArray(40)))) {
            val done = complete(name, header(true), between, data)
            assertEquals(listOf("ftyp", "free") + (if (between.isEmpty()) emptyList() else listOf("free")) + listOf("mdat", "moov"), done.map { it.first })
            check(done.last().second, listOf(0, 1, 53_000, 1152, 1 shl 16))
            assertArrayEquals(data, box("mdat", done[done.size - 2].second))
        }
    }

    /** Of twelve pictures the first, the fifth, the sixth and the last are key pictures. */
    @Test fun saysWhichKindEachKeyPictureIs() {
        fun picture(vararg more: ByteArray) = box("trak", box("tkhd", n(0, 0)), box("mdia", box("hdlr", n(0, 0), "vide".toByteArray()), box("minf", box("stbl",
            box("stsd", n(0, 1), box("hvc1", n(0, 1))), box("stss", n(0, 4, 1, 5, 6, 12)), box("stsz", n(0, 0, 12), n(*IntArray(12) { 7 })), *more))))
        val sync = 0x73796e63
        val groups = box("sgpd", n(1 shl 24, sync, 1, 3), byteArrayOf(20, 21, 18)) + box("sbgp", n(0, sync, 6, 1, 1, 3, 0, 1, 2, 1, 3, 5, 0, 1, 2))
        fun header(track: ByteArray) = box("moov", box("mvhd", movie), track, track("soun", "mp4a", 5, true))
        val done = complete(name, header(picture()), box("free", ByteArray(500)), data, keys = listOf(20, 21, 18, 21))
        assertEquals(listOf("ftyp", "moov", "free", "mdat"), done.map { it.first })
        assertArrayEquals(split(picture(groups)).single().second, split(done[1].second).first { it.first == "trak" }.second)
        assertArrayEquals(roll, inside(done[1].second, "trak", "mdia", "minf", "stbl").takeLast(roll.size).toByteArray())
        // If they don't fit together, it's better to say nothing.
        val other = complete(name, header(picture()), box("free", ByteArray(500)), data, keys = listOf(20, 21))
        assertArrayEquals(split(picture()).single().second, split(other[1].second).first { it.first == "trak" }.second)
    }

    @Test fun leavesOtherSoundAlone() {
        for (moov in listOf(box("moov", box("mvhd", movie), track("vide", "avc1", 7, false)), box("moov", box("mvhd", movie), track("soun", "ac-3", 5, false)))) {
            val done = complete(name, moov, data)
            assertEquals(listOf("ftyp", "moov", "mdat"), done.map { it.first })
            assertArrayEquals(moov, box("moov", done[1].second))
        }
    }
}
