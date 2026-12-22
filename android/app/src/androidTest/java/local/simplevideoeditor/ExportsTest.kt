package local.simplevideoeditor

import android.Manifest
import android.accessibilityservice.AccessibilityService
import android.app.Activity
import android.app.ActivityManager
import android.app.Notification
import android.app.NotificationManager
import android.content.ComponentName
import android.content.ContentValues
import android.content.Intent
import android.os.Build
import android.os.Handler
import android.os.Looper
import android.os.Messenger
import android.os.ParcelFileDescriptor
import android.provider.MediaStore
import androidx.core.content.IntentCompat
import androidx.core.net.toUri
import androidx.test.ext.junit.runners.AndroidJUnit4
import androidx.test.platform.app.InstrumentationRegistry
import java.io.File
import java.io.RandomAccessFile
import java.util.concurrent.CompletableFuture
import java.util.concurrent.TimeUnit
import org.junit.After
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNotEquals
import org.junit.Assert.assertTrue
import org.junit.Before
import org.junit.Test
import org.junit.runner.RunWith

/** An export as the person sees it: its notification, what happens when they leave the app, and how it ends. */
@RunWith(AndroidJUnit4::class)
class ExportsTest {
    private val tests = InstrumentationRegistry.getInstrumentation()
    private val app = Look.app
    private val notices = app.getSystemService(NotificationManager::class.java)
    private val copies = File(app.cacheDir, "copies").apply { mkdirs() }
    private lateinit var window: Activity

    @Before fun open() {
        Bridge.build()
        if (Build.VERSION.SDK_INT >= 33) tests.uiAutomation.grantRuntimePermission(app.packageName, Manifest.permission.POST_NOTIFICATIONS)
        notices.cancelAll()
        window = tests.startActivitySync(Intent(app, MainActivity::class.java).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK))
        until("the app is on screen") { Exports.watched }
    }

    @After fun close() {
        tests.runOnMainSync { Exports.cancel(); window.finishAndRemoveTask() }
        until("nothing goes on") { Exports.stage != Exports.Stage.Running && service() == null }
        (Exports.stage as? Exports.Stage.Done)?.let { app.contentResolver.delete(it.video.uri, null, null) }
        tests.runOnMainSync { Exports.clear() }
        notices.cancelAll()
    }

    private fun shot(file: File, start: Double, end: Double) =
        Shot(path = file.toUri().toString(), title = file.name, start = start, end = end, sourceDuration = 20.0, sourceSize = file.length())

    private fun start(vararg shots: Shot) = tests.runOnMainSync { Exports.start(app, copies, shots.toList(), Choice(lines = 480)) }

    /** Long enough to look around. */
    private fun startLong() = Look.asset("camera.mp4").let { start(shot(it, 0.0, 19.0), shot(it, 0.5, 19.5), shot(it, 0.0, 19.0)) }

    private fun until(what: String, seconds: Int = 10, done: () -> Boolean) {
        val end = System.nanoTime() + seconds * 1_000_000_000L
        while (!done()) {
            if (System.nanoTime() > end) throw AssertionError("Not in $seconds s: $what. The export is ${Exports.stage} at ${Exports.progress}")
            Thread.sleep(20)
        }
    }

    @Suppress("DEPRECATION")    // still tells an app about its own
    private fun service() = app.getSystemService(ActivityManager::class.java).getRunningServices(100).firstOrNull { it.service.className == ExportService::class.java.name }
    private fun notice(id: Int): Notification? = notices.activeNotifications.firstOrNull { it.id == id }?.notification
    private fun Notification.says(key: String) = extras.getCharSequence(key)?.toString()

    private fun shell(command: String) = ParcelFileDescriptor.AutoCloseInputStream(tests.uiAutomation.executeShellCommand(command)).bufferedReader().use { it.readText() }

    /** This app's videos in the gallery, unfinished ones too: name to whether it is unfinished. */
    private fun gallery() = app.contentResolver.query(MediaStore.setIncludePending(MediaStore.Video.Media.EXTERNAL_CONTENT_URI),
        arrayOf(MediaStore.Video.Media.DISPLAY_NAME, MediaStore.Video.Media.IS_PENDING),
        "${MediaStore.Video.Media.OWNER_PACKAGE_NAME} = ?", arrayOf(app.packageName), null)!!.use { c ->
        buildList { while (c.moveToNext()) add(c.getString(0) to (c.getInt(1) == 1)) }
    }

    private fun checkLong(before: List<Pair<String, Boolean>>) {
        val video = (Exports.stage as Exports.Stage.Done).video
        assertEquals(before + (video.name to false), gallery())
        assertEquals(57.0, Look.length(video.uri, "video/"), 0.05)
        assertEquals(57.0, Look.length(video.uri, "audio/"), 0.05)
        assertEquals((0 until 570).toList() + (15 until 585) + (0 until 570), Look.frames(video.uri).map { it.number })
    }

    @Test fun showsHowFarItIs() {
        val before = gallery()
        startLong()
        until("the service is in the foreground") { service()?.foreground == true }
        until("there is a notification") { notice(1) != null }
        if (Build.VERSION.SDK_INT >= 34) {
            val kind = if (Build.VERSION.SDK_INT >= 35) 0x2000 else 1       // media processing, or data sync before that
            val seen = Regex("types=(?:0x)?([0-9A-Fa-f]+)").find(shell("dumpsys activity services ${app.packageName}"))
            assertEquals(kind, seen!!.groupValues[1].toInt(16))
        }
        assertTrue(notice(1)!!.flags and Notification.FLAG_FOREGROUND_SERVICE != 0)
        assertEquals(app.getString(R.string.exporting), notice(1)!!.says(Notification.EXTRA_TITLE))
        val seen = LinkedHashSet<Int>()
        until("it is finished", 90) {
            notice(1)?.says(Notification.EXTRA_TEXT)?.let { seen += it.removeSuffix("%").toInt() }
            Exports.stage != Exports.Stage.Running
        }
        assertTrue("$seen", seen.size > 4 && seen.toList() == seen.sorted())
        checkLong(before)
        until("the service has gone") { service() == null }
        // The person saw it finish.
        until("no notification is left") { notices.activeNotifications.isEmpty() }
    }

    @Test fun goesOnOutOfSight() {
        val before = gallery()
        startLong()
        until("the service is in the foreground") { service()?.foreground == true }
        tests.uiAutomation.performGlobalAction(AccessibilityService.GLOBAL_ACTION_HOME)
        until("the app is out of sight") { !Exports.watched }
        assertTrue("already at ${Exports.progress}", Exports.progress < 0.9f)
        until("it is finished", 90) { Exports.stage != Exports.Stage.Running }
        checkLong(before)
        until("a notification says so") { notice(2) != null }
        assertEquals(app.getString(R.string.ready), notice(2)!!.says(Notification.EXTRA_TITLE))
        assertTrue(notice(2)!!.says(Notification.EXTRA_TEXT)!!, notice(2)!!.says(Notification.EXTRA_TEXT)!!.startsWith("0:57 · "))
        assertEquals(app.getString(R.string.share), notice(2)!!.actions.single().title)
        until("only that is left") { notice(1) == null && service() == null }
        shell("am start -n ${app.packageName}/${MainActivity::class.java.name}")
        until("the app is on screen") { Exports.watched }
        until("the notification has gone") { notice(2) == null }
        assertTrue("the app says it now", Exports.stage is Exports.Stage.Done)
    }

    @Test fun cancelsFromTheNotification() {
        val before = gallery()
        startLong()
        until("there is a notification") { notice(1) != null }
        until("it has begun") { Exports.progress > 0.05f }
        assertEquals("an unfinished video", before.size + 1, gallery().size)
        notice(1)!!.actions.single().let { assertEquals(app.getString(R.string.cancel), it.title); it.actionIntent.send() }
        until("it has stopped") { Exports.stage == Exports.Stage.None }
        assertEquals(before, gallery())
        until("nothing is left") { service() == null && notices.activeNotifications.isEmpty() }
        // And everything is ready for another.
        start(shot(Look.asset("camera.mp4"), 2.0, 4.0))
        until("the next is finished", 60) { Exports.stage is Exports.Stage.Done }
    }

    @Test fun saysWhatWentWrong() {
        val before = gallery()
        tests.runOnMainSync { Exports.watched = false }
        start(shot(Look.asset("camera.mp4"), 2.0, 4.0), shot(File("/nowhere.mp4"), 1.0, 2.0))
        until("it has failed") { Exports.stage is Exports.Stage.Failed }
        val lost = app.getString(R.string.missing_footage, "nowhere.mp4")
        assertEquals(lost, (Exports.stage as Exports.Stage.Failed).message)
        assertEquals("file:///nowhere.mp4", (Exports.stage as Exports.Stage.Failed).missing?.path)
        until("a notification says so") { notice(2) != null }
        assertEquals(app.getString(R.string.export_failed), notice(2)!!.says(Notification.EXTRA_TITLE))
        assertEquals(lost, notice(2)!!.says(Notification.EXTRA_TEXT))
        until("only that is left") { notice(1) == null && service() == null }
        assertEquals(before, gallery())

        // Half of this one can't be read, which only shows on the way.
        val broken = File(app.cacheDir, "broken.mp4")
        Look.asset("camera.mp4").copyTo(broken, overwrite = true)
        RandomAccessFile(broken, "rw").use { f -> f.seek(broken.length() / 2); f.write(ByteArray((broken.length() / 4).toInt()) { -1 }) }
        tests.runOnMainSync { Exports.clear() }
        start(shot(broken, 0.0, 19.0))
        until("it has failed", 100) { Exports.stage is Exports.Stage.Failed }      // the library gives up after a minute without anything new
        val words = listOf(R.string.export_failed, R.string.check_failed).map(app::getString)
        assertTrue((Exports.stage as Exports.Stage.Failed).message in words)
        assertEquals(before, gallery())
        broken.delete()
    }

    @Test fun clearsUpAfterOneThatWasCutShort() {
        val before = gallery()
        app.contentResolver.insert(MediaStore.Video.Media.EXTERNAL_CONTENT_URI, ContentValues().apply {
            put(MediaStore.Video.Media.DISPLAY_NAME, "Unfinished.mp4")
            put(MediaStore.Video.Media.MIME_TYPE, "video/mp4")
            put(MediaStore.Video.Media.IS_PENDING, 1)
        })
        assertEquals(before.size + 1, gallery().size)
        start(shot(Look.asset("camera.mp4"), 2.0, 4.0))
        until("it is finished", 60) { Exports.stage is Exports.Stage.Done }
        assertEquals(before + ((Exports.stage as Exports.Stage.Done).video.name to false), gallery())
    }

    @Test fun sharingLetsTheOtherAppIn() {
        start(shot(Look.asset("camera.mp4"), 2.0, 4.0))
        until("it is finished", 60) { Exports.stage is Exports.Stage.Done }
        val video = (Exports.stage as Exports.Stage.Done).video
        assertEquals("the other app can't read it by itself", -1, length(Intent("look").putExtra(Intent.EXTRA_STREAM, video.uri)))
        val sheet = sharing(app, video.uri)
        assertEquals(Intent.ACTION_CHOOSER, sheet.action)
        // What the share sheet starts once an app is chosen.
        val shared = IntentCompat.getParcelableExtra(sheet, Intent.EXTRA_INTENT, Intent::class.java)!!
        assertEquals("video/mp4", shared.type)
        assertEquals(video.bytes.toInt(), length(shared))
    }

    /** How long another app finds the video that [intent] brings it. */
    private fun length(intent: Intent): Int {
        val answer = CompletableFuture<Int>()
        val messenger = Messenger(Handler(Looper.getMainLooper()) { m ->
            assertNotEquals(android.os.Process.myUid(), m.arg2)
            answer.complete(m.arg1)
        })
        val other = ComponentName(tests.context.packageName, Receiver::class.java.name)
        tests.runOnMainSync { window.startActivity(Intent(intent).setComponent(other).putExtra("answer", messenger)) }
        return answer.get(20, TimeUnit.SECONDS)
    }
}
