package local.simplevideoeditor

import java.nio.ByteBuffer

/**
 * Makes an encoder's H.264 pictures go by the recording's own SPS, so that decoders notice nothing where the new pictures
 * begin and end. Android's own starts all over when it meets another SPS, and loses pictures if somebody jumps just then.
 *
 * Every slice begins with some numbers about itself, and the SPS says how long they are. Those are written anew, and what
 * is drawn stays as it is. Only the PPS is the encoder's, under a number that the recording doesn't use. Throws when the
 * two don't go together.
 */
internal class Slices(private val own: Sps, private val new: Sps, theirs: List<ByteArray>, pps: ByteArray) {
    private val number = theirs.map { Bits(it).run { skip(8); number() } }.let { taken -> (0..255).first { it !in taken } }
    val pps = Bits(pps).run { renumber(number, own.number); unit() }

    private val arithmetic: Boolean     // how the pictures are packed (CABAC)
    private val late: Boolean           // whether slices say when the second field is shown
    private val usual: Int              // how many pictures a slice can lean on, if it doesn't say
    private val weighted: Boolean
    private val filter: Boolean         // whether slices say how their blocks are smoothed
    private val again: Boolean          // whether slices say if they are sent twice
    private var count = 0               // how many pictures others can lean on there were since the last key picture

    init {
        val b = Bits(pps)
        b.skip(8)
        repeat(2) { b.number() }
        arithmetic = b.yes()
        late = b.yes()
        require(b.number() == 0) { "slices in groups" }
        usual = b.number() + 1
        b.number()
        weighted = b.yes()
        b.skip(2)
        repeat(3) { b.number() }
        filter = b.yes()
        b.skip(1)
        again = b.yes()
        // What the recording's profile doesn't have, some decoders don't expect.
        require(own.fits(new) && own.order != 1 && (own.profile >= 100 || !b.more && (own.profile == 77 || !arithmetic))) { "another kind of H.264" }
    }

    /**
     * Copies the slice from [unit] to [end], one after another. [n] says how many pictures ago the last key picture was, and
     * [id] is that key picture's number, which must not be the same for two in a row.
     */
    fun copy(from: ByteBuffer, unit: Int, end: Int, n: Int, id: Int, to: ByteBuffer) {
        val first = from.get(unit).toInt()
        val key = first and 31 == 5
        val r = In(from, unit + 1, end)
        val w = Out(to.put(first.toByte()))
        fun same(bits: Int) = r.take(bits).also { w.put(bits, it) }
        fun number() = r.number().also(w::number)

        number()                                                    // where it is in the picture
        val leans = when (number() % 5) { 0 -> true; 2 -> false; else -> error("an unusual slice") }
        r.number()
        w.number(number)
        // Which picture it is. The encoder may start over sooner or later than the recording does.
        val which = r.take(new.counted)
        count = if (key) 0 else count + (which - count and (1 shl new.counted) - 1)
        w.put(own.counted, count and (1 shl own.counted) - 1)
        if (key) { r.number(); w.number(id) }
        // When it is shown. Always right after the one before.
        if (new.order == 0) r.take(new.ordered)
        repeat(if (new.order == 2 || new.order == 1 && new.steady) 0 else (if (new.order == 1) 1 else 0) + if (late) 1 else 0) { r.number() }
        if (own.order == 0) { w.put(own.ordered, 2 * n and (1 shl own.ordered) - 1); if (late) w.number(0) }
        if (again) number()
        var moved = false
        if (leans) {
            val on = if (same(1) == 1) number() + 1 else usual
            if (same(1) == 1) { moved = true; while (number() != 3) number() }
            if (weighted) { repeat(2) { number() }; repeat(on) { for (values in listOf(2, 4)) if (same(1) == 1) repeat(values) { number() } } }
            require(on <= own.leaned) { "it leans on too many pictures" }
        }
        if (first and 0x60 != 0) {                                  // others lean on it
            if (key) same(2) else if (same(1) == 1) {
                moved = true
                while (true) { val what = number(); if (what == 0) break; require(what != 5); repeat(if (what == 3) 2 else 1) { number() } }
            }
        }
        // The recording may have fewer pictures kept than the encoder counts on. The usual ones are still there then.
        require(!moved || new.leaned <= own.leaned) { "it keeps too many pictures" }
        if (arithmetic && leans) number()
        number()                                                    // how coarse it is
        if (filter && number() != 1) repeat(2) { number() }
        if (arithmetic) { r.align(); w.align() }
        while (r.has(8)) w.put(8, r.take(8))
        r.left.let { if (it > 0) same(it) }
        w.end()
    }

    /** Reads a unit bit by bit, without the threes that are only there to keep its zeros apart. */
    private class In(private val from: ByteBuffer, private var at: Int, private val end: Int) {
        private var bits = 0L
        private var zeros = 0
        var left = 0
            private set

        fun has(n: Int): Boolean {
            while (left < n) {
                if (at < end && zeros >= 2 && from.get(at) == 3.toByte()) { at++; zeros = 0 }
                if (at >= end) return false
                val b = from.get(at++).toInt() and 0xff
                zeros = if (b == 0) zeros + 1 else 0
                bits = bits shl 8 or b.toLong()
                left += 8
            }
            return true
        }

        fun take(n: Int): Int { check(has(n)); left -= n; return (bits ushr left).toInt() and (1 shl n) - 1 }
        fun number(): Int { var n = 0; while (take(1) == 0) n++; return (1 shl n or take(n)) - 1 }
        fun align() { left -= left % 8 }
    }

    /** Writes one. */
    private class Out(private val to: ByteBuffer) {
        private var bits = 0L
        private var count = 0
        private var zeros = 0

        fun put(n: Int, value: Int) {
            bits = bits shl n or value.toLong()
            count += n
            while (count >= 8) {
                count -= 8
                val b = (bits ushr count).toInt() and 0xff
                if (zeros == 2 && b <= 3) { to.put(3); zeros = 0 }
                to.put(b.toByte())
                zeros = if (b == 0) zeros + 1 else 0
            }
        }

        fun number(value: Int) { val size = 32 - Integer.numberOfLeadingZeros(value + 1); put(size - 1, 0); put(size, value + 1) }
        fun align() { while (count > 0) put(1, 1) }
        /** The last bit that is set marks the end. */
        fun end() { if (count > 0) put(8 - count, 0); while (to.get(to.position() - 1) == 0.toByte()) to.position(to.position() - 1) }
    }
}
