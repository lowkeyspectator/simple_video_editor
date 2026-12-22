package local.simplevideoeditor

import java.io.EOFException
import java.io.FileDescriptor
import java.io.FileInputStream
import java.io.FileOutputStream
import java.io.IOException
import java.nio.ByteBuffer
import java.nio.channels.FileChannel
import kotlin.math.min

/**
 * Completes the header of a finished video, so that iPhones and Macs play its sound in step with the picture.
 *
 * Encoded sound begins with a moment of nothing, and the file says how much of it to skip. Apple's players only go by that
 * if the file also says that every packet of sound needs the one before it. If not, they skip 2112 samples more, and all
 * of the sound comes 44 ms early. The library that writes our files leaves this out.
 */
object Header {
    fun complete(file: FileDescriptor) = complete(FileInputStream(file).channel, FileOutputStream(file).channel)

    internal fun complete(from: FileChannel, to: FileChannel) {
        val end = from.size()
        var at = 0L
        while (at + 8 <= end) {
            val (kind, size) = from.box(at)
            if (kind != "moov") { at += size; continue }
            val old = from.bytes(at, size.toInt()).array()
            val new = old.with(old.boxes(0, old.size).single()) { if (it.kind == "trak") old.sound(it) else null }
            val more = new.size - size
            if (more == 0L) return
            val next = at + size
            val (neighbour, room) = if (next + 8 <= end) from.box(next) else "" to 0L
            when {
                next == end -> to.put(new, at)
                neighbour == "free" && room >= more + 8 -> {
                    to.put(pack("free").also { ByteBuffer.wrap(it).putInt((room - more).toInt()) }, at + new.size)
                    to.put(new, at)
                }
                // It doesn't fit here. Players skip what is called free, and find the new one at the end.
                else -> {
                    to.put(new, end)
                    to.put("free".toByteArray(), at + 4)
                }
            }
            return
        }
    }

    /** A part of the file: four letters that say what it is, and what it holds. */
    private class Box(val kind: String, val start: Int, val end: Int) { val body get() = start + 8 }

    /** The track with what is missing, or null if that is nothing. */
    private fun ByteArray.sound(track: Box): ByteArray? {
        val table = find(track, "mdia", "minf", "stbl") ?: return null
        val kinds = find(table, "stsd") ?: return null
        val sizes = find(table, "stsz") ?: return null
        val head = find(track, "tkhd") ?: return null
        if (String(this, kinds.body + 12, 4, Charsets.ISO_8859_1) != "mp4a" || find(table, "sgpd") != null) return null
        val b = ByteBuffer.wrap(this)
        val packets = b.getInt(sizes.body + 8)
        // Every packet belongs to one group, and what is said about that is "one packet back".
        val groups = pack("sgpd", numbers(1 shl 24, ROLL, 2, 1) + byteArrayOf(-1, -1)) + pack("sbgp", numbers(0, ROLL, 1, packets, 1))
        val timed = find(track, "edts") != null
        return with(track) { part ->
            when (part.kind) {
                // From the beginning to the end, which goes without saying, except to some players.
                "tkhd" -> if (timed || this[part.body] != 0.toByte()) null
                    else copyOfRange(part.start, part.end) + pack("edts", pack("elst", numbers(0, 1, b.getInt(part.body + 20), 0, 1 shl 16)))
                "mdia" -> with(part) { info ->
                    if (info.kind != "minf") null
                    else with(info) { if (it.kind == "stbl") pack("stbl", copyOfRange(it.body, it.end) + groups) else null }
                }
                else -> null
            }
        }
    }

    private const val ROLL = 0x726f6c6c     // "roll"

    private fun numbers(vararg n: Int): ByteArray = ByteBuffer.allocate(4 * n.size).apply { n.forEach(::putInt) }.array()

    private fun pack(kind: String, content: ByteArray = ByteArray(0)): ByteArray = numbers(8 + content.size) + kind.toByteArray() + content

    private fun ByteArray.boxes(from: Int, to: Int): List<Box> = buildList {
        var at = from
        while (at + 8 <= to) {
            val size = ByteBuffer.wrap(this@boxes).getInt(at)
            if (size < 8 || size > to - at) throw IOException("$size bytes at $at of $to")
            add(Box(String(this@boxes, at + 4, 4, Charsets.ISO_8859_1), at, at + size))
            at += size
        }
    }

    private fun ByteArray.find(box: Box, vararg path: String): Box? =
        path.fold(box as Box?) { b, kind -> b?.let { boxes(it.body, it.end).firstOrNull { inner -> inner.kind == kind } } }

    /** The same box, but with what [change] makes of those inside it. */
    private fun ByteArray.with(box: Box, change: (Box) -> ByteArray?): ByteArray =
        pack(box.kind, boxes(box.body, box.end).map { change(it) ?: copyOfRange(it.start, it.end) }.fold(ByteArray(0), ByteArray::plus))

    private fun FileChannel.box(at: Long): Pair<String, Long> {
        val head = bytes(at, min(16, size() - at).toInt())
        val size = when (val n = head.getInt(0).toLong() and 0xffffffffL) {
            0L -> size() - at       // everything that is left
            1L -> head.getLong(8)   // too long for four bytes
            else -> n
        }
        if (size < 8 || size > size() - at) throw IOException("$size bytes at $at of ${size()}")
        return String(head.array(), 4, 4, Charsets.ISO_8859_1) to size
    }

    private fun FileChannel.bytes(at: Long, size: Int): ByteBuffer {
        val b = ByteBuffer.allocate(size)
        while (b.hasRemaining()) if (read(b, at + b.position()) < 0) throw EOFException()
        return b.flip() as ByteBuffer
    }

    private fun FileChannel.put(data: ByteArray, at: Long) {
        val b = ByteBuffer.wrap(data)
        while (b.hasRemaining()) write(b, at + b.position())
    }
}
