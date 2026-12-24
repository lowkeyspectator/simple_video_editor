package local.simplevideoeditor

import android.content.Context
import android.graphics.Bitmap
import android.graphics.BitmapFactory
import android.media.MediaMetadataRetriever
import android.net.Uri
import android.os.Build
import android.util.LruCache
import androidx.compose.ui.graphics.ImageBitmap
import androidx.compose.ui.graphics.asAndroidBitmap
import androidx.compose.ui.graphics.asImageBitmap
import java.io.File
import kotlin.math.min
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.delay
import kotlinx.coroutines.sync.Semaphore
import kotlinx.coroutines.sync.withPermit
import kotlinx.coroutines.withContext

/** Still pictures from videos: posters for the library, and frames along the trim strip. */
class Frames(private val context: Context, busy: () -> Boolean = { false }) {
    private data class Key(val uri: Uri, val ms: Long, val height: Int, val exact: Boolean)
    private class Reader(val uri: Uri, val retriever: MediaMetadataRetriever)

    private val memory = object : LruCache<Key, ImageBitmap>((Runtime.getRuntime().maxMemory() / 6 / 1024).toInt()) {
        override fun sizeOf(key: Key, value: ImageBitmap) = value.asAndroidBitmap().allocationByteCount / 1024 + 1
    }
    // Opening a video is slow, so a few stay open. Each can only do one thing at a time.
    private val idle = ArrayList<Reader>()
    private val gate = Semaphore(3)
    // The video chip is asked first, unless it is [busy].
    private val stills = Stills(context, busy, ::read)
    private val folder = File(context.cacheDir, "posters")

    fun known(uri: Uri, seconds: Double, height: Int, exact: Boolean = false): ImageBitmap? = memory[key(uri, seconds, height, exact)]

    private fun key(uri: Uri, seconds: Double, height: Int, exact: Boolean) = Key(uri, (seconds * 1000).toLong(), height, exact)

    /** The frame at [seconds], or with [exact] off the closest one that is quick to get. */
    suspend fun at(uri: Uri, seconds: Double, height: Int, exact: Boolean = false): ImageBitmap? {
        val key = key(uri, seconds, height, exact)
        memory[key]?.let { return it }
        return withContext(Dispatchers.IO) {
            suspend fun get() = gate.withPermit { memory[key] ?: read(uri, seconds, height, exact)?.let { keep(key, it) } }
            // While it is busy playing, a phone may have none to give. A moment later it does.
            stills.at(uri, seconds, height, exact)?.let { keep(key, it) } ?: get() ?: run { delay(500); get() }
        }
    }

    private fun keep(key: Key, picture: Bitmap) = picture.asImageBitmap().also { it.prepareToDraw(); memory.put(key, it) }

    /** A picture that stands for the whole video. Kept on disk, so the library is there at once next time. */
    suspend fun poster(uri: Uri, size: Long, duration: Double, height: Int): ImageBitmap? {
        val key = Key(uri, -1, height, false)
        memory[key]?.let { return it }
        return withContext(Dispatchers.IO) {
            val file = File(folder, "${mark(uri, size)}$height.webp")
            suspend fun get(seconds: Double) = stills.at(uri, seconds, height, false) ?: gate.withPermit { read(uri, seconds, height, false) }
            val made = BitmapFactory.decodeFile(file.path) ?: run {
                // Videos often begin in the dark. Take a later frame if this one is nearly black.
                val first = get(min(duration * 0.15, 20.0))
                (if (first == null || dark(first)) get(duration * 0.45) ?: first else first)?.also { b ->
                    runCatching {
                        folder.mkdirs()
                        val side = File(folder, ".${file.name}")
                        @Suppress("DEPRECATION")
                        val kind = if (Build.VERSION.SDK_INT >= 30) Bitmap.CompressFormat.WEBP_LOSSY else Bitmap.CompressFormat.WEBP
                        side.outputStream().use { b.compress(kind, 85, it) }
                        side.renameTo(file)
                    }
                }
            }
            made?.let { keep(key, it) }
        }
    }

    fun knownPoster(uri: Uri, height: Int): ImageBitmap? = memory[Key(uri, -1, height, false)]

    /** The largest poster there is of a video that can't be read any more. */
    suspend fun oldPoster(uri: Uri, size: Long): ImageBitmap? = withContext(Dispatchers.IO) {
        folder.listFiles { f -> f.name.startsWith(mark(uri, size)) }?.maxByOrNull { it.length() }?.let { BitmapFactory.decodeFile(it.path)?.asImageBitmap() }
    }

    private fun mark(uri: Uri, size: Long) = "${"$uri $size".hashCode().toUInt()}-$size-"

    private fun dark(b: Bitmap): Boolean {
        var sum = 0L
        for (i in 0 until 64) {
            val c = b.getPixel(b.width * (i % 8 * 2 + 1) / 16, b.height * (i / 8 * 2 + 1) / 16)
            sum += (c shr 16 and 0xff) + (c shr 8 and 0xff) + (c and 0xff)
        }
        return sum / 192 < 14
    }

    /** Android 10 sometimes gives a picture before it is filled in, above all while a video plays. It comes out as one flat green, and is better left out. */
    internal fun read(uri: Uri, seconds: Double, height: Int, exact: Boolean): Bitmap? {
        if (Build.VERSION.SDK_INT > 29) return ask(uri, seconds, height, exact)
        for (wait in listOf(0L, 5, 20, 60, 150, 300)) {
            if (wait > 0) Thread.sleep(wait)
            ask(uri, seconds, height, exact).let { if (it == null || !blank(it)) return it }
        }
        return null
    }

    private fun ask(uri: Uri, seconds: Double, height: Int, exact: Boolean): Bitmap? {
        var reader = synchronized(idle) { idle.indexOfLast { it.uri == uri }.takeIf { it >= 0 }?.let(idle::removeAt) }
        return try {
            if (reader == null) {
                val r = MediaMetadataRetriever()
                reader = Reader(uri, r)
                r.setDataSource(context, uri)
            }
            val option = if (exact) MediaMetadataRetriever.OPTION_CLOSEST else MediaMetadataRetriever.OPTION_CLOSEST_SYNC
            // Wide enough for any shape: the frame is made to fit without being stretched.
            reader.retriever.getScaledFrameAtTime(seconds.micros, option, height * 3, height).also {
                val done = reader
                reader = null
                val old = synchronized(idle) { idle += done; if (idle.size > 4) idle.removeAt(0) else null }
                old?.retriever?.release()
            }
        } catch (_: Exception) {
            null
        } finally {
            runCatching { reader?.retriever?.release() }
        }
    }

    /** Lets go of open files, for when the app is left or a video is deleted. */
    fun rest() {
        stills.rest()
        synchronized(idle) { idle.toList().also { idle.clear() } }.forEach { runCatching { it.retriever.release() } }
    }
}

/** Whether a picture is one flat green, or black. */
internal fun blank(b: Bitmap): Boolean {
    val first = b.getPixel(0, 0)
    if (first and 0xff00ff != 0) return false
    return (0 until 64).all { b.getPixel(b.width * (it % 8 * 2 + 1) / 16, b.height * (it / 8 * 2 + 1) / 16) == first }
}
