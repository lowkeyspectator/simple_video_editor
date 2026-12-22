package local.simplevideoeditor

import java.time.LocalDateTime
import java.time.ZoneId
import java.time.ZoneOffset
import java.time.format.DateTimeFormatter
import java.time.format.FormatStyle
import java.util.Locale
import java.util.UUID
import kotlin.math.floor
import kotlin.math.max
import kotlin.math.roundToLong
import kotlinx.serialization.Serializable

/** One piece of the highlights reel: a range of a video, in seconds. Saved the same way by every version of the app. */
@Serializable
data class Shot(
    val id: String = newId(),
    val path: String,
    val title: String,
    val start: Double,
    val end: Double,
    val sourceDuration: Double,
    val sourceSize: Long,
    val copy: SafeCopy? = null,
    // Optional, so lists saved by earlier versions still open.
    val speed: Double? = null,      // 0.5 is half speed
    val volume: Double? = null,     // 0 is silent, 1 is as recorded
) {
    /** How much footage the clip uses. */
    val length get() = max(0.0, end - start)
    /** How long the clip lasts in the reel. */
    val duration get() = length / pace
    val pace get() = max(0.1, speed ?: 1.0)
    val loudness get() = (volume ?: 1.0).coerceIn(0.0, 1.0)
    val adjusted get() = pace != 1.0 || loudness != 1.0
}

/** A private copy of the footage, so the reel survives the original being deleted. */
@Serializable
data class SafeCopy(
    val file: String,
    val offset: Double,     // where the copy begins, in source time
    val duration: Double,
) {
    fun covers(s: Shot) = offset <= s.start + 0.03 && offset + duration >= s.end - 0.06
}

@Serializable
data class Project(val shots: List<Shot> = emptyList())

fun newId() = UUID.randomUUID().toString().uppercase(Locale.ROOT)

fun clock(seconds: Double, tenths: Boolean = false): String {
    if (!seconds.isFinite()) return "–"
    val v = max(0.0, seconds)
    val t = if (tenths) floor(v * 10 + 1e-6).toLong() else v.roundToLong() * 10
    val s = t / 10
    val base = if (s >= 3600) String.format(Locale.ROOT, "%d:%02d:%02d", s / 3600, s / 60 % 60, s % 60)
        else String.format(Locale.ROOT, "%d:%02d", s / 60, s % 60)
    return if (tenths) "$base.${t % 10}" else base
}

/** Reads names such as "Video name [youtubeID] 1080p [clip 39m37s-1h7m0s].mp4" and the ones cameras give. */
class VideoName(file: String, recorded: LocalDateTime? = null, locale: Locale = Locale.getDefault()) {
    val title: String
    val videoId: String?
    val clipStart: Double?
    val clipLabel: String?

    init {
        var name = file.substringBeforeLast('.', file).replace("⧸", "/")
        val clip = CLIP.find(name)
        clipStart = clip?.let { seconds(it.groupValues[1]) }
        clipLabel = clip?.let { "${clock(seconds(it.groupValues[1]))} – ${clock(seconds(it.groupValues[2]))}" }
        if (clip != null) name = name.removeRange(clip.range)
        val id = ID.find(name)
        videoId = id?.groupValues?.get(1)
        if (id != null) name = name.removeRange(id.range)
        name = name.replace(QUALITY, "").trim()

        val taken = CAMERA.find(name)?.destructured?.let { (camera, date, time) ->
            val t = runCatching { LocalDateTime.parse(date + time, DateTimeFormatter.ofPattern("yyyyMMddHHmmss")) }.getOrNull()
            // Pixel phones put Greenwich time in the name.
            if (camera == "PXL") t?.atOffset(ZoneOffset.UTC)?.atZoneSameInstant(ZoneId.systemDefault())?.toLocalDateTime() else t
        }
        // The photo picker hands out bare numbers instead of names.
        val moment = taken ?: recorded.takeIf { name.isEmpty() || name.all(Char::isDigit) }
        title = moment?.format(DateTimeFormatter.ofLocalizedDateTime(FormatStyle.MEDIUM, FormatStyle.SHORT).withLocale(locale))
            ?: name.ifEmpty { file }
    }

    private companion object {
        val CLIP = Regex("""\s*\[clip ([0-9hms]+)-([0-9hms]+)]""")
        val ID = Regex("""\s*\[([A-Za-z0-9_\-]{11})]""")
        val QUALITY = Regex("""\s+\d{3,4}p\d*\s*$""")
        val CAMERA = Regex("""^(VID|PXL|MOV|IMG|MVIMG)?[_-]?(20\d{6})[_-](\d{6})\d{0,3}(?:[._~-].*)?$""")

        fun seconds(s: String): Double {
            var total = 0.0
            for (m in Regex("""(\d+)([hms])""").findAll(s)) {
                total += m.groupValues[1].toDouble() * when (m.groupValues[2]) { "h" -> 3600; "m" -> 60; else -> 1 }
            }
            return total
        }
    }
}
