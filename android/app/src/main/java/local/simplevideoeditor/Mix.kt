package local.simplevideoeditor

import android.content.Context
import android.net.Uri
import androidx.annotation.OptIn
import androidx.core.net.toUri
import androidx.media3.common.C
import androidx.media3.common.audio.AudioProcessor
import androidx.media3.common.audio.SonicAudioProcessor
import androidx.media3.common.util.UnstableApi
import java.io.Closeable
import java.io.File
import java.nio.ByteBuffer
import java.nio.ByteOrder
import java.util.concurrent.Callable
import java.util.concurrent.CompletableFuture
import java.util.concurrent.Executors
import java.util.concurrent.Future
import kotlin.math.max
import kotlin.math.min
import kotlin.math.roundToLong

/** Music that has been found and can be played. */
class Song(val uri: Uri, val loudness: Double, val rate: Int) {
    companion object {
        /** Takes a moment, because only trying to play it tells whether it can be played. */
        fun find(context: Context, music: Music, copies: File): Song = try {
            val uri = File(copies, music.file).toUri()
            Song(uri, music.loudness, Tape(context, uri).use { it.rate })
        } catch (e: Exception) { throw Trouble(context.getString(R.string.music_missing, music.title), e) }
    }
}

/** A clip of the reel, as far as its sound is concerned. One without sound isn't loud at all. */
class Voiced(val piece: Piece, val pace: Double, val loudness: Double)

/**
 * Everything the reel's sound has besides its clips one after the other: how they fade, the last moment of a clip that
 * is still heard when the next one has begun, and the music.
 *
 * It all goes by the place in the reel, counted in samples. So an export, which goes through the whole reel, and the
 * player, which may begin anywhere, get exactly the same. Files are read ahead of time, on a thread of their own.
 * Only an export is [patient] when something takes longer. The player has to go on without it.
 */
@OptIn(UnstableApi::class)
class Mix(private val context: Context, score: Score, private val rate: Int, private val patient: Boolean) : Closeable {
    private val clips = score.clips
    private val seams = score.seams
    private val song = score.song?.takeIf { it.loudness > 0 }
    private val starts = seams.starts.map(::place)
    private val end = place(seams.end)
    private val reader = Executors.newSingleThreadExecutor { Thread(it, "Music") }
    private val music = HashMap<Long, Future<ShortArray?>>()
    private val tails = HashMap<Int, Future<ShortArray?>>()
    private var work = ShortArray(0)

    private fun place(seconds: Double) = (seconds * rate).roundToLong()

    /** Whether clip [i] goes on after the next one has begun. */
    private fun overlaps(i: Int) = i in clips.indices && seams.overlap(i + 1) > 0

    /** Gets everything that is needed from the place [at] on. True when all is there for the next [count] samples. */
    fun ready(at: Long, count: Int): Boolean {
        val now = at / PART
        val soon = if (song == null) LongRange.EMPTY else now..min(max(now + AHEAD, (at + count) / PART), (end - 1) / PART)
        music.keys.filter { it !in soon }.forEach { music.remove(it)!!.cancel(false) }
        for (k in soon) music.getOrPut(k) { reader.submit(Callable { part(song!!, k) }) }
        val near = clips.indices.filter { overlaps(it) && starts[it + 1] - 3L * rate < at + count && ending(it) > at }
        tails.keys.filter { it !in near }.forEach { tails.remove(it)!!.cancel(false) }
        for (i in near) tails.getOrPut(i) { reader.submit(Callable { tail(i) }) }
        return music.all { (k, sound) -> k * PART >= at + count || sound.isDone } &&
            tails.all { (i, sound) -> starts[i + 1] - SLIDE >= at + count || sound.isDone }
    }

    private fun <T> HashMap<T, Future<ShortArray?>>.take(key: T): ShortArray? {
        val sound = getValue(key)
        if (patient) return sound.get()
        if (sound.isDone) return runCatching { sound.get() }.getOrNull()
        // Coming in halfway would be worse than being left out.
        sound.cancel(false)
        put(key, CompletableFuture.completedFuture(null))
        return null
    }

    /** Puts what belongs at the place [at] into [sound], which is a little of the clips' own. */
    fun add(sound: ByteBuffer, at: Long) {
        val samples = sound.slice().order(ByteOrder.nativeOrder()).asShortBuffer()
        val count = samples.remaining() / 2
        if (count == 0) return
        ready(at, count)
        if (work.size < count * 2) work = ShortArray(count * 2)
        samples.get(work, 0, count * 2)
        var i = starts.indexOfLast { it <= at }.coerceAtLeast(0)
        var n = 0
        while (n < count) {
            val until = min(count.toLong(), (starts.getOrNull(i + 1) ?: Long.MAX_VALUE) - at).toInt()
            fade(i, at, n, until)
            n = until
            i++
        }
        song?.let { under(it, at, count) }
        samples.rewind()
        samples.put(work, 0, count * 2)
    }

    /** Fades clip [i], and adds the rest of the one before where they overlap. */
    private fun fade(i: Int, at: Long, from: Int, until: Int) {
        fun level(i: Int, n: Int) = seams.level(i, (at + n - starts[i]).toDouble() / rate).toFloat()
        val slide = if (overlaps(i)) starts[i + 1] - SLIDE else Long.MAX_VALUE
        val after = if (at + until > slide) tails.take(i) else null
        val both = overlaps(i - 1) && at + from < ending(i - 1)
        val before = if (both) tails.take(i - 1) else null
        val cut = both && before == null
        if (after == null && before == null && (cut || level(i, from) == 1f && level(i, until - 1) == 1f)) return
        for (n in from until until) {
            val mine = if (cut) 1f else level(i, n)
            // The rest of a clip is read by itself. It is the same sound, but not always to the sample, so one slides into the other.
            val along = if (after == null) 0f else ((at + n - slide) / SLIDE.toFloat()).coerceIn(0f, 1f)
            val old = if (before == null) 0f else level(i - 1, n)
            for (k in n * 2..n * 2 + 1) {
                var v = work[k] * mine
                if (along > 0) v += (after!!.getOrElse(k + ((at - slide) * 2).toInt()) { 0 } - v) * along
                if (old > 0) v += before!!.getOrElse(k + ((at - starts[i] + SLIDE) * 2).toInt()) { 0 } * old
                work[k] = v.toSound()
            }
        }
    }

    private fun under(song: Song, at: Long, count: Int) {
        val loud = song.loudness.toFloat()
        val fades = seams.under((at + count).toDouble() / rate) < 1
        var n = 0
        while (n < count && at + n < end) {
            val part = (at + n) / PART
            val until = min(min(count.toLong(), end - at), (part + 1) * PART - at).toInt()
            val sound = music.take(part)
            if (sound == null) { n = until; continue }
            val shift = ((at - part * PART) * 2).toInt()
            while (n < until) {
                val level = if (fades) loud * seams.under((at + n).toDouble() / rate).toFloat() else loud
                for (k in n * 2..n * 2 + 1) work[k] = (work[k] + sound[k + shift] * level).toSound()
                n++
            }
        }
    }

    private fun ending(i: Int) = starts[i + 1] + place(seams.overlap(i + 1))

    override fun close() {
        if (reader.isShutdown) return
        (music.values + tails.values).forEach { it.cancel(false) }
        reader.execute { tape?.close() }
        reader.shutdown()
    }

    // From here on, everything happens on the reader's thread.

    private var tape: Tape? = null
    private var rates: Rates? = null

    private fun part(song: Song, k: Long): ShortArray {
        val tape = tape ?: Tape(context, song.uri, endless = true).also { tape = it }
        val rates = rates ?: Rates(tape.rate, rate).also { rates = it }
        return rates.turn(k * PART, PART.toInt(), tape::cut)
    }

    /** The rest of clip [i], from a little before the next one begins. */
    private fun tail(i: Int): ShortArray {
        val clip = clips[i]
        if (clip.loudness <= 0) return ShortArray(0)
        val tape = try { Tape(context, clip.piece.uri) } catch (e: Exception) { if (patient) throw e else return ShortArray(0) }
        return tape.use {
            /** Where in the file something is that is heard [at] in the reel. */
            fun source(at: Long) = ((clip.piece.start - SLACK.seconds + (at - starts[i]).toDouble() / rate * clip.pace - tape.begins) * tape.rate).roundToLong()
            val from = starts[i + 1] - SLIDE
            var sound = tape.cut(source(from), source(ending(i)))
            if (clip.pace != 1.0) sound = pace(sound, tape.rate, clip.pace)
            Rates(tape.rate, rate).turn(0, (ending(i) - from).toInt()) { a, b -> ShortArray(((b - a) * 2).toInt()) { sound.getOrElse((a * 2 + it).toInt()) { 0 } } }
                .also { for (k in it.indices) it[k] = (it[k] * clip.loudness.toFloat()).toSound() }
        }
    }

    private fun pace(sound: ShortArray, rate: Int, pace: Double): ShortArray {
        val steps = SonicAudioProcessor()
        steps.setSpeed(pace.toFloat())
        steps.configure(AudioProcessor.AudioFormat(rate, 2, C.ENCODING_PCM_16BIT))
        steps.flush(AudioProcessor.StreamMetadata.DEFAULT)
        steps.queueInput(ByteBuffer.allocateDirect(sound.size * 2).order(ByteOrder.nativeOrder()).apply { asShortBuffer().put(sound) })
        steps.queueEndOfStream()
        var out = ShortArray(0)
        while (!steps.isEnded) out += steps.output.asShortBuffer().let { ShortArray(it.remaining()).also(it::get) }
        return out
    }

    private companion object {
        const val PART = 24_000L        // samples of music that are read at once
        const val AHEAD = 3
        const val SLIDE = 384L          // 8 ms
    }
}
