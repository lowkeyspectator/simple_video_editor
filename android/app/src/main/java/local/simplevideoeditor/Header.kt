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
 * Completes the header of a finished video with what the library that writes our files leaves out. Only Apple's players
 * need it, on iPhones and Macs.
 *
 * Encoded sound begins with a moment of nothing, and the file says how much of it to skip. These players only go by that
 * if the file also says that every packet of sound needs the one before it. If not, they skip 2112 samples more, and all
 * of the sound comes 44 ms early.
 *
 * In HEVC, a few pictures shown just before a key picture may lean on it and on earlier ones as well. If the file doesn't
 * say which kind each key picture is, these players can't jump to them.
 */
object Header {
    /** [keys] has the kind of every key picture, for HEVC only. */
    fun complete(file: FileDescriptor, keys: List<Int> = emptyList()) = complete(FileInputStream(file).channel, FileOutputStream(file).channel, keys)

    internal fun complete(from: FileChannel, to: FileChannel, keys: List<Int> = emptyList()) {
        val end = from.size()
        var at = 0L
        while (at + 8 <= end) {
            val (kind, size) = from.box(at)
            if (kind != "moov") { at += size; continue }
            val old = from.bytes(at, size.toInt()).array()
            val new = old.with(old.boxes(0, old.size).single()) { if (it.kind == "trak") old.sound(it) ?: old.picture(it, keys) else null }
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

    /** A sound track with what is missing, or null if that is nothing. */
    private fun ByteArray.sound(track: Box): ByteArray? {
        val table = table(track) ?: return null
        val kinds = find(table, "stsd") ?: return null
        val head = find(track, "tkhd") ?: return null
        if (String(this, kinds.body + 12, 4, Charsets.ISO_8859_1) != "mp4a") return null
        val packets = number(find(table, "stsz") ?: return null, 8)
        // From the beginning to the end, which goes without saying, except to some players.
        val edit = if (find(track, "edts") != null || this[head.body] != 0.toByte()) ByteArray(0)
            else pack("edts", pack("elst", numbers(0, 1, number(head, 20), 0, 1 shl 16)))
        // Every packet belongs to one group, and what is said about that is "one packet back".
        val groups = groups("roll", listOf(byteArrayOf(-1, -1)), listOf(packets to 1))
        return with(track) {
            when (it.kind) {
                "tkhd" -> copyOfRange(it.start, it.end) + edit
                "mdia" -> with(it, listOf("minf", "stbl"), groups)
                else -> null
            }
        }
    }

    /** The same for the picture, the only one with a list of [keys]. */
    private fun ByteArray.picture(track: Box, keys: List<Int>): ByteArray? {
        val table = table(track) ?: return null
        val places = find(table, "stss") ?: return null
        val pictures = number(find(table, "stsz") ?: return null, 8)
        if (keys.isEmpty() || number(places, 4) != keys.size) return null
        val kinds = keys.distinct()
        // Each key picture belongs to the group of its kind, and those between them to none.
        val runs = ArrayList<Pair<Int, Int>>()
        var next = 1
        for ((i, kind) in keys.withIndex()) {
            val at = number(places, 8 + 4 * i)
            if (at > next) runs += at - next to 0
            runs += 1 to kinds.indexOf(kind) + 1
            next = at + 1
        }
        if (next <= pictures) runs += pictures + 1 - next to 0
        return with(track, listOf("mdia", "minf", "stbl"), groups("sync", kinds.map { byteArrayOf(it.toByte()) }, runs))
    }

    /** Where a track lists its packets, unless they are in groups already. */
    private fun ByteArray.table(track: Box): Box? = find(track, "mdia", "minf", "stbl")?.takeIf { find(it, "sgpd") == null }

    /** What there is to say about groups of packets, and which packets belong to which: how many in a row, and the group from 1. */
    private fun groups(name: String, about: List<ByteArray>, runs: List<Pair<Int, Int>>): ByteArray =
        pack("sgpd", numbers(1 shl 24) + name.toByteArray() + numbers(about[0].size, about.size) + about.reduce(ByteArray::plus)) +
            pack("sbgp", numbers(0) + name.toByteArray() + numbers(runs.size) + numbers(*runs.flatMap { it.toList() }.toIntArray()))

    private fun ByteArray.number(box: Box, at: Int) = ByteBuffer.wrap(this).getInt(box.body + at)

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

    /** The same box, with [more] at the end of the one that [path] leads to. */
    private fun ByteArray.with(box: Box, path: List<String>, more: ByteArray): ByteArray =
        if (path.isEmpty()) pack(box.kind, copyOfRange(box.body, box.end) + more)
        else with(box) { if (it.kind == path[0]) with(it, path.drop(1), more) else null }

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
