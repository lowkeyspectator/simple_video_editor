package local.simplevideoeditor

import android.content.Context
import android.media.MediaCodecList
import android.media.MediaFormat
import android.media.MediaMetadataRetriever
import android.net.Uri
import android.provider.DocumentsContract
import android.provider.MediaStore
import android.provider.OpenableColumns
import androidx.annotation.OptIn
import androidx.core.net.toFile
import androidx.core.net.toUri
import androidx.media3.common.C
import androidx.media3.common.ColorInfo
import androidx.media3.common.Format
import androidx.media3.common.MimeTypes
import androidx.media3.common.util.MediaFormatUtil
import androidx.media3.common.util.UnstableApi
import androidx.media3.inspector.MediaExtractorCompat
import java.io.Closeable
import java.io.File
import java.io.IOException
import java.time.LocalDateTime
import java.time.ZoneOffset
import java.time.format.DateTimeFormatter
import kotlin.math.roundToLong

/** The person sees [message], so it says what happened in plain words. */
class Trouble(message: String, cause: Throwable? = null) : IOException(message, cause)

/** Seconds to the microseconds media files count in. */
val Double.micros get() = (this * C.MICROS_PER_SECOND).roundToLong()
val Long.seconds get() = this / C.MICROS_PER_SECOND.toDouble()

/** Frame times are rounded in files, so cuts are made this far before the frame they are meant for. */
const val SLACK = 500L

/** The picture and sound of one file, read packet by packet. */
@OptIn(UnstableApi::class)
class Source(context: Context, val uri: Uri) : Closeable {
    val extractor = MediaExtractorCompat(context)
    val video: Int
    val audio: Int
    val picture: Format
    val sound: Format?
    val duration: Double
    /** Sound in the file runs this far behind the picture, because encoders need a run-up. */
    val soundDelay: Long
    val soundEnd: Long

    init {
        try {
            extractor.setDataSource(uri, 0)
            val formats = (0 until extractor.trackCount).map { extractor.getTrackFormat(it) }
            fun first(prefix: String) = formats.indexOfFirst { it.getString(MediaFormat.KEY_MIME)?.startsWith(prefix) == true }
            video = first("video/")
            audio = first("audio/")
            if (video < 0) throw Trouble(context.getString(R.string.no_video))
            picture = MediaFormatUtil.createFormatFromMediaFormat(formats[video])
            sound = formats.getOrNull(audio)?.let(MediaFormatUtil::createFormatFromMediaFormat)
            duration = formats[video].getLong(MediaFormat.KEY_DURATION, 0).seconds
            soundEnd = formats.getOrNull(audio)?.getLong(MediaFormat.KEY_DURATION, Long.MAX_VALUE) ?: 0
            val warmUp = formats.getOrNull(audio)?.getInteger(MediaFormat.KEY_ENCODER_DELAY, 0) ?: 0
            soundDelay = if (warmUp > 0 && sound!!.sampleRate > 0) warmUp * C.MICROS_PER_SECOND / sound.sampleRate else 0
            extractor.selectTrack(video)
            if (audio >= 0) extractor.selectTrack(audio)
        } catch (e: Exception) {
            extractor.release()
            throw e
        }
    }

    override fun close() = extractor.release()
}

/** What a video is, looked up once when it is added. */
data class Facts(
    val duration: Double,
    val width: Int, val height: Int,    // as shown, after any rotation
    val fps: Double,
    val hdr: Boolean,
    val hasSound: Boolean,
    val bitrate: Double,                // of the whole file
) {
    val tall get() = height > width
    val shape get() = if (height > 0) width.toFloat() / height else 16 / 9f
}

@OptIn(UnstableApi::class)
object Media {
    fun facts(context: Context, uri: Uri): Facts = Source(context, uri).use { s ->
        val p = s.picture
        val playable = MediaCodecList(MediaCodecList.REGULAR_CODECS)
            .findDecoderForFormat(MediaFormat.createVideoFormat(baseType(p), p.width, p.height)) != null
        if (!playable || p.width <= 0) throw Trouble(context.getString(R.string.no_video))
        val turned = p.rotationDegrees % 180 != 0
        val stretch = if (p.pixelWidthHeightRatio > 0) p.pixelWidthHeightRatio else 1f
        val w = (p.width * stretch).roundToLong().toInt()
        val fps = p.frameRate.toDouble().takeIf { it > 0 } ?: measure(s)
        Facts(s.duration, if (turned) p.height else w, if (turned) w else p.height, fps,
            ColorInfo.isTransferHdr(p.colorInfo), s.sound != null,
            if (s.duration > 0) (size(context, uri) ?: 0) * 8 / s.duration else 0.0)
    }

    /** Dolby Vision from phones holds an ordinary HEVC picture. */
    private fun baseType(f: Format) = f.sampleMimeType.takeIf { it != MimeTypes.VIDEO_DOLBY_VISION } ?: MimeTypes.VIDEO_H265

    /** For files that don't say how many frames a second they have. */
    private fun measure(s: Source): Double {
        val times = ArrayList<Long>()
        while (times.size < 40 && s.extractor.sampleTrackIndex >= 0) {
            if (s.extractor.sampleTrackIndex == s.video) times += s.extractor.sampleTime
            if (!s.extractor.advance()) break
        }
        times.sort()
        val span = times.lastOrNull()?.minus(times.first()) ?: 0
        return if (span > 0) (times.size - 1) / span.seconds else 30.0
    }

    /** Null when the file can't be read any more. */
    fun size(context: Context, uri: Uri): Long? = try {
        if (uri.scheme == "file" || uri.scheme == null) File(uri.path!!).takeIf { it.isFile }?.length()
        else context.contentResolver.query(uri, arrayOf(OpenableColumns.SIZE), null, null, null)?.use {
            if (it.moveToFirst() && !it.isNull(0)) it.getLong(0) else null
        } ?: context.contentResolver.openAssetFileDescriptor(uri, "r")?.use { it.length.takeIf { n -> n >= 0 } }
    } catch (_: Exception) { null }

    /** When it was filmed, or else when the file was made, in milliseconds since 1970. */
    fun recorded(context: Context, uri: Uri): Long? {
        fun ask(column: String) = runCatching {
            context.contentResolver.query(uri, arrayOf(column), null, null, null)?.use { if (it.moveToFirst() && !it.isNull(0)) it.getLong(0) else null }
        }.getOrNull()?.takeIf { it > 0 }
        ask(MediaStore.MediaColumns.DATE_TAKEN)?.let { return it }
        val inside = runCatching {
            val r = MediaMetadataRetriever()
            try {
                r.setDataSource(context, uri)
                r.extractMetadata(MediaMetadataRetriever.METADATA_KEY_DATE)?.take(15)
                    ?.let { LocalDateTime.parse(it, DateTimeFormatter.ofPattern("yyyyMMdd'T'HHmmss")) }
                    ?.takeIf { it.year > 1995 }?.toInstant(ZoneOffset.UTC)?.toEpochMilli()
            } finally { r.release() }
        }.getOrNull()
        return inside ?: ask(DocumentsContract.Document.COLUMN_LAST_MODIFIED)
    }

    fun name(context: Context, uri: Uri): String = try {
        if (uri.scheme == "file") uri.toFile().name
        else context.contentResolver.query(uri, arrayOf(OpenableColumns.DISPLAY_NAME), null, null, null)?.use {
            if (it.moveToFirst()) it.getString(0) else null
        }
    } catch (_: Exception) { null } ?: uri.lastPathSegment ?: "Video"
}

/** Where a clip's footage can be read from. */
data class Footage(val uri: Uri, val offset: Double, val safe: Boolean)   // source time = file time + offset

/** The original file if it is still there and unchanged, otherwise the app's own copy. */
fun locate(context: Context, shots: List<Shot>, copies: File): Map<String, Footage> {
    val sizes = HashMap<String, Long?>()
    return shots.mapNotNull { s ->
        val copy = s.copy?.takeIf { it.covers(s) }?.let { File(copies, it.file) }?.takeIf { it.isFile }
        val here = sizes.getOrPut(s.path) { Media.size(context, s.path.toUri()) } == s.sourceSize
        when {
            here -> s.id to Footage(s.path.toUri(), 0.0, copy != null)
            copy != null -> s.id to Footage(copy.toUri(), s.copy.offset, true)
            else -> null
        }
    }.toMap()
}
