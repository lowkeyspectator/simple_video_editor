package local.simplevideoeditor

import android.media.MediaFormat
import android.net.Uri
import androidx.annotation.OptIn
import androidx.core.net.toUri
import androidx.media3.common.util.UnstableApi
import androidx.test.ext.junit.runners.AndroidJUnit4
import java.io.File
import kotlin.coroutines.cancellation.CancellationException
import kotlin.math.abs
import kotlin.math.roundToInt
import org.junit.After
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test
import org.junit.runner.RunWith

/** Clips that are only copied and still begin and end with any picture, because the few that can't be copied are made again. */
@OptIn(UnstableApi::class)
@RunWith(AndroidJUnit4::class)
class PatchTest {
    private val rates = mapOf("camera.mp4" to 30, "simple.mp4" to 25, "open.mp4" to 25, "simple-hevc.mp4" to 30, "upright.mp4" to 30, "silent.mp4" to 30,
        "apple-encoder.mp4" to 30, "android-encoder.mp4" to 25)

    private val patience = Maker.patience
    @After fun allCodecsAgain() { Maker.usable = { true }; Maker.patience = patience }

    private fun piece(name: String, start: Double, end: Double) = Piece(Look.uri(name), start, end, name)
    private fun packets(uri: Uri) = Look.track(uri, "video/")!!.packets
    private fun keys(uri: Uri) = packets(uri).filter { it.key }.map { it.time.seconds }

    private class Reel(val uri: Uri, val starts: List<Double>, val clips: List<List<Look.Frame>>)

    private fun make(name: String, pieces: List<Piece>): Pair<File, Splice.Joined> {
        val file = File(Look.app.cacheDir, "reel-$name.mp4")
        val began = System.nanoTime()
        val made = Look.write(file) { out -> Splice(Look.app).use { it.join(pieces, out) } }
        println("REEL $name ${pieces.size} clips ${made.seconds} s in ${(System.nanoTime() - began) / 1_000_000} ms ${file.length()} bytes")
        return file to made
    }

    /** Joins them and looks at everything: each clip has the chosen pictures and no others, each of them once and at its time. */
    private fun check(name: String, pieces: List<Piece>): Reel {
        val check = Splice(Look.app).use { it.check(pieces) }
        assertNull(check.problem)
        assertEquals("every clip is promised to begin where it should", List(pieces.size) { 0.0 }, check.early)
        val (file, made) = make(name, pieces)
        println("REEL $name ${check.bytes} bytes expected")
        val uri = file.toUri()
        assertEquals("none begins early", 0.0, made.early, 0.001)
        assertEquals(made.seconds, Look.length(uri, "video/"), 0.05)
        assertEquals("one kind of packets", 1, Look.descriptions(uri, "vide"))
        assertTrue("nothing to hide in the picture", Look.edits(uri, "vide").all { it == 0L })
        val clips = ArrayList<List<Look.Frame>>()
        val plan = StringBuilder()      // so that other systems can be asked too
        for (system in listOf(false, true)) {
            val frames = Look.frames(uri, system)
            assertTrue("pictures come out in order", frames.zipWithNext().all { (a, b) -> b.time > a.time })
            clips.clear()
            plan.clear()
            pieces.forEachIndexed { n, p ->
                val end = if (n + 1 < made.starts.size) made.starts[n + 1] else made.seconds + 1
                val shown = frames.filter { it.time.seconds > made.starts[n] - 0.002 && it.time.seconds < end - 0.002 }
                // The test videos count their pictures from 0.
                val all = packets(p.uri).map { it.time }.sorted()
                val wanted = all.withIndex().filter { it.value >= p.start.micros - SLACK && it.value < p.end.micros - SLACK }
                assertEquals("clip $n has the chosen pictures (system=$system)", wanted.map { it.index }, shown.map { it.number })
                shown.forEachIndexed { i, f -> assertEquals("clip $n picture $i", made.starts[n] + (wanted[i].value - wanted[0].value).seconds, f.time.seconds, 0.0015) }
                // The last one stays until the next would have come, or not much longer than the one before if that takes a while.
                val last = wanted.last().value
                val usual = if (wanted.size > 1) last - wanted[wanted.size - 2].value else (1_000_000.0 / rates[p.title]!!).toLong()
                val over = minOf(all.firstOrNull { it > last } ?: Long.MAX_VALUE, maxOf(p.end.micros, last + usual))
                assertEquals("how long clip $n lasts", (over - wanted[0].value).seconds, (if (n + 1 < made.starts.size) made.starts[n + 1] else made.seconds) - made.starts[n], 0.0015)
                plan.append("clip ${made.starts[n]}\n")
                for (w in wanted) plan.append("${w.index} ${made.starts[n].micros + w.value - wanted[0].value}\n")
                clips += shown
            }
            assertEquals("nothing else is in it", frames.size, clips.sumOf { it.size })
        }
        checkPackets(uri, made.starts, pieces)
        for (e in checkSound(uri, made.starts, pieces)) plan.append("tone $e\n")
        File(Look.app.cacheDir, "reel-$name.txt").writeText(plan.toString())
        return Reel(uri, made.starts, clips)
    }

    /** Only the pictures that can't be copied were made again, and players find out about them where they look for it. */
    private fun checkPackets(uri: Uri, starts: List<Double>, pieces: List<Piece>) {
        val track = Look.track(uri, "video/")!!
        val hevc = track.format.getString(MediaFormat.KEY_MIME) == "video/hevc"
        val header = Look.settings(track.format.getByteBuffer("csd-0")!!.let { b -> ByteArray(b.remaining()).also(b.duplicate()::get) }, hevc).map { it.asList() }
        // An encoder may describe its pictures just as a recording that it has made itself. Then what the header says is enough, though key pictures may bring it too.
        val same = hevc && header.size == 3
        for (p in track.packets) {
            val settings = Look.settings(p.bytes, hevc).map { it.asList() }
            assertEquals("key pictures bring their settings, and only they, at ${p.time}", if (same && p.key) settings.isNotEmpty() else p.key, settings.isNotEmpty())
            if (hevc) assertTrue("the settings at ${p.time} are in the header too", header.containsAll(settings))
        }
        // Android's own H.264 decoder starts all over at another SPS, and loses pictures if somebody jumps just then.
        if (!hevc) assertEquals("the new pictures go by the recordings' own SPS", pieces.map { p -> Look.settings(Look.track(p.uri, "video/")!!.format.getByteBuffer("csd-0")!!.let { b -> ByteArray(b.remaining()).also(b.duplicate()::get) }, false)[0].asList() }.toSet(),
            track.packets.filter { it.key }.map { p -> Look.settings(p.bytes, false).first { kind(it[0], hevc = false) == 7 }.asList() }.toSet())
        if (hevc) {
            val numbers = header.map { val b = it.toByteArray(); val k = kind(b[0], true); k to Bits(b).number(k) }
            assertEquals("every recording has its own numbers", numbers.distinct(), numbers)
            assertEquals("the kinds of key pictures", track.packets.withIndex().filter { it.value.key }.map { (i, p) ->
                i + 1 to Look.units(p.bytes).map { kind(it[0], hevc = true) }.first { it < 32 }
            }, Look.keys(uri))
        }
        pieces.forEachIndexed { n, p ->
            val end = if (n + 1 < starts.size) starts[n + 1] else Double.MAX_VALUE
            val source = packets(p.uri)
            val known = source.map { Look.essence(it.bytes, hevc) }.toSet()
            val copied = track.packets.filter { it.time.seconds > starts[n] - 0.002 && it.time.seconds < end - 0.002 }.map { Look.essence(it.bytes, hevc) in known }
            assertTrue("clip $n: everything in the middle is copied", copied.dropWhile { !it }.dropLastWhile { !it }.all { it })
            val made = copied.count { !it }
            again(p, source.map { it.time }).let { assertTrue("clip $n: $made were made again instead of $it", made in it) }
        }
    }

    /** How many pictures of a clip have to be made again, given when each is shown, in the order they are stored. */
    private fun again(p: Piece, stored: List<Long>): List<Int> {
        fun shown(t: Long) = t >= p.start.micros - SLACK && t < p.end.micros - SLACK
        val all = stored.count(::shown)
        val key = keys(p.uri).map { it.micros }.firstOrNull { it >= p.start.micros - SLACK } ?: return listOf(all)
        // From the first key picture up to the first packet that isn't shown.
        val copied = stored.dropWhile { it < key - SLACK }.filter { it >= key - SLACK }.takeWhile(::shown).size
        if (copied == all || key <= p.start.micros + SLACK) return listOf(all - copied)
        // Fewer than five aren't worth copying. The app goes by the usual time between two, so where that changes it may be either.
        val steps = stored.sorted().zipWithNext { a, b -> b - a }
        return if (steps.max() > steps.min() * 1.5) listOf(all - copied, all) else listOf(if (copied < 5) all else all - copied)
    }

    private val heard = HashMap<Uri, List<Double>>()

    /** A tone starts about every second of the test videos. It has to stay with the picture it is heard with there. Returns when they start. */
    private fun checkSound(uri: Uri, starts: List<Double>, pieces: List<Piece>): List<Double> {
        val all = ArrayList<Double>()
        if (pieces.all { it.title == "silent.mp4" }) return all
        assertTrue("sound for Apple's players", Look.rolls(uri))
        assertEquals("sound and picture end together", Look.length(uri, "video/"), Look.length(uri, "audio/"), 0.03)
        val tones = Look.tones(uri)
        pieces.forEachIndexed { n, p ->
            if (p.title == "silent.mp4") return@forEachIndexed
            val from = packets(p.uri).map { it.time }.filter { it >= p.start.micros - SLACK }.min().seconds
            val own = heard.getOrPut(p.uri) { Look.tones(p.uri).also { assertTrue("${p.title}: $it", it.zipWithNext().all { (a, b) -> b - a < 1.5 } && it.size > Look.length(p.uri, "audio/") - 1.5) } }
            // One that begins right after a cut can't be told from the end of the clip before.
            for (t in own) if (t > from + 0.11 && t < p.end - 0.08) {
                val e = starts[n] + t - from
                assertTrue("sound at $e, heard ${tones.minByOrNull { abs(it - e) }}", tones.any { abs(it - e) < 0.016 })
                all += e
            }
        }
        return all
    }

    /** One decoder jumps to the pictures on both sides of every place where something begins, as players do. */
    private fun checkJumps(reel: Reel) {
        val frames = reel.clips.flatten()
        val around = packets(reel.uri).filter { it.key }.flatMap { key -> frames.indexOfFirst { abs(it.time - key.time) < SLACK }.let { listOf(it - 1, it, it + 1, it + 2) } }
        val spots = around.distinct().filter { it in frames.indices }.map { frames[it] }.let { all -> all.indices.map { all[it * 7 % all.size] } + all }.distinct()
        assertEquals(spots.map { it.number }, Look.jumps(reel.uri, spots.map { it.time.seconds }))
        // Whichever recording a decoder begins with, its settings have to count at once.
        for (n in reel.clips.indices) for (f in listOf(reel.clips[n].first(), reel.clips[n].last())) assertEquals("the first jump, to ${f.time}", listOf(f.number), Look.jumps(reel.uri, listOf(f.time.seconds)))
    }

    /** Cuts on, just before, just after and far from a key picture, wholly between two of them, and very short ones. */
    private fun cuts(name: String): List<Piece> {
        val key = keys(Look.uri(name))
        val frame = 1.0 / rates[name]!!
        fun p(start: Double, end: Double) = piece(name, start, end)
        return listOf(p(key[1] + frame, key[2] + 0.4), p(key[1], key[1] + 0.6), p(key[2] - frame, key[2] + 0.5), p((key[0] + key[1]) / 2, key[2] + 0.3),
            p(key[1] + 5 * frame, key[1] + 0.6), p(key[2] - 2 * frame, key[2] + 2 * frame), p(key[1] + 3 * frame, key[1] + 4 * frame), p(key[2] - 4 * frame, key[2]),
            p(key[1] - 0.5 * frame, key[1] + 0.5), p(0.0, 0.3), p(2 * frame, key[1] + 0.2))
    }

    private fun checkCuts(name: String) = checkJumps(check(name.removeSuffix(".mp4"), cuts(name)))

    @Test fun camera() = checkCuts("camera.mp4")
    @Test fun simple() = checkCuts("simple.mp4")
    @Test fun upright() = checkCuts("upright.mp4").also { assertTrue(Media.facts(Look.app, File(Look.app.cacheDir, "reel-upright.mp4").toUri()).tall) }
    @Test fun openHevc() = checkCuts("open.mp4")
    @Test fun simpleHevc() = checkCuts("simple-hevc.mp4")
    @Test fun appleHevc() = checkCuts("apple-encoder.mp4")
    @Test fun androidHevc() = checkCuts("android-encoder.mp4")

    /** A clip for every place where one can begin and end between two key pictures. */
    private fun checkEveryCut(name: String) {
        val key = keys(Look.uri(name))
        val rate = rates[name]!!
        val all = ((key[2] - key[1]) * rate).roundToInt()
        // Beginnings that are far from both key pictures are all alike.
        val from = (0 until all).filter { it < 6 || it > all - 14 || it % 7 == 0 }
        check("every-${name.removeSuffix(".mp4")}", from.mapIndexed { n, i -> piece(name, key[1] + i.toDouble() / rate, key[2] + (n * 5 % from.size + 1.0) / rate) })
    }
    @Test fun everyCut() = checkEveryCut("camera.mp4")
    @Test fun everyCutHevc() = checkEveryCut("open.mp4")

    private fun checkMix(a: String, b: String) = checkJumps(check("${a.removeSuffix(".mp4")}-${b.removeSuffix(".mp4")}", cuts(a).zip(cuts(b)).flatMap { (x, y) -> listOf(x, y) }))
    @Test fun twoCameras() = checkMix("camera.mp4", "simple.mp4")
    @Test fun twoHevcCameras() = checkMix("open.mp4", "simple-hevc.mp4")
    @Test fun twoMakersHevcCameras() = checkMix("android-encoder.mp4", "apple-encoder.mp4")
    @Test fun withoutSound() { check("silent", listOf(piece("silent.mp4", 1.0, 2.5), piece("camera.mp4", 5.1, 7.0), piece("silent.mp4", 3.3, 4.0))) }

    @Test fun manyShortClips() {
        // Any rounding that adds up would show by the end.
        val cuts = (0 until 40).map { val a = 0.37 + (it * 7 % 38) * 0.5; piece("camera.mp4", a, a + 0.62) }
        val reel = check("many", cuts)
        assertEquals("each has the chosen length, to a picture", cuts.size * 0.62, Look.length(reel.uri, "video/"), cuts.size * 1.5 / 30)
    }

    @Test fun splitClipsStayWhole() {
        val (file, made) = make("split", listOf(piece("camera.mp4", 3.0, 4.5), piece("camera.mp4", 4.5, 6.0), piece("camera.mp4", 9.0, 9.5)))
        assertEquals(listOf(0.0, 3.0), made.starts.map { (it * 1000).roundToInt() / 1000.0 })
        assertEquals((90 until 180) + (270 until 285), Look.frames(file.toUri()).map { it.number }.let { all -> all.filter { it < 180 } + all.filter { it in 270 until 285 } })
    }

    /** Phones don't take pictures at quite the same distance, and fewer of them where it is dark. */
    @Test fun varyingFrameTimes() {
        for (name in listOf("camera.mp4", "open.mp4", "simple.mp4")) {
            fun slower(t: Double) = if (t < 3) t else if (t < 5) 3 + (t - 3) * 2 else t + 2
            val file = Look.changed(name, "varying-$name", time = { video, t -> if (video) (slower(t.seconds) * 1e6 + 9000 * kotlin.math.sin(t / 40_000.0)).toLong() else t })
            val times = packets(file).map { it.time }.sorted().map { it.seconds }
            val steps = times.zipWithNext { a, b -> b - a }
            assertTrue("$name: from ${steps.min()} to ${steps.max()}", steps.min() < 0.033 && steps.max() > 0.07)
            val key = keys(file)
            fun p(start: Double, end: Double) = Piece(file, start, end, name)
            // Exactly at a picture, between two, where there are fewer, and around a key picture.
            val reel = check("varying-${name.removeSuffix(".mp4")}", listOf(p(times[20], times[95]), p(times[20] + 0.02, times[101] - 0.02), p(3.7, 5.3), p(4.1, 6.9),
                p(times.last { it < key[1] - 0.001 }, key[1] + 0.5), p(times.first { it > key[1] + 0.001 }, key[2] + 0.3), p(1.0, times.first { it > key[2] + 0.001 })))
            checkJumps(reel)
        }
    }

    /** In a screen recording no picture comes while nothing moves. */
    @Test fun beginsWhileNothingMoves() {
        val key = keys(Look.uri("camera.mp4"))[1]
        // A quiet stretch of four seconds, once before an ordinary picture and once before a key picture.
        for ((n, at) in listOf(3.5, key).withIndex()) {
            val still = Look.changed("camera.mp4", "still-$n.mp4", time = { video, t -> if (video && t.seconds > at - 0.001) t + 4_000_000 else t })
            val before = (at * 30).roundToInt() - 1
            fun p(start: Double, end: Double) = Piece(still, start, end, "")
            val pieces = listOf(p(at + 1.25, at + 5.0), p(at + 2.0, at + 3.0), p(at + 0.5, at + 4.02))
            assertEquals(listOf(0.0, 0.0, 0.0), Splice(Look.app).use { it.check(pieces) }.early)
            val (file, made) = make("still-$n", pieces)
            assertEquals(0.0, made.early, 0.001)
            val frames = Look.frames(file.toUri())
            println("REEL still $at ${made.starts} ${frames.take(8)} ${frames.takeLast(6)}")
            // It begins with the picture that is on the screen, and the next one comes when it did.
            assertEquals(before to 0L, frames[0].number to frames[0].time)
            assertEquals(before + 1, frames[1].number)
            assertEquals(2.75, frames[1].time.seconds, 0.002)
            val second = frames.indexOfFirst { abs(it.time.seconds - made.starts[1]) < 0.001 }
            assertEquals(listOf(before, before, before + 1), frames.subList(second, second + 3).map { it.number })
            assertEquals("the quiet stretch keeps its length", 1.0, made.starts[2] - made.starts[1], 0.001)
            assertEquals(3.5, frames[second + 2].time.seconds - made.starts[2], 0.002)
            // The sound goes on meanwhile.
            val tones = Look.tones(file.toUri())
            for (t in Look.tones(still)) pieces.forEachIndexed { i, p -> if (t > p.start + 0.11 && t < p.end - 0.08)
                assertTrue("sound of $t in clip $i, heard $tones", tones.any { abs(it - made.starts[i] - t + p.start) < 0.016 }) }
        }
    }

    @Test fun clipsShorterThanAPicture() {
        for (name in listOf("camera.mp4", "open.mp4")) {
            val frame = 1.0 / rates[name]!!
            val key = keys(Look.uri(name))[1]
            // Nothing begins in them, so they show what is on the screen.
            val (file, made) = make("tiny", listOf(piece(name, key + 3.3 * frame, key + 3.8 * frame), piece(name, key - 0.7 * frame, key - 0.2 * frame), piece(name, 1.0, 1.5)))
            val first = (key / frame).roundToInt()
            assertEquals(listOf(first + 3, first - 1), Look.frames(file.toUri()).take(2).map { it.number })
            assertEquals(3, made.starts.size)
        }
    }

    /** Apps that trim without re-encoding only tell players to begin later. What comes before has times below zero. */
    @Test fun recordingsWithAHiddenBeginning() {
        for ((name, fps) in listOf("camera.mp4" to 30, "open.mp4" to 25)) {
            val trimmed = Look.changed(name, "trimmed-$name", time = { _, t -> t - 520_000 })
            assertTrue("it has a hidden beginning", packets(trimmed)[0].time < -500_000)
            val (file, made) = make("trimmed", listOf(Piece(trimmed, 0.0, 1.5, ""), Piece(trimmed, 0.2, 0.9, "")))
            val frames = Look.frames(file.toUri())
            println("REEL trimmed $name ${frames.take(5)} ${made.starts}")
            assertEquals(0.0, made.early, 0.001)
            val first = kotlin.math.ceil(0.52 * fps - 0.01).toInt()
            assertEquals(List(20) { first + it }, frames.take(20).map { it.number })
            assertEquals(kotlin.math.ceil(0.72 * fps - 0.01).toInt(), frames.first { it.time.seconds > made.starts[1] - 0.002 }.number)
        }
    }

    // When it can't be done

    /** What is left then: the clip begins with the key picture before, the person is told, and the video is fine. */
    private fun checkEarly(uri: Uri, start: Double, end: Double, early: Double) {
        val pieces = listOf(Piece(uri, start, end, "it"))
        val check = Splice(Look.app).use { it.check(pieces) }
        assertNull(check.problem)
        assertEquals(early, check.early.single(), 0.01)
        val (file, made) = make("early", pieces)
        assertEquals(early, made.early, 0.01)
        assertEquals(end - start + early, Look.length(file.toUri(), "video/"), 0.2)
        assertTrue(packets(file.toUri()).size > 10)
    }

    @Test fun tenBitsAreLeftAlone() = checkEarly(Look.uri("deep.mp4"), 0.6, 1.5, 0.6)

    @Test fun keyPicturesFarApart() {
        val rare = Look.changed("camera.mp4", "rare.mp4", key = { it == 0L })
        checkEarly(rare, 16.0, 18.0, 16.0)
        // Within reach it is worth it, even without one to go on from.
        assertEquals(listOf(0.0), Splice(Look.app).use { it.check(listOf(Piece(rare, 5.0, 7.0, ""))) }.early)
        assertEquals((150 until 210).toList(), Look.frames(make("rare", listOf(Piece(rare, 5.0, 7.0, ""))).first.toUri()).map { it.number })
        assertEquals("too much to make again", listOf(2.0), Splice(Look.app).use { it.check(listOf(Piece(rare, 2.0, 18.0, ""))) }.early)
    }

    @Test fun withoutAnEncoder() {
        Maker.usable = { !it.isEncoder }
        checkEarly(Look.uri("camera.mp4"), 3.5, 5.0, 0.667)
        checkEarly(Look.uri("open.mp4"), 3.0, 5.0, 3.0 - keys(Look.uri("open.mp4")).last { it <= 3.0 })
        Maker.usable = { it.isEncoder }
        checkEarly(Look.uri("camera.mp4"), 3.5, 5.0, 0.667)
    }

    /** The header has been written when the pictures are made. If they turn out differently then, the clip is copied after all. */
    @Test fun encoderThatChangesItsMind() {
        for ((name, other) in listOf("camera.mp4" to "simple.mp4", "open.mp4" to "simple-hevc.mp4")) {
            val uri = Look.uri(name)
            val maker = Source(Look.app, uri).use { Maker.of(Look.app, it, 0) {} }!!
            val settings = Maker::class.java.getDeclaredField("settings").apply { isAccessible = true }
            settings.set(maker, Source(Look.app, Look.uri(other)).use { it.picture.initializationData })
            val key = keys(uri)[1]
            val pieces = listOf(piece(name, key + 0.5, key + 1.5), piece(name, 0.4, 1.4), piece(name, key, key + 1.0))
            assertEquals(0.0, Splice(Look.app).use { it.check(pieces) }.early.max(), 0.0)
            val (file, made) = make("changed", pieces)
            assertEquals("it says so afterwards", 0.5, made.early, 0.01)
            val frames = Look.frames(file.toUri())
            val starts = made.starts.map { s -> frames.first { it.time.seconds > s - 0.002 }.number }
            assertEquals(listOf((key * rates[name]!!).roundToInt(), 0, (key * rates[name]!!).roundToInt()), starts)
            Maker.usable = { true }     // forgets this one
        }
    }

    /** Some cameras mark pictures as key pictures that lean on earlier ones. Nothing can go on from those in the middle of a reel. */
    @Test fun marksThatPromiseTooMuch() {
        val key = keys(Look.uri("camera.mp4"))
        val times = packets(Look.uri("camera.mp4")).map { it.time }
        val wrong = key.mapNotNull { k -> times.firstOrNull { it.seconds > k + 0.3 } }
        val marked = Look.changed("camera.mp4", "marked.mp4", more = { it in wrong })
        assertEquals("marks", key.size + wrong.size, keys(marked).size)
        fun p(start: Double, end: Double) = Piece(marked, start, end, "camera.mp4")
        val pieces = listOf(p(key[0], 1.0), p(key[1] + 0.5, key[1] + 1.5), p(key[2] + 0.4, key[2] + 0.6), p(key[1] + 0.8, key[2] + 0.7))
        fun numbers(early: (Piece) -> Double) = pieces.flatMap { p -> (((p.start - early(p)) * 30).roundToInt() until (p.end * 30).roundToInt()).toList() }

        assertEquals(List(4) { 0.0 }, Splice(Look.app).use { it.check(pieces) }.early)
        val (file, made) = make("marked", pieces)
        assertEquals(0.0, made.early, 0.001)
        assertEquals(numbers { 0.0 }, Look.frames(file.toUri()).map { it.number })
        // If the codecs stop now, the clips begin with the last picture that really is one.
        Maker.patience = 0
        val (other, late) = make("marked", pieces)
        assertEquals(0.8, late.early, 0.04)
        assertEquals("they begin with key pictures", late.starts.map { s -> Look.frames(other.toUri()).first { it.time.seconds > s - 0.002 }.number }, listOf(0, key[1], key[2], key[1]).map { (it.toDouble() * 30).roundToInt() })
        // Without any codecs nobody is promised that.
        Maker.usable = { !it.isEncoder }
        assertEquals(Splice.Problem.PICTURE, Splice(Look.app).use { it.check(pieces) }.problem)
    }

    /** The worst that codecs do is nothing. Then nobody should have to wait long, and the clips are copied. */
    @Test fun codecsThatStop() {
        val pieces = List(6) { piece("camera.mp4", 3.5 + it, 5.0 + it) }
        val early = pieces.map { p -> p.start - keys(p.uri).last { it <= p.start } }
        fun promised() = Splice(Look.app).use { it.check(pieces) }.early.zip(early) { a, b -> if (abs(a - b) < 0.002) b else a }
        Maker.patience = 0
        Maker.usable = { true }
        assertEquals("they stop when they are tried", early, promised())
        Maker.patience = patience
        assertEquals("the phone may just have been busy", List(6) { 0.0 }, promised())
        Maker.patience = 0
        Maker.usable = { true }
        repeat(2) { assertEquals(early, promised()) }
        assertEquals(early.max(), make("stopped", pieces).second.early, 0.002)
        Maker.patience = patience
        assertEquals("nobody waits for them a third time", early, promised())
        Maker.usable = { true }
        assertEquals(List(6) { 0.0 }, promised())
        Maker.patience = 0
        val (file, made) = make("stopped", pieces)
        assertEquals("they stop later", early.max(), made.early, 0.002)
        assertEquals(pieces.sumOf { it.end - it.start } + early.sum(), Look.length(file.toUri(), "video/"), 0.6)
        Maker.patience = patience
        assertEquals("they may be fine again the next time", 0.0, make("stopped", pieces).second.early, 0.0)
        assertEquals(List(6) { 0.0 }, promised())
    }

    @Test fun stopsWheneverAsked() {
        val files = Look.app.cacheDir.list()!!.toSet()
        val pieces = cuts("camera.mp4").take(4)
        val out = File(Look.app.cacheDir, "reel-stopping.mp4")
        var longest = 0L
        fun all(): Int {
            var asked = 0
            var last = System.nanoTime()
            Look.write(out) { file -> Splice(Look.app) { asked++; System.nanoTime().let { longest = maxOf(longest, it - last); last = it } }.use { it.join(pieces, file) } }
            return asked
        }
        Maker.usable = { true }
        val first = all()           // when it has to look for codecs
        val again = all()
        println("REEL asked $first times, then $again, at least every ${longest / 1_000_000} ms")
        // More often than a phone has codecs, so none may be left behind.
        var stopped = 0
        var slowest = 0L
        for (n in 0 until 36) {
            if (n % 4 == 0) Maker.usable = { true }
            var asked = 0
            var since = 0L
            val end = (if (n % 4 == 0) first else again) * n / 40
            val e = runCatching { Look.write(out) { file -> Splice(Look.app) { if (asked++ == end) { since = System.nanoTime(); throw CancellationException("enough") } }.use { it.join(pieces, file) } } }.exceptionOrNull()
            assertTrue("$n: $e", e is CancellationException || e == null && asked <= end)
            if (e != null) { stopped++; slowest = maxOf(slowest, System.nanoTime() - since) }
        }
        println("REEL stopping took at most ${slowest / 1_000_000} ms")
        assertTrue("stopping takes ${slowest / 1_000_000} ms after up to ${longest / 1_000_000} ms", slowest + longest < 1_000_000_000)
        assertTrue("stopped $stopped times", stopped > 30)
        assertEquals(files, Look.app.cacheDir.list()!!.toSet() - "reel-stopping.mp4" + files.filter { it == "reel-stopping.mp4" })
        check("stopping", pieces)
    }

    /** How true the new pictures are, how long they take, and what looking at a reel costs. */
    @Test fun measured() {
        for (name in rates.keys) {
            val uri = Look.uri(name)
            val key = keys(uri)
            val p = piece(name, key[0] + 0.1, minOf(key[1] + 1, 3.5))
            fun ms(work: () -> Unit): Long { val t = System.nanoTime(); work(); return (System.nanoTime() - t) / 1_000_000 }
            Maker.usable = { true }
            val first = ms { Splice(Look.app).use { it.check(listOf(p)) } }
            val again = ms { Splice(Look.app).use { it.check(List(10) { p }) } }
            Source(Look.app, uri).use { s ->
                val gap = Gap.of(s, p)!!
                val maker = Maker.of(Look.app, s, gap.from) {}
                assertNotNull(name, maker)
                var patch: Patch? = null
                val took = ms { patch = maker!!.make(Look.app, s, p, gap, {}) }
                assertNotNull(name, patch)
                patch!!.use { println("REEL $name ${it.pictures.size} pictures in $took ms, alike ${it.alike.roundToInt()} dB, ${it.pictures.sumOf { x -> x.size }} bytes, asked for ${maker!!.bitrate}, first look $first ms, ten more $again ms") }
            }
        }
    }
}
