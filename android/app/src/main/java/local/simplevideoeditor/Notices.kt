package local.simplevideoeditor

import android.app.Notification
import android.app.PendingIntent
import android.content.Context
import android.content.Intent
import android.text.format.Formatter
import androidx.core.app.NotificationChannelCompat
import androidx.core.app.NotificationCompat
import androidx.core.app.NotificationManagerCompat

/** What notifications say about an export while the app is out of sight. */
class Notices(private val context: Context) {
    private val all = NotificationManagerCompat.from(context)
    private val percent get() = (Exports.progress * 100).toInt()

    init {
        all.createNotificationChannelsCompat(listOf(
            NotificationChannelCompat.Builder(PROGRESS, NotificationManagerCompat.IMPORTANCE_LOW).setName(context.getString(R.string.channel_progress)).build(),
            NotificationChannelCompat.Builder(DONE, NotificationManagerCompat.IMPORTANCE_DEFAULT).setName(context.getString(R.string.channel_done)).build(),
        ))
    }

    /** How far it is, such as "42% · About 2 minutes left". */
    val far: String get() {
        val more = if (!Exports.watched && Exports.leave.stay) context.getString(R.string.export_keep_open) else Exports.left?.let { context.timeLeft(it) }
        return listOfNotNull(context.getString(R.string.percent, percent), more).joinToString(" · ")
    }

    fun running(): Notification = note(PROGRESS)
        .setContentTitle(context.getString(R.string.exporting))
        .setContentText(far)
        .setStyle(NotificationCompat.ProgressStyle().setProgress(percent).setProgressIndeterminate(percent == 0))
        .setShortCriticalText(context.getString(R.string.percent, percent))
        .setRequestPromotedOngoing(true)
        .setOngoing(true).setOnlyAlertOnce(true).setAutoCancel(false)
        .setForegroundServiceBehavior(NotificationCompat.FOREGROUND_SERVICE_IMMEDIATE)
        .addAction(0, context.getString(R.string.cancel),
            PendingIntent.getService(context, 2, Intent(context, ExportService::class.java).setAction(ExportService.CANCEL), FIXED))
        .build()

    fun ended(stage: Exports.Stage) {
        when (stage) {
            is Exports.Stage.Done -> post(NEWS, note(DONE).setContentTitle(context.getString(R.string.ready))
                .setContentText("${clock(stage.video.seconds)} · ${Formatter.formatShortFileSize(context, stage.video.bytes)}")
                .addAction(0, context.getString(R.string.share), PendingIntent.getActivity(context, 1, sharing(context, stage.video.uri), FIXED)).build())
            is Exports.Stage.Failed -> post(NEWS, note(DONE).setContentTitle(context.getString(R.string.export_failed))
                .apply { if (stage.message != context.getString(R.string.export_failed)) say(stage.message) }.build())
            else -> {}
        }
    }

    /** The export stands still until the app is on screen again. */
    fun waiting() = post(NEWS, note(DONE).setContentTitle(context.getString(R.string.export_waiting)).say(context.getString(R.string.export_waiting_why)).build())

    /** Quietly does nothing when notifications are switched off. */
    fun post(id: Int, note: Notification) = try { all.notify(id, note) } catch (_: SecurityException) {}

    fun remove(id: Int) = all.cancel(id)

    private fun note(channel: String) = NotificationCompat.Builder(context, channel)
        .setSmallIcon(R.drawable.ic_notice)
        .setColor(context.getColor(R.color.amber))
        .setContentIntent(PendingIntent.getActivity(context, 0, Intent(context, MainActivity::class.java), FIXED))
        .setAutoCancel(true)

    /** In full, however long it is. */
    private fun NotificationCompat.Builder.say(text: String) = setContentText(text).setStyle(NotificationCompat.BigTextStyle())

    companion object {
        const val RUNNING = 1
        /** The channel for what the person is waiting for. */
        const val DONE = "done"
        /** It has ended, or needs the person. One takes the place of the other. */
        private const val NEWS = 2
        private const val PROGRESS = "progress"
        private const val FIXED = PendingIntent.FLAG_IMMUTABLE or PendingIntent.FLAG_UPDATE_CURRENT

        /** The app is on screen again and shows itself how it is. */
        fun seen(context: Context) = NotificationManagerCompat.from(context).run {
            cancel(NEWS)
            // An app that was killed may have left it behind.
            if (Exports.stage != Exports.Stage.Running) cancel(RUNNING)
        }
    }
}
