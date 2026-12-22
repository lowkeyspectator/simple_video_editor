package local.simplevideoeditor

import java.net.URI
import java.text.Normalizer
import kotlin.math.abs
import kotlin.math.min

/** A video that isn't where it was, as far as its clips and the library still know it. */
data class Lost(
    val path: String,
    val size: Long,
    val duration: Double,
    val title: String,
    // Not always known.
    val name: String? = null,
    val picture: Pair<Int, Int>? = null,
    val recorded: Long? = null,
)

/** The rules for pointing clips at a video that was moved or renamed, or that has another address on this device. The same as on Apple's systems. */
object Relink {
    /** How a video compares with the lost one: the same, maybe the same for one of three reasons, or surely another one. */
    enum class Fit { SAME, ROUGHLY, OTHER_FILE, OTHER_PICTURE, OTHER_LENGTH, TOO_SHORT }

    /** [starts] is where the clips begin that need the video. */
    fun fit(found: Video, lost: Lost, starts: List<Double> = emptyList()): Fit {
        val apart = abs(found.duration - lost.duration)
        return when {
            apart > 1 -> Fit.OTHER_LENGTH
            starts.any { it > found.duration - 0.1 } -> Fit.TOO_SHORT
            found.size == lost.size && lost.size > 0 -> Fit.SAME
            apart > 0.1 -> Fit.ROUGHLY
            lost.picture == null -> Fit.OTHER_FILE
            lost.picture != found.picture -> Fit.OTHER_PICTURE
            else -> Fit.SAME
        }
    }

    /** Whether nobody has to be asked: the same number of bytes, the same length and the same name. */
    fun certain(found: Video, lost: Lost): Boolean {
        if (lost.size <= 0 || found.size != lost.size || fit(found, lost) != Fit.SAME) return false
        if (lost.name != null && !bare(lost.name) && !bare(found.name)) return alike(lost.name, found.name)
        // Without names to go by, everything else has to agree. Some cameras write files of always the same size and length.
        return lost.recorded != null && found.recorded != null && abs(lost.recorded - found.recorded) < 2000 &&
            abs(found.duration - lost.duration) <= 0.1 && (lost.picture == null || lost.picture == found.picture)
    }

    /**
     * The clips cut from the lost video now come from the found one. Those that were [missing] get a new identity: a safe copy
     * belongs to a clip, and one made from a video chosen by mistake must never be used again after undo. Those that still have
     * a copy of their own are fine as they are, but if it is the very same file, they belong to it again too.
     */
    fun apply(found: Video, lost: Lost, missing: Set<String>, shots: List<Shot>): List<Shot> = shots.map { s ->
        when {
            s.path != lost.path || s.sourceSize != lost.size || found.uri == s.path && found.size == s.sourceSize -> s
            s.id in missing -> s.copy(id = newId(), path = found.uri, sourceSize = found.size, sourceDuration = found.duration,
                end = min(s.end, found.duration), copy = null)
            found.size == lost.size -> s.copy(path = found.uri)
            else -> s
        }
    }

    /** The library with the found video in the place of the lost one, and only once. With [front], it goes where new videos go. */
    fun shelve(found: Video, lost: Lost, shelf: List<Video>, front: Boolean): List<Video> {
        val old = shelf.firstOrNull { it.uri == lost.path && it.size == lost.size }
        val here = shelf.firstOrNull { it.uri == found.uri }
        val place = old ?: here
        val named = if (!bare(found.name) || old == null && here != null) found else found.copy(name = lost.name ?: found.name,
            title = lost.title, clipLabel = if (old != null) old.clipLabel else lost.name?.let { VideoName(it).clipLabel })
        return listOf(named.copy(added = if (front || place == null) found.added else place.added,
            watched = if (found.watched > 0) found.watched else place?.watched ?: 0.0)) + shelf.filter { it !== old && it !== here }
    }

    /** What the file at an address is called, also in lists that come from a Mac or a PC. Android's pickers give addresses that don't tell. */
    fun name(path: String): String? {
        val plain = if (path.startsWith("file:")) runCatching { URI(path).path }.getOrNull() ?: path else path
        if ("://" in plain) return null
        return plain.substringAfterLast('/').let { if (plain.startsWith("/")) it else it.substringAfterLast('\\') }.ifEmpty { null }
    }

    /** The photo picker hands out numbers instead of names, and other ones on every device. */
    private fun bare(name: String) = name.substringBeforeLast('.').let { it.isNotEmpty() && it.all(Char::isDigit) }

    /** Macs write an é as two characters, others as one. */
    private fun alike(a: String, b: String) = Normalizer.normalize(a, Normalizer.Form.NFC).equals(Normalizer.normalize(b, Normalizer.Form.NFC), ignoreCase = true)
}

/** As shown, so upright for a phone video. */
val Video.picture get() = (width to height).takeIf { width > 0 }
