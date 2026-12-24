package local.simplevideoeditor

import android.app.Application
import android.content.Context
import android.content.Intent
import android.content.SharedPreferences
import android.net.Uri
import android.os.Looper
import android.view.accessibility.AccessibilityManager
import android.webkit.MimeTypeMap
import androidx.annotation.StringRes
import androidx.compose.runtime.derivedStateOf
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableDoubleStateOf
import androidx.compose.runtime.mutableFloatStateOf
import androidx.compose.runtime.mutableStateListOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue
import androidx.core.content.edit
import androidx.core.net.toFile
import androidx.core.net.toUri
import androidx.core.os.bundleOf
import androidx.lifecycle.AndroidViewModel
import androidx.lifecycle.SavedStateHandle
import androidx.lifecycle.viewModelScope
import androidx.media3.common.PlaybackException
import java.io.File
import java.io.InputStream
import java.io.OutputStream
import java.time.Instant
import java.time.LocalDateTime
import java.time.ZoneId
import java.util.concurrent.ConcurrentHashMap
import kotlin.math.abs
import kotlin.math.max
import kotlin.math.min
import kotlin.math.roundToInt
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.currentCoroutineContext
import kotlinx.coroutines.delay
import kotlinx.coroutines.ensureActive
import kotlinx.coroutines.launch
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock
import kotlinx.coroutines.withContext
import kotlinx.serialization.Serializable
import kotlinx.serialization.json.Json

/** What is on screen. */
@Serializable
sealed interface Screen {
    @Serializable data object Library : Screen
    @Serializable data class Watch(val uri: String) : Screen
    @Serializable data class Trim(val id: String) : Screen
    @Serializable data object Reel : Screen
}

class Action(@StringRes val label: Int, val run: () -> Unit)
/** Shown for a few seconds, without getting in the way. */
class Message(val text: String, val actions: List<Action> = emptyList())
/** While a video is copied into the app, [progress] stays at 0 if nobody knows how large it is. */
class Importing(val number: Int, val count: Int, val progress: Float, val copying: Boolean = progress > 0)
enum class Order { NEWEST, OLDEST, NAME }

/** Everything the app does. The screens show this and call it; they decide nothing themselves. */
class Editor(
    private val app: Application,
    saved: SavedStateHandle,
    home: File = File(app.filesDir, "Highlights"),
    private val settings: SharedPreferences = app.getSharedPreferences("settings", Context.MODE_PRIVATE),
) : AndroidViewModel(app) {
    private val store = Store(home)
    private data class Reel(val shots: List<Shot>, val finish: Finish)
    private val history = History<Reel>()
    // Finishes writing even when the screen is closed right after a change.
    private val disk = CoroutineScope(SupervisorJob() + inOrder)
    val frames = Frames(app) { Exports.stage == Exports.Stage.Running || this.player.isInitialized() && deck.busy }
    val waves = Waves(app)

    private val player = lazy { Deck(app, ::stopped) }
    /** Made when the first video opens, or as soon as there is nothing better to do. */
    val deck by player

    var ready by mutableStateOf(false)
        private set
    var videos by mutableStateOf(emptyList<Video>())
        private set
    /** Videos that can't be read any more, because they were deleted or moved. */
    var gone by mutableStateOf(emptySet<String>())
        private set
    var shots by mutableStateOf(emptyList<Shot>())
        private set
    /** Music under the clips and fades between them. */
    var finish by mutableStateOf(Finish())
        private set
    /** Whether music is on its way into the app. */
    var tuning by mutableStateOf(false)
        private set
    /** Where each clip's footage is. Clips whose footage is gone aren't in here. */
    var found by mutableStateOf<Map<String, Footage>?>(null)
        private set
    /** Clips whose footage is still being copied. */
    var securing by mutableStateOf(emptySet<String>())
        private set
    var screen by mutableStateOf<Screen>(Screen.Library)
        private set
    var selection by mutableStateOf<Span?>(null)
        private set
    /** The seconds that the filmstrip shows while it is [close] up. */
    var view by mutableStateOf(Span(0.0, 30.0))
        private set
    private var zoomed by mutableStateOf(false)
    /** The filmstrip shows the whole video until there is a clip to look at, or the person zooms in. */
    val close by derivedStateOf { screen != Screen.Reel && (selection != null || zoomed) }
    var message by mutableStateOf<Message?>(null)
        private set
    /** Something went wrong, in words for the person. */
    var trouble by mutableStateOf<String?>(null)
        private set
    /** A clip whose footage is missing, if that is the [trouble]. */
    val missing get() = absent?.takeIf { it.message == trouble }?.shots?.first()
    private var absent by mutableStateOf<Missing?>(null)
    var canUndo by mutableStateOf(false)
        private set
    var canRedo by mutableStateOf(false)
        private set
    /** The clip that was just added, for as long as the message about it shows. */
    var added by mutableStateOf<String?>(null)
        private set
    var importing by mutableStateOf<Importing?>(null)
        private set
    /** How loud each quarter of a second of the open video is, once known. */
    var levels by mutableStateOf<FloatArray?>(null)
        private set
    var moments by mutableStateOf(emptyList<Double>())
        private set
    /** How far listening to the video is, while the person waits for it. */
    var listening by mutableStateOf<Float?>(null)
        private set
    /** Whether the export sheet is open, and what it can offer once that is known. */
    var exporting by mutableStateOf(false)
        private set
    var options by mutableStateOf<Options?>(null)
        private set

    /** How far the skip buttons move, in seconds. */
    var jump by mutableDoubleStateOf(Marks.jumps.firstOrNull { it.toFloat() == settings.getFloat("jump", 1f) } ?: 1.0)
        private set
    /** How fast videos play while looking for something. Clips and the reel always play as they will be exported. */
    var rate by mutableFloatStateOf(1f)
        private set
    /** How much one press on "Add last seconds" takes. */
    var quick by mutableDoubleStateOf(Marks.quickLengths.firstOrNull { it == settings.getFloat("quick", 8f).toDouble() } ?: 8.0)
        private set
    var order by mutableStateOf(Order.entries[settings.getInt("order", 0).coerceIn(0, 2)])
        private set

    private val seams by derivedStateOf { Seams(finish.fade, shots.map { it.duration }) }
    val total get() = seams.end
    val watching get() = (screen as? Screen.Watch)?.let { s -> videos.firstOrNull { it.uri == s.uri } }
    val editing get() = (screen as? Screen.Trim)?.let { s -> shots.firstOrNull { it.id == s.id } }
    /** How many clips came from each video. */
    val used by derivedStateOf { shots.groupingBy { it.path }.eachCount() }

    private class Place(val screen: Screen, val at: Double, val range: Span?)
    private val trail = mutableStateListOf<Place>()
    /** Whether going back leads to the library. */
    val leaving get() = screen != Screen.Library && !choosing && trail.isEmpty()
    private var offset by mutableDoubleStateOf(0.0)     // source time minus the time in the open file
    private var untouched = false       // the selection is the one a short video opens with
    private var goal = 0.0 to false     // where the reel will open, and whether it plays
    private val loading: Job
    private var bringing: Job? = null
    private var opening: Job? = null
    private var finding: Job? = null
    private var hearing: Job? = null
    private var talking: Job? = null
    private var wanted: Int? = null     // which way to go once the loud moments are known
    private var heard = 0f              // how much of the open video the app has listened to
    private val copying = HashMap<String, Job>()
    private val oneAtATime = Mutex()
    private val made = HashMap<String, ArrayList<SafeCopy>>()       // every copy so far, so undo can find them again
    private val hopeless = HashSet<String>()                        // clips whose footage can't be copied
    private val facts = ConcurrentHashMap<Uri, Facts>()
    val finder = Finder(app, viewModelScope, this, store.copies, saved)

    init {
        // An export that was cut short comes first, because it may need what is thrown away below.
        val stopped = !Exports.takeUp(app, opening = true)
        if (stopped) Exports.drop(app)
        val place = saved.get<android.os.Bundle>("place")
        saved.setSavedStateProvider("place") {
            val now = selection.takeUnless { untouched }
            bundleOf("screen" to Json.encodeToString<Screen>(screen), "at" to if (screen == Screen.Library) 0.0 else deck.moment,
                "from" to (now?.start ?: -1.0), "to" to (now?.end ?: -1.0))
        }
        loading = viewModelScope.launch {
            val (opened, list) = withContext(inOrder) { store.open() to store.videos() }
            for (s in opened.shots) s.copy?.let { made.getOrPut(s.id, ::ArrayList) += it }
            shots = opened.shots
            finish = opened.finish
            videos = list
            opened.setAside?.let { trouble = text(R.string.list_unreadable, it) }
            ready = true
            // An export that outlived the last visit may still need what is no longer in the list.
            if (Exports.stage != Exports.Stage.Running) launch(Dispatchers.IO) { store.tidy(opened.used); letGo(list, opened.shots) }
            find()
            if (place != null) runCatching { Json.decodeFromString<Screen>(place.getString("screen")!!) }.getOrNull()?.let {
                if (it != Screen.Library) show(it, place.getDouble("at"), Span(place.getDouble("from"), place.getDouble("to")).takeIf { r -> r.start >= 0 })
            }
            if (stopped) say(text(R.string.export_stopped), Action(R.string.export_again) { hush(); openExport() }, seconds = 6.0)
            Looper.myQueue().addIdleHandler { deck; false }
        }
        finder.resume()
    }

    override fun onCleared() { if (player.isInitialized()) deck.release(); frames.rest() }

    private fun text(@StringRes id: Int, vararg args: Any) = app.getString(id, *args)
    private fun count(id: Int, n: Int, vararg args: Any) = app.resources.getQuantityString(id, n, *args)

    // Telling

    fun say(text: String, vararg actions: Action, seconds: Double = 2.5) {
        talking?.cancel()
        message = Message(text, actions.toList())
        talking = viewModelScope.launch {
            // People who need more time to read or reach a button can ask Android for it.
            val time = app.getSystemService(AccessibilityManager::class.java).getRecommendedTimeoutMillis((seconds * 1000).toInt(),
                AccessibilityManager.FLAG_CONTENT_TEXT or if (actions.isEmpty()) 0 else AccessibilityManager.FLAG_CONTENT_CONTROLS)
            delay(time.toLong())
            hush()
        }
    }

    fun hush() { talking?.cancel(); message = null; added = null }
    fun problem(text: String?) { trouble = text }
    private fun problem(e: Missing) { absent = e; trouble = e.message; find() }

    // The library

    fun listed(search: String): List<Video> {
        val words = search.trim()
        val some = if (words.isEmpty()) videos else videos.filter { it.title.contains(words, ignoreCase = true) || it.name.contains(words, ignoreCase = true) }
        return when (order) {
            Order.NEWEST -> some.sortedByDescending { it.added }
            Order.OLDEST -> some.sortedBy { it.added }
            Order.NAME -> some.sortedWith(compareBy(String.CASE_INSENSITIVE_ORDER) { it.title })
        }
    }

    /** A full-length video is more likely the one to work on than a recent short clip. */
    val featured by derivedStateOf {
        val newest = videos.sortedByDescending { it.added }
        newest.take(12).firstOrNull { !it.short } ?: newest.firstOrNull()
    }

    /** Adds videos. Those that were only lent to the app are copied into it. */
    fun bring(uris: List<Uri>, open: Boolean = false) {
        if (uris.isEmpty()) return
        val before = bringing
        bringing = viewModelScope.launch {
            before?.join()
            loading.join()      // a video may be what opened the app
            val failed = ArrayList<String>()
            var last: Video? = null
            try {
                for ((i, uri) in uris.withIndex()) {
                    importing = Importing(i + 1, uris.size, 0f)
                    try {
                        val v = withContext(Dispatchers.IO) { take(uri, System.currentTimeMillis() - i) { importing = Importing(i + 1, uris.size, it, copying = true) } }
                        videos = listOf(v) + videos.filter { it.uri != v.uri }
                        keepVideos()
                        last = v
                    } catch (e: CancellationException) { throw e } catch (e: Exception) {
                        failed += withContext(Dispatchers.IO) { Media.name(app, uri) } + (e as? Trouble)?.message?.let { "\n$it" }.orEmpty()
                    }
                }
            } finally {
                importing = null
                find()      // this may be what some clips were waiting for
            }
            if (failed.isNotEmpty()) trouble = text(R.string.not_added, failed.joinToString("\n\n"))
            else if (open && uris.size == 1) last?.let { trail.clear(); if (screen != Screen.Watch(it.uri)) screen = Screen.Library; watch(it) }
        }
    }

    fun stopBringing() { bringing?.cancel() }

    /** Tells its [progress] only while it copies something. */
    private suspend fun take(uri: Uri, now: Long, progress: (Float) -> Unit): Video {
        val kept = runCatching { app.contentResolver.takePersistableUriPermission(uri, Intent.FLAG_GRANT_READ_URI_PERMISSION) }.isSuccess
        val name = Media.name(app, uri)
        val size = Media.size(app, uri)
        // The same video again only moves to the front.
        videos.firstOrNull { it.uri == uri.toString() || it.name == name && it.size == size }?.takeIf { Media.size(app, it.uri.toUri()) == it.size }
            ?.let { return it.copy(added = now) }
        val recorded = Media.recorded(app, uri)
        val place = if (kept) uri else carryIn(uri, name, progress)
        try {
            val f = Media.facts(app, place).also { facts[place] = it }
            val n = VideoName(name, recorded?.let { LocalDateTime.ofInstant(Instant.ofEpochMilli(it), ZoneId.systemDefault()) })
            // Picked together, they keep the order they were picked in.
            return Video(place.toString(), name, n.title, n.clipLabel, Media.size(app, place) ?: 0, now, recorded,
                f.duration, f.width, f.height, f.fps, owned = !kept)
        } catch (e: Exception) {
            if (!kept) place.toFile().delete()
            throw e
        }
    }

    private suspend fun carryIn(uri: Uri, name: String, progress: (Float) -> Unit): Uri {
        store.brought.mkdirs()
        val size = Media.size(app, uri) ?: 0
        if (store.brought.usableSpace < size + 200_000_000) throw Trouble(text(R.string.no_room))
        val clean = name.replace(Regex("[/\\\\\\p{Cntrl}]"), "_").takeLast(120).trimStart('.').ifEmpty { "Video.mp4" }
        val file = generateSequence(1) { it + 1 }.map { File(store.brought, if (it == 1) clean else "$it $clean") }.first { !it.exists() }
        val side = File(store.brought, ".tmp-${file.name}")
        progress(0f)
        try {
            (app.contentResolver.openInputStream(uri) ?: throw Trouble(text(R.string.no_video))).use { from ->
                side.outputStream().use { pour(from, it) { done -> if (size > 0) progress(done.toFloat() / size) } }
            }
            side.renameTo(file)
            return file.toUri()
        } finally { side.delete() }
    }

    /** Takes a video off the list. The video itself isn't touched, and clips made from it stay. */
    fun forget(v: Video) {
        videos = videos - v
        keepVideos()
        say(text(R.string.video_removed), Action(R.string.undo) { hush(); if (v !in videos) { videos = videos + v; keepVideos() } }, seconds = 4.0)
    }

    private fun keepVideos() { val list = videos; disk.launch { runCatching { store.save(Shelf(list)) } } }

    /** Gives back access to videos nothing uses any more, and deletes copies that were made of them. */
    private fun letGo(videos: List<Video>, shots: List<Shot>) {
        val needed = videos.map { it.uri }.toSet() + shots.map { it.path }
        val lists = store.lists()       // also those that couldn't be read, because someone may still rescue them
        fun unused(uri: Uri) = uri.toString() !in needed && "\"$uri\"" !in lists
        for (p in app.contentResolver.persistedUriPermissions) if (unused(p.uri))
            runCatching { app.contentResolver.releasePersistableUriPermission(p.uri, Intent.FLAG_GRANT_READ_URI_PERMISSION) }
        store.brought.listFiles()?.forEach { if (unused(it.toUri())) it.delete() }
    }

    fun sort(by: Order) { order = by; settings.edit { putInt("order", by.ordinal) } }

    // Going places

    fun watch(v: Video, at: Double = v.watched) = go(Screen.Watch(v.uri), at, play = !v.short)
    fun trim(id: String) { if (editing?.id != id) go(Screen.Trim(id)) }
    fun playReel(at: Double = 0.0) { if (shots.isNotEmpty()) go(Screen.Reel, at, play = true) }
    fun playFrom(id: String) = playReel(seams.starts.getOrElse(shots.indexOfFirst { it.id == id }) { 0.0 })
    /** From just before the last clip, to check how the newest one joins on. */
    fun playEnding() = playReel(max(0.0, (seams.starts.lastOrNull() ?: 0.0) - 3))

    private fun go(to: Screen, at: Double? = null, play: Boolean = false) {
        val seen = trail.indexOfFirst { it.screen == to }
        if (seen >= 0) trail.subList(seen, trail.size).clear()
        // Hopping from clip to clip doesn't make the way back any longer.
        else if (screen != Screen.Library && screen != to && !(screen is Screen.Trim && to is Screen.Trim))
            trail += Place(screen, deck.moment, selection.takeUnless { untouched })
        show(to, at, null, play)
    }

    /** Whether going back first gives up a selection. */
    val choosing get() = screen is Screen.Watch && selection != null && !untouched

    fun back() {
        if (choosing) return drop()
        while (true) {
            val place = trail.removeLastOrNull() ?: return show(Screen.Library)
            if (place.screen is Screen.Trim && shots.none { it.id == place.screen.id } || place.screen == Screen.Reel && shots.isEmpty()) continue
            return show(place.screen, place.at, place.range)
        }
    }

    fun home() { trail.clear(); show(Screen.Library) }

    private fun show(to: Screen, at: Double? = null, range: Span? = null, play: Boolean = false) {
        opening?.cancel()
        hearing?.cancel()
        remember()
        if (added != null) hush()       // it points at something on the screen being left
        if (screen != Screen.Library || to != Screen.Library) deck.clear()
        screen = to
        selection = null
        zoomed = false
        offset = 0.0
        levels = null
        moments = emptyList()
        listening = null
        wanted = null
        heard = 0f
        when (to) {
            Screen.Library -> trail.clear()
            is Screen.Watch -> {
                val v = videos.firstOrNull { it.uri == to.uri } ?: return home()
                untouched = range == null
                selection = range ?: Span(0.0, v.duration).takeIf { v.short }
                deck.open(v.uri.toUri(), v.duration, v.fps, v.shape, at ?: 0.0, play, rate = rate)
                fit()
                hear(v.uri.toUri(), v.size, v.duration)
            }
            is Screen.Trim -> opening = viewModelScope.launch {
                val s = shots.firstOrNull { it.id == to.id } ?: return@launch back()
                val place = withContext(Dispatchers.IO) { locate(app, listOf(s), store.copies)[s.id] }
                val f = place?.let { runCatching { withContext(Dispatchers.IO) { facts.getOrPut(it.uri) { Media.facts(app, it.uri) } } }.getOrNull() }
                val size = place?.let { if (it.uri.toString() == s.path) s.sourceSize else withContext(Dispatchers.IO) { Media.size(app, it.uri) } }
                ensureActive()
                if (f == null) { problem(Missing(app, listOf(s))); return@launch back() }
                offset = place.offset
                val now = Marks.clamp(s.start - offset, s.end - offset, f.duration)
                selection = now
                deck.open(place.uri, f.duration, f.fps, f.shape, at ?: now.start, play, pace = s.pace, loudness = s.loudness)
                fit()
                hear(place.uri, size ?: 0, f.duration)
            }
            Screen.Reel -> {
                goal = (at ?: 0.0) to play
                opening = viewModelScope.launch {
                    val list = shots
                    val with = finish
                    val where = withContext(Dispatchers.IO) { locate(app, list, store.copies) }
                    val missing = list.filter { it.id !in where }
                    ensureActive()
                    if (missing.isNotEmpty() || list.isEmpty()) {
                        if (missing.isNotEmpty()) problem(Missing(app, missing))
                        return@launch back()
                    }
                    val song = try { with.music?.let { withContext(Dispatchers.IO) { Song.find(app, it, store.copies) } } } catch (e: Trouble) {
                        ensureActive()
                        trouble = e.message
                        return@launch back()
                    }
                    val pieces = list.map { s -> where.getValue(s.id).let { Piece(it.uri, max(0.0, s.start - it.offset), s.end - it.offset, s.title) } }
                    val seams = Seams(with.fade, list.zip(pieces) { s, p -> (p.end - p.start) / s.pace })
                    val parts = list.mapIndexed { i, s ->
                        Deck.Part(pieces[i], seams.starts[i], s.pace, s.loudness, (videos.firstOrNull { it.uri == s.path }?.fps ?: 30.0) * s.pace)
                    }
                    deck.open(parts, min(at ?: 0.0, max(0.0, seams.end - 0.1)), play, with.fade, song)
                }
            }
        }
        // Behind the export sheet nothing plays, and the export needs the video chip.
        if (Exports.stage == Exports.Stage.Running) viewModelScope.launch { opening?.join(); if (screen != Screen.Library) deck.rest() }
    }

    /** Next time, the video opens where watching stopped. */
    private fun remember() {
        val v = watching ?: return
        val at = deck.time
        val keep = if (v.short || at < 5 || at > v.duration - 10) 0.0 else at
        if (keep == v.watched) return
        videos = videos.map { if (it.uri == v.uri) it.copy(watched = keep) else it }
        keepVideos()
    }

    /** The video on screen can't be played, or not any more. */
    private fun stopped(e: PlaybackException) {
        // Another app needed the video chip. It can have it until this one is used again.
        if (e.errorCode == PlaybackException.ERROR_CODE_DECODING_RESOURCES_RECLAIMED) return
        trouble = text(R.string.no_play)
        drop()
        back()
    }

    /** The app is out of sight. */
    fun rest() {
        frames.rest()
        waves.rest()
        if (screen == Screen.Library) return
        remember()
        deck.rest()
    }

    fun wake() {
        if (ready) find()       // footage may have been deleted in the meantime
        if (Exports.stage != Exports.Stage.None) exporting = true
        if (screen != Screen.Library && Exports.stage != Exports.Stage.Running) deck.wake()
    }

    // Choosing a clip

    private val canMark get() = deck.duration > 0 && (screen is Screen.Watch || screen is Screen.Trim)
    private val frame get() = 1 / deck.fps

    /** The frame on screen becomes the first one of the clip. */
    fun markStart() {
        if (!canMark) return
        val r = Marks.startAt(deck.moment, selection, quick)
        select(r.start, r.end)
        follow()
    }

    /** The frame on screen becomes the last one of the clip. */
    fun markEnd() {
        if (!canMark) return
        val r = Marks.endAt(deck.moment + frame, selection, quick)
        select(r.start, r.end)
        follow()
    }

    /** Moves an edge. While it is being dragged ([final] is false) nothing is saved yet. */
    fun select(start: Double, end: Double, final: Boolean = true) {
        if (!canMark) return
        val r = Marks.clamp(start, end, deck.duration)
        val fresh = selection == null
        selection = r
        untouched = false
        if (fresh) fit()
        val s = editing ?: return
        val from = r.start + offset
        val to = min(r.end + offset, s.sourceDuration)
        if (!final || abs(from - s.start) < 0.0005 && abs(to - s.end) < 0.0005) return
        change(shots.map { if (it.id == s.id) it.copy(start = from, end = to) else it })
        protect(s.id)
    }

    fun drop() { selection = null; untouched = false; zoomed = false }

    fun preview() { selection?.let { deck.play(it.start, it.end) } }

    /** One press adds the last few seconds, and the video carries on. */
    fun grab() {
        if (screen !is Screen.Watch || selection != null) return
        val end = deck.moment + frame
        if (end < 1) return
        add(Marks.clamp(end - quick, end, deck.duration))
    }

    fun addSelection() {
        val r = selection ?: return
        if (screen !is Screen.Watch) return
        add(r)
        drop()
    }

    private fun add(r: Span) {
        val v = watching ?: return
        val s = Shot(path = v.uri, title = v.title, start = r.start, end = r.end, sourceDuration = v.duration, sourceSize = v.size)
        change(shots + s)
        protect(s.id)
        say(text(R.string.clip_added, shots.size), Action(R.string.trim) { trim(s.id) }, Action(R.string.undo) { undo() }, seconds = 4.0)
        added = s.id
    }

    // The trim strip

    /** A close-up of the selection with some room around it. */
    fun fit() {
        val r = selection ?: return
        if (deck.duration <= 0) return
        val span = Marks.zoom(Marks.fitStrip(r.length), deck.duration)
        val start = Marks.window((r.start + r.end) / 2, span, r, deck.duration)
        view = Span(start, start + span)
    }

    /** Keeps both edges in sight when they fit. */
    fun follow() {
        val r = selection ?: return
        if (r.length > view.length || view.length > deck.duration) return fit()
        val start = Marks.window((view.start + view.end) / 2, view.length, r, deck.duration)
        view = Span(start, start + view.length)
    }

    /** Zooms the strip, keeping the moment [around] where it is. */
    fun zoom(factor: Double, around: Double = deck.time) {
        if (deck.duration <= 0 || screen == Screen.Reel) return
        val old = if (close) view else Span(0.0, deck.duration)
        val span = Marks.zoom(old.length / factor, deck.duration)
        val start = (around - (around - old.start) * span / old.length).coerceIn(0.0, max(0.0, deck.duration - span))
        view = Span(start, start + span)
        zoomed = span < deck.duration
    }

    fun pan(seconds: Double) {
        if (!close) return
        val start = (view.start + seconds).coerceIn(0.0, max(0.0, deck.duration - view.length))
        view = Span(start, start + view.length)
    }

    /** Moves a close-up along so that [t] is in it. */
    fun lookAt(t: Double) {
        if (!close || t in view) return
        val start = (t - view.length / 2).coerceIn(0.0, max(0.0, deck.duration - view.length))
        view = Span(start, start + view.length)
    }

    /** The parts of the open video that are in the highlights already. */
    val taken by derivedStateOf {
        val s = screen
        val path = if (s is Screen.Watch) s.uri else editing?.path
        if (path == null) emptyList() else shots.filter { it.path == path && it.id != editing?.id }.map { Span(it.start - offset, it.end - offset) }
    }

    /** Places worth stopping at: where clips begin and end, and loud moments. */
    val landmarks by derivedStateOf {
        if (screen == Screen.Reel) deck.parts.drop(1).map { it.start }
        else (taken.flatMap { listOf(it.start, it.end) } + moments + listOfNotNull(selection?.start, selection?.end)).sorted()
    }

    // Playing

    fun nudge(direction: Int) {
        if (jump < 1 && deck.playing) deck.pause()      // small moves are for finding an exact moment
        deck.skip(direction * jump)
    }

    fun changeRate(by: Int) { Marks.rates.getOrNull(Marks.rates.indexOf(rate) + by)?.let(::play) }

    /** Changes how fast the video plays while watching. */
    fun play(rate: Float) {
        if (screen !is Screen.Watch) return
        this.rate = rate
        deck.go(rate)
    }

    fun jumpBy(seconds: Double) { jump = seconds; settings.edit { putFloat("jump", seconds.toFloat()) } }
    fun take(seconds: Double) { quick = seconds; settings.edit { putFloat("quick", seconds.toFloat()) } }

    // Loud moments

    /** Selects the next or previous loud moment and plays it. The first time, the app listens to the whole video. */
    fun moment(direction: Int) {
        val v = watching ?: return
        if (listening != null) return
        if (levels != null) return visit(direction)
        wanted = direction
        listening = heard
        if (heard == 0f || hearing?.isActive != true) hear(v.uri.toUri(), v.size, v.duration)
    }

    /** Shorter videos are listened to without being asked, so their sound is drawn along the timeline. */
    private fun hear(uri: Uri, size: Long, duration: Double) {
        hearing?.cancel()
        hearing = viewModelScope.launch {
            try {
                val found = withContext(Dispatchers.IO) { Listen.known(app, uri, size) } ?: run {
                    if (wanted == null) { if (duration > 900) return@launch; delay(1500) }
                    Listen.levels(app, uri, size) { heard = it; if (wanted != null) listening = it } ?: FloatArray(0)
                }
                val peaks = withContext(Dispatchers.Default) { Loudness.peaks(found) }
                levels = found
                moments = peaks
                wanted?.let(::visit)
            } catch (e: CancellationException) { throw e } catch (_: Exception) {
                if (wanted != null) say(text(R.string.no_moments))
            }
            listening = null
            wanted = null
        }
    }

    private fun visit(direction: Int) {
        if (moments.isEmpty()) return say(text(R.string.no_moments))
        val next = Marks.next(moments, direction, deck.time, selection, quick)
            ?: return say(text(if (direction > 0) R.string.no_later_moments else R.string.no_earlier_moments))
        val r = Marks.around(next, quick)
        selection = null
        select(r.start, r.end)
        preview()
    }

    // Changing the reel

    private fun change(new: List<Shot>, with: Finish = finish) {
        if (new == shots && with == finish) return
        history.changed(Reel(shots, finish))
        put(new, with)
    }

    private fun put(new: List<Shot>, with: Finish) {
        val (at, play) = if (screen != Screen.Reel) 0.0 to false else if (opening?.isActive == true) goal else deck.time to deck.playing
        // Copies made since don't count: the clips are the same ones.
        val same = new.map { it.copy(copy = null) } == shots.map { it.copy(copy = null) }
        shots = new
        finish = with
        canUndo = history.canUndo
        canRedo = history.canRedo
        disk.launch { try { store.save(new, with) } catch (_: Exception) { withContext(Dispatchers.Main) { trouble = text(R.string.list_unsaved) } } }
        find()
        // Music and fades can be changed while the reel plays: it carries on from the same place.
        if (screen == Screen.Reel) if (new.isEmpty()) back() else show(Screen.Reel, at, play = play && same)
    }

    fun undo() { history.undo(Reel(shots, finish))?.let(::restore) }
    fun redo() { history.redo(Reel(shots, finish))?.let(::restore) }

    private fun restore(reel: Reel) {
        hush()
        put(reel.shots.map { s ->
            if (s.copy?.covers(s) == true) s else s.copy(copy = made[s.id]?.lastOrNull { it.covers(s) } ?: s.copy)
        }, reel.finish)
        if (screen !is Screen.Trim) return
        val s = editing ?: return back()
        if (deck.duration <= 0) return
        selection = Marks.clamp(s.start - offset, s.end - offset, deck.duration)
        deck.adjust(s.pace, s.loudness)
        follow()
    }

    fun remove(id: String) {
        val open = editing?.id == id
        change(shots.filter { it.id != id })
        if (open) back()
        say(text(R.string.clip_removed), Action(R.string.undo) { undo() }, seconds = 4.0)
    }

    fun move(id: String, to: Int) {
        val s = shots.firstOrNull { it.id == id } ?: return
        val rest = shots - s
        val i = to.coerceIn(0, rest.size)
        change(rest.take(i) + s + rest.drop(i))
    }

    fun duplicate(id: String) {
        val i = shots.indexOfFirst { it.id == id }
        if (i < 0) return
        val twin = shots[i].copy(id = newId())
        twin.copy?.let { made.getOrPut(twin.id, ::ArrayList) += it }
        change(shots.take(i + 1) + twin + shots.drop(i + 1))
    }

    fun pace(id: String, pace: Double) = adjust(id) { it.copy(speed = pace.takeIf { p -> p != 1.0 }) }
    fun loudness(id: String, level: Double) = adjust(id) { it.copy(volume = level.takeIf { l -> l != 1.0 }) }

    private fun adjust(id: String, edit: (Shot) -> Shot) {
        change(shots.map { if (it.id == id) edit(it) else it })
        editing?.takeIf { it.id == id }?.let { deck.adjust(it.pace, it.loudness) }
    }

    /** Cuts the open clip in two at the frame on screen, for example to take something out of the middle. */
    fun split() {
        val s = editing ?: return
        val t = deck.moment + offset
        if (t <= s.start + Marks.SHORTEST || t >= s.end - Marks.SHORTEST) return say(text(R.string.split_outside))
        val second = s.copy(id = newId(), start = t)
        second.copy?.let { made.getOrPut(second.id, ::ArrayList) += it }
        change(shots.flatMap { if (it.id == s.id) listOf(it.copy(end = t), second) else listOf(it) })
        selection = Marks.clamp(s.start - offset, t - offset, deck.duration)
        say(text(R.string.split_done), Action(R.string.undo) { undo() }, seconds = 4.0)
    }

    /** Adds a video from start to end. */
    fun addWhole(v: Video) {
        val s = Shot(path = v.uri, title = v.title, start = 0.0, end = v.duration, sourceDuration = v.duration, sourceSize = v.size)
        change(shots + s)
        say(text(R.string.whole_added, v.title), Action(R.string.undo) { undo() }, seconds = 4.0)
        added = s.id
    }

    // Music and fades

    fun fade(fade: Fade) = change(shots, finish.copy(fade = fade))
    fun musicLevel(level: Double) = change(shots, finish.copy(music = finish.music?.copy(volume = level.takeIf { it != 1.0 })))

    fun removeMusic() {
        change(shots, finish.copy(music = null))
        say(text(R.string.music_removed), Action(R.string.undo) { undo() }, seconds = 4.0)
    }

    /** Copies music into the app, so the original can be moved or deleted. It takes the place of any there was. */
    fun addMusic(uri: Uri) {
        if (tuning) return
        tuning = true
        viewModelScope.launch {
            try {
                loading.join()
                val new = withContext(Dispatchers.IO) { keepMusic(uri) }
                // It starts at half volume, which leaves room for the sound of the clips.
                change(shots, finish.copy(music = new.copy(volume = finish.music.let { if (it != null) it.volume else 0.5 })))
            } catch (e: CancellationException) { throw e } catch (e: Exception) {
                trouble = (e as? Trouble)?.message ?: text(R.string.music_unusable, withContext(Dispatchers.IO) { Media.name(app, uri) }.substringBeforeLast('.'))
            } finally { tuning = false }
        }
    }

    private suspend fun keepMusic(uri: Uri): Music {
        val name = Media.name(app, uri)
        val title = name.substringBeforeLast('.')
        val kind = name.substringAfterLast('.', "").takeIf { it.matches(Regex("""\w{1,8}""")) }
            ?: MimeTypeMap.getSingleton().getExtensionFromMimeType(app.contentResolver.getType(uri)) ?: "m4a"
        store.copies.mkdirs()
        if (store.copies.usableSpace < (Media.size(app, uri) ?: 0) + 200_000_000) throw Trouble(text(R.string.no_room))
        val id = newId()
        val side = File(store.copies, ".tmp-music-$id")
        try {
            app.contentResolver.openInputStream(uri)!!.use { from -> side.outputStream().use { pour(from, it) } }
            val length = try { Tape(app, side.toUri()).use { it.length() } } catch (e: Exception) {
                currentCoroutineContext().ensureActive()
                throw Trouble(text(R.string.music_unusable, title), e)
            }
            if (length < 1) throw Trouble(text(R.string.music_short, title))
            val file = File(store.copies, "music-$id.$kind")
            if (!side.renameTo(file)) throw Trouble(text(R.string.no_save))
            return Music(file.name, title)
        } finally { side.delete() }
    }

    /** Copies everything, but stops at once when nobody waits for it any more. */
    private suspend fun pour(from: InputStream, to: OutputStream, progress: (Long) -> Unit = {}) {
        val buffer = ByteArray(1 shl 20)
        var done = 0L
        while (true) {
            currentCoroutineContext().ensureActive()
            val n = from.read(buffer)
            if (n < 0) break
            to.write(buffer, 0, n)
            done += n
            progress(done)
        }
    }

    // Keeping footage safe

    /** Looks up where the footage of every clip is, and starts copying what isn't safe yet. */
    private fun find() {
        finding?.cancel()
        val list = shots
        val shelf = videos
        finding = viewModelScope.launch {
            val where = withContext(Dispatchers.IO) { locate(app, list, store.copies) }
            found = where
            gone = withContext(Dispatchers.IO) { shelf.filter { Media.size(app, it.uri.toUri()) == null }.map { it.uri }.toSet() }
            for (s in list) if (where[s.id]?.safe == false && s.id !in securing && s.id !in hopeless) protect(s.id)
            finder.sweep(where)     // last, because finding something begins all of this again
        }
    }

    // What the finder needs

    internal suspend fun settled() = loading.join()

    /** Gets hold of a video as if it was added, but only tells about it. */
    internal suspend fun adopt(uri: Uri, progress: (Float) -> Unit) = withContext(Dispatchers.IO) { take(uri, System.currentTimeMillis(), progress) }

    internal fun shelve(list: List<Video>) { videos = list; keepVideos() }

    /** Puts clips and videos in the place of others, one for one. With [step], that can be undone. */
    internal fun mend(list: List<Shot>, shelf: List<Video>, step: Boolean) {
        val open = shots.indexOfFirst { it.id == editing?.id }
        if (shelf != videos) shelve(shelf)
        if (list == shots) return find()
        if (step) history.changed(Reel(shots, finish))
        put(list, finish)
        if (open >= 0 && editing == null) show(Screen.Trim(list[open].id))
    }

    /** Copies the footage of a clip into the app, so the reel survives the original video being deleted. */
    private fun protect(id: String) {
        copying.remove(id)?.cancel()
        securing += id
        val job = viewModelScope.launch {
            delay(400)      // an edge may still be moving
            loading.join()
            oneAtATime.withLock {
                val s = shots.firstOrNull { it.id == id } ?: return@withLock
                val copy = try {
                    withContext(Dispatchers.IO) {
                        (listOfNotNull(s.copy) + made[id].orEmpty()).lastOrNull { it.covers(s) && File(store.copies, it.file).isFile } ?: safeCopy(s)
                    }
                } catch (_: Exception) {
                    ensureActive()
                    // The clip still works for as long as the original is there.
                    hopeless += id
                    say(text(R.string.not_safe, s.title), seconds = 6.0)
                    null
                } ?: return@withLock
                val known = made.getOrPut(id, ::ArrayList)
                if (copy !in known) known += copy
                val list = shots.map { if (it.id == id) it.copy(copy = copy) else it }
                if (list == shots) return@withLock
                shots = list
                val with = finish
                disk.launch { runCatching { store.save(list, with) } }
                found = found?.let { f -> f[id]?.let { f + (id to it.copy(safe = true)) } ?: f }
            }
        }
        copying[id] = job
        job.invokeOnCompletion {
            if (copying[id] !== job) return@invokeOnCompletion
            copying.remove(id)
            securing -= id
        }
    }

    private suspend fun safeCopy(s: Shot): SafeCopy? {
        val uri = s.path.toUri()
        if (Media.size(app, uri) != s.sourceSize) return null       // nothing left to copy
        val job = currentCoroutineContext()
        val from = max(0.0, s.start - ROOM)
        val to = min(s.sourceDuration, s.end + ROOM)
        store.copies.mkdirs()
        val side = File(store.copies, ".tmp-${s.id}")
        try {
            val needed = s.sourceSize * (to - from) / max(1.0, s.sourceDuration)
            if (store.copies.usableSpace < needed * 2 + 500_000_000) throw Trouble(text(R.string.no_room))
            val c = try {
                Splice(app) { job.ensureActive() }.use { it.copy(Piece(uri, from, to, s.title), side) }
            } catch (e: Exception) {
                job.ensureActive()
                // Some kinds of footage can't be cut without re-encoding. Then a small file is kept whole.
                if (s.sourceSize > WHOLE) throw e
                app.contentResolver.openInputStream(uri)!!.use { i -> side.outputStream().use(i::copyTo) }
                Splice.Copy(0.0, s.sourceDuration)
            }
            val name = "${s.id}-${(c.offset * 100).roundToInt()}-${((c.offset + c.duration) * 100).roundToInt()}.mp4"
            if (!side.renameTo(File(store.copies, name))) throw Trouble(text(R.string.no_save))
            return SafeCopy(name, c.offset, c.duration)
        } finally { side.delete() }
    }

    // Exporting

    fun openExport() {
        if (shots.isEmpty() || exporting) return
        if (screen != Screen.Library) deck.pause()
        exporting = true
        options = null
        if (Exports.stage != Exports.Stage.None) return
        val list = shots
        val with = finish
        viewModelScope.launch {
            try { options = Exporter(app, store.copies).options(list, with) }
            catch (e: CancellationException) { throw e }
            catch (e: Missing) { exporting = false; problem(e) }
            catch (e: Exception) { exporting = false; trouble = (e as? Trouble)?.message ?: text(R.string.export_failed) }
        }
    }

    fun export(choice: Choice) {
        // The video chip has better things to do.
        frames.rest()
        if (screen != Screen.Library) deck.rest()
        Exports.start(app, store.copies, shots, choice, finish)
    }

    fun closeExport() {
        exporting = false
        if ((Exports.stage as? Exports.Stage.Failed)?.missing != null) find()
        Exports.clear()
        if (screen != Screen.Library) deck.wake()
    }

    private companion object {
        const val ROOM = 5.0                // seconds kept on both sides, to trim later
        const val WHOLE = 300_000_000L
        // One after the other, also when the app is opened again at once. It reads what was still being written then.
        val inOrder = Dispatchers.IO.limitedParallelism(1)
    }
}
