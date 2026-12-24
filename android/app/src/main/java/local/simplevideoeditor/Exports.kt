package local.simplevideoeditor

import android.app.Service
import android.content.Context
import android.content.Intent
import android.content.pm.ServiceInfo
import android.net.Uri
import android.os.Build
import android.os.PowerManager
import android.os.SystemClock
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableFloatStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue
import androidx.core.content.ContextCompat
import java.io.File
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.NonCancellable
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.cancel
import kotlinx.coroutines.coroutineScope
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.first
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import kotlinx.coroutines.withTimeoutOrNull
import kotlinx.serialization.Serializable

/** The export under way. It belongs to the app rather than a screen, so it carries on while the person does something else. */
object Exports {
    @Serializable
    sealed interface Stage {
        @Serializable data object None : Stage
        @Serializable data object Running : Stage
        @Serializable class Done(val video: Finished) : Stage
        /** [missing] is a clip whose video has to be found first. */
        @Serializable class Failed(val message: String, val missing: Shot? = null) : Stage
    }

    /** Whether the export goes on when the person leaves the app. */
    enum class Leave {
        /** Not known yet, for a moment at the beginning. */
        ASKING,
        YES,
        /** The person has restricted what the app may do in the background, in the battery settings. */
        RESTRICTED,
        /** This phone has stopped an export in the background before. */
        STOPPED,
        /** Android lets an app work for some hours without being opened, and they are over. */
        TIME,
        /** Android refused, without a reason that could be told. */
        REFUSED;

        /** Whether this is a reason to keep the app open. */
        val stay get() = this != ASKING && this != YES
    }

    var stage by mutableStateOf<Stage>(Stage.None)
        private set
    var progress by mutableFloatStateOf(0f)
        private set
    /** Whether the person can leave the app while this one runs. */
    var leave by mutableStateOf(Leave.ASKING)
        internal set
    /** The export was cut short, not by the person, and had to begin again. */
    var restarted by mutableStateOf(false)
        internal set
    /** Seconds to go, or null while it is too early to tell. */
    var left by mutableStateOf<Double?>(null)
        internal set

    private val scope = CoroutineScope(SupervisorJob() + Dispatchers.Main.immediate)
    // One after the other, so that what was written last stays.
    private val disk = Dispatchers.IO.limitedParallelism(1)
    private val screen = MutableStateFlow(false)
    private lateinit var app: Context
    private val diary by lazy { Diary(app) }
    private lateinit var underway: Underway
    private var job: Job? = null
    /** What became of the service that lets the app work out of sight: ASKING, YES, TIME or REFUSED. */
    private var service = Leave.ASKING
    /** Out of sight and without the service, nothing gets far until the app is on screen again. */
    private val stranded get() = !watched && (service == Leave.TIME || service == Leave.REFUSED)
    /** Whether the app was out of sight at any time since the export began, or began again. */
    private var away = false
    /** Whether Android has frozen the app since then. The codecs have lost what they had ready, so this one would never get any further. */
    private val frozen = MutableStateFlow(false)
    /** Whether the export only goes on when the app is on screen again. */
    private var waiting = false
    private var time = TimeLeft()
    /** How many seconds to wait each time before beginning again, while another app may have the video chip. */
    internal var waits = listOf(2, 5, 15, 30, 60)
    /** In milliseconds. It stands still while the phone sleeps, because then the codecs do so too. */
    internal var clock: () -> Long = SystemClock::uptimeMillis

    /** Whether the app is on screen. When it isn't, notifications tell how the export goes. */
    var watched: Boolean
        get() = screen.value
        set(on) {
            if (on == screen.value) return
            screen.value = on
            if (stage != Stage.Running) return
            // Android may have ended the service without a word, or the person has changed what the app may do.
            if (on) serve() else { away = true; ask() }
            look()
        }

    fun start(context: Context, copies: File, shots: List<Shot>, choice: Choice, finish: Finish = Finish()) {
        if (stage == Stage.Running) return
        app = context.applicationContext
        begin(Underway(shots, choice, finish, copies.path))
        serve()
    }

    fun cancel() { job?.cancel() }

    fun clear() {
        if (stage == Stage.None || stage == Stage.Running) return
        stage = Stage.None
        scope.launch(disk) { diary.end = null }
    }

    /**
     * Takes up an export that was cut short because the app was killed, or shows how the last one ended. [opening] is whether the
     * app is about to be on screen, and not only its service started again. False means that the person had stopped the export.
     */
    fun takeUp(context: Context, opening: Boolean): Boolean {
        if (stage != Stage.None) return true
        app = context.applicationContext
        val was = diary.underway
        if (was == null) {
            diary.end?.let { if (it !is Stage.Done || Media.size(app, it.video.uri) != null) stage = it }
            return true
        }
        val who = app.ended(was.began)
        if (who == Rules.Who.SYSTEM && was.alone == app.boot) diary.killed = System.currentTimeMillis()
        when (Rules.next(who, was.starts)) {
            Rules.Next.DROP -> return false
            Rules.Next.AGAIN -> { begin(was); if (opening) serve() }
            Rules.Next.GIVE_UP -> {
                val end = Stage.Failed(app.getString(R.string.export_gave_up))
                stage = end
                drop(app)
                scope.launch(disk) { diary.end = end }
                if (!opening) Notices(app).ended(end)
            }
        }
        return true
    }

    /** Clears away what is left of an export that isn't taken up. */
    fun drop(context: Context) {
        app = context.applicationContext
        scope.launch(disk) { diary.underway = null; sweep(app) }
    }

    /** The service tells what became of it. */
    fun held(how: Leave) {
        if (stage != Stage.Running) return
        service = how
        look()
        ask()
    }

    private fun begin(what: Underway) {
        underway = what.copy(began = System.currentTimeMillis(), starts = what.starts + 1, alone = null)
        restarted = what.starts > 0
        service = Leave.ASKING
        progress = 0f
        Hardware.clear()
        stage = Stage.Running
        look()
        job = scope.launch {
            val care = launch { care() }
            val end: Stage = try {
                // Written down before anything else, or an export that crashes the app would do so every time the app opens.
                val now = underway
                withContext(disk) { diary.end = null; diary.underway = now }
                Stage.Done(make())
            } catch (_: CancellationException) { Stage.None } catch (e: Exception) {
                Stage.Failed((e as? Trouble)?.message ?: app.getString(R.string.export_failed), (e as? Missing)?.shots?.first())
            }
            withContext(NonCancellable) { over(end) }
            care.cancel()       // not before that, or the phone might fall asleep without having told anybody
        }
    }

    private suspend fun make(): Finished {
        val pauses = waits.iterator()
        var before: Float? = null
        while (true) {
            waiting = false
            away = !watched
            frozen.value = false
            time = TimeLeft()
            try {
                return coroutineScope {
                    val thaw = launch { frozen.first { it }; throw Trouble(app.getString(R.string.export_failed)) }
                    Exporter(app, File(underway.copies)).export(underway.shots, underway.choice, underway.finish) { progress = it }.also { thaw.cancel() }
                }
            } catch (e: Trouble) {
                val chip = e.cause != null && e.message == app.getString(R.string.export_failed)
                if (!frozen.value && !(chip && Rules.again(away, progress, before)) || !stranded && !pauses.hasNext()) throw e
            }
            before = progress
            progress = 0f
            left = null
            Hardware.clear()
            restarted = true
            waiting = stranded
            withTimeoutOrNull(if (waiting) Long.MAX_VALUE else pauses.next() * 1000L) { screen.first { it } }
        }
    }

    /** While the export runs, this keeps the phone awake, tells how long it still takes, and notices what Android and the person do to the app. */
    private suspend fun care() {
        val awake = app.getSystemService(PowerManager::class.java).newWakeLock(PowerManager.PARTIAL_WAKE_LOCK, "highlights:export").apply { setReferenceCounted(false) }
        var second = 0
        var last = clock()
        try {
            while (true) {
                if (waiting) awake.release()
                else if (second % 60 == 0 || !awake.isHeld) awake.acquire(10 * 60 * 1000L)      // never for good, should anything go wrong here
                if (second % 5 == 0) look()
                if (stranded && clock() - last > 5000) frozen.value = true
                last = clock()
                time.add(progress / 0.97, SystemClock.elapsedRealtime() / 1000.0)
                left = if (progress >= 0.97f) 0.0 else time.seconds         // then only the check is missing
                second++
                delay(1000)
            }
        } finally {
            awake.release()
            left = null
        }
    }

    /** Remembers how it ended until the person has seen it, and tells them if they aren't looking. */
    private suspend fun over(end: Stage) {
        withContext(disk) {
            if (end is Stage.Done && underway.alone != null) diary.killed = null
            diary.underway = null
            diary.end = end.takeIf { it != Stage.None }
        }
        // The app may be gone as soon as its service is, and that ends with the stage.
        if (!watched) Notices(app).ended(end)
        stage = end
    }

    /** Works out whether the app can be left, and writes down when it is left although Android has agreed to let it work. */
    private fun look() {
        leave = Rules.leave(service, app.restricted, Rules.stops(diary.killed, System.currentTimeMillis()))
        val alone = if (watched || service != Leave.YES || leave == Leave.RESTRICTED) null else app.boot
        if (alone == underway.alone) return
        val now = underway.copy(alone = alone)
        underway = now
        // Not if it has ended in the meantime, or it would begin once more the next time the app is opened.
        scope.launch(disk) { if (diary.underway != null) diary.underway = now }
    }

    /** Without its service the app is stopped soon after it is out of sight. */
    private fun serve() {
        runCatching { ContextCompat.startForegroundService(app, Intent(app, ExportService::class.java)) }.onFailure { held(Rules.refusal(it.message)) }
    }

    private fun ask() { if (stranded) Notices(app).waiting() }
}

/** Opens the system's share sheet for a finished video. */
fun sharing(context: Context, uri: Uri): Intent = Intent.createChooser(Intent(Intent.ACTION_SEND).apply {
    type = "video/mp4"
    putExtra(Intent.EXTRA_STREAM, uri)
    clipData = android.content.ClipData.newRawUri(null, uri)
    addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION)
}, context.getString(R.string.share)).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)

/** Keeps the app going while it exports, and shows how far it is in a notification. */
class ExportService : Service() {
    private val scope = CoroutineScope(SupervisorJob() + Dispatchers.Main)
    private val notices by lazy { Notices(this) }
    private var showing: Job? = null
    /** What the notification says. */
    private var shown = ""
    private var latest = 0

    override fun onBind(intent: Intent?) = null

    override fun onStartCommand(intent: Intent?, flags: Int, startId: Int): Int {
        latest = startId
        if (intent?.action == CANCEL) {
            if (Exports.stage == Exports.Stage.Running) Exports.cancel() else Exports.drop(this)
            if (showing?.isActive != true) stopSelf()
            return START_NOT_STICKY
        }
        // Without an intent, Android has killed the app and started this again.
        if (intent == null) {
            Exports.takeUp(this, opening = false)
            if (Exports.stage != Exports.Stage.Running) { stopSelf(); return START_NOT_STICKY }
        }
        val how = hold()
        Exports.held(how)
        if (how != Exports.Leave.YES) { end(); return START_NOT_STICKY }
        if (showing?.isActive != true) showing = scope.launch { show() }
        return START_STICKY
    }

    /** Asks Android to let the app work out of sight. */
    private fun hold(): Exports.Leave {
        val kind = if (Build.VERSION.SDK_INT >= 35) ServiceInfo.FOREGROUND_SERVICE_TYPE_MEDIA_PROCESSING
            else ServiceInfo.FOREGROUND_SERVICE_TYPE_DATA_SYNC
        return try {
            shown = notices.far
            // Not with ServiceCompat, which doesn't know media processing yet and would leave out the kind altogether.
            startForeground(Notices.RUNNING, notices.running(), kind)
            if (foregroundServiceType != 0) Exports.Leave.YES else Exports.Leave.REFUSED       // it may be ignored without a word
        } catch (e: IllegalStateException) { Rules.refusal(e.message) }
    }

    private suspend fun show() {
        while (Exports.stage == Exports.Stage.Running) {
            val far = notices.far
            if (far != shown) { shown = far; notices.post(Notices.RUNNING, notices.running()) }
            delay(250)      // the system ignores notifications that change more than five times a second
        }
        stopForeground(STOP_FOREGROUND_REMOVE)
        notices.remove(Notices.RUNNING)     // also when Android had taken the foreground away
        stopSelf(latest)                    // unless it was just started for the next one
    }

    /** Ends the service, but not the export. */
    private fun end() {
        showing?.cancel()
        stopForeground(STOP_FOREGROUND_REMOVE)
        stopSelf()
    }

    /** Android allows some hours of this after the app was last on screen, and then wants it to end at once. */
    override fun onTimeout(startId: Int, fgsType: Int) {
        Exports.held(Exports.Leave.TIME)
        end()
    }

    override fun onDestroy() {
        // Still at work, so Android has ended it. It does that to an app that the person has restricted.
        if (showing?.isActive == true) Exports.held(Exports.Leave.REFUSED)
        scope.cancel()
    }

    companion object { const val CANCEL = "cancel" }
}
