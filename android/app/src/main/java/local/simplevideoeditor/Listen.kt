package local.simplevideoeditor

import android.content.Context
import android.media.AudioFormat
import android.media.MediaCodec
import android.media.MediaExtractor
import android.media.MediaFormat
import android.net.Uri
import java.io.File
import java.nio.ByteBuffer
import java.nio.ByteOrder
import kotlin.math.ceil
import kotlin.math.max
import kotlin.math.min
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.coroutineScope
import kotlinx.coroutines.isActive
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext

/** Listens to a whole video, much faster than playing it, to learn how loud each quarter of a second is. */
object Listen {
    /** Null when the video has no sound. What was heard is kept, so each video is only listened to once. */
    suspend fun levels(context: Context, uri: Uri, size: Long, progress: (Float) -> Unit = {}): FloatArray? = withContext(Dispatchers.Default) {
        known(context, uri, size)?.let { return@withContext it.takeIf(FloatArray::isNotEmpty) }
        val found = hear(context, uri, progress)
        runCatching {
            val file = file(context, uri, size)
            file.parentFile?.mkdirs()
            val bytes = ByteBuffer.allocate(4 + (found?.size ?: 0) * 4).putInt(found?.size ?: 0)
            found?.forEach(bytes::putFloat)
            file.writeBytes(bytes.array())
        }
        found
    }

    /** What was heard last time, empty for a video without sound, or null if nobody has listened yet. */
    fun known(context: Context, uri: Uri, size: Long): FloatArray? = runCatching {
        val bytes = ByteBuffer.wrap(file(context, uri, size).readBytes())
        val count = bytes.getInt()
        check(bytes.remaining() == count * 4)       // otherwise the phone was switched off while writing it
        FloatArray(count) { bytes.getFloat() }
    }.getOrNull()

    private fun file(context: Context, uri: Uri, size: Long) = File(context.cacheDir, "levels/${"$uri $size".hashCode().toUInt()}-$size")

    private suspend fun hear(context: Context, uri: Uri, progress: (Float) -> Unit): FloatArray? {
        val length = open(context, uri).let { (x, format) ->
            x.release()
            format?.getLong(MediaFormat.KEY_DURATION, 0)?.seconds ?: return null
        }
        val steps = ceil(length / Loudness.STEP).toInt()
        if (steps == 0) return null
        val power = DoubleArray(steps)
        val count = IntArray(steps)
        // Several stretches at once: a two-hour match should take seconds.
        val parts = (length / 60).toInt().coerceIn(1, min(4, Runtime.getRuntime().availableProcessors()))
        val done = FloatArray(parts)
        coroutineScope {
            for (p in 0 until parts) launch {
                val from = steps * p / parts
                val to = steps * (p + 1) / parts
                stretch(context, uri, from, to, power, count) {
                    done[p] = it / parts
                    progress(done.sum())
                }
            }
        }
        return FloatArray(steps) { Loudness.level(if (count[it] > 0) power[it] / count[it] else 0.0) }
    }

    private fun open(context: Context, uri: Uri): Pair<MediaExtractor, MediaFormat?> {
        val x = MediaExtractor()
        try {
            x.setDataSource(context, uri, null)
            val i = (0 until x.trackCount).firstOrNull { x.getTrackFormat(it).getString(MediaFormat.KEY_MIME)?.startsWith("audio/") == true }
                ?: return x to null
            x.selectTrack(i)
            return x to x.getTrackFormat(i)
        } catch (e: Exception) {
            x.release()
            throw e
        }
    }

    /** Adds up the power of the sound in steps [from] until [to]. Stretches never share a step. */
    private fun CoroutineScope.stretch(context: Context, uri: Uri, from: Int, to: Int, power: DoubleArray, count: IntArray, progress: (Float) -> Unit) {
        val (x, format) = open(context, uri)
        var codec: MediaCodec? = null
        try {
            format ?: return
            codec = MediaCodec.createDecoderByType(format.getString(MediaFormat.KEY_MIME)!!)
            format.setInteger(MediaFormat.KEY_PCM_ENCODING, AudioFormat.ENCODING_PCM_16BIT)
            codec.configure(format, null, null, 0)
            codec.start()
            val start = (from * Loudness.STEP).micros
            val end = (to * Loudness.STEP).micros
            if (from > 0) x.seekTo(start, MediaExtractor.SEEK_TO_PREVIOUS_SYNC)
            var rate = format.getInteger(MediaFormat.KEY_SAMPLE_RATE)
            var channels = format.getInteger(MediaFormat.KEY_CHANNEL_COUNT)
            var samples = ShortArray(8192)
            val info = MediaCodec.BufferInfo()
            var fed = false
            var told = 0f
            while (isActive) {
                while (!fed) {
                    val i = codec.dequeueInputBuffer(0)
                    if (i < 0) break
                    val n = x.readSampleData(codec.getInputBuffer(i)!!, 0)
                    fed = n < 0 || x.sampleTime > end
                    if (fed) codec.queueInputBuffer(i, 0, 0, 0, MediaCodec.BUFFER_FLAG_END_OF_STREAM)
                    else { codec.queueInputBuffer(i, 0, n, x.sampleTime, 0); x.advance() }
                }
                val o = codec.dequeueOutputBuffer(info, 10_000)
                if (o == MediaCodec.INFO_OUTPUT_FORMAT_CHANGED) codec.outputFormat.let {
                    rate = it.getInteger(MediaFormat.KEY_SAMPLE_RATE)
                    channels = it.getInteger(MediaFormat.KEY_CHANNEL_COUNT)
                }
                if (o < 0) continue
                val n = info.size / 2
                if (n > 0) {
                    if (samples.size < n) samples = ShortArray(n)
                    codec.getOutputBuffer(o)!!.order(ByteOrder.nativeOrder()).asShortBuffer().get(samples, 0, n)
                    // Go step by step, so the inner loop does nothing but add.
                    var i = 0
                    while (i < n) {
                        val time = info.presentationTimeUs.seconds + (i / channels).toDouble() / rate
                        val step = (time / Loudness.STEP + 1e-9).toInt()
                        val left = ((step + 1) * Loudness.STEP - time) * rate
                        val stop = min(n, i + max(1, ceil(left).toInt()) * channels)
                        if (time >= 0 && step in from until to) {
                            var sum = 0L
                            for (k in i until stop) { val v = samples[k].toLong(); sum += v * v }
                            power[step] += sum / (32768.0 * 32768.0)
                            count[step] += stop - i
                        }
                        i = stop
                    }
                }
                codec.releaseOutputBuffer(o, false)
                val at = ((info.presentationTimeUs - start).toFloat() / max(1, end - start)).coerceIn(0f, 1f)
                if (at > told + 0.01f) { told = at; progress(at) }
                if (info.flags and MediaCodec.BUFFER_FLAG_END_OF_STREAM != 0) break
            }
        } finally {
            codec?.release()
            x.release()
        }
    }
}
