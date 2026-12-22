package local.simplevideoeditor

import android.content.Context
import android.media.AudioFormat
import android.media.MediaCodec
import android.media.MediaExtractor
import android.media.MediaFormat
import android.net.Uri
import android.os.Process
import android.util.LruCache
import androidx.compose.animation.core.Animatable
import androidx.compose.animation.core.tween
import androidx.compose.runtime.Stable
import androidx.compose.runtime.mutableStateMapOf
import androidx.compose.runtime.snapshotFlow
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.geometry.Size
import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.drawscope.DrawScope
import androidx.compose.ui.graphics.nativeCanvas
import androidx.compose.ui.graphics.toArgb
import androidx.compose.ui.unit.dp
import java.io.FileInputStream
import java.io.IOException
import java.nio.ByteBuffer
import java.nio.ByteOrder
import java.util.concurrent.LinkedBlockingQueue
import java.util.concurrent.ThreadPoolExecutor
import java.util.concurrent.TimeUnit
import kotlin.math.abs
import kotlin.math.ceil
import kotlin.math.max
import kotlin.math.min
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.asCoroutineDispatcher
import kotlinx.coroutines.channels.Channel
import kotlinx.coroutines.channels.ProducerScope
import kotlinx.coroutines.coroutineScope
import kotlinx.coroutines.delay
import kotlinx.coroutines.ensureActive
import kotlinx.coroutines.flow.Flow
import kotlinx.coroutines.flow.buffer
import kotlinx.coroutines.flow.channelFlow
import kotlinx.coroutines.flow.collectLatest
import kotlinx.coroutines.flow.flowOn
import kotlinx.coroutines.job
import kotlinx.coroutines.launch

/**
 * Listens to stretches of a video to draw their sound, only to what is asked for. That is kept in one fine resolution, so zooming
 * never has to listen again, and never written down. [Listen] is for whole videos, and much coarser.
 */
class Waves(private val context: Context, limit: Int = 256) {
    private data class Key(val file: String, val block: Int)
    private class Source(val uri: Uri, val file: String, val reader: MediaExtractor, val track: Int, val format: MediaFormat?, val stretches: List<Stretch>, val zero: Long)

    private val memory = LruCache<Key, Levels>(limit)       // by default for 40 minutes, in 2 MB
    val kept get() = memory.size()
    private var source: Source? = null      // finding one's way in a long file takes a while, so the last one stays open

    // One thing at a time and with the least priority, so that nothing on screen ever waits for this.
    private val thread = ThreadPoolExecutor(1, 1, 5, TimeUnit.SECONDS, LinkedBlockingQueue()) { work ->
        Thread({ Process.setThreadPriority(Process.THREAD_PRIORITY_BACKGROUND); work.run() }, "waves")
    }.apply { allowCoreThreadTimeOut(true) }
    private val there = thread.asCoroutineDispatcher()

    /** Hands over each of these [blocks] as soon as it is known. For videos without sound, nothing comes. */
    fun levels(uri: Uri, blocks: IntRange): Flow<Pair<Int, Levels>> = channelFlow {
        try {
            val source = open(uri)
            if (source.format == null) return@channelFlow
            val missing = blocks.filter { n -> memory[Key(source.file, n)]?.also { trySend(n to it) } == null }
            // What lies side by side is read in one go.
            var i = 0
            while (i < missing.size) {
                var j = i
                while (j + 1 < missing.size && missing[j + 1] == missing[j] + 1) j++
                listen(source, missing[i]..missing[j])
                i = j + 1
            }
        } catch (e: CancellationException) {
            throw e
        } catch (_: Exception) {
            close()     // a sound that can't be read is no reason to disturb anyone
        }
    }.buffer(Channel.UNLIMITED).flowOn(there)

    /** Lets go of the open file, once what is being listened to is done or given up. */
    fun rest() = thread.execute(::close)

    private fun close() { source?.reader?.release(); source = null }

    private fun open(uri: Uri): Source {
        source?.let { if (it.uri == uri) return it }
        close()
        context.contentResolver.openAssetFileDescriptor(uri, "r")!!.use { file ->
            val x = MediaExtractor()
            try {
                x.setDataSource(file)
                val i = (0 until x.trackCount).firstOrNull { x.getTrackFormat(it).getString(MediaFormat.KEY_MIME)?.startsWith("audio/") == true }
                val format = i?.let(x::getTrackFormat)
                var stretches = emptyList<Stretch>()
                var zero = 0L
                if (format != null) {
                    x.selectTrack(i)
                    val edits = runCatching {
                        Edits.read(FileInputStream(file.fileDescriptor).channel, format.getInteger(MediaFormat.KEY_TRACK_ID, 0), file.startOffset, file.startOffset + file.length)
                    }.getOrNull()
                    // On its own clock, a recording begins at zero. Newer versions of Android move all of it to where the first part is heard.
                    if (edits?.split == false) zero = x.sampleTime
                    val runUp = format.getInteger(MediaFormat.KEY_ENCODER_DELAY, 0) * 1_000_000L / max(1, format.getInteger(MediaFormat.KEY_SAMPLE_RATE, 0))
                    stretches = edits?.stretches?.ifEmpty { null } ?: listOf(Stretch(0, runUp))
                }
                return Source(uri, "$uri ${file.length}", x, i ?: -1, format, stretches, zero).also { source = it }
            } catch (e: Throwable) {
                x.release()
                throw e
            }
        }
    }

    private fun ProducerScope<Pair<Int, Levels>>.listen(source: Source, blocks: IntRange) {
        val first = blocks.first.toLong() * Levels.COUNT
        val peaks = IntArray(blocks.count() * Levels.COUNT)
        var next = blocks.first
        fun finish(until: Int) {
            while (next < until) {
                val levels = Levels(peaks, (next - blocks.first) * Levels.COUNT)
                memory.put(Key(source.file, next), levels)
                trySend(next to levels)
                next++
            }
        }
        for (s in source.stretches.sortedBy { it.at }) {
            val from = max(first * Levels.STEP, s.at)
            val to = min((first + peaks.size) * Levels.STEP, s.at + s.length)
            if (from < to) decode(source, from - s.at + s.from, to - s.at + s.from) { samples, frames, channels, rate, moment ->
                // Every packet is put where its own time says, so a gap in the sound doesn't move what comes after it.
                val begin = moment - s.from + s.at
                var i = 0
                while (i < frames) {
                    val time = begin + i * 1_000_000L / rate
                    val slot = Math.floorDiv(time, Levels.STEP)
                    val end = min(frames, i + max(1, ceil(((slot + 1) * Levels.STEP - time) * rate / 1e6).toInt()))
                    if (time in from until to) {
                        val at = (slot - first).toInt()
                        var most = peaks[at]
                        for (k in i * channels until end * channels) most = max(most, abs(samples[k].toInt()))
                        peaks[at] = most
                    }
                    i = end
                }
                finish(min(blocks.last.toLong(), (begin + frames * 1_000_000L / rate) / (Levels.STEP * Levels.COUNT)).toInt())
            }
        }
        finish(blocks.last + 1)
    }

    /** Decodes what lies between two moments of the recording's own clock. [heard] is told the samples, how many times how many there are, and when. */
    private fun CoroutineScope.decode(source: Source, from: Long, to: Long, heard: (ShortArray, Int, Int, Int, Long) -> Unit) {
        val x = source.reader
        val format = MediaFormat(source.format!!)
        // Where the sound begins is already known. A decoder that leaves out the run-up as well would move everything.
        format.setInteger(MediaFormat.KEY_ENCODER_DELAY, 0)
        format.setInteger(MediaFormat.KEY_ENCODER_PADDING, 0)
        format.setInteger(MediaFormat.KEY_PCM_ENCODING, AudioFormat.ENCODING_PCM_16BIT)
        val codec = MediaCodec.createDecoderByType(format.getString(MediaFormat.KEY_MIME)!!)
        try {
            codec.configure(format, null, null, 0)
            codec.start()
            // Decoders need a moment to get going.
            val early = source.zero + max(0, from - WARM_UP)
            x.seekTo(max(0, early), MediaExtractor.SEEK_TO_PREVIOUS_SYNC)
            // The reader never jumps to what a file leaves out at first, but gives it to those who start from the beginning.
            if (x.sampleTrackIndex >= 0 && x.sampleTime > early) { x.unselectTrack(source.track); x.selectTrack(source.track) }
            // Not every file can be entered anywhere, and what comes before is of no use.
            while (x.sampleTrackIndex >= 0 && x.sampleTime < early) { ensureActive(); x.advance() }
            var rate = format.getInteger(MediaFormat.KEY_SAMPLE_RATE)
            var channels = format.getInteger(MediaFormat.KEY_CHANNEL_COUNT)
            var kind = AudioFormat.ENCODING_PCM_16BIT
            var samples = ShortArray(8192)
            val info = MediaCodec.BufferInfo()
            var fed = false
            var idle = 0
            while (true) {
                ensureActive()
                while (!fed) {
                    val i = codec.dequeueInputBuffer(0)
                    if (i < 0) break
                    val n = x.readSampleData(codec.getInputBuffer(i)!!, 0)
                    fed = n < 0 || x.sampleTime >= source.zero + to
                    if (fed) codec.queueInputBuffer(i, 0, 0, 0, MediaCodec.BUFFER_FLAG_END_OF_STREAM)
                    else { codec.queueInputBuffer(i, 0, n, x.sampleTime - source.zero, 0); x.advance() }
                }
                val o = codec.dequeueOutputBuffer(info, 10_000)
                if (o == MediaCodec.INFO_OUTPUT_FORMAT_CHANGED) codec.outputFormat.let {
                    rate = it.getInteger(MediaFormat.KEY_SAMPLE_RATE)
                    channels = it.getInteger(MediaFormat.KEY_CHANNEL_COUNT)
                    kind = it.getInteger(MediaFormat.KEY_PCM_ENCODING, AudioFormat.ENCODING_PCM_16BIT)
                }
                if (o == MediaCodec.INFO_TRY_AGAIN_LATER && ++idle > 300) throw IOException("The decoder stopped")
                if (o < 0) continue
                idle = 0
                val wide = when (kind) { AudioFormat.ENCODING_PCM_8BIT -> 1; AudioFormat.ENCODING_PCM_24BIT_PACKED -> 3; AudioFormat.ENCODING_PCM_FLOAT, AudioFormat.ENCODING_PCM_32BIT -> 4; else -> 2 }
                val n = info.size / wide
                if (n > 0) {
                    if (samples.size < n) samples = ShortArray(n)
                    codec.getOutputBuffer(o)!!.order(ByteOrder.nativeOrder()).into(samples, n, kind, wide)
                    heard(samples, n / channels, channels, rate, info.presentationTimeUs)
                }
                codec.releaseOutputBuffer(o, false)
                if (info.flags and MediaCodec.BUFFER_FLAG_END_OF_STREAM != 0) break
            }
        } finally {
            codec.release()
        }
    }

    /** Some decoders give more than the 16 bits they were asked for. The upper ones are enough here. */
    private fun ByteBuffer.into(samples: ShortArray, n: Int, kind: Int, wide: Int) {
        val at = position()
        when (kind) {
            AudioFormat.ENCODING_PCM_FLOAT -> for (i in 0 until n) samples[i] = (getFloat(at + 4 * i).coerceIn(-1f, 1f) * 32767).toInt().toShort()
            AudioFormat.ENCODING_PCM_8BIT -> for (i in 0 until n) samples[i] = ((get(at + i).toInt() and 0xff) - 128 shl 8).toShort()
            AudioFormat.ENCODING_PCM_16BIT -> asShortBuffer().get(samples, 0, n)
            else -> for (i in 0 until n) samples[i] = getShort(at + wide * i + wide - 2)
        }
    }

    private companion object { const val WARM_UP = 150_000L }
}

/** The sound of what the trim strip shows, and of a bit around it. */
@Stable
class Waveform(private val waves: Waves, private val uri: Uri) {
    private class Part(val levels: Levels) { val shown = Animatable(0f) }

    private val parts = mutableStateMapOf<Int, Part>()
    private val shown = Animatable(0f)
    private val fine = Animatable(0f)       // the grain of the bars, and in between while they part or join
    private val paint = android.graphics.Paint().apply {
        isAntiAlias = true
        style = android.graphics.Paint.Style.STROKE
        strokeCap = android.graphics.Paint.Cap.ROUND
        color = Color.White.toArgb()
    }
    private var lines = FloatArray(0)
    private var ground: Brush? = null       // dark behind the bars, so they can be read over snow as well as at night
    private var floor = 0f

    /** Listens to what is needed for as long as this runs. The strip shows [view], or is on its way there, of a video of [length]. */
    suspend fun follow(length: Double, view: () -> Span, grain: () -> Int) = coroutineScope {
        val rising = this
        coroutineContext.job.invokeOnCompletion { waves.rest() }
        fun appear() { if (shown.targetValue < 1) rising.launch { shown.animateTo(1f, tween(300)) } }
        launch {
            snapshotFlow(grain).collectLatest { if (shown.value == 0f) fine.snapTo(it.toFloat()) else fine.animateTo(it.toFloat(), tween(220)) }
        }
        var first = true
        snapshotFlow {
            val part = view()
            // More than that is what the position bar is for.
            if (part.length > LONGEST) null else {
                val more = min(60.0, part.length / 2)
                Levels.blocks(part) to Levels.blocks(Span(max(0.0, part.start - more), min(length, part.end + more)))
            }
        }.collectLatest { wanted ->
            if (wanted == null) { shown.animateTo(0f, tween(200)); parts.clear(); return@collectLatest }
            val (visible, wide) = wanted
            parts.keys.filter { it !in wide }.forEach(parts::remove)
            if (parts.isNotEmpty()) appear()
            if (wide.all { it in parts }) return@collectLatest
            // The player and the frames come first. Later, only where a movement rests is worth listening to.
            delay(if (first) 200 else 60)
            first = false
            for (range in listOf(visible, wide)) waves.levels(uri, range).collect { (n, levels) ->
                if (n in parts) return@collect
                val part = Part(levels)
                parts[n] = part
                rising.launch { part.shown.animateTo(1f, tween(280)) }
                appear()
            }
        }
    }

    /** Draws the sound of [view] between [left] and [right], at the lower end of the frames. */
    fun DrawScope.draw(view: Span, left: Float, right: Float, bottom: Float, framed: Float) {
        val visible = shown.value * framed
        if (visible <= 0 || right <= left || view.length <= 0) return
        val tall = TALL.toPx()
        val high = tall * 1.45f
        val dark = ground.takeIf { floor == bottom } ?: Brush.verticalGradient(0f to Color.Transparent, 0.45f to Color.Black.copy(alpha = 0.42f),
            1f to Color.Black.copy(alpha = 0.62f), startY = bottom - high, endY = bottom).also { ground = it; floor = bottom }
        drawRect(dark, Offset(left - 1, bottom - high), Size(right - left + 2, high), alpha = visible)
        val wide = (right - left) / (view.length * Levels.RATE)     // the width of one level
        val best = Levels.grain(wide, LEAST.toPx())
        val f = fine.value.coerceIn(best - 1f, best + 1f).coerceIn(0f, Levels.GRAINS.toFloat())
        val grain = f.toInt()
        val apart = 1 - (f - grain)
        val space = (wide * (1 shl grain)).toFloat()
        val thick = space * 0.56f * (2 - apart)
        val room = 4 * (((right - left) / space).toInt() + 6)
        if (lines.size < room) lines = FloatArray(room)
        paint.strokeWidth = thick
        val middle = bottom - LINE.toPx() - tall / 2
        for (n in Levels.blocks(Span(max(0.0, view.start), view.end))) {
            val part = parts[n] ?: continue
            val begin = left + ((n * Levels.LENGTH - view.start) * Levels.RATE * wide).toFloat()
            val count = part.levels.bars(grain, apart, begin, space, left, right, middle, (tall - thick) * part.shown.value, lines)
            paint.alpha = (242 * visible * part.shown.value).toInt()
            drawContext.canvas.nativeCanvas.drawLines(lines, 0, count, paint)
        }
    }

    companion object {
        private val TALL = 20.dp
        private val LINE = 4.dp         // leaves the line of what is already in the highlights in sight
        val LEAST = 2.6.dp              // between two bars
        const val LONGEST = 15 * 60.0
    }
}
