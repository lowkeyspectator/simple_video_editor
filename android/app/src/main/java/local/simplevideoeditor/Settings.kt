package local.simplevideoeditor

import androidx.annotation.OptIn
import androidx.media3.common.Format
import androidx.media3.common.MimeTypes
import androidx.media3.common.util.UnstableApi
import androidx.media3.container.NalUnitUtil
import java.io.ByteArrayOutputStream
import java.nio.ByteBuffer
import kotlin.math.min

/**
 * What a decoder must know before it can draw a recording's pictures. A file keeps this in its header, and a reel from
 * several recordings needs that of each. For Apple's HEVC decoder all of it has to be there, every recording's under
 * numbers of its own ([Numbers]). For H.264 the header has room for one only, so there every key picture brings its
 * recording's along. HEVC does that too, because a decoder may forget the header when it jumps.
 */
@OptIn(UnstableApi::class)
internal class Settings(f: Format) {
    private val hevc = f.sampleMimeType == MimeTypes.VIDEO_H265
    private val all = f.initializationData.flatMap { csd ->
        val at = units(ByteBuffer.wrap(csd)).toList()
        at.mapIndexed { i, from ->
            var to = if (i + 1 < at.size) at[i + 1] - 3 else csd.size
            while (csd[to - 1] == 0.toByte()) to--
            csd.copyOfRange(from, to)
        }
    }
    private fun of(kind: Int) = all.filter { kind(it[0], hevc) == kind }
    /** The units, one list for each kind, in the order in which they build on each other. */
    val sets = (if (hevc) listOf(of(32), of(33), of(34)) else listOf(of(7), of(8))).onEach { require(it.isNotEmpty()) }
    /** What else there is, such as how bright HDR footage gets. */
    val others = all.filter { u -> sets.none { u in it } }

    /** All of them, ready to go in front of a picture. */
    val lead = marked(sets.flatten())
    /** Whether the library can write them all into a header. It takes one of each for H.264, and HEVC's in this order only. */
    val fits = if (hevc) all.take(2).map { kind(it[0], hevc) } == listOf(32, 33) else sets.all { it.size == 1 }
    /** What has to be the same for one decoder to draw two recordings: how finely colours are stored, and in what size. */
    val same: List<Any>
    /** Whether they can get other numbers. A second picture for the other eye is laid out differently. */
    val plain = !hevc || sets.flatten().none(::second)
    /** How much the pictures ask of a decoder: the profile first for H.264, whose [level] can be raised in the header. */
    val demand: Int
    val level: Int
    /** How many pictures an HEVC decoder has to keep, and how many can come out of turn. */
    val room: Pair<Int, Int>
    /** The size of what is seen. */
    private val shown: Pair<Int, Int>

    init {
        if (hevc) {
            val sps = of(33)[0].let { NalUnitUtil.parseH265SpsNalUnit(it, 0, it.size, null) }
            val p = sps.profileTierLevel!!
            same = listOf(sps.bitDepthLumaMinus8, sps.bitDepthChromaMinus8, sps.chromaFormatIdc, sps.decodedWidth, sps.decodedHeight)
            level = p.generalLevelIdc
            demand = level * 512 + (if (p.generalTierFlag) 256 else 0) + p.generalProfileIdc
            room = Bits(of(33)[0]).room()
            shown = sps.width to sps.height
        } else {
            val sps = of(7)[0].let { NalUnitUtil.parseSpsNalUnit(it, 0, it.size) }
            // Baseline, Main, Extended and High store colours the same way. The others are each a case of their own.
            same = listOf(sps.bitDepthLumaMinus8, sps.bitDepthChromaMinus8, sps.frameMbsOnlyFlag, if (sps.profileIdc in listOf(66, 77, 88, 100)) 0 else sps.profileIdc)
            level = sps.levelIdc
            demand = sps.profileIdc * 256 + level
            room = 0 to 0
            shown = sps.width to sps.height
        }
    }

    /**
     * In which sizes an encoder can be asked for more pictures like these: as they are seen, or else with the margin that is
     * cut off again, because they have to be stored in the same size. None if they are out of the ordinary.
     */
    fun sizes(): List<Pair<Int, Int>> {
        val sps = runCatching { Sps(of(if (hevc) 33 else 7)[0], hevc) }.getOrNull()
        return if (sps == null || sps.odd) emptyList() else listOf(shown, sps.width to sps.height).distinct()
    }

    /** How the recording's pictures are packed (its profile), so that an encoder can do the same. Null if that has no name. */
    val profile get() = if (hevc) null else Sps(of(7)[0], hevc).profile

    /**
     * What an encoder says about its pictures, in the words of the recording that they go with. For H.264 its SPS simply
     * counts for them too ([Slices]). An HEVC one says much more about how pictures are packed, so there the encoder keeps
     * its own with the recording's words in it (see [Sps]), and asks for the same class of decoder. Throws when the two
     * don't fit together.
     */
    fun like(own: Settings): Terms {
        val theirs = own.sets[if (hevc) 1 else 0][0]
        val sps = Sps(theirs, hevc)
        if (!hevc) return Slices(sps, Sps(sets[0][0], hevc = false), own.sets[1], sets[1].single()).let { Terms(listOf(marked(listOf(theirs)), marked(listOf(it.pps))), it) }
        val new = sets.map { list ->
            list.map { u ->
                val kind = kind(u[0], hevc)
                val said = if (kind == 33) Sps(u, hevc).also { require(it.fits(sps)) { "stored in another size" } }.like(sps) else u
                if (kind == 32 || kind == 33) Bits(said).run { rank(vps = kind == 32, Bits(theirs)); unit() } else said
            }
        }
        // The library reads them in a way of its own, so if something went wrong, it finds something else in them.
        for (u in new[1]) require(seen(u) == seen(theirs)) { "the settings came out wrong" }
        return Terms(listOf(marked(new.flatten())), null)
    }

    private fun seen(sps: ByteArray): List<Any> =
        NalUnitUtil.parseH265SpsNalUnit(sps, 0, sps.size, null).run { listOf(decodedWidth, decodedHeight, width, height, pixelWidthHeightRatio, colorSpace, colorRange, colorTransfer) }

    companion object {
        /** Null when a file doesn't say, and for kinds of video that don't have them. */
        fun of(f: Format): Settings? =
            if (f.sampleMimeType == MimeTypes.VIDEO_H264 || f.sampleMimeType == MimeTypes.VIDEO_H265) runCatching { Settings(f) }.getOrNull() else null
    }
}

/** What a decoder has to know about new pictures that go with a recording, and what has to change in them for that. */
internal class Terms(val settings: List<ByteArray>, val slices: Slices?)

/**
 * What a reel from several recordings tells players: they prepare for the most demanding one, and so for all of them.
 * Throws when there are more recordings than HEVC has numbers for.
 */
@OptIn(UnstableApi::class)
internal class Needs(pictures: List<Format>) {
    private val hevc = pictures[0].sampleMimeType == MimeTypes.VIDEO_H265
    private val all = pictures.map(::Settings)
    private val level = all.maxOf { it.level }
    private val room = all.maxOf { it.room.first } to all.maxOf { it.room.second }
    /** The different ones, the most demanding first. */
    private val kinds = all.sortedByDescending { it.demand }.distinctBy { it.lead.asList() }
    private val numbers = if (hevc && kinds.size > 1) Numbers.of(kinds.map { it.sets }) else null

    /** What goes in front of a recording's key pictures. */
    fun lead(picture: Format): ByteArray = marked(own(Settings(picture)))

    /** Copies a packet of a recording the way it has to be in this file. Null when it can stay as it is. */
    fun change(picture: Format): ((ByteBuffer, ByteBuffer) -> Unit)? {
        val n = numbers(Settings(picture)) ?: return null
        return { from, to -> n.copy(from, to) { n.raised(it, level, room) } }
    }

    private fun numbers(s: Settings) = numbers?.get(kinds.indexOfFirst { it.lead.contentEquals(s.lead) })
    private fun own(s: Settings) = s.sets.flatten().map { numbers(s)?.raised(it, level, room) ?: it }

    /** For H.264 the library takes the first of each, and for HEVC everything, which has to begin in the usual order. */
    val header: Format = pictures[all.indexOfFirst { it === kinds[0] }].buildUpon().setInitializationData(
        if (hevc) listOf(marked(kinds.flatMap(::own) + kinds.flatMap { it.others }.distinctBy { it.asList() }))
        else kinds[0].sets.let { (sps, pps) -> listOf(marked(listOf(sps[0].copyOf().also { it[3] = level.toByte() })), marked(pps.take(1))) }
    ).build()
}

/**
 * The numbers of an HEVC recording's settings in the finished video, by the numbers they had. The first recording keeps
 * its own. In the others, every slice has to name the new number, right at its beginning. That takes more bits there, so
 * only numbers that need whole bytes more are used, and nothing after them changes.
 */
internal class Numbers(private val vps: Map<Int, Int>, private val sps: Map<Int, Int>, private val pps: Map<Int, Int>) {
    /**
     * Android's own HEVC decoder can only change how many pictures it keeps once it has drawn one. If a recording asked
     * for another number than the header, everything up to its second key picture would be lost after a jump. So they
     * all ask for the same, which does no harm: these numbers only say how many could be needed at most.
     */
    fun raised(unit: ByteArray, level: Int, room: Pair<Int, Int>): ByteArray {
        val kind = kind(unit[0], hevc = true)
        return if (second(unit) || kind !in 32..34) unit else Bits(unit).run { change(kind, level, room, vps, sps, pps); unit() }
    }

    /** Copies a packet with the new numbers. [set] changes the settings it may already bring along. */
    fun copy(from: ByteBuffer, to: ByteBuffer, set: (ByteArray) -> ByteArray) {
        var done = from.position()
        fun rest(until: Int) { to.put(from.duplicate().apply { limit(until); position(done) }); done = until }
        val at = units(from).toList()
        for ((i, unit) in at.withIndex()) {
            val kind = kind(from.get(unit), hevc = true)
            if (kind in 32..34) {
                rest(unit)
                done = if (i + 1 < at.size) at[i + 1] - 3 else from.limit()
                to.put(set(ByteArray(done - unit) { from.get(unit + it) }.dropLastWhile { it == 0.toByte() }.toByteArray()))
            } else if (kind < 32) {
                rest(unit + 2)
                done = slice(from, unit + 2, if (i + 1 < at.size) at[i + 1] - 3 else from.limit(), kind in 16..23, to)
            }
        }
        rest(from.limit())
    }

    /** Writes the beginning of a slice, and returns where the rest goes on unchanged. */
    private fun slice(from: ByteBuffer, start: Int, end: Int, key: Boolean, to: ByteBuffer): Int {
        var at = start
        var seen = 0                // zeros in a row, after two of which a 3 is only there to keep them apart
        var written = 0
        fun next(): Int {
            var b = from.get(at++).toInt() and 0xff
            if (seen == 2 && b == 3 && at < end) { seen = 0; b = from.get(at++).toInt() and 0xff }
            seen = if (b == 0) seen + 1 else 0
            return b
        }
        fun put(b: Int) {
            if (written == 2 && b <= 3) { to.put(3); written = 0 }
            to.put(b.toByte())
            written = if (b == 0) written + 1 else 0
        }
        // Whether it is the first of its picture, for key pictures one bit more, and then the number.
        val flags = if (key) 2 else 1
        var bits = 0L
        repeat(3) { bits = bits shl 8 or next().toLong() }
        val zeros = java.lang.Long.numberOfLeadingZeros(bits shl 40 + flags)
        val size = 2 * zeros + 1
        val old = (bits shr 24 - flags - size).toInt() and (1 shl zeros + 1) - 1
        val new = (pps[old - 1] ?: (old - 1)) + 1
        val more = size(new - 1) - size
        val after = 24 - flags - size
        val all = ((bits shr 24 - flags shl size + more or new.toLong()) shl after) or (bits and (1L shl after) - 1)
        for (n in (24 + more) / 8 - 1 downTo 0) put((all shr 8 * n).toInt() and 0xff)
        while (seen != written && at < end) put(next())
        return at
    }

    companion object {
        /** New numbers for the units of several recordings. */
        fun of(recordings: List<List<List<ByteArray>>>): List<Numbers> {
            val taken = HashSet<Int>()
            var videos = 0
            var sequences = 0
            return recordings.map { (vps, sps, pps) ->
                Numbers(vps.associate { Bits(it).number(32) to videos++ }, sps.associate { Bits(it).number(33) to sequences++ }, pps.associate { unit ->
                    val old = Bits(unit).number(34)
                    old to (0..63).first { it !in taken && size(it) >= size(old) && (size(it) - size(old)) % 8 == 0 }.also(taken::add)
                })
            }.also { require(videos <= 16 && sequences <= 16) }
        }

        /** How many bits a number takes. */
        private fun size(n: Int) = 63 - 2 * Integer.numberOfLeadingZeros(n + 1)
    }
}

/** The bits of a unit in a file's header, to read and change what it says. */
internal class Bits(unit: ByteArray) {
    private val bits = StringBuilder()
    var at = 0
        private set

    init {
        var zeros = 0
        for (b in unit) {
            // A 3 after two zeros is only there so that nothing looks like the start of a unit.
            if (zeros >= 2 && b == 3.toByte()) { zeros = 0; continue }
            zeros = if (b == 0.toByte()) zeros + 1 else 0
            bits.append((b.toInt() and 0xff or 0x100).toString(2), 1, 9)
        }
    }

    fun skip(n: Int) { at += n }
    fun take(n: Int) = bits.substring(at, at + n).toInt(2).also { at += n }
    fun yes() = take(1) == 1

    /** Replaces the next [n] bits. */
    private fun put(n: Int, value: Int) { bits.replace(at, at + n, (value or (1 shl n)).toString(2).substring(1)); at += n }

    /** A number as these units write it: as many zeros as it has bits after the first. */
    fun number(): Int { val zeros = bits.indexOf("1", at) - at; at += zeros; return take(zeros + 1) - 1 }

    private fun number(new: (Int) -> Int) {
        val from = at
        val code = code(new(number()))
        bits.replace(from, at, code)
        at = from + code.length
    }

    /** Whether there is more than the bit that marks the end. */
    val more get() = at < bits.lastIndexOf("1")

    /** Gives an H.264 PPS another number, and that of the SPS it goes with. */
    fun renumber(new: Int, sps: Int) { at = 8; number { new }; number { sps } }

    fun text(from: Int, to: Int): String = bits.substring(from, to)
    /** Puts other bits in the place of some. Without an end, of all that follow. */
    fun replace(from: Int, to: Int = bits.length, with: String) { bits.replace(from, to, with) }

    /** Goes past the profile of an HEVC unit, raising its level on the way. Returns how many lower layers it has. */
    fun profile(vps: Boolean, level: Int = 0): Int {
        at = if (vps) 28 else 20
        val layers = take(3)
        at += (if (vps) 17 else 1) + 88
        val now = take(8)
        if (now < level) { at -= 8; put(8, level) }
        if (layers > 0) {
            val more = List(layers) { take(1) * 88 + take(1) * 8 }
            at += 2 * (8 - layers) + more.sum()
        }
        return layers
    }

    /** Asks for the same class of decoder as the SPS of another recording: how fast it is, and how much it can keep up with. */
    fun rank(vps: Boolean, sps: Bits) {
        val from = if (vps) 48 else 24
        for ((place, n) in listOf(2 to 1, 88 to 8)) replace(from + place, from + place + n, sps.text(24 + place, 24 + place + n))
    }

    /** The number by which others refer to an HEVC unit of this kind. */
    fun number(kind: Int): Int {
        at = 16
        return if (kind == 32) take(4) else { if (kind == 33) profile(vps = false); number() }
    }

    /** From after the number of a unit to where it says how many pictures to keep. */
    private fun sizes(vps: Boolean, layers: Int) {
        if (!vps) {
            if (number() == 3) at++         // how colours are stored
            repeat(2) { number() }          // width and height
            if (take(1) == 1) repeat(4) { number() }
            repeat(3) { number() }
        }
        if (take(1) == 1) repeat(layers * 3) { number() }       // the lower layers, which need no more than the last
    }

    /** How many pictures an HEVC recording needs kept, and how many come out of turn. */
    fun room(): Pair<Int, Int> { val layers = profile(vps = false); number(); sizes(false, layers); return number() to number() }

    fun change(kind: Int, level: Int, room: Pair<Int, Int>, vps: Map<Int, Int>, sps: Map<Int, Int>, pps: Map<Int, Int>) {
        at = 16
        if (kind == 34) { number { pps[it] ?: it }; number { sps[it] ?: it }; return }
        val video = take(4)
        at -= 4
        put(4, vps[video] ?: video)
        val layers = profile(kind == 32, level)
        if (kind == 33) number { sps[it] ?: it }
        sizes(kind == 32, layers)
        number { maxOf(it, room.first) }
        number { maxOf(it, room.second) }
    }

    fun unit(): ByteArray {
        bits.setLength(bits.lastIndexOf("1") + 1)               // the end is marked by a 1, and filled up with zeros
        while (bits.length % 8 != 0) bits.append('0')
        val out = ByteArrayOutputStream()
        var zeros = 0
        for (i in bits.indices step 8) {
            val b = bits.substring(i, i + 8).toInt(2)
            if (zeros >= 2 && b <= 3) { out.write(3); zeros = 0 }
            zeros = if (b == 0) zeros + 1 else 0
            out.write(b)
        }
        return out.toByteArray()
    }

    companion object {
        /** The bits of a number, see [number]. */
        fun code(n: Int) = (n + 1).toString(2).let { "0".repeat(it.length - 1) + it }
    }
}

/**
 * What all pictures of a recording share (its SPS), taken apart. Most of an HEVC one is the encoder's own business. But it
 * also says what to cut off at the edges and what the colours mean, and every encoder has its own words for that, or none.
 * So new pictures take over the recording's, or they would look different for a moment.
 */
internal class Sps(private val unit: ByteArray, private val hevc: Boolean) {
    private val b = Bits(unit)
    /** The size pictures are stored in, before anything is cut off. */
    val width: Int
    val height: Int
    /** What phones and downloads don't have: something cut off at the left or the top, fields, or finer colours. */
    val odd: Boolean

    // Only for H.264: its number, the profile, how slices say which picture they belong to and when it is shown, how many
    // bits that takes, and how many pictures others can lean on.
    var number = 0; private set
    var profile = 0; private set
    var counted = 0; private set
    var order = 0; private set
    var ordered = 0; private set
    var steady = false; private set
    var leaned = 0; private set

    // Only for HEVC, where it says what is cut off, and how the pictures are meant.
    private var edges = 0
    private var edgesEnd = 0
    private var words = 0
    private var wordsEnd = 0
    private var said = false

    init {
        var chroma = 1
        var other = false
        var deep = 0
        val cut: List<Int>
        if (hevc) {
            val layers = b.profile(vps = false)
            b.number()
            chroma = b.number()
            if (chroma == 3) b.skip(1)
            width = b.number()
            height = b.number()
            edges = b.at
            cut = cut()
            edgesEnd = b.at
            deep = b.number() + b.number()
            val order = b.number() + 4
            repeat(if (b.yes()) layers + 1 else 1) { repeat(3) { b.number() } }
            repeat(6) { b.number() }
            // How finely each part of a block is stored.
            if (b.yes() && b.yes()) for (size in 0..3) repeat(if (size == 3) 2 else 6) {
                if (!b.yes()) b.number() else repeat(min(64, 16 shl 2 * size) + if (size > 1) 1 else 0) { b.number() }
            }
            b.skip(2)
            if (b.yes()) { b.skip(8); repeat(2) { b.number() }; b.skip(1) }
            // Which pictures others lean on, and how far away they are. A list can also be told from the one before it.
            var far = emptyList<Int>()
            repeat(b.number()) { n ->
                far = if (n > 0 && b.yes()) {
                    val by = if (b.yes()) -1 - b.number() else 1 + b.number()
                    val next = (far + 0).map { it + by }.filter { (b.yes() || b.yes()) && it != 0 }
                    next.filter { it < 0 }.sortedDescending() + next.filter { it > 0 }.sorted()
                } else List(2) { b.number() }.flatMapIndexed { later, count ->
                    var place = 0
                    List(count) { place += (b.number() + 1) * if (later == 1) 1 else -1; b.skip(1); place }
                }
            }
            if (b.yes()) repeat(b.number()) { b.skip(order + 1) }
            b.skip(2)
            words = b.at
            said = b.yes()
            if (said) {
                if (b.yes() && b.take(8) == 255) b.skip(32)
                if (b.yes()) b.skip(1)
                if (b.yes()) { b.skip(4); if (b.yes()) b.skip(24) }
                if (b.yes()) repeat(2) { b.number() }
            }
            wordsEnd = b.at
        } else {
            b.skip(8)
            profile = b.take(8)
            b.skip(16)
            number = b.number()
            if (profile !in listOf(66, 77, 88)) {
                chroma = b.number()
                if (chroma == 3) b.skip(1)
                deep = b.number() + b.number()
                // Packed without loss, or each part of a block as finely as it says here.
                other = b.yes() or b.yes()
            }
            // The rest is somewhere else then.
            if (!other) {
                counted = b.number() + 4
                order = b.number()
                if (order == 0) ordered = b.number() + 4
                if (order == 1) { steady = b.yes(); repeat(2) { b.number() }; repeat(b.number()) { b.number() } }
                leaned = b.number()
                b.skip(1)
            }
            width = if (other) 0 else (b.number() + 1) * 16
            height = if (other) 0 else (b.number() + 1) * 16
            if (!other && !b.yes()) other = true        // fields
            b.skip(1)
            cut = if (other) emptyList() else cut()
        }
        odd = other || chroma != 1 || deep != 0 || cut.isNotEmpty() && (cut[0] != 0 || cut[2] != 0)
    }

    /** What is cut off at the left, right, top and bottom. */
    private fun cut() = if (b.yes()) List(4) { b.number() } else emptyList()

    fun fits(own: Sps) = !odd && !own.odd && width == own.width && height == own.height

    /** An HEVC one in the words of the recording that its pictures go with. */
    fun like(own: Sps): ByteArray = Bits(unit).run {
        // From the back, so that what comes before stays where it is.
        val theirs = own.b.text(own.words, own.wordsEnd)
        replace(words, wordsEnd, if (!own.said && said) "10000" else if (own.said && !said) theirs + "000000" else theirs)
        replace(edges, edgesEnd, own.b.text(own.edges, own.edgesEnd))
        unit()
    }
}

private fun marked(units: List<ByteArray>) = units.fold(ByteArray(0)) { sum, u -> sum + byteArrayOf(0, 0, 0, 1) + u }

/** Whether an HEVC unit is about another picture than the main one, such as that for the other eye. */
private fun second(unit: ByteArray) = unit[0].toInt() and 1 != 0 || unit[1].toInt() and 0xf8 != 0

/** Where each unit of an H.264 or HEVC packet begins, just after its 00 00 01 mark. */
internal fun units(data: ByteBuffer) = sequence {
    var i = data.position()
    val end = data.limit() - 3
    while (i < end) {
        if (data.get(i + 2).toInt() and 0xff > 1) i += 3
        else if (data.get(i).toInt() == 0 && data.get(i + 1).toInt() == 0 && data.get(i + 2).toInt() == 1) { yield(i + 3); i += 3 }
        else i++
    }
}

/** What a unit is for, from its first byte. */
internal fun kind(first: Byte, hevc: Boolean) = if (hevc) first.toInt() shr 1 and 0x3f else first.toInt() and 0x1f
