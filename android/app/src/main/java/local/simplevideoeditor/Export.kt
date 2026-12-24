package local.simplevideoeditor

import android.content.ContentValues
import android.content.Context
import android.media.MediaMetadataRetriever
import android.net.Uri
import android.os.Environment
import android.os.StatFs
import android.provider.MediaStore
import androidx.annotation.OptIn
import androidx.media3.common.util.UnstableApi
import java.io.File
import java.time.LocalDate
import java.time.LocalDateTime
import java.time.format.DateTimeFormatter
import java.util.Locale
import kotlin.coroutines.cancellation.CancellationException
import kotlin.math.abs
import kotlin.math.max
import kotlin.math.min
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.NonCancellable
import kotlinx.coroutines.currentCoroutineContext
import kotlinx.coroutines.ensureActive
import kotlinx.coroutines.withContext
import kotlinx.serialization.Serializable

/** What the export sheet needs to know about the reel. */
class Options(
    val plan: Plan,
    /** Null when a clip's own speed or volume rules out an untouched copy. */
    val check: Splice.Check?,
    /** Titles of the clips with their own speed or volume. */
    val adjusted: List<String>,
    val clips: Int,
    /** What an untouched copy couldn't hold. */
    val extras: Finish.Extras? = null,
) {
    val original get() = check != null && check.problem == null && extras == null
    /** How much sooner than chosen a clip begins in an untouched copy, where this phone can't make the frames it lacks. */
    val early get() = check?.early?.maxOrNull() ?: 0.0
    /** Untouched is best, unless clips would then begin noticeably early. */
    val first get() = Choice(lines = if (original && early <= 0.5) 0 else plan.closest)

    fun bytes(c: Choice) = if (c.original) check?.bytes ?: 0 else plan.bytes(plan.recipe(c))
}

/** An export that was cut short, such as by an empty battery, leaves an unfinished video that nobody can see. */
fun sweep(context: Context) {
    val videos = MediaStore.setIncludePending(MediaStore.Video.Media.getContentUri(MediaStore.VOLUME_EXTERNAL_PRIMARY))
    val unfinished = "${MediaStore.Video.Media.IS_PENDING} = 1 AND ${MediaStore.Video.Media.OWNER_PACKAGE_NAME} = ?"
    runCatching { context.contentResolver.delete(videos, unfinished, arrayOf(context.packageName)) }
}

/** [early] is how much sooner than chosen a clip begins. */
@Serializable
class Finished(@Serializable(Address::class) val uri: Uri, val name: String, val bytes: Long, val seconds: Double, val early: Double = 0.0)

/** Makes the finished video: joined untouched or re-encoded, and checked before it appears in the gallery. */
@OptIn(UnstableApi::class)
class Exporter(private val context: Context, private val copies: File) {
    private class Ready(val shot: Shot, val piece: Piece, val facts: Facts)

    private fun ready(shots: List<Shot>): List<Ready> {
        val found = locate(context, shots, copies)
        val missing = shots.filter { it.id !in found }
        if (missing.isNotEmpty()) throw Missing(context, missing)
        val facts = HashMap<Uri, Facts>()
        return shots.map { s ->
            val f = found.getValue(s.id)
            Ready(s, Piece(f.uri, max(0.0, s.start - f.offset), s.end - f.offset, s.title), facts.getOrPut(f.uri) { Media.facts(context, f.uri) })
        }
    }

    suspend fun options(shots: List<Shot>, finish: Finish = Finish()): Options = withContext(Dispatchers.IO) {
        val clips = ready(shots)
        finish.music?.let { Song.find(context, it, copies) }
        val adjusted = shots.filter { it.adjusted }.map { it.title }
        val job = currentCoroutineContext()
        Options(
            plan = plan(clips, finish),
            check = if (adjusted.isEmpty()) Splice(context) { job.ensureActive() }.use { it.check(clips.map(Ready::piece)) } else null,
            adjusted = adjusted, clips = shots.size, extras = finish.extras(shots.size),
        )
    }

    private fun plan(clips: List<Ready>, finish: Finish) = Plan(clips.map { Cut(it.facts, it.shot.duration, it.shot.pace) }, finish.fade, Render::canEncode)

    suspend fun export(shots: List<Shot>, choice: Choice, finish: Finish = Finish(), progress: (Float) -> Unit): Finished = withContext(Dispatchers.IO) {
        val clips = ready(shots)
        val song = finish.music?.let { Song.find(context, it, copies) }
        val job = currentCoroutineContext()
        val plan = plan(clips, finish)
        check(!choice.original || finish.extras(shots.size) == null) { "An untouched copy can't hold music or fades" }
        val recipe = if (choice.original) null else plan.recipe(choice)
        val resolver = context.contentResolver
        val videos = MediaStore.Video.Media.getContentUri(MediaStore.VOLUME_EXTERNAL_PRIMARY)
        sweep(context)
        val need = recipe?.let(plan::bytes) ?: clips.sumOf { (it.facts.bitrate / 8 * it.shot.length).toLong() }
        if (space() < need * 1.1 + SPARE) throw Trouble(context.getString(R.string.no_space))
        val uri = named(name(LocalDate.now().toString())) { name ->
            resolver.insert(videos, ContentValues().apply {
                put(MediaStore.Video.Media.DISPLAY_NAME, name)
                put(MediaStore.Video.Media.MIME_TYPE, "video/mp4")
                put(MediaStore.Video.Media.RELATIVE_PATH, "${Environment.DIRECTORY_MOVIES}/${context.getString(R.string.highlights)}")
                // Nobody else sees it until it is finished and checked.
                put(MediaStore.Video.Media.IS_PENDING, 1)
            })
        } ?: throw Trouble(context.getString(R.string.no_save))
        try {
            val file = resolver.openFileDescriptor(uri, "rw") ?: throw Trouble(context.getString(R.string.no_save))
            val seconds: Double
            val joins: List<Double>
            var early = 0.0
            file.use {
                if (recipe == null) {
                    val made = Splice(context) { job.ensureActive() }.use { s -> s.join(clips.map(Ready::piece), it.fileDescriptor) { p -> progress(p.toFloat() * 0.97f) } }
                    seconds = made.seconds
                    joins = made.starts
                    early = made.early
                } else {
                    Render.export(context, clips.map { c ->
                        val sound = if (c.facts.hasSound) Source(context, c.piece.uri).use { s -> s.sound } else null
                        Render.Clip(c.piece, c.shot.pace, c.shot.loudness, sound, c.facts.fps)
                    }, recipe, it.fileDescriptor, finish.fade, song) { p -> progress(p * 0.97f) }
                    seconds = plan.seconds
                    joins = plan.seams.starts
                }
            }
            job.ensureActive()
            val heard = song != null && song.loudness > 0 || clips.any { it.facts.hasSound && it.shot.loudness > 0 }
            if (!sound(uri, seconds, joins, heard)) throw Trouble(context.getString(R.string.check_failed))
            progress(1f)
            // From now on others see it. It keeps its name, if that is still free.
            named(null) { name ->
                resolver.update(uri, ContentValues().apply {
                    put(MediaStore.Video.Media.IS_PENDING, 0)
                    if (name != null) put(MediaStore.Video.Media.DISPLAY_NAME, name)
                }, null, null)
            }
            Finished(uri, Media.name(context, uri), Media.size(context, uri) ?: 0, seconds, early)
        } catch (e: Throwable) {
            val full = space() < SPARE
            withContext(NonCancellable) { runCatching { resolver.delete(uri, null, null) } }
            throw if (e is CancellationException || e is Trouble) e else Trouble(context.getString(if (full) R.string.no_space else R.string.export_failed), e)
        }
    }

    private fun name(day: String) = "${context.getString(R.string.file_name, day)}.mp4"

    /**
     * Android numbers videos of the same name, but only up to 31. After those of one day, the time makes it a new name.
     * Android 10 finds out when the video is begun, later ones when others are to see it. Android 10 also says no, with null,
     * when another app deleted a video of that name without telling it.
     */
    private fun <T : Any> named(name: String?, save: (String?) -> T?): T? = try { save(name) } catch (_: IllegalStateException) { null }
        ?: save(name(LocalDateTime.now().format(DateTimeFormatter.ofPattern("yyyy-MM-dd HH.mm.ss", Locale.ROOT))))

    private fun space() = StatFs(Environment.getExternalStorageDirectory().path).availableBytes

    /** Whether the finished video can be trusted: the right length, with sound, and playable at the last joins and the end. */
    private fun sound(uri: Uri, seconds: Double, joins: List<Double>, heard: Boolean): Boolean = try {
        Source(context, uri).use { s ->
            abs(s.duration - seconds) < max(0.25, seconds * 0.002) && (s.sound != null || !heard)
        } && MediaMetadataRetriever().let { r ->
            try {
                r.setDataSource(context, uri)
                (joins.takeLast(3) + max(0.0, seconds - 0.1)).all { t ->
                    r.getScaledFrameAtTime(min(t + 0.05, seconds).micros, MediaMetadataRetriever.OPTION_CLOSEST, 160, 160) != null
                }
            } finally { r.release() }
        }
    } catch (_: Exception) { false }

    private companion object {
        const val SPARE = 50_000_000L       // bytes to leave free on the phone
    }
}
