package local.simplevideoeditor

import android.media.MediaCodecList
import android.util.Log
import androidx.annotation.MainThread
import androidx.annotation.OptIn
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue
import androidx.media3.common.util.UnstableApi
import androidx.media3.transformer.ExportException
import java.util.Locale
import java.util.concurrent.ConcurrentSkipListSet
import kotlin.coroutines.cancellation.CancellationException
import kotlin.math.max
import kotlin.math.min

/** Who does a part of the work: a chip made for it, the phone's processor, or nobody, because there is nothing to do. */
enum class Worker { CHIP, PROCESSOR, NOBODY }

/** What the export that is under way has the phone's chips do. Each is null until it is known for sure. */
object Hardware {
    /** Drawing each picture: its size, its shape, and how one clip crosses into the next. */
    var graphics by mutableStateOf<Worker?>(null)
        internal set
    /** Encoding the pictures. */
    var video by mutableStateOf<Worker?>(null)
        internal set

    /**
     * Before the screen shows that an export runs. The first call is also what makes these two states. If another thread did
     * that while a screen is being composed, reading them there would crash the app.
     */
    @MainThread internal fun clear() { graphics = null; video = null }
}

/**
 * Who does what in one export. [Hardware] shows it while it runs. Afterwards one line in the log has it too, so that one
 * look at a real phone tells whether its chips do the work.
 */
@OptIn(UnstableApi::class)
internal class Crew(private val width: Int, private val height: Int) {
    private var size = "${width}x$height"
    private val began = System.nanoTime()
    // The library works on several threads.
    private val drawers = ConcurrentSkipListSet<String>()
    private val decoders = ConcurrentSkipListSet<String>()
    private val encoders = ConcurrentSkipListSet<String>()
    private var note = ""

    /** Pictures are being drawn. [by] is what OpenGL calls the one who does it. */
    fun draws(by: String) { drawers += by; Hardware.graphics = drawer(by) }
    /** This one reads the footage. Those that read its sound don't matter. */
    fun decodes(by: String) { if (codec(by)?.supportedTypes.orEmpty().any { it.startsWith("video/") }) decoders += by }
    fun encodes(by: String) { encoders += by; Hardware.video = worker(by) }

    /** Clips are joined as they are. These make the few pictures next to a cut that can't be copied, which is next to nothing. */
    fun joins(makers: List<Maker>) {
        for (m in makers) { decoders += m.decoder; encoders += m.encoder }
        Hardware.graphics = Worker.NOBODY
        Hardware.video = Worker.NOBODY
    }

    /** The library makes a smaller picture without a word when an encoder can't do the size. Upright ones lie on their side while they are encoded. */
    fun made(long: Int, short: Int) {
        val real = if (height > width) "${short}x$long" else "${long}x$short"
        if (real != size) size = "$real instead of $size"
    }

    /** It didn't work out, and everything begins once more. */
    fun again(why: Throwable) { drawers.clear(); decoders.clear(); encoders.clear(); note = ", second try after ${name(why)}" }

    /** Does all the work, and then says how it went. */
    inline fun <T> log(work: () -> T): T = try { work().also { say(null) } } catch (e: Throwable) { say(e); throw e }

    /** Only what the phone did: nothing about anybody's videos belongs in a log. */
    fun say(why: Throwable?) {
        fun Set<String>.by(who: (String) -> Worker) = joinToString(" and ") { "$it (${who(it).name.lowercase()})" }.ifEmpty { "none" }
        val end = when (why) { null -> "done in"; is CancellationException -> "cancelled after"; else -> "failed with ${name(why)} after" }
        Log.i("Export", "$size $end ${"%.1f".format(Locale.ROOT, (System.nanoTime() - began) / 1e9)} s, " +
            "graphics ${drawers.by(::drawer)}, decoder ${decoders.by(::worker)}, encoder ${encoders.by(::worker)}$note")
    }

    private fun name(e: Throwable) = if (e is ExportException) e.errorCodeName else e.javaClass.simpleName
}

private fun codec(name: String) = MediaCodecList(MediaCodecList.REGULAR_CODECS).codecInfos.firstOrNull { it.name == name }
/** Android knows of each codec whether it is a chip. */
private fun worker(name: String) = if (codec(name)?.isHardwareAccelerated == true) Worker.CHIP else Worker.PROCESSOR

/** Where there is no graphics chip, a program does the same. */
internal fun drawer(name: String) = if (PROGRAMS.any { name.contains(it, ignoreCase = true) }) Worker.PROCESSOR else Worker.CHIP
private val PROGRAMS = listOf("SwiftShader", "llvmpipe", "softpipe", "swrast", "software", "PixelFlinger")

/** One of the phone's video encoders. [fits] says whether it can make pictures of this size, the longer side first. */
internal class Coder(val name: String, val hevc: Boolean, val chip: Boolean, val fits: (long: Int, short: Int) -> Boolean)

/**
 * The encoder for videos of this size, or null when none counts. Where a chip makes a kind of video, only the chip counts.
 * The processor is slow with HEVC and gets hot, so that doesn't count either where a chip can make H.264 instead.
 */
internal fun List<Coder>.best(width: Int, height: Int, hevc: Boolean): Coder? {
    fun of(kind: Boolean) = filter { it.hevc == kind }.let { all -> all.filter { it.chip }.ifEmpty { all } }
        .firstOrNull { it.fits(max(width, height), min(width, height)) }
    return of(hevc)?.takeUnless { hevc && !it.chip && of(false)?.chip == true }
}

/** Which decoder to try with which encoder: the chips first, wherever they are in the phone's list, then its first ones, then Android's own. */
internal fun <T : Any> pairs(decoders: List<T>, encoders: List<T>, chip: (T) -> Boolean, plain: (T) -> Boolean): List<Pair<T, T>> {
    val own = decoders.firstOrNull(plain)
    val fast = listOfNotNull(decoders.firstOrNull(chip), decoders.firstOrNull(), own)
    return (listOfNotNull(encoders.firstOrNull(chip), encoders.firstOrNull()).flatMap { e -> fast.map { it to e } } +
        listOfNotNull(encoders.firstOrNull(plain)?.let { e -> own?.to(e) })).distinct()
}
