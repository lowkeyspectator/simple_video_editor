package local.simplevideoeditor

import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test

/** What a recording says about its pictures, and what an encoder says in the recording's words. A script of its own worked out what has to come out. */
class SpsTest {
    private val camera = "2764000dac56505067e79a80808081"
    private val cheers = "2764000bac5650c3784649a808080810"
    private val simple = "2742000dab40a0cfcf3501010102"
    /** Holds everything there can be: its own way of storing, another order, the shape of its pixels, how fast the bits come. */
    private val full = "6764002a22db4d34d34d34d4221ffffffffffffffff1508d98e401e0089f97ff00040003b7091009a500000303e90000ea60d21803e9007e5003e8801f6b7bdf148600fa401f9400fa2007dadef7c3b4101ecb"

    private val open = "420101016000000300b0000003000003003ca00a080c1f3e2057b91655350101010080"
    private val simpleHevc = "420101016000000300b0000003000003003ca00a080c1f3e205ee45914bff2e7f13fa9a808080804"
    private val apple = "420101016000000300b0000003000003001ea014206162057b9165535010101008"
    private val android = "420101014000000300a0000003000003001ea0142061fe71b924224b9a8080808840"
    private val x265 = "42010101600000030090000003000003007ba002348011a77796566924caf016a020202080000003008000001e04"
    private val muteHevc = "420101014000000300a0000003000003001ea0142061fe71b924224b20"
    private val fullHevc = "4201210160000003009000000300000300784800f0200441f2e595e4913dd3216990b4c8598828ce990b4c85a642d3216990b4c85a642d3216990b4c85a642d3216990c414665a642d3216990b4c85a642d3216990b4c85a642d3216990b4c85a6431051996990b4c85a642d3216990b4c85a642d3216990b4c85a642d3216993bbdccd6a46a9265ef17aec0201f01f50101010400000fa40001d4c020"
    private val deep = "420101022000000300b0000003000003003ca00a080c1f3b62057b9165535010101008"

    private fun sps(hex: String, hevc: Boolean) = Sps(hex.chunked(2).map { it.toInt(16).toByte() }.toByteArray(), hevc)
    private fun check(new: String, own: String, result: String) =
        assertEquals("$new like $own", result, sps(new, true).like(sps(own, true)).joinToString("") { "%02x".format(it) })

    @Test fun findsTheSize() {
        for ((s, w, h) in listOf(Triple(camera, 320, 192), Triple(cheers, 192, 96), Triple(simple, 320, 192)))
            sps(s, false).let { assertEquals(w to h, it.width to it.height); assertFalse(it.odd) }
        for ((s, w, h) in listOf(Triple(open, 320, 192), Triple(simpleHevc, 320, 192), Triple(apple, 160, 96), Triple(android, 160, 96), Triple(x265, 1128, 1128), Triple(fullHevc, 1920, 1088)))
            sps(s, true).let { assertEquals(w to h, it.width to it.height); assertFalse(it.odd) }
        assertTrue("ten bits", sps(deep, true).odd)
        assertTrue("some parts of a block are stored more finely than others", sps(full, false).odd)
        assertTrue(sps(camera, false).fits(sps(simple, false)))
        assertFalse(sps(camera, false).fits(sps(cheers, false)))
        assertFalse(sps(open, true).fits(sps(deep, true)))
    }

    @Test fun h264() {
        fun told(s: String) = sps(s, false).run { listOf(profile, number, counted, order, ordered, leaned) }
        assertEquals(listOf(100, 0, 5, 0, 6, 4), told(camera))
        assertEquals(listOf(100, 0, 5, 0, 6, 4), told(cheers))
        assertEquals(listOf(66, 0, 5, 0, 6, 1), told(simple))
        assertEquals("Android's encoder", listOf(66, 0, 16, 2, 0, 1), told("6742c00d8d681419f9e6a020202040"))
    }

    @Test fun hevc() {
        check(open, simpleHevc, open)
        check(open, apple, "420101016000000300b0000003000003003ca00a080c162057b91655350101010080")
        check(simpleHevc, android, "420101016000000300b0000003000003003ca00a080c1fe205ee45914bff2e7f13fa9a8080808040")
        check(apple, x265, "420101016000000300b0000003000003001ea0142061dde2057b9165580b5010101008")
        check(x265, apple, "42010101600000030090000003000003007ba002348011a596566924cae6a020202080000003008000001e04")
        check(android, fullHevc, "420101014000000300a0000003000003001ea0142061f2e71b924224bc07d404040442")
        check(simpleHevc, fullHevc, "420101016000000300b0000003000003003ca00a080c1f2e205ee45914bff2e7f13fac07d404040402")
        check(open, muteHevc, "420101016000000300b0000003000003003ca00a080c1fe2057b91655001")
        check(muteHevc, x265, "420101014000000300a0000003000003001ea0142061dde71b924224bc05a808080804")
        for (s in listOf(open, simpleHevc, apple, android, x265, muteHevc, fullHevc)) check(s, s, s)
    }

    /** The level is in the same place in every one, and the video's settings (its VPS) say it too. */
    @Test fun asksForTheSameClassOfDecoder() {
        fun bits(hex: String) = Bits(hex.chunked(2).map { it.toInt(16).toByte() }.toByteArray())
        fun hex(b: Bits) = b.unit().joinToString("") { "%02x".format(it) }
        val new = bits(android).apply { rank(vps = false, bits(x265)) }
        assertEquals("420101014000000300a0000003000003007ba0142061fe71b924224b9a8080808840", hex(new))
        val video = bits("40010c01ffff014000000300a0000003000003001e1b0240").apply { rank(vps = true, bits(x265)) }
        assertEquals("40010c01ffff014000000300a0000003000003007b1b0240", hex(video))
        assertEquals("the high tier", "4201212140", hex(bits("4201210140").apply { replace(26, 27, "1") }))
    }
}
