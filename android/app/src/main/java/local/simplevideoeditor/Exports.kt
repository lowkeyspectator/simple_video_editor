package local.simplevideoeditor

import android.app.Notification
import android.app.PendingIntent
import android.app.Service
import android.content.Context
import android.content.Intent
import android.content.pm.ServiceInfo
import android.net.Uri
import android.os.Build
import android.os.PowerManager
import android.text.format.Formatter
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableFloatStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue
import androidx.core.app.NotificationChannelCompat
import androidx.core.app.NotificationCompat
import androidx.core.app.NotificationManagerCompat
import androidx.core.content.ContextCompat
import java.io.File
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.cancel
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch

/** The export under way. It belongs to the app rather than a screen, so it carries on while the person does something else. */
object Exports {
    sealed interface Stage {
        data object None : Stage
        data object Running : Stage
        class Done(val video: Finished) : Stage
        /** [missing] is a clip whose video has to be found first. */
        class Failed(val message: String, val missing: Shot? = null) : Stage
    }

    var stage by mutableStateOf<Stage>(Stage.None)
        private set
    var progress by mutableFloatStateOf(0f)
        private set
    /** Whether the app is on screen. When it isn't, a notification tells that the video is ready. */
    var watched = false

    private val scope = CoroutineScope(SupervisorJob() + Dispatchers.Main.immediate)
    private var job: Job? = null
    private var excuse: String? = null

    fun start(context: Context, copies: File, shots: List<Shot>, choice: Choice, finish: Finish = Finish()) {
        if (stage == Stage.Running) return
        val app = context.applicationContext
        progress = 0f
        excuse = null
        stage = Stage.Running
        job = scope.launch {
            stage = try {
                Stage.Done(Exporter(app, copies).export(shots, choice, finish) { progress = it })
            } catch (_: CancellationException) {
                excuse?.let { Stage.Failed(it) } ?: Stage.None
            } catch (e: Exception) {
                Stage.Failed((e as? Trouble)?.message ?: app.getString(R.string.export_failed), (e as? Missing)?.shots?.first())
            }
        }
        // Without this the system may stop the app as soon as it is out of sight.
        runCatching { ContextCompat.startForegroundService(app, Intent(app, ExportService::class.java)) }
    }

    /** [why] is what to tell the person when it wasn't them who stopped it. */
    fun cancel(why: String? = null) {
        excuse = why
        job?.cancel()
    }

    fun clear() { if (stage != Stage.Running) stage = Stage.None }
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
    private var awake: PowerManager.WakeLock? = null

    override fun onBind(intent: Intent?) = null

    override fun onStartCommand(intent: Intent?, flags: Int, startId: Int): Int {
        if (intent?.action == CANCEL) {
            Exports.cancel()
            if (awake == null) stopSelf()
            return START_NOT_STICKY
        }
        channels()
        val kind = if (Build.VERSION.SDK_INT >= 35) ServiceInfo.FOREGROUND_SERVICE_TYPE_MEDIA_PROCESSING
            else ServiceInfo.FOREGROUND_SERVICE_TYPE_DATA_SYNC
        try {
            // Not with ServiceCompat, which doesn't know media processing yet and would leave out the kind altogether.
            startForeground(RUNNING, running(percent()), kind)
        } catch (_: IllegalStateException) {
            // The system won't have it now. The export still goes on for as long as the app is open.
            stopSelf()
            return START_NOT_STICKY
        }
        if (awake == null) {
            awake = getSystemService(PowerManager::class.java).newWakeLock(PowerManager.PARTIAL_WAKE_LOCK, "highlights:export")
                .apply { acquire(6 * 60 * 60 * 1000L) }
            scope.launch {
                var shown = percent()
                while (Exports.stage == Exports.Stage.Running) {
                    if (percent() != shown) { shown = percent(); post(RUNNING, running(shown)) }
                    delay(250)      // the system ignores notifications that change more than five times a second
                }
                finish(Exports.stage)
            }
        }
        return START_NOT_STICKY
    }

    /** Android allows a few hours of this a day, and then wants it to end at once. */
    override fun onTimeout(startId: Int, fgsType: Int) {
        val why = getString(R.string.export_too_long)
        Exports.cancel(why)
        finish(Exports.stage.takeIf { it != Exports.Stage.Running } ?: Exports.Stage.Failed(why))
    }

    override fun onDestroy() {
        scope.cancel()
        awake?.takeIf { it.isHeld }?.release()
    }

    private fun finish(stage: Exports.Stage) {
        scope.cancel()
        stopForeground(STOP_FOREGROUND_REMOVE)
        if (!Exports.watched) when (stage) {
            is Exports.Stage.Done -> post(FINISHED, note(DONE).setContentTitle(getString(R.string.ready))
                .setContentText("${clock(stage.video.seconds)} · ${Formatter.formatShortFileSize(this, stage.video.bytes)}")
                .addAction(0, getString(R.string.share), PendingIntent.getActivity(this, 1, sharing(this, stage.video.uri), FIXED)).build())
            is Exports.Stage.Failed -> post(FINISHED, note(DONE).setContentTitle(getString(R.string.export_failed))
                .apply { if (stage.message != getString(R.string.export_failed)) setContentText(stage.message).setStyle(NotificationCompat.BigTextStyle()) }.build())
            else -> {}
        }
        stopSelf()
    }

    private fun percent() = (Exports.progress * 100).toInt()

    private fun running(percent: Int): Notification = note(PROGRESS)
        .setContentTitle(getString(R.string.exporting))
        .setContentText(getString(R.string.percent, percent))
        .setStyle(NotificationCompat.ProgressStyle().setProgress(percent).setProgressIndeterminate(percent == 0))
        .setShortCriticalText(getString(R.string.percent, percent))
        .setRequestPromotedOngoing(true)
        .setOngoing(true).setOnlyAlertOnce(true).setAutoCancel(false)
        .setForegroundServiceBehavior(NotificationCompat.FOREGROUND_SERVICE_IMMEDIATE)
        .addAction(0, getString(R.string.cancel), PendingIntent.getService(this, 2, Intent(this, ExportService::class.java).setAction(CANCEL), FIXED))
        .build()

    private fun note(channel: String) = NotificationCompat.Builder(this, channel)
        .setSmallIcon(R.drawable.ic_notice)
        .setColor(getColor(R.color.amber))
        .setContentIntent(PendingIntent.getActivity(this, 0, Intent(this, MainActivity::class.java), FIXED))
        .setAutoCancel(true)

    /** Quietly does nothing when notifications are switched off. */
    private fun post(id: Int, note: Notification) = try { NotificationManagerCompat.from(this).notify(id, note) } catch (_: SecurityException) {}

    private fun channels() = NotificationManagerCompat.from(this).createNotificationChannelsCompat(listOf(
        NotificationChannelCompat.Builder(PROGRESS, NotificationManagerCompat.IMPORTANCE_LOW).setName(getString(R.string.channel_progress)).build(),
        NotificationChannelCompat.Builder(DONE, NotificationManagerCompat.IMPORTANCE_DEFAULT).setName(getString(R.string.channel_done)).build(),
    ))

    companion object {
        private const val CANCEL = "cancel"
        private const val PROGRESS = "progress"
        private const val DONE = "done"
        private const val RUNNING = 1
        private const val FINISHED = 2
        private const val FIXED = PendingIntent.FLAG_IMMUTABLE or PendingIntent.FLAG_UPDATE_CURRENT

        /** The app is on screen again and shows itself how the export went. */
        fun seen(context: Context) = NotificationManagerCompat.from(context).cancel(FINISHED)
    }
}
