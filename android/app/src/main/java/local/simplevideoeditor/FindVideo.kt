package local.simplevideoeditor

import android.app.Application
import android.content.Context
import android.net.Uri
import android.text.format.DateUtils
import android.text.format.Formatter
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.PickVisualMediaRequest
import androidx.activity.result.contract.ActivityResultContracts
import androidx.annotation.StringRes
import androidx.compose.animation.AnimatedContent
import androidx.compose.animation.AnimatedVisibility
import androidx.compose.animation.SizeTransform
import androidx.compose.animation.core.animateFloatAsState
import androidx.compose.animation.core.tween
import androidx.compose.animation.expandVertically
import androidx.compose.animation.fadeIn
import androidx.compose.animation.fadeOut
import androidx.compose.animation.togetherWith
import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.BoxWithConstraints
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.ColumnScope
import androidx.compose.foundation.layout.FlowRow
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.defaultMinSize
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.widthIn
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.AlertDialogDefaults
import androidx.compose.material3.BasicAlertDialog
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.ExperimentalMaterial3ExpressiveApi
import androidx.compose.material3.Icon
import androidx.compose.material3.LoadingIndicator
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.ImageBitmap
import androidx.compose.ui.graphics.vector.ImageVector
import androidx.compose.ui.keepScreenOn
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.platform.LocalWindowInfo
import androidx.compose.ui.res.pluralStringResource
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.LiveRegionMode
import androidx.compose.ui.semantics.heading
import androidx.compose.ui.semantics.liveRegion
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.window.DialogProperties
import androidx.core.net.toUri
import androidx.lifecycle.SavedStateHandle
import java.io.File
import java.time.Instant
import java.time.LocalDateTime
import java.time.ZoneId
import kotlin.math.abs
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext

/** There are clips whose footage can't be found. */
class Missing(context: Context, val shots: List<Shot>) :
    Trouble(context.getString(R.string.missing_footage, shots.map { it.title }.distinct().joinToString(", ")))

/** A video the person is looking for, and how far that is. */
data class Search(
    val lost: Lost,
    /** How many clips have no footage without it. */
    val clips: Int,
    /** Its entry in the library, if that is where the search began. */
    val video: Video?,
    val step: Step = Step.Where,
) {
    sealed interface Step {
        /** The person says where it is now. */
        data object Where : Step
        /** The chosen video is looked at. If it was only lent to the app, it is copied too. */
        data object Wait : Step
        /** It may be the right one. */
        data class Ask(val uri: Uri, val why: String) : Step
        /** It isn't, or it can't be played. */
        data class No(@StringRes val title: Int, val why: String) : Step
    }
}

/** Finds videos that were moved or renamed: by asking the person, or by itself when there is no doubt. What counts as the same video is in [Relink]. */
class Finder(
    private val app: Application, private val scope: CoroutineScope, private val editor: Editor, private val copies: File, private val saved: SavedStateHandle,
) {
    var search by mutableStateOf<Search?>(null)
        private set
    /** How much of the chosen video is in the app already, while it is being copied. It stays at 0 if nobody knows how large it is. */
    var copied by mutableStateOf<Float?>(null)
        private set
    private var job: Job? = null
    /** What was found before. If it is missing again, the person took it back, so it isn't done again without them. */
    private val done = HashSet<String>()

    // With the person's help

    fun seek(clip: Shot) = seek(clip.path, clip.sourceSize)
    fun seek(video: Video) = seek(video.uri, video.size, video)

    private fun seek(path: String, size: Long, video: Video? = null) {
        stop()
        saved["lost"] = path
        saved["lost size"] = size
        job = scope.launch {
            editor.settled()
            val lost = lost(path, size) ?: return@launch stop()
            search = Search(lost, missing(lost).size, video)
        }
    }

    /** Android may close the app while its picker is on top, and give the answer to a new one. */
    fun resume() { saved.get<String>("lost")?.let { seek(it, saved["lost size"] ?: 0) } }

    fun again() { search = search?.copy(step = Search.Step.Where) }

    fun stop() {
        job?.cancel()
        search = null
        copied = null
        saved.remove<String>("lost")
    }

    /** Uses the chosen video if it is clearly the right one. Otherwise asks, or explains why it can't be used. */
    fun check(uri: Uri) = doing { now ->
        val found = withContext(Dispatchers.IO) { look(uri) }
        val lost = if (now.lost.picture != null) now.lost else now.lost.copy(picture = withContext(Dispatchers.IO) { picture(now.lost) })
        val missing = missing(lost)
        val fit = Relink.fit(found, lost, editor.shots.filter { it.id in missing }.map { it.start })
        if (fit == Relink.Fit.SAME) return@doing use(uri, now)
        val why = why(fit, found, lost, missing.isNotEmpty())
        search = now.copy(step = if (fit < Relink.Fit.OTHER_LENGTH) Search.Step.Ask(uri, why) else Search.Step.No(R.string.find_different, why))
    }

    /** The person said yes to a video that may not be the same. */
    fun useAnyway(uri: Uri) = doing { use(uri, it) }

    private fun doing(work: suspend (Search) -> Unit) {
        val before = job
        job = scope.launch {
            before?.join()      // it may still be finding out what was being looked for
            val now = search ?: return@launch
            search = now.copy(step = Search.Step.Wait)
            try { work(now) } catch (e: CancellationException) { throw e } catch (e: Exception) {
                search = now.copy(step = Search.Step.No(R.string.find_unusable, (e as? Trouble)?.message ?: app.getString(R.string.no_video)))
            }
            copied = null
        }
    }

    private suspend fun use(uri: Uri, now: Search) {
        val v = editor.adopt(uri) { copied = it }
        val missing = missing(now.lost)     // asked again: the list may have changed while it was copied
        val undo = mend(listOf(now.lost to v), missing, front = false)
        search = null
        saved.remove<String>("lost")
        // Under its old address, it only had to be allowed again.
        val back = if (v.uri == now.lost.path && v.size == now.lost.size) now.clips else missing.size
        if (back == 0) editor.say(app.getString(R.string.find_found)) else said(back, undo.takeIf { missing.isNotEmpty() })
    }

    // By itself

    /** A video that was added again brings its clips back. [where] is where the footage of every clip is now. */
    suspend fun sweep(where: Map<String, Footage>) {
        val here = editor.videos.filter { it.uri !in editor.gone }
        // Clips may still have a copy of their own, and yet their video is lost.
        val lost = (editor.shots.filter { where[it.id]?.uri?.toString() != it.path }.map { it.path to it.sourceSize } +
            editor.videos.filter { it.uri in editor.gone }.map { it.uri to it.size }).toSet().mapNotNull { (path, size) -> lost(path, size) }
        fun missing(l: Lost) = editor.shots.filter { it.path == l.path && it.sourceSize == l.size && it.id !in where }.map { it.id }
        val found = lost.mapNotNull { l ->
            val v = here.firstOrNull { it.uri != l.path && Relink.certain(it, l) } ?: return@mapNotNull null
            (l to v).takeIf { missing(l).isEmpty() || mark(l, v) !in done }
        }
        if (found.isEmpty()) return
        // Another version may have taken its place since it was added.
        val sure = withContext(Dispatchers.IO) { found.filter { (_, v) -> Media.size(app, v.uri.toUri()) == v.size } }
        if (sure.isEmpty()) return
        val back = sure.flatMap { (l, _) -> missing(l) }.toSet()
        val undo = mend(sure, back, front = true)
        if (back.isNotEmpty()) said(back.size, undo)
    }

    // Both

    /** Gives everything that came from the lost videos to the found ones, and returns what takes that back. [missing] are the clips that had nothing left. */
    private fun mend(found: List<Pair<Lost, Video>>, missing: Set<String>, front: Boolean): Action {
        val before = editor.videos
        var shots = editor.shots
        var videos = before
        for ((lost, v) in found) {
            shots = Relink.apply(v, lost, missing, shots)
            videos = Relink.shelve(v, lost, videos, front)
            done += mark(lost, v)
        }
        editor.mend(shots, videos, step = missing.isNotEmpty())
        val touched = found.flatMap { (lost, v) -> listOf(lost.path, v.uri) }.toSet()
        return Action(R.string.undo) {
            editor.undo()
            // The library may have changed since, but these are as they were.
            editor.shelve(before.filter { it.uri in touched } + editor.videos.filter { it.uri !in touched })
        }
    }

    private fun said(clips: Int, undo: Action?) =
        editor.say(app.resources.getQuantityString(R.plurals.find_footage, clips, clips), *listOfNotNull(undo).toTypedArray(), seconds = 4.0)

    private fun mark(lost: Lost, found: Video) = "${lost.path} ${lost.size} ${found.uri}"

    /** What the clips and the library still know about it. */
    private fun lost(path: String, size: Long): Lost? {
        val v = editor.videos.firstOrNull { it.uri == path && it.size == size }
        val s = editor.shots.firstOrNull { it.path == path && it.sourceSize == size }
        return Lost(path, size, v?.duration ?: s?.sourceDuration ?: return null, v?.title ?: s?.title ?: "", v?.name ?: Relink.name(path), v?.picture, v?.recorded)
    }

    /** The clips that have no footage without it. */
    private suspend fun missing(lost: Lost): Set<String> {
        val clips = editor.shots.filter { it.path == lost.path && it.sourceSize == lost.size }
        return clips.map { it.id }.toSet() - withContext(Dispatchers.IO) { locate(app, clips, copies) }.keys
    }

    /** The list doesn't say how large the picture was, but any clip's own copy of the same video does. */
    private fun picture(lost: Lost): Pair<Int, Int>? = editor.shots.filter { it.path == lost.path && it.sourceSize == lost.size }.firstNotNullOfOrNull { s ->
        s.copy?.let { runCatching { Media.facts(app, File(copies, it.file).toUri()) }.getOrNull() }?.let { it.width to it.height }
    }

    /** The chosen video, as the library would show it. */
    private fun look(uri: Uri): Video {
        val f = Media.facts(app, uri)
        val name = Media.name(app, uri)
        val day = Media.recorded(app, uri)?.let { LocalDateTime.ofInstant(Instant.ofEpochMilli(it), ZoneId.systemDefault()) }
        return Video(uri.toString(), name, VideoName(name, day).title, size = Media.size(app, uri) ?: 0, added = 0, duration = f.duration, width = f.width, height = f.height)
    }

    private fun why(fit: Relink.Fit, found: Video, lost: Lost, clips: Boolean): String {
        fun text(@StringRes id: Int, vararg args: Any) = app.getString(id, *args)
        fun size(p: Pair<Int, Int>?) = text(R.string.find_picture, p?.first ?: 0, p?.second ?: 0)
        fun also(@StringRes id: Int) = if (clips) " " + text(id) else ""
        return when (fit) {
            Relink.Fit.OTHER_LENGTH -> {
                val close = abs(found.duration - lost.duration) < 10
                text(R.string.find_other_length, found.title, clock(found.duration, close), clock(lost.duration, close)) + also(R.string.find_other_length_clips)
            }
            Relink.Fit.TOO_SHORT -> text(R.string.find_too_short, found.title)
            Relink.Fit.ROUGHLY -> text(R.string.find_roughly, found.title) + also(R.string.find_roughly_clips)
            Relink.Fit.OTHER_PICTURE -> text(R.string.find_other_picture, found.title, size(found.picture), size(lost.picture))
            Relink.Fit.OTHER_FILE, Relink.Fit.SAME -> text(R.string.find_other_file, found.title)
        }
    }
}

/** Asks where a lost video is now, and says what came of it. */
@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun FindVideo(editor: Editor) {
    val finder = editor.finder
    // Always there, because an answer may come before anything else is.
    val photos = rememberLauncherForActivityResult(ActivityResultContracts.PickVisualMedia()) { it?.let(finder::check) }
    val files = rememberLauncherForActivityResult(ActivityResultContracts.OpenDocument()) { it?.let(finder::check) }
    val search = finder.search ?: return

    // Mostly it takes no time to look at a video, and then there is no need to mention it.
    val waiting = search.step == Search.Step.Wait
    var slow by remember { mutableStateOf(false) }
    LaunchedEffect(waiting) { slow = false; if (waiting) { delay(350); slow = true } }
    val last = remember { arrayOf<Search.Step>(Search.Step.Where) }
    if (!waiting || slow) last[0] = search.step

    val low = with(LocalDensity.current) { LocalWindowInfo.current.containerSize.height.toDp() } < 480.dp
    // Copying may take a while, and one careless tap shouldn't end it.
    BasicAlertDialog(finder::stop, Modifier.padding(24.dp, 16.dp).widthIn(max = if (low) 560.dp else 400.dp),
        DialogProperties(dismissOnClickOutside = !waiting, usePlatformDefaultWidth = false)) {
        Surface(shape = AlertDialogDefaults.shape, color = MaterialTheme.colorScheme.surfaceContainerLow) {
            AnimatedContent(last[0], transitionSpec = { fadeIn(tween(220, 60)) togetherWith fadeOut(tween(90)) using SizeTransform(clip = false) },
                contentAlignment = Alignment.Center, label = "step") { step ->
                Column(Modifier.fillMaxWidth().verticalScroll(rememberScrollState()).padding(24.dp)) {
                    when (step) {
                        Search.Step.Where -> Where(editor, search,
                            { runCatching { photos.launch(PickVisualMediaRequest(ActivityResultContracts.PickVisualMedia.VideoOnly)) } },
                            { runCatching { files.launch(arrayOf("video/*")) } })
                        Search.Step.Wait -> Waiting(finder.copied, finder::stop)
                        is Search.Step.Ask -> Question(Icons.Info, stringResource(R.string.find_right), step.why, stringResource(R.string.find_use), finder::stop) { finder.useAnyway(step.uri) }
                        is Search.Step.No -> Question(Icons.Alert, stringResource(step.title), step.why, stringResource(R.string.find_another), finder::stop, finder::again)
                    }
                }
            }
        }
    }
}

@Composable
private fun Title(text: String, modifier: Modifier = Modifier) =
    Text(text, modifier.fillMaxWidth().semantics { heading() }, AlertDialogDefaults.titleContentColor, textAlign = TextAlign.Center, style = MaterialTheme.typography.headlineSmall)

@Composable
private fun Where(editor: Editor, search: Search, photos: () -> Unit, files: () -> Unit) {
    val context = LocalContext.current
    val lost = search.lost
    val quiet = AlertDialogDefaults.textContentColor
    Title(stringResource(R.string.find_where))
    Row(Modifier.padding(vertical = 18.dp), Arrangement.spacedBy(14.dp), Alignment.CenterVertically) {
        // A picture is the quickest way to know a video among others.
        var image by remember(lost) { mutableStateOf<ImageBitmap?>(null) }
        LaunchedEffect(lost) { image = editor.frames.oldPoster(lost.path.toUri(), lost.size) }
        Box(Modifier.size(100.dp, 60.dp).clip(MaterialTheme.shapes.small).background(MaterialTheme.colorScheme.surfaceContainerHighest), Alignment.Center) {
            if (image == null) Icon(Icons.Videos, null, Modifier.size(26.dp), quiet) else Picture(image, Modifier.fillMaxSize())
        }
        Column {
            Text(lost.title, color = AlertDialogDefaults.titleContentColor, style = MaterialTheme.typography.titleMedium, maxLines = 2, overflow = TextOverflow.Ellipsis)
            val day = lost.recorded?.let { DateUtils.formatDateTime(context, it, DateUtils.FORMAT_SHOW_DATE or DateUtils.FORMAT_ABBREV_MONTH) }
            Text(listOfNotNull(clock(lost.duration), Formatter.formatShortFileSize(context, lost.size), day).joinToString(" · "), color = quiet, style = MaterialTheme.typography.bodyMedium.digits)
        }
    }
    val clips = when {
        search.clips > 0 -> pluralStringResource(R.plurals.find_needed, search.clips, search.clips)
        (editor.used[lost.path] ?: 0) > 0 -> stringResource(R.string.find_unneeded)
        else -> null
    }
    Text(listOfNotNull(stringResource(R.string.find_lost), clips).joinToString(" "), color = quiet, style = MaterialTheme.typography.bodyMedium)
    BoxWithConstraints(Modifier.padding(top = 18.dp, bottom = 10.dp)) {
        val places = listOf(Triple(R.string.videos_from_photos, Icons.Photos, photos), Triple(R.string.videos_from_files, Icons.Files, files))
        if (maxWidth > 380.dp) Row(horizontalArrangement = Arrangement.spacedBy(10.dp)) {
            for ((name, icon, go) in places) QuietButton(stringResource(name), go, Modifier.weight(1f), icon)
        } else Column(verticalArrangement = Arrangement.spacedBy(8.dp)) {
            for ((name, icon, go) in places) QuietButton(stringResource(name), go, Modifier.fillMaxWidth(), icon)
        }
    }
    FlowRow(Modifier.fillMaxWidth(), Arrangement.End) {
        if (search.video != null) TextButton({ editor.finder.stop(); editor.forget(search.video) }) { Text(stringResource(R.string.video_forget)) }
        TextButton(editor.finder::stop) { Text(stringResource(R.string.cancel)) }
    }
}

@OptIn(ExperimentalMaterial3ExpressiveApi::class)
@Composable
private fun Waiting(copied: Float?, stop: () -> Unit) {
    // A copy stops once the app is out of sight. Most are over before there is any need to say so.
    val copying = copied != null
    var long by remember { mutableStateOf(false) }
    LaunchedEffect(copying) { long = false; if (copying) { delay(1500); long = true } }
    val awake = if (copying && long) Modifier.keepScreenOn() else Modifier
    Column(Modifier.fillMaxWidth().padding(top = 16.dp).then(awake), Arrangement.spacedBy(16.dp), Alignment.CenterHorizontally) {
        val far by animateFloatAsState(copied ?: 0f, label = "copied")
        if (copied == null || copied == 0f) LoadingIndicator(Modifier.size(56.dp), Tint.yellow)
        else CircularProgressIndicator({ far }, Modifier.size(56.dp), Tint.yellow, 5.dp, MaterialTheme.colorScheme.surfaceContainerHighest)
        Column(horizontalAlignment = Alignment.CenterHorizontally) {
            Text(stringResource(if (copied == null) R.string.find_checking else R.string.find_copying), Modifier.semantics { liveRegion = LiveRegionMode.Polite },
                AlertDialogDefaults.textContentColor, textAlign = TextAlign.Center, style = MaterialTheme.typography.bodyLarge)
            // A screen reader only hears what appears in a region that was there before, and it isn't there without a size.
            Column(Modifier.defaultMinSize(1.dp, 1.dp).semantics { liveRegion = LiveRegionMode.Polite }) {
                AnimatedVisibility(copying && long, enter = fadeIn(tween(500)) + expandVertically()) {
                    Text(stringResource(R.string.find_stay), Modifier.padding(top = 4.dp), AlertDialogDefaults.textContentColor, textAlign = TextAlign.Center,
                        style = MaterialTheme.typography.bodyMedium)
                }
            }
        }
        TextButton(stop, Modifier.align(Alignment.End)) { Text(stringResource(R.string.cancel)) }
    }
}

@Composable
private fun ColumnScope.Question(icon: ImageVector, title: String, text: String, yes: String, no: () -> Unit, go: () -> Unit) {
    Icon(icon, null, Modifier.align(Alignment.CenterHorizontally), AlertDialogDefaults.iconContentColor)
    Title(title, Modifier.padding(vertical = 16.dp))
    Text(text, Modifier.semantics { liveRegion = LiveRegionMode.Polite }, AlertDialogDefaults.textContentColor, style = MaterialTheme.typography.bodyLarge)
    FlowRow(Modifier.fillMaxWidth().padding(top = 20.dp), Arrangement.End) {
        TextButton(no) { Text(stringResource(R.string.cancel)) }
        TextButton(go) { Text(yes) }
    }
}
