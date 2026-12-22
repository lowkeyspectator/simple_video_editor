package local.simplevideoeditor

import java.nio.ByteBuffer
import org.junit.Assert.assertEquals
import org.junit.Assert.assertThrows
import org.junit.Assert.assertTrue
import org.junit.Test

/**
 * An encoder's H.264 pictures in the words of a recording. A script of its own made these slices: once as the encoder
 * writes them, and once with the recording's lengths. What follows their first numbers is noise with many zeros.
 */
class SlicesTest {
    private fun bytes(hex: String) = hex.chunked(2).map { it.toInt(16).toByte() }.toByteArray()
    private fun hex(b: ByteBuffer) = (b.position() until b.limit()).joinToString("") { "%02x".format(b.get(it)) }

    private fun slices(own: String, new: String, pps: String) =
        Slices(Sps(bytes(own), hevc = false), Sps(bytes(new), hevc = false), listOf(bytes("68ce3c80"), bytes("6873834b20")), bytes(pps))

    private fun copy(s: Slices, slice: String, n: Int): String {
        // Whatever surrounds it stays out of it.
        val from = ByteBuffer.wrap(bytes("ff00$slice" + "00ff"))
        val to = ByteBuffer.allocate(slice.length + 64).apply { putInt(1) }
        s.copy(from, 2, 2 + slice.length / 2, n, 1234, to)
        to.flip().position(4)
        return hex(to)
    }

    private fun check(own: String, new: String, pps: String, result: String, vararg slices: Triple<Int, String, String>) {
        val s = slices(own, new, pps)
        assertEquals("the settings of the pictures", result, hex(ByteBuffer.wrap(s.pps)))
        for ((n, from, to) in slices) assertEquals("picture $n", to, copy(s, from, n))
    }

    @Test fun goesByTheRecordingsSettings() {
        // Packed simply, as most encoders do unless told otherwise, for a recording that says when each picture is shown.
        check("6742001e22b40a0cfce8", "6742001e8d681419f9d0", "6873834b20", "68443834b2",
            Triple(0, "658860000407c8c00000400000201000001030000003000b20000030", "65884000269800f918000008000004020000030206000003000164000006"),
            Triple(1, "6199800081f23030000008000003000ec00000030020000003000018", "619904203e4606000003010000030001d8000003000400000300000303"),
            Triple(14, "619980077d32548a56e751f23402c000765802c00000030018", "619939cfa64a914adcea3e468058000ecb00580000030003"),
            Triple(27, "6199800d81f23b5ac000002000180c000004000004000003000006", "61996f603e476b58000004000301800000800000800000030000c0"),
            Triple(40, "010746600500f918000003000006c060000020001600b00000030004000006", "01074648401f2300000300000300d80c0000040002c0160000030000800000c0"),
        )

        // Everything there can be, for a recording with other lengths.
        check("6764001e22c56505067e74", "674d001e96660a0cfce8", "687eb0d2d8", "6844eb0d2d80",
            Triple(0, "6588600403a83e4700000301000003008040000040c0000003002c800000c0", "658840002698183e4700000301000003008040000040c0000003002c800000c0"),
            Triple(1, "619980829431a06b07f03b81140ec1a83003c8c7c8ff0000030081d80000030100000301000300030080", "6199042c31a06b07f03b81140ec1a83003c8c7c8ff0000030081d80000030100000301000300030080"),
            Triple(14, "6199870c56ba6431a06705c82e0b2a452b73ab1f23b000000300040c0000030000030000030300000300000301b004", "619939ceba6431a06705c82e0b2a452b73ab1f23b000000300040c0000030000030000030300000300000301b004"),
            Triple(27, "61998d96143191409c0a0058607203082731f23f0300c0303b0000030040000040000040e0", "61996f6c3191409c0a0058607203082731f23f0300c0303b0000030040000040000040e0"),
            Triple(40, "0107466507f50c640a805906c06340ae08c80c98f91fd8000004d800000302018020", "01074648430c640a805906c06340ae08c80c98f91fd8000004d800000302018020"),
        )

        // The encoder tells the time in a roundabout way, and the recording doesn't at all.
        check("674d001e2096505067e740", "674d001ed0e469941419f9d0", "6876e0d288", "68446e0d2880",
            Triple(0, "658860428807800000800000402000002060000003001640000060", "65884000004d3078000008000004020000030206000003000164000006"),
            Triple(1, "6199894401e060000010000003001d800000030040000003000030", "619900081e06000003010000030001d8000003000400000300000303"),
            Triple(14, "6199f14449d32548a56e751e8058000ecb00580000030003", "619900749d32548a56e751e8058000ecb005800000030030"),
            Triple(27, "6199d94401f6b58000004000301800000800000800000300000c", "619900d81f6b58000004000301800000800000800000030000c0"),
            Triple(40, "010746705100f000000300000d80c0000040002c0160000003000800000c", "01074640500f00000300000300d80c0000040002c0160000030000800000c0"),
        )

        // The same, but it needs no numbers for that.
        check("6764001e22ce405067e740", "6764001eac3a9c8d3202833f3a", "687b834a25", "6844b834a250",
            Triple(0, "6588600101ff00000301000003008040000040c0000003002c800000c0", "658840004d3007ff00000301000003008040000040c0000003002c800000c0"),
            Triple(1, "619980218f03000003008000000300ec00000300020000030000030180", "619909063f03000003008000000300ec00000300020000030000030180"),
            Triple(14, "619981d7d32548a56e7563ff402c000765802c000003000180", "6199765f4c952295b9d58f402c000765802c000003000180"),
            Triple(27, "619983618fb5ac00000302000180c0000040000040000003000060", "61995b063fb5ac00000302000180c0000040000040000003000060"),
            Triple(40, "0107466140c7ff00000300000300d80c0000040002c0160000030000800000c0", "01074650031f00000300000300d80c0000040002c0160000030000800000c0"),
        )
    }

    @Test fun refusesWhatWouldGoWrong() {
        val high = "6764001e22c56505067e74"; val plain = "6742001e22b40a0cfce8"
        val simple = "68ce3c80"; val packed = "68ee3c80"; val fine = "68ce3cb0"
        slices(high, plain, simple)
        assertTrue(assertThrows(IllegalArgumentException::class.java) { slices(plain, high, packed) }.message!!.contains("another kind"))
        assertThrows(IllegalArgumentException::class.java) { slices(plain, high, fine) }
        assertThrows("the recording tells the time in a roundabout way", IllegalArgumentException::class.java) { slices("674d001ed0e469941419f9d0", plain, simple) }
        assertThrows("another size", IllegalArgumentException::class.java) { slices(high, "2764000bac5650c3784649a808080810", simple) }
        assertThrows("finer in some places", IllegalArgumentException::class.java) { slices("6764002a22db4d34d34d34d4221ffffffffffffffff1508d98e401e0089f97ff00040003b7091009a500000303e90000ea60d21803e9007e5003e8801f6b7bdf148600fa401f9400fa2007dadef7c3b4101ecb", plain, simple) }
        assertThrows("leans on later pictures", IllegalStateException::class.java) { copy(slices(high, high, simple), "419e4278", 1) }
        assertThrows("leans on more than the recording keeps", IllegalArgumentException::class.java) { copy(slices(plain, high, simple), "619a12a81f23030000c0", 1) }
    }
}
