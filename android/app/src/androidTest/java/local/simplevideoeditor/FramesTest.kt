package local.simplevideoeditor

import android.graphics.Bitmap
import android.graphics.Color
import android.graphics.ImageFormat
import android.media.Image
import android.media.ImageReader
import android.media.MediaCodec
import android.media.MediaCodecInfo
import android.media.MediaCodecList
import android.media.MediaFormat
import android.media.MediaMetadataRetriever
import android.media.MediaMuxer
import android.net.Uri
import android.os.Build
import android.os.Bundle
import android.os.Handler
import android.os.Looper
import androidx.annotation.OptIn
import androidx.compose.ui.graphics.asAndroidBitmap
import androidx.core.net.toUri
import androidx.media3.common.C
import androidx.media3.common.ColorInfo
import androidx.media3.common.util.UnstableApi
import androidx.media3.container.Mp4OrientationData
import androidx.media3.muxer.BufferInfo
import androidx.media3.muxer.Mp4Muxer
import androidx.media3.muxer.SeekableMuxerOutput
import androidx.test.ext.junit.runners.AndroidJUnit4
import androidx.test.platform.app.InstrumentationRegistry
import java.io.File
import java.io.FileOutputStream
import java.io.IOException
import java.nio.ByteBuffer
import java.util.concurrent.CountDownLatch
import java.util.concurrent.atomic.AtomicInteger
import kotlin.math.abs
import kotlin.math.min
import kotlin.random.Random
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.async
import kotlinx.coroutines.awaitAll
import kotlinx.coroutines.coroutineScope
import kotlinx.coroutines.delay
import kotlinx.coroutines.runBlocking
import kotlinx.coroutines.withContext
import kotlinx.coroutines.withTimeout
import org.junit.After
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Assume.assumeTrue
import org.junit.Before
import org.junit.Test
import org.junit.runner.RunWith

/** Still pictures: the right frames in the right colours, however they are asked for, and never in the way of anything else. */
@OptIn(UnstableApi::class)
@RunWith(AndroidJUnit4::class)
class FramesTest {
    private val make = Stills.make
    private val ask = Stills.ask
    private val patience = Stills.patience
    private val codecs = ArrayList<MediaCodec>()
    private val decoded = AtomicInteger()
    /** The way it was before. */
    private val android = Frames(Look.app) { true }

    @Before fun watch() {
        Stills.make = { name -> make(name).also { synchronized(codecs) { codecs += it } } }
        Stills.ask = { codec, info -> ask(codec, info).also { if (it >= 0) decoded.incrementAndGet() } }
    }
    @After fun asUsual() { Stills.make = make; Stills.ask = ask; Stills.patience = patience; android.rest() }

    private val made get() = synchronized(codecs) { codecs.size }
    /** How many decoders there are at the moment. */
    private val alive get() = synchronized(codecs) { codecs.toList() }.count { runCatching { it.name }.isSuccess }

    private class Film(val name: String) {
        val uri = Look.uri(name)
        val height = if (name == "upright.mp4") 160 else 90
        val frames = Look.frames(uri)
        val keys = Look.track(uri, "video/")!!.packets.filter { it.key }.map { it.time }.let { keys -> frames.filter { it.time in keys } }

        /** Moments all over the video, none of them nearly halfway between two frames. */
        val moments = Random(name.length).let { r ->
            listOf(0.0, frames.last().time.seconds + 0.2) + List(14) {
                val i = r.nextInt(1, frames.size - 1)
                val near = min(frames[i].time - frames[i - 1].time, frames[i + 1].time - frames[i].time)
                (frames[i].time + near * r.nextDouble(-0.35, 0.35)).toLong().seconds
            }
        }
        fun closest(t: Double, among: List<Look.Frame> = frames) = among.minBy { abs(it.time - t.micros) }.number
    }

    // Android 10's own decoder gets stuck on pictures as small as those of the last three.
    private val films = listOf("camera.mp4", "open.mp4", "upright.mp4", "silent.mp4", "simple.mp4", "simple-hevc.mp4") +
        if (Build.VERSION.SDK_INT == 29) emptyList() else listOf("apple-encoder.mp4", "android-encoder.mp4", "cheers.mp4")

    private fun stills(busy: () -> Boolean = { false }) = Stills(Look.app, busy, android::read)
    private suspend fun Frames.picture(uri: Uri, seconds: Double, height: Int, exact: Boolean = true) = at(uri, seconds, height, exact)?.asAndroidBitmap()
    private suspend fun Stills.all(f: Film, moments: List<Double>, exact: Boolean = true) =
        coroutineScope { moments.map { async { at(f.uri, it, f.height, exact) } }.awaitAll() }

    /** The number that a frame carries. */
    private fun number(b: Bitmap): Int {
        var n = 0
        for (bit in 0 until 16) n = n shl 1 or if (Color.green(b.getPixel(((bit + 0.5) / 16 * b.width).toInt(), (0.12 * b.height).toInt())) > 126) 1 else 0
        return n
    }

    /** How far apart two pictures are, from 0 to 255, on average and where it is most, in 16 x 9 places. */
    private fun apart(a: Bitmap, b: Bitmap): Pair<Double, Double> {
        fun places(b: Bitmap) = Array(16 * 9 * 3) { ArrayList<Int>() }.also { all ->
            for (y in 0 until b.height) for (x in 0 until b.width) {
                val c = b.getPixel(x, y)
                val i = (y * 9 / b.height * 16 + x * 16 / b.width) * 3
                all[i] += Color.red(c); all[i + 1] += Color.green(c); all[i + 2] += Color.blue(c)
            }
        }.map { it.average() }
        val off = places(a).zip(places(b)) { x, y -> abs(x - y) }
        return off.average() to off.max()
    }

    /** Comes out next to the results. */
    private fun say(what: String) = InstrumentationRegistry.getInstrumentation().sendStatus(2, Bundle().apply { putString("says", what) })

    private suspend fun soon(why: String, ms: Long, there: () -> Boolean) {
        val until = System.nanoTime() + ms * 1_000_000
        while (!there()) { assertTrue(why, System.nanoTime() < until); delay(10) }
    }

    @Test fun theRightFramesInAnyOrder() = runBlocking {
        val wrong = ArrayList<String>()
        for (name in films) {
            val f = Film(name)
            val t = f.moments
            val wanted = t.map { f.closest(it) }
            val order = t.indices.shuffled(Random(7))
            suspend fun check(way: String, get: suspend (Stills) -> List<Bitmap?>) {
                val s = stills()
                val got = get(s).map { it?.let(::number) }
                s.rest()
                for (i in t.indices) if (got[i] != wanted[i]) wrong += "$name $way at ${t[i]}: ${got[i]} instead of ${wanted[i]}"
            }
            check("all at once") { it.all(f, t) }
            check("all at once in any order") { s -> s.all(f, order.map { t[it] }).let { got -> t.indices.map { got[order.indexOf(it)] } } }
            check("one by one") { s -> t.map { s.at(f.uri, it, f.height, true) } }
            check("one by one in any order") { s -> val got = order.associateWith { s.at(f.uri, t[it], f.height, true) }; t.indices.map { got[it] } }
        }
        assertEquals("", wrong.joinToString("\n"))
    }

    /** With long pauses between the frames, the one that is wanted may be one that nothing else depends on, and far away. */
    @Test fun framesFarApart() = runBlocking {
        val uri = changed(slow = 20)
        val frames = Look.frames(uri)
        val s = stills()
        val t = List(12) { 0.1 + it * 1.37 }
        val got = coroutineScope { t.map { async { s.at(uri, it, 90, true) } }.awaitAll() }
        assertTrue(frames[1].time - frames[0].time > 600_000)
        assertEquals(t.map { frames.minBy { f -> abs(f.time - it.micros) }.number }, got.map { number(it!!) })
        s.rest()
    }

    @Test fun keyPictures() = runBlocking {
        val wrong = ArrayList<String>()
        for (name in films) {
            val f = Film(name)
            val s = stills()
            val wanted = f.moments.map { f.closest(it, f.keys) }
            val got = s.all(f, f.moments, exact = false).map { it?.let(::number) }
            if (got != wanted) wrong += "$name: $got instead of $wanted at ${f.moments}"
            s.rest()
        }
        assertEquals("", wrong.joinToString("\n"))
    }

    /** Android's own decoder swallows a key picture if it had the same one last. */
    @Test fun theSameKeyPictureAgain() = runBlocking {
        for (name in films) {
            val f = Film(name)
            val s = stills()
            suspend fun check(t: Double, exact: Boolean) =
                assertEquals("$name at $t, exact $exact", f.closest(t, if (exact) f.frames else f.keys), s.at(f.uri, t, f.height, exact)?.let(::number))
            for (key in f.keys.drop(1).take(3).map { it.time.seconds }) {
                for (exact in listOf(false, true, false)) check(key, exact)
                check(key + 0.31, true)
                check(key, false)
            }
            s.rest()
        }
    }

    @Test fun lookLikeThoseOfAndroid() = runBlocking {
        val wrong = ArrayList<String>()
        for (name in films) {
            val f = Film(name)
            val s = stills()
            for (t in f.moments.take(8)) for (exact in listOf(true, false)) {
                val a = s.at(f.uri, t, f.height, exact)
                val b = android.picture(f.uri, t, f.height, exact)
                if (a == null || b == null) { wrong += "$name at $t: $a and $b"; continue }
                val (all, most) = apart(a, b)
                val both = "$name at $t, exact $exact: ${number(a)} and ${number(b)}, ${a.width}x${a.height} and ${b.width}x${b.height}, apart $all, at most $most"
                say(both)
                if (a.width != b.width || a.height != b.height || all > 5 || most > 40) wrong += both
            }
            s.rest()
        }
        assertEquals("", wrong.joinToString("\n"))
    }

    /** A copy of camera.mp4 that is to be shown turned, with dots that are wider than high, or [slow] times as long. */
    private fun changed(turn: Int = 0, wide: Boolean = false, slow: Int = 1): Uri {
        val file = File(Look.app.cacheDir, "changed-$turn-$wide-$slow.mp4")
        Look.write(file) { out ->
            Mp4Muxer.Builder(SeekableMuxerOutput.of(FileOutputStream(out))).build().use { muxer ->
                muxer.addMetadataEntry(Mp4OrientationData(turn))
                Source(Look.app, Look.uri("camera.mp4")).use { s ->
                    val track = muxer.addTrack(s.picture)
                    val x = s.extractor
                    while (x.sampleTrackIndex >= 0) {
                        if (x.sampleTrackIndex == s.video) {
                            val data = ByteBuffer.allocateDirect(x.sampleSize.toInt())
                            x.readSampleData(data, 0)
                            muxer.writeSampleData(track, data, BufferInfo(x.sampleTime * slow, data.remaining(), x.sampleFlags and C.BUFFER_FLAG_KEY_FRAME))
                        }
                        if (!x.advance()) break
                    }
                }
            }
        }
        if (wide) file.writeBytes(file.readBytes().also { ByteBuffer.wrap(it).putInt(place(it, "pasp") + 4, 4).putInt(place(it, "pasp") + 8, 3) })
        return file.toUri()
    }

    private fun place(all: ByteArray, name: String) = String(all, Charsets.ISO_8859_1).lastIndexOf(name)

    @Test fun turnedAndStretched() = runBlocking {
        val s = stills()
        suspend fun check(turn: Int, wide: Boolean, width: Int, height: Int) {
            val uri = changed(turn, wide)
            Source(Look.app, uri).use {
                assertEquals(turn, it.picture.rotationDegrees)
                assertEquals(if (wide) 4 / 3f else 1f, it.picture.pixelWidthHeightRatio, 0.001f)
            }
            val a = s.at(uri, 3.0, height, true)!!
            val b = android.picture(uri, 3.0, height)!!
            val (all, most) = apart(a, b)
            val both = "turned by $turn, wide $wide: ${a.width}x${a.height} and ${b.width}x${b.height}, apart $all, at most $most"
            say(both)
            assertEquals(both, width to height, a.width to a.height)
            // Android 10 doesn't stretch any.
            if (!wide || Build.VERSION.SDK_INT > 29) assertEquals(both, width to height, b.width to b.height)
            assertTrue(both, all < 5 && most < 40)
        }
        check(0, false, 160, 90)
        check(90, false, 90, 160)
        check(180, false, 160, 90)
        check(270, false, 90, 160)
        check(0, true, 213, 90)
        check(90, true, 68, 160)
        s.rest()
    }

    // Colours

    private class Tint(val y: Int, val u: Int, val v: Int) {
        /** By the book: BT.601 for old and small pictures, BT.709 for all others. Both go from 16 to 235. */
        fun shown(old: Boolean): List<Int> {
            val light = 1.164383 * (y - 16)
            val a = u - 128
            val b = v - 128
            return (if (old) listOf(light + 1.596027 * b, light - 0.391762 * a - 0.812968 * b, light + 2.017232 * a)
                else listOf(light + 1.792741 * b, light - 0.213249 * a - 0.532909 * b, light + 2.112402 * a)).map { it.toInt().coerceIn(0, 255) }
        }
    }

    private val tints = listOf(Tint(80, 105, 200), Tint(145, 54, 34), Tint(41, 220, 110), Tint(170, 90, 150), Tint(100, 150, 90), Tint(200, 128, 128))

    /** A short video of six upright bars. */
    private fun bars(old: Boolean): Uri {
        val file = File(Look.app.cacheDir, "bars-$old.mp4").also { it.delete() }
        val wish = MediaFormat.createVideoFormat("video/avc", 384, 216).apply {
            @Suppress("DEPRECATION")
            setInteger(MediaFormat.KEY_COLOR_FORMAT, MediaCodecInfo.CodecCapabilities.COLOR_FormatYUV420Planar)
            setInteger(MediaFormat.KEY_BIT_RATE, 4_000_000)
            setInteger(MediaFormat.KEY_FRAME_RATE, 30)
            setInteger(MediaFormat.KEY_I_FRAME_INTERVAL, 1)
            setInteger(MediaFormat.KEY_COLOR_STANDARD, if (old) MediaFormat.COLOR_STANDARD_BT601_NTSC else MediaFormat.COLOR_STANDARD_BT709)
            setInteger(MediaFormat.KEY_COLOR_TRANSFER, MediaFormat.COLOR_TRANSFER_SDR_VIDEO)
            setInteger(MediaFormat.KEY_COLOR_RANGE, MediaFormat.COLOR_RANGE_LIMITED)
        }
        val codec = software(encoder = true)
        codec.configure(wish, null, null, MediaCodec.CONFIGURE_FLAG_ENCODE)
        codec.start()
        val picture = ByteArray(384 * 216 * 3 / 2) { i ->
            fun tint(at: Int, width: Int) = tints[at % width * tints.size / width]
            val chroma = i - 384 * 216
            if (chroma < 0) tint(i, 384).y.toByte() else if (chroma < 192 * 108) tint(chroma, 192).u.toByte() else tint(chroma, 192).v.toByte()
        }
        val muxer = MediaMuxer(file.path, MediaMuxer.OutputFormat.MUXER_OUTPUT_MPEG_4)
        val info = MediaCodec.BufferInfo()
        var fed = 0
        var over = false
        while (!over) {
            val i = if (fed <= 20) codec.dequeueInputBuffer(2000) else -1
            if (i >= 0) {
                if (fed < 20) { codec.getInputBuffer(i)!!.put(picture); codec.queueInputBuffer(i, 0, picture.size, fed * 33_333L, 0) }
                else codec.queueInputBuffer(i, 0, 0, 0, MediaCodec.BUFFER_FLAG_END_OF_STREAM)
                fed++
            }
            val o = codec.dequeueOutputBuffer(info, 2000)
            if (o == MediaCodec.INFO_OUTPUT_FORMAT_CHANGED) { muxer.addTrack(codec.outputFormat); muxer.start() }
            if (o < 0) continue
            if (info.size > 0 && info.flags and MediaCodec.BUFFER_FLAG_CODEC_CONFIG == 0) muxer.writeSampleData(0, codec.getOutputBuffer(o)!!, info)
            over = info.flags and MediaCodec.BUFFER_FLAG_END_OF_STREAM != 0
            codec.releaseOutputBuffer(o, false)
        }
        codec.release()
        muxer.release()
        return file.toUri()
    }

    private fun software(encoder: Boolean) = MediaCodec.createByCodecName(MediaCodecList(MediaCodecList.REGULAR_CODECS).codecInfos
        .first { it.isEncoder == encoder && it.isSoftwareOnly && "video/avc" in it.supportedTypes }.name)

    /** What a decoder says about the middle of each bar. */
    private fun decoded(uri: Uri): List<Tint> {
        val t = Look.track(uri, "video/")!!
        ImageReader.newInstance(384, 216, ImageFormat.YUV_420_888, 2).use { reader ->
            val codec = software(encoder = false)
            codec.configure(t.format, reader.surface, null, 0)
            codec.start()
            var i = codec.dequeueInputBuffer(-1)
            codec.getInputBuffer(i)!!.put(t.packets[0].bytes)
            codec.queueInputBuffer(i, 0, t.packets[0].bytes.size, 0, 0)
            i = codec.dequeueInputBuffer(-1)
            codec.queueInputBuffer(i, 0, 0, 0, MediaCodec.BUFFER_FLAG_END_OF_STREAM)
            val info = MediaCodec.BufferInfo()
            var o: Int
            do o = codec.dequeueOutputBuffer(info, -1) while (o < 0)
            codec.releaseOutputBuffer(o, true)
            var image: Image? = null
            while (image == null) { image = reader.acquireNextImage(); Thread.sleep(1) }
            return image.use { im ->
                tints.indices.map { bar ->
                    val at = im.planes.mapIndexed { n, p ->
                        val part = if (n == 0) 1 else 2
                        val x = (im.cropRect.left + (bar * 2 + 1) * 384 / tints.size / 2) / part
                        p.buffer.get((im.cropRect.top + 150) / part * p.rowStride + x * p.pixelStride).toInt() and 0xff
                    }
                    Tint(at[0], at[1], at[2])
                }
            }.also { codec.release() }
        }
    }

    /** A copy of a test video that says something else about its colours: three numbers, which don't begin on a whole byte of its settings. */
    private fun says(name: String, box: String, place: Int, colours: List<Int>): Uri {
        val all = Look.asset(name).readBytes()
        val bits = colours.joinToString("") { it.toString(2).padStart(8, '0') }
        val from = (place(all, box) + 4) * 8 + place
        for ((i, bit) in bits.withIndex()) {
            val n = from + i
            val there = 0x80 shr n % 8
            all[n / 8] = all[n / 8].toInt().let { if (bit == '1') it or there else it and there.inv() }.toByte()
        }
        return File(Look.app.cacheDir, "says-${colours.first()}.mp4").apply { writeBytes(all) }.toUri()
    }

    @Test fun oldAndNewColours() = runBlocking {
        val old = says("camera.mp4", "avcC", 153, listOf(6, 6, 6))
        assertEquals(C.COLOR_SPACE_BT601, Source(Look.app, old).use { it.picture.colorInfo?.colorSpace })
        Stills.shades.clear()
        val pictures = listOf(old, Look.uri("camera.mp4")).map { uri ->
            val s = stills()
            val a = s.at(uri, 3.0, 90, true)!!
            val (all, most) = apart(a, android.picture(uri, 3.0, 90)!!)
            say("$uri: apart $all, at most $most, ${Stills.shades}")
            assertTrue("$uri: apart $all, at most $most", all < 5 && most < 40)
            s.rest()
            a
        }
        assertEquals(2, Stills.shades.size)
        assertTrue("it makes no difference", apart(pictures[0], pictures[1]).first > 2)
    }

    @Test fun theRightColours() = runBlocking {
        assumeTrue("Android 10's own encoder makes nothing of what it is given", Build.VERSION.SDK_INT > 29)
        val wrong = ArrayList<String>()
        for (old in listOf(false, true)) {
            val uri = bars(old)
            val s = stills()
            val new = s.at(uri, 0.0, 108, true)!!
            s.rest()
            val before = android.picture(uri, 0.0, 108)!!
            val there = decoded(uri)
            for (i in tints.indices) {
                fun middle(b: Bitmap) = b.getPixel(b.width * (2 * i + 1) / tints.size / 2, b.height * 2 / 3).let { listOf(Color.red(it), Color.green(it), Color.blue(it)) }
                val wanted = there[i].shown(old)
                say("old $old, bar $i: $wanted, new ${middle(new)}, before ${middle(before)}, the other way ${there[i].shown(!old)}")
                if (middle(new).zip(wanted) { a, b -> abs(a - b) }.max() > 6) wrong += "old $old, bar $i: ${middle(new)} instead of $wanted"
            }
        }
        assertEquals("", wrong.joinToString("\n"))
    }

    // Never in the way

    @Test fun nobodyWaitsForWhatIsNotWantedAnyMore() = runBlocking {
        val f = Film("camera.mp4")
        val s = stills()
        val end = f.frames.last().time.seconds
        s.at(f.uri, 0.0, f.height, true)
        val before = decoded.get()
        val others = List(40) { async(Dispatchers.IO) { s.at(f.uri, 0.7 + it * 0.47, f.height, true) } }
        delay(20)
        others.forEach { it.cancel() }
        val got = s.at(f.uri, end, f.height, true)!!
        assertEquals(f.closest(end), number(got))
        val each = decoded.get() - before
        say("decoded $each of ${f.frames.size} frames")
        assertTrue("$each frames were decoded", each < 100)
        s.rest()
    }

    /** Only the first key picture gets the chip. Those of other videos would have to stand in line. */
    @Test fun posters() = runBlocking {
        val all = films.map(::Film)
        val frames = Frames(Look.app)
        val got = coroutineScope { all.map { f -> async { frames.picture(f.uri, 1.51, f.height, exact = false) } }.awaitAll() }
        assertEquals(all.map { it.closest(1.51, it.keys) }, got.map { number(it!!) })
        assertTrue("$made decoders", made in 1..2)
        // Exact ones do.
        val s = stills()
        val exact = coroutineScope { all.map { f -> async { s.at(f.uri, 1.51, f.height, true) } }.awaitAll() }
        assertEquals(all.map { it.closest(1.51) }, exact.map { number(it!!) })
        frames.rest(); s.rest()
    }

    @Test fun theDecoderGoes() = runBlocking {
        val f = Film("camera.mp4")
        var busy = false
        val s = stills { busy }
        // At once when the app is left, also in the middle of its work.
        assertNotNull(s.at(f.uri, 1.0, f.height, true))
        assertEquals(1, alive)
        s.rest()
        soon("still there after a rest", 500) { alive == 0 }
        val some = List(12) { async(Dispatchers.IO) { s.at(f.uri, 1.9 + it * 1.5, f.height, true) } }
        soon("nothing goes on", 5000) { alive == 1 && some.any { it.isCompleted } }
        s.rest()
        soon("still there after a rest", 500) { alive == 0 }
        withTimeout(1000) { assertTrue(some.awaitAll().any { it == null }) }
        // When something else needs it.
        assertNotNull(s.at(f.uri, 1.0, f.height, true))
        assertEquals(1, alive)
        busy = true
        soon("still there while something plays", 500) { alive == 0 }
        val made = made
        assertNull(s.at(f.uri, 1.0, f.height, true))
        assertEquals(made, this@FramesTest.made)
        busy = false
        // And by itself a moment after the last one.
        assertNotNull(s.at(f.uri, 1.0, f.height, true))
        delay(700)
        assertEquals("gone too early", 1, alive)
        soon("it never goes", 2000) { alive == 0 }
    }

    @Test fun thePlayerComesFirst() = runBlocking {
        val reader = ImageReader.newInstance(320, 180, ImageFormat.YUV_420_888, 4)
        reader.setOnImageAvailableListener({ it.acquireLatestImage()?.close() }, Handler(Looper.getMainLooper()))
        val f = Film("camera.mp4")
        withContext(Dispatchers.Main) {
            val deck = Deck(Look.app)
            val frames = Frames(Look.app) { deck.busy }
            try {
                deck.show(reader.surface)
                assertTrue("nothing is open", !deck.busy)
                deck.open(f.uri, 20.0, 30.0, 16 / 9f, at = 5.0)
                assertTrue("it is just opening", deck.busy)
                soon("no picture", 5000) { !deck.busy }
                assertEquals(f.closest(7.0), number(frames.picture(f.uri, 7.0, f.height)!!))
                assertEquals(1, made)
                deck.play()
                soon("still there while it plays", 500) { alive == 0 }
                assertEquals(f.closest(9.0), number(frames.picture(f.uri, 9.0, f.height)!!))
                assertEquals(1, made)
                deck.pause()
                assertEquals(f.closest(11.0), number(frames.picture(f.uri, 11.0, f.height)!!))
                assertEquals(2, made)
            } finally { frames.rest(); deck.release() }
        }
        reader.close()
    }

    // When it doesn't work

    @Test fun withoutADecoder() = runBlocking {
        val f = Film("camera.mp4")
        val g = Film("simple.mp4")
        var tried = 0
        Stills.make = { tried++; throw IOException("none") }
        val frames = Frames(Look.app)
        for ((i, t) in f.moments.take(5).withIndex()) {
            assertEquals(f.closest(t), number(frames.picture(f.uri, t, f.height)!!))
            assertEquals("tried again and again", min(i + 1, 2), tried)
        }
        // That says nothing about other videos.
        assertEquals(g.closest(3.0), number(frames.picture(g.uri, 3.0, g.height)!!))
        assertEquals(3, tried)
        frames.rest()
    }

    @Test fun aDecoderThatStops() = runBlocking {
        val f = Film("camera.mp4")
        val g = Film("simple.mp4")
        Stills.patience = 400_000_000
        // Everything it makes is lost.
        Stills.ask = { _, _ -> Thread.sleep(2); MediaCodec.INFO_TRY_AGAIN_LATER }
        val frames = Frames(Look.app)
        val began = System.nanoTime()
        val got = withTimeout(20_000) { coroutineScope { f.moments.map { async { frames.picture(f.uri, it, f.height) } }.awaitAll() } }
        say("a strip after ${(System.nanoTime() - began) / 1_000_000} ms, although the decoder stopped")
        assertEquals(f.moments.map { f.closest(it) }, got.map { number(it!!) })
        assertEquals("the others didn't wait for it as well", 1, made)
        assertNotNull(frames.picture(f.uri, 9.1, f.height))
        assertEquals(2, made)
        // Twice is enough, for all videos.
        assertNotNull(frames.picture(g.uri, 3.1, g.height))
        assertEquals(2, made)
        assertEquals(0, alive)
        frames.rest()
    }

    @Test fun aCallThatNeverComesBack() = runBlocking {
        val f = Film("camera.mp4")
        val g = Film("simple.mp4")
        Stills.patience = 300_000_000
        val gate = CountDownLatch(1)
        Stills.make = { gate.await(); make(it) }
        val s = stills()
        withTimeout(5000) { assertEquals(listOf(null, null, null), s.all(f, listOf(1.0, 2.0, 3.0))) }
        val began = System.nanoTime()
        assertNull(s.at(g.uri, 1.0, g.height, true))
        assertTrue("another one waits as well", System.nanoTime() - began < 100_000_000)
        gate.countDown()
        delay(500)
        assertEquals(g.closest(1.0), number(s.at(g.uri, 1.0, g.height, true)!!))
        s.rest()
    }

    /** Loses the 7th picture of each of the first [slips] decoders. */
    private fun slip(slips: Int) {
        val n = HashMap<MediaCodec, Int>()
        Stills.ask = { codec, info ->
            val i = ask(codec, info)
            if (i >= 0) n.merge(codec, 1, Int::plus)
            if (i >= 0 && n[codec] == 7 && n.size <= slips) { codec.releaseOutputBuffer(i, false); MediaCodec.INFO_OUTPUT_BUFFERS_CHANGED } else i
        }
    }

    @Test fun aDecoderThatLeavesOutAPicture() = runBlocking {
        val f = Film("camera.mp4")
        val t = listOf(0.8, 0.9, 0.95)       // all without a jump, which on Android 10 would take another decoder
        // Another one makes up for it.
        slip(1)
        var s = stills()
        assertEquals(t.map { f.closest(it) }, s.all(f, t).map { it?.let(::number) })
        assertEquals(2, made)
        s.rest()
        // If that one does the same, it is the video.
        slip(9)
        s = stills()
        assertEquals(listOf(null, null, null), s.all(f, t))
        assertEquals(4, made)
        assertNull(s.at(f.uri, 5.0, f.height, true))
        assertEquals("it is tried once more", 4, made)
        s.rest()
    }

    @Test fun aWrongPicture() = runBlocking {
        val f = Film("camera.mp4")
        val known = HashMap(Stills.shades)
        // As if all that comes from the graphics chip were noise.
        val s = Stills(Look.app, { false }) { uri, t, height, exact ->
            android.read(uri, t, height, exact)!!.copy(Bitmap.Config.ARGB_8888, true).apply { eraseColor(Color.MAGENTA) }
        }
        try {
            Stills.shades.clear()
            assertNull(s.at(f.uri, 1.0, f.height, true))
            assertEquals(2, made)
            assertTrue(Stills.shades.isEmpty())
        } finally { Stills.shades.putAll(known) }
        s.rest()
    }

    @Test fun notForTheChip() = runBlocking {
        val s = stills()
        val mixed = Look.uri("two-settings.mp4")
        assertNull(s.at(mixed, 0.5, 90, true))
        assertNull(s.at("file:///nowhere.mp4".toUri(), 0.5, 90, true))
        val hdr = says("deep.mp4", "hvcC", 700, listOf(9, 18, 9))
        assertTrue(ColorInfo.isTransferHdr(Source(Look.app, hdr).use { it.picture.colorInfo }))
        assertNull(s.at(hdr, 0.5, 90, true))
        assertEquals(0, made)
        s.rest()
        // They come the other way, as far as Android can.
        val frames = Frames(Look.app)
        assertNotNull(frames.at(mixed, 0.5, 90, true))
        for (uri in listOf(hdr, Look.uri("deep.mp4"))) {
            val before = android.picture(uri, 0.5, 90)
            val now = frames.picture(uri, 0.5, 90)
            say("ten bits: $before and $now")
            assertEquals(before?.let(::number), now?.let(::number))
        }
        frames.rest()
    }

    // How long it takes

    /** Longer videos can be put in the app's folder "measure". */
    private val longer = File(Look.app.filesDir, "measure").listFiles()?.filter { it.name.endsWith(".mp4") }?.sorted()?.map { it.toUri() }.orEmpty()

    private suspend fun measure(what: String, ask: suspend (Frames) -> List<Any?>) = repeat(3) {
        for (old in listOf(true, false)) {
            val frames = Frames(Look.app) { old }
            val before = decoded.get()
            val began = System.nanoTime()
            val got = ask(frames)
            say("$what: ${if (old) "old" else "new"} ${(System.nanoTime() - began) / 1_000_000} ms, ${decoded.get() - before} frames")
            assertTrue(got.none { it == null })
            frames.rest()
            delay(300)
        }
    }

    /** Exact ones over ten seconds, and key pictures all over the video. */
    @Test fun strips() = runBlocking {
        for (uri in longer.ifEmpty { listOf(Look.uri("camera.mp4")) }) {
            val length = MediaMetadataRetriever().run {
                setDataSource(Look.app, uri)
                extractMetadata(MediaMetadataRetriever.METADATA_KEY_DURATION)!!.toDouble() / 1000
            }
            val from = if (length > 40) 20.0 else 1.0
            for (exact in listOf(true, false)) measure("strip of ${uri.lastPathSegment}, exact $exact") { frames ->
                coroutineScope { List(12) { async { frames.at(uri, if (exact) from + it * 10 / 12.0 else it * length / 12, 150, exact) } }.awaitAll() }
            }
        }
    }

    /** One of each video, as the library wants them, or exact ones, as the clips do. */
    @Test fun oneOfEach() = runBlocking {
        val videos = films.map(Look::uri) + longer
        for (exact in listOf(false, true)) measure("${videos.size} videos, exact $exact") { frames ->
            coroutineScope { videos.map { async { frames.at(it, 2.3, 250, exact) } }.awaitAll() }
        }
    }
}
