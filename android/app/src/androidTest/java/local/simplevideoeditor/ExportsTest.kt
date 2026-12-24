package local.simplevideoeditor

import android.Manifest
import android.accessibilityservice.AccessibilityService
import android.app.Activity
import android.app.ActivityManager
import android.app.Application
import android.app.ApplicationExitInfo
import android.app.Notification
import android.app.NotificationManager
import android.content.ComponentName
import android.content.ContentValues
import android.content.Context
import android.content.Intent
import android.graphics.ImageFormat
import android.media.ImageReader
import android.media.metrics.LogSessionId
import android.os.Build
import android.os.Handler
import android.os.Looper
import android.os.Messenger
import android.os.ParcelFileDescriptor
import android.provider.MediaStore
import androidx.annotation.OptIn
import androidx.core.content.IntentCompat
import androidx.core.net.toUri
import androidx.lifecycle.SavedStateHandle
import androidx.lifecycle.ViewModelProvider
import androidx.lifecycle.ViewModelStore
import androidx.media3.common.Format
import androidx.media3.common.util.UnstableApi
import androidx.media3.transformer.Codec
import androidx.test.ext.junit.runners.AndroidJUnit4
import androidx.test.platform.app.InstrumentationRegistry
import java.io.File
import java.io.RandomAccessFile
import java.util.concurrent.CompletableFuture
import java.util.concurrent.CountDownLatch
import java.util.concurrent.TimeUnit
import org.junit.After
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNotEquals
import org.junit.Assert.assertNull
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
    private val diary = Diary(app)
    private val usualWaits = Exports.waits
    private val usualClock = Exports.clock
    private val usualReason = died
    private lateinit var usualEncoders: (Codec.EncoderFactory) -> Codec.EncoderFactory
    private val gate = CountDownLatch(1)

    @Before fun begin() {
        Bridge.build()
        usualEncoders = Render.around
        if (Build.VERSION.SDK_INT >= 33) tests.uiAutomation.grantRuntimePermission(app.packageName, Manifest.permission.POST_NOTIFICATIONS)
        // Somebody may have used the app before.
        notices.cancelAll()
        diary.run { underway = null; end = null; killed = null }
        sweep(app)
        open()
    }

    @After fun end() {
        gate.countDown()
        close()
        tests.runOnMainSync { Exports.cancel() }
        until("nothing goes on") { Exports.stage != Exports.Stage.Running && service() == null }
        if (video() != null) deleteVideo()
        tests.runOnMainSync { Exports.clear() }
        until("nothing is written down") { diary.end == null && diary.underway == null }
        diary.killed = null
        Exports.waits = usualWaits
        Exports.clock = usualClock
        died = usualReason
        Render.around = usualEncoders
        notices.cancelAll()
    }

    /** A new window. */
    private fun open() {
        window = tests.startActivitySync(Intent(app, MainActivity::class.java).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK))
        until("the app is on screen") { Exports.watched }
    }

    /** As if it had been swiped away. */
    private fun close() {
        tests.runOnMainSync { window.finishAndRemoveTask() }
        until("the window has gone") { !Exports.watched }
    }

    private fun goHome() {
        tests.uiAutomation.performGlobalAction(AccessibilityService.GLOBAL_ACTION_HOME)
        until("the app is out of sight") { !Exports.watched }
    }

    private fun comeBack() {
        shell("am start -n ${app.packageName}/${MainActivity::class.java.name}")
        until("the app is on screen") { Exports.watched }
    }

    private val editor get() = ViewModelProvider(window as MainActivity)[Editor::class.java]

    private fun shot(file: File, start: Double, end: Double) =
        Shot(path = file.toUri().toString(), title = file.name, start = start, end = end, sourceDuration = 20.0, sourceSize = file.length())

    private fun start(vararg shots: Shot) = tests.runOnMainSync { Exports.start(app, copies, shots.toList(), Choice(lines = 480)) }

    private fun long() = Look.asset("camera.mp4").let { arrayOf(shot(it, 0.0, 19.0), shot(it, 0.5, 19.5), shot(it, 0.0, 19.0)) }

    /** Long enough to look around. */
    private fun startLong() = start(*long())

    private val short get() = shot(Look.asset("camera.mp4"), 2.0, 4.0)

    /** An export that stands still until the gate opens, so that it doesn't matter how fast the phone is. */
    private fun startShut() { shut(); start(short) }
    private fun shut() = encoding { gate.await() }

    /** [first] is done each time before the library gets a video encoder. */
    private fun encoding(first: () -> Unit) { Render.around = { Encoders(usualEncoders(it), first) } }

    @OptIn(UnstableApi::class)
    private class Encoders(private val usual: Codec.EncoderFactory, private val first: () -> Unit) : Codec.EncoderFactory {
        override fun createForAudioEncoding(format: Format, session: LogSessionId?): Codec = usual.createForAudioEncoding(format, session)
        override fun createForVideoEncoding(format: Format, session: LogSessionId?): Codec { first(); return usual.createForVideoEncoding(format, session) }
        override fun isVideoFormatSupported(format: Format) = usual.isVideoFormatSupported(format)
        override fun audioNeedsEncoding() = usual.audioNeedsEncoding()
        override fun videoNeedsEncoding() = usual.videoNeedsEncoding()
    }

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

    private fun leaveUnfinished() = app.contentResolver.insert(MediaStore.Video.Media.EXTERNAL_CONTENT_URI, ContentValues().apply {
        put(MediaStore.Video.Media.DISPLAY_NAME, "Unfinished.mp4")
        put(MediaStore.Video.Media.MIME_TYPE, "video/mp4")
        put(MediaStore.Video.Media.IS_PENDING, 1)
    })

    /** What is found when the app was killed after [starts] starts of an export. [alone] is the run of the phone in which it was out of sight then. */
    private fun cutShort(starts: Int, alone: Int? = null, vararg shots: Shot = long()) {
        close()
        leaveUnfinished()
        diary.underway = Underway(shots.toList(), Choice(lines = 480), Finish(), copies.path, System.currentTimeMillis(), starts, alone)
    }

    /** What the last export made, if it is finished. */
    private fun video() = (Exports.stage as? Exports.Stage.Done)?.video
    private fun deleteVideo() { app.contentResolver.delete(video()!!.uri, null, null) }
    /** Whether the export keeps the phone awake. Further down, the same list has a log with older ones. */
    private fun awake() = shell("dumpsys power").lines().any { "PARTIAL_WAKE_LOCK" in it && "highlights:export" in it }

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
        val texts = LinkedHashSet<String>()
        until("it is finished", 90) {
            notice(1)?.says(Notification.EXTRA_TEXT)?.let { texts += it }
            Exports.stage != Exports.Stage.Running
        }
        val seen = texts.map { it.substringBefore('%').toInt() }.distinct()
        assertTrue("$seen", seen.size > 4 && seen == seen.sorted())
        assertTrue("$texts", texts.any { "% · " in it })        // the time left, in whichever words
        assertFalse(Exports.restarted)
        assertNull(Exports.left)
        checkLong(before)
        until("the service has gone") { service() == null }
        // The person saw it finish.
        until("no notification is left") { notices.activeNotifications.isEmpty() }
    }

    @Test fun goesOnOutOfSight() {
        val before = gallery()
        startLong()
        until("the service is in the foreground") { service()?.foreground == true }
        goHome()
        assertTrue("already at ${Exports.progress}", Exports.progress < 0.9f)
        until("it is finished", 90) { Exports.stage != Exports.Stage.Running }
        checkLong(before)
        until("a notification says so") { notice(2) != null }
        assertEquals(app.getString(R.string.ready), notice(2)!!.says(Notification.EXTRA_TITLE))
        assertTrue(notice(2)!!.says(Notification.EXTRA_TEXT)!!, notice(2)!!.says(Notification.EXTRA_TEXT)!!.startsWith("0:57 · "))
        assertEquals(app.getString(R.string.share), notice(2)!!.actions.single().title)
        until("only that is left") { notice(1) == null && service() == null }
        comeBack()
        until("the notification has gone") { notice(2) == null }
        assertTrue("the app says it now", Exports.stage is Exports.Stage.Done)
        assertTrue(editor.exporting)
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
        // While somebody looks on, nothing else can be the reason.
        tests.runOnMainSync { Exports.clear(); Exports.watched = true }
        start(shot(broken, 0.0, 19.0))
        until("it has failed", 100) { Exports.stage is Exports.Stage.Failed }      // the library gives up after a minute without anything new
        val words = listOf(R.string.export_failed, R.string.check_failed).map(app::getString)
        assertTrue((Exports.stage as Exports.Stage.Failed).message in words)
        assertEquals(before, gallery())
        broken.delete()
    }

    @Test fun clearsUpAfterOneThatWasCutShort() {
        val before = gallery()
        leaveUnfinished()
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

    @Test fun beginsAgainAfterTheAppWasKilled() {
        val before = gallery()
        shut()
        cutShort(starts = 1, shots = arrayOf(short))
        open()
        assertEquals(Exports.Stage.Running, Exports.stage)
        assertTrue(Exports.restarted && editor.exporting)
        until("the app can be left") { Exports.leave == Exports.Leave.YES && service()?.foreground == true }
        assertEquals(2, diary.underway!!.starts)
        gate.countDown()
        until("it is finished", 60) { Exports.stage != Exports.Stage.Running }
        assertEquals("only the new one is there", before + (video()!!.name to false), gallery())
        assertEquals(2.0, video()!!.seconds, 0.1)
        assertNull(diary.underway)
        assertNull(Exports.left)
    }

    /**
     * The screen shows who does the work as soon as an export runs. Nothing may be left of the export before then, and no other
     * thread may be the first to touch it, or the app crashes now and then.
     */
    @Test fun knowsNothingYetWhenItBegins() {
        shut()
        lateinit var known: List<Any?>
        tests.runOnMainSync {
            Hardware.graphics = Worker.CHIP
            Hardware.video = Worker.CHIP
            Exports.start(app, copies, listOf(short), Choice(lines = 480))
            known = listOf(Exports.stage, Hardware.graphics, Hardware.video)
        }
        assertEquals(listOf(Exports.Stage.Running, null, null), known)
    }

    @Test fun givesUpAfterTheThirdStart() {
        val before = gallery()
        cutShort(starts = 3)
        open()
        assertEquals(app.getString(R.string.export_gave_up), (Exports.stage as Exports.Stage.Failed).message)
        assertTrue(editor.exporting)
        until("nothing is left of it") { gallery() == before && diary.underway == null }
        assertNull(service())
        assertTrue("the person sees it", notices.activeNotifications.isEmpty())
        // Pressing the button is a new start.
        tests.runOnMainSync { Exports.clear() }
        startShut()
        until("it is written down") { diary.underway?.starts == 1 }
        assertFalse(Exports.restarted)
    }

    @Test fun leavesOneThatThePersonStopped() {
        val before = gallery()
        cutShort(starts = 1, alone = app.boot)
        died = { _, _ -> ApplicationExitInfo.REASON_USER_REQUESTED }
        val home = File(app.cacheDir, "stopped-test").apply { deleteRecursively() }
        Store(home).save(listOf(short), Finish())
        withEditor(home) { e ->
            until("it says so") { e.message != null }
            assertEquals(app.getString(R.string.export_stopped), e.message!!.text)
            assertTrue(Exports.stage == Exports.Stage.None && !e.exporting)
            until("nothing is left of it") { gallery() == before && diary.underway == null }
            assertNull("that says nothing about the system", diary.killed)
            tests.runOnMainSync { e.message!!.actions.single().run() }
            assertTrue(e.exporting && e.message == null)
            until("there is something to choose") { e.options != null }
        }
        home.deleteRecursively()
    }

    /** An app with its own list, without a window. */
    private fun withEditor(home: File, test: (Editor) -> Unit) {
        val store = ViewModelStore()
        lateinit var editor: Editor
        tests.runOnMainSync {
            editor = Editor(app.applicationContext as Application, SavedStateHandle(), home, app.getSharedPreferences("exports-test", Context.MODE_PRIVATE))
            store.put("editor", editor)
        }
        try { test(editor) } finally { tests.runOnMainSync { store.clear() }; app.deleteSharedPreferences("exports-test") }
    }

    @Test fun showsItInANewWindow() {
        startShut()
        until("the app can be left") { Exports.leave == Exports.Leave.YES }
        close()
        open()
        assertTrue("it goes on", Exports.stage == Exports.Stage.Running && !Exports.restarted)
        assertTrue(editor.exporting)
        close()
        gate.countDown()
        until("it is finished", 60) { Exports.stage is Exports.Stage.Done }
        until("a notification says so") { notice(2) != null }
        open()
        assertTrue(Exports.stage is Exports.Stage.Done && editor.exporting)
        until("the notification has gone") { notice(2) == null }
    }

    @Test fun remembersHowItEndedUntilThePersonHasSeenIt() {
        start(short)
        until("it is finished", 60) { Exports.stage is Exports.Stage.Done }
        val video = video()!!
        val end = diary.end as Exports.Stage.Done
        assertEquals(listOf(video.uri, video.name, video.bytes, video.seconds), listOf(end.video.uri, end.video.name, end.video.bytes, end.video.seconds))
        tests.runOnMainSync { Exports.clear() }
        until("it is forgotten") { diary.end == null }
        // The app was killed before anybody saw it.
        close()
        diary.end = end
        open()
        assertEquals(video.uri, video()!!.uri)
        assertTrue(editor.exporting)
        // Somebody has deleted the video since.
        tests.runOnMainSync { Exports.clear() }
        until("it is forgotten") { diary.end == null }
        close()
        app.contentResolver.delete(video.uri, null, null)
        diary.end = end
        open()
        assertTrue(Exports.stage == Exports.Stage.None && !editor.exporting)
        diary.end = null
    }

    /** Somebody may leave the app in the very moment when it ends. That must not bring it back. */
    @Test fun isOverForGood() {
        startShut()
        goHome()
        gate.countDown()
        var times = 0
        while (Exports.stage == Exports.Stage.Running) {
            tests.runOnMainSync { Exports.held(if (times++ % 2 == 0) Exports.Leave.ASKING else Exports.Leave.YES) }
            if (Exports.progress < 0.97f) Thread.sleep(20)      // and as often as possible at the end
        }
        deleteVideo()
        // This is written after everything else.
        tests.runOnMainSync { Exports.clear() }
        until("everything is written down") { diary.end == null }
        assertNull("it would begin again", diary.underway)
    }

    @Test fun noticesThatThePersonRestrictsTheApp() {
        startShut()
        until("the app can be left") { Exports.leave == Exports.Leave.YES }
        try {
            shell("cmd appops set ${app.packageName} RUN_ANY_IN_BACKGROUND ignore")
            until("it is noticed") { Exports.leave == Exports.Leave.RESTRICTED }
            goHome()
            until("the notification says so") { notice(1)?.says(Notification.EXTRA_TEXT)?.endsWith("% · ${app.getString(R.string.export_keep_open)}") == true }
            assertNull("nobody can count on it", diary.underway!!.alone)
        } finally { shell("cmd appops set ${app.packageName} RUN_ANY_IN_BACKGROUND allow") }
        comeBack()
        until("the app can be left again") { Exports.leave == Exports.Leave.YES && service()?.foreground == true }
        assertEquals(Exports.Stage.Running, Exports.stage)
    }

    @Test fun remembersASystemThatKills() {
        cutShort(starts = 1, alone = app.boot)
        open()
        until("it has learned") { Exports.leave == Exports.Leave.STOPPED }
        tests.runOnMainSync { Exports.cancel() }
        until("it has stopped") { Exports.stage == Exports.Stage.None }
        // The next one finishes while somebody looks on. That proves nothing.
        start(short)
        until("the next is finished", 60) { Exports.stage is Exports.Stage.Done }
        assertTrue(Rules.stops(diary.killed, System.currentTimeMillis()))
        deleteVideo()
        startShut()
        until("the app should stay open") { Exports.leave == Exports.Leave.STOPPED }
        goHome()
        until("the notification says so") { notice(1)?.says(Notification.EXTRA_TEXT)?.endsWith("% · ${app.getString(R.string.export_keep_open)}") == true }
        until("it is written down") { diary.underway?.alone == app.boot }
        gate.countDown()
        until("it is finished", 60) { Exports.stage is Exports.Stage.Done }
        assertNull("this one has got through", diary.killed)
    }

    @Test fun doesNotBlameTheSystemForTheRest() {
        // The phone was started again, the app was on screen, or it crashed.
        for ((alone, reason) in listOf(app.boot - 1 to null, null to ApplicationExitInfo.REASON_SIGNALED, app.boot to ApplicationExitInfo.REASON_CRASH)) {
            cutShort(starts = 1, alone = alone)
            died = { _, _ -> reason }
            open()
            until("the app can be left") { Exports.leave == Exports.Leave.YES }
            assertNull(diary.killed)
            tests.runOnMainSync { Exports.cancel() }
            until("it has stopped") { Exports.stage == Exports.Stage.None && service() == null }
        }
    }

    @Test fun asksForTheAppWhenAndroidEndsItsService() {
        startShut()
        until("the app can be left") { Exports.leave == Exports.Leave.YES }
        goHome()
        tests.runOnMainSync { Exports.held(Exports.Leave.TIME) }
        until("a notification asks for the app") { notice(2)?.says(Notification.EXTRA_TITLE) == app.getString(R.string.export_waiting) }
        assertEquals("one that makes a sound", "done", notice(2)!!.channelId)
        assertTrue(Exports.leave == Exports.Leave.TIME && Exports.stage == Exports.Stage.Running)
        comeBack()
        until("the notification has gone") { notice(2) == null }
        until("the app can be left again") { Exports.leave == Exports.Leave.YES }

        goHome()
        app.stopService(Intent(app, ExportService::class.java))
        until("a notification asks for the app") { notice(2) != null && notice(1) == null && service() == null }
        assertEquals(Exports.Leave.REFUSED, Exports.leave)
        assertTrue("the phone doesn't fall asleep over it", awake())
        // Nobody comes, and it gets there all the same.
        gate.countDown()
        until("it is finished", 60) { Exports.stage is Exports.Stage.Done }
        until("a notification says so without the service") { notice(2)?.says(Notification.EXTRA_TITLE) == app.getString(R.string.ready) }
        assertNull(service())
        until("the phone may sleep") { !awake() }
    }

    @Test fun beginsAgainWhenAnotherAppHasTheVideoChip() {
        val before = gallery()
        var taken = true
        encoding { check(!taken) }
        // Nobody takes it from an app on screen.
        start(short)
        until("it has failed", 30) { Exports.stage is Exports.Stage.Failed }
        assertEquals(app.getString(R.string.export_failed), (Exports.stage as Exports.Stage.Failed).message)

        fun startOutOfSight() { tests.runOnMainSync { Exports.clear(); Exports.watched = false }; start(short) }
        startOutOfSight()
        until("it waits", 30) { Exports.restarted }
        assertTrue(Exports.stage == Exports.Stage.Running && Exports.progress == 0f)
        taken = false
        until("it is finished", 60) { Exports.stage is Exports.Stage.Done }
        deleteVideo()

        // It doesn't wait any longer once the person looks on.
        taken = true
        Exports.waits = listOf(1000)
        startOutOfSight()
        until("it waits", 30) { Exports.restarted }
        taken = false
        tests.runOnMainSync { Exports.watched = true }
        until("it is finished", 60) { Exports.stage is Exports.Stage.Done }
        deleteVideo()

        taken = true
        Exports.waits = listOf(0, 0)
        startOutOfSight()
        until("it has failed", 60) { Exports.stage is Exports.Stage.Failed }
        assertTrue(Exports.restarted)
        until("a notification says so") { notice(2)?.says(Notification.EXTRA_TITLE) == app.getString(R.string.export_failed) }
        assertEquals(before, gallery())
    }

    @Test fun beginsAgainAfterTheAppWasFrozen() {
        val before = gallery()
        startLong()
        until("it has begun", 30) { Exports.progress > 0.02f && Hardware.graphics != null && Hardware.video != null }
        goHome()
        tests.runOnMainSync { Exports.held(Exports.Leave.TIME) }
        assertFalse(Exports.restarted)
        // As if the app had been frozen for a while.
        Exports.clock = { usualClock() + 6000 }
        until("it is cut short", 30) { Exports.restarted }
        Thread.sleep(1500)
        assertTrue("nothing gets far now", Exports.stage == Exports.Stage.Running && Exports.progress == 0f)
        assertTrue("so nobody works", Hardware.graphics == null && Hardware.video == null)
        assertFalse("the phone may sleep until then", awake())
        assertEquals("nothing is left of the first one", before, gallery())
        comeBack()
        until("it gets further", 30) { Exports.progress > 0.02f }
        until("the phone stays awake", 3) { awake() }
    }

    @Test fun leavesTheVideoChipToTheExport() {
        val home = File(app.cacheDir, "chip-test").apply { deleteRecursively() }
        startLong()
        withEditor(home) { e ->
            val screen = ImageReader.newInstance(320, 180, ImageFormat.PRIVATE, 3)
            tests.runOnMainSync {
                e.deck.show(screen.surface)
                e.bring(listOf(Look.uri("camera.mp4")), open = true)
            }
            until("the video is open") { e.screen is Screen.Watch }
            Thread.sleep(1500)
            assertTrue("nothing plays behind the export", !e.deck.visible && !e.deck.playing)
            tests.runOnMainSync { Exports.cancel() }
            until("it has stopped") { Exports.stage == Exports.Stage.None }
            tests.runOnMainSync { e.closeExport() }
            until("the video can be seen") { e.deck.visible }
            tests.runOnMainSync { e.home() }
            screen.close()
        }
        home.deleteRecursively()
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
