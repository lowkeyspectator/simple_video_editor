package local.simplevideoeditor

import android.app.Application
import android.content.Context
import android.content.Intent
import android.graphics.Bitmap
import android.os.Build
import android.os.SystemClock
import android.view.View
import android.view.ViewGroup
import android.view.accessibility.AccessibilityEvent
import android.view.accessibility.AccessibilityNodeInfo
import android.view.inspector.WindowInspector
import androidx.activity.ComponentActivity
import androidx.activity.compose.setContent
import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.material3.MaterialTheme
import androidx.compose.runtime.Composable
import androidx.compose.runtime.MutableState
import androidx.compose.runtime.remember
import androidx.compose.ui.Modifier
import androidx.core.net.toUri
import androidx.lifecycle.SavedStateHandle
import androidx.lifecycle.ViewModelStore
import androidx.test.ext.junit.runners.AndroidJUnit4
import androidx.test.platform.app.InstrumentationRegistry
import java.io.File
import java.util.Collections
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.delay
import kotlinx.coroutines.runBlocking
import kotlinx.coroutines.withContext
import kotlinx.coroutines.withTimeout
import org.junit.After
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Test
import org.junit.runner.RunWith

/** What happens to the list of videos between one start of the app and the next, and while videos are added to it. */
@RunWith(AndroidJUnit4::class)
class LibraryTest {
    private val home = File(Look.app.cacheDir, "library-test").apply { deleteRecursively(); mkdirs() }
    private val settings = Look.app.getSharedPreferences("library-test", Context.MODE_PRIVATE).apply { edit().clear().commit() }

    @After fun tidy() { home.deleteRecursively(); Look.app.deleteSharedPreferences("library-test") }

    private fun start(test: suspend (Editor) -> Unit) = runBlocking {
        withContext(Dispatchers.Main) {
            val editor = Editor(Look.app.applicationContext as Application, SavedStateHandle(), home, settings)
            val store = ViewModelStore().apply { put("editor", editor) }
            try { withTimeout(30_000) { test(editor) } } finally { store.clear() }
        }
    }

    private suspend fun until(done: suspend () -> Boolean) { while (!done()) delay(10) }

    @Test fun videoThatOpensTheAppJoinsTheOthers() {
        start { e ->
            until { e.ready }
            e.bring(listOf(Look.uri("camera.mp4"), Look.uri("silent.mp4")))
            until { e.videos.size == 2 && e.importing == null }
            delay(300)
        }
        start { e ->
            // Not even the list has been read yet.
            e.bring(listOf(Look.uri("cheers.mp4")), open = true)
            until { e.screen is Screen.Watch }
            assertEquals(setOf("camera.mp4", "silent.mp4", "cheers.mp4"), e.videos.map { it.name }.toSet())
            assertEquals("cheers.mp4", e.watching?.name)
            delay(300)
        }
        start { e ->
            until { e.ready }
            assertEquals(3, e.videos.size)
            until { File(home, "Videos").list()!!.size == 3 }
        }
    }

    @Test fun nothingIsLostWithAListThatCannotBeRead() {
        start { e ->
            until { e.ready }
            e.bring(listOf(Look.uri("camera.mp4")))
            until { e.videos.size == 1 && e.importing == null }
            delay(300)
        }
        val shelf = File(home, "library.json")
        shelf.writeText(shelf.readText().dropLast(20))
        start { e ->
            until { e.ready }
            delay(500)      // time enough to tidy up
            assertTrue(e.videos.isEmpty())
            assertTrue("its video is still there", File(home, "Videos/camera.mp4").isFile)
            assertTrue("and so is the list", home.list()!!.any { it.startsWith("library-unreadable") })
        }
    }

    @Test fun smallestJumpIsRemembered() {
        start { e -> until { e.ready }; e.jumpBy(0.1); e.take(3.0); e.sort(Order.NAME) }
        start { e -> assertEquals(0.1, e.jump, 0.0); assertEquals(3.0, e.quick, 0.0); assertEquals(Order.NAME, e.order) }
    }

    @Test fun longCopyAsksToKeepTheAppOpen() = start { e ->
        until { e.ready }
        Page.open { LibraryScreen(e, remember { Spots() }) }.use { page ->
            val words = Look.app.getString(R.string.videos_adding_stay)
            val importing = state<Importing?>(e, "importing")
            importing.value = Importing(1, 3, 0f)
            delay(2500)
            assertFalse("nothing is being copied yet", page.says(words) || page.awake())

            importing.value = Importing(1, 3, 0.2f)
            delay(700)
            assertFalse("too soon", page.awake())      // the line comes with it, and takes longer to look for
            page.listen()
            until { page.says(words) && page.awake() }
            delay(700)
            assertEquals("a screen reader hears it once", 1, page.heard(words))
            picture("pill-several")
            importing.value = Importing(2, 3, 0f)       // the next one has not begun
            delay(400)
            assertTrue(page.says(words) && page.awake())
            importing.value = Importing(3, 3, 0.9f)
            delay(400)
            assertEquals(1, page.heard(words))

            importing.value = null                      // done, or stopped
            until { !page.says(words) && !page.awake() }

            importing.value = Importing(1, 1, 0.5f)     // a quick one
            delay(900)
            assertFalse(page.awake())
            importing.value = null
            delay(1500)
            assertFalse(page.says(words) || page.awake())

            importing.value = Importing(1, 1, 0.3f)
            until { page.says(words) }
            delay(700)
            picture("pill-one")
            importing.value = null
            until { !page.says(words) }
            importing.value = Importing(1, 1, 0f, copying = true)       // nobody knows how large it is
            until { page.says(words) && page.awake() }
            page.show { }                               // the pill leaves the screen
            until { !page.awake() }
        }
    }

    @Test fun messagesAreHeard() = start { e ->
        until { e.ready }
        Page.open { LibraryScreen(e, remember { Spots() }) }.use { page ->
            assertFalse(page.says("The first one"))
            delay(500)
            page.listen()
            e.say("The first one", seconds = 60.0)
            until { page.says("The first one") }
            delay(700)
            assertEquals("a screen reader hears it once", 1, page.heard("The first one"))
            e.say("The next one", seconds = 60.0)
            until { page.says("The next one") && !page.says("The first one") }
            delay(700)
            assertTrue("and the one that takes its place", page.heard("The next one") > 0)
            picture("message")
            e.hush()
            until { !page.says("The next one") }
        }
    }

    @Test fun quickCopyNeverAsks() = start { e ->
        until { e.ready }
        Page.open { LibraryScreen(e, remember { Spots() }) }.use { page ->
            var asked = false
            e.bring(listOf(Look.uri("camera.mp4")))
            until { asked = asked || page.awake(); e.videos.size == 1 && e.importing == null }
            repeat(20) { asked = asked || page.awake() || page.says(Look.app.getString(R.string.videos_adding_stay)); delay(100) }
            assertTrue("it was copied", e.videos.single().owned)
            assertFalse(asked)
        }
    }

    @Test fun videoTakenOffTheListIsDeletedOnlyOnceItIsNotNeeded() {
        start { e ->
            until { e.ready }
            e.bring(listOf(Look.uri("camera.mp4"), Look.uri("silent.mp4")))
            until { e.videos.size == 2 && e.importing == null }
            e.addWhole(e.videos.first { it.name == "camera.mp4" })
            e.videos.toList().forEach(e::forget)
            delay(500)
        }
        start { e ->
            until { e.ready }
            until { File(home, "Videos").list()!!.toList() == listOf("camera.mp4") }
            assertEquals(File(home, "Videos/camera.mp4").toUri().toString(), e.shots.single().path)
        }
    }
}

/** A value that the app only lets itself change, to hold it where it is for as long as a test looks. */
@Suppress("UNCHECKED_CAST")
fun <V> state(of: Any, name: String) = of.javaClass.getDeclaredField("$name\$delegate").apply { isAccessible = true }.get(of) as MutableState<V>

/** A picture of the screen, to look at afterwards. */
fun picture(name: String) {
    val shot = InstrumentationRegistry.getInstrumentation().uiAutomation.takeScreenshot() ?: return
    File(Look.app.filesDir, "$name.png").outputStream().use { shot.compress(Bitmap.CompressFormat.PNG, 100, it) }
}

/** Part of the app on the screen, as a screen reader finds it. */
class Page private constructor(content: @Composable () -> Unit) : AutoCloseable {
    private val phone = InstrumentationRegistry.getInstrumentation()
    private val reader = phone.uiAutomation
    private val changes = Collections.synchronizedList(ArrayList<AccessibilityEvent>())
    private val activity: ComponentActivity

    init {
        // Asked about while they come in, Android 10 stops the app for five seconds. So they are only looked into later.
        reader.setOnAccessibilityEventListener { if (it.eventType == AccessibilityEvent.TYPE_WINDOW_CONTENT_CHANGED) changes.add(@Suppress("DEPRECATION") AccessibilityEvent.obtain(it)) }
        activity = phone.startActivitySync(Intent(Look.app, ComponentActivity::class.java).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)) as ComponentActivity
        show(content)
    }

    companion object {
        /** An activity can't be started from the thread that it starts on. */
        suspend fun open(content: @Composable () -> Unit) = withContext(Dispatchers.IO) { Page(content) }
    }

    fun show(content: @Composable () -> Unit) = activity.runOnUiThread {
        activity.setTurnScreenOn(true)
        activity.setContent { HighlightsTheme { Box(Modifier.fillMaxSize().background(MaterialTheme.colorScheme.background)) { content() } } }
    }

    /** Compose only tells of changes while a screen reader is on, which this test isn't to Android. A dialog is a window of its own. */
    private fun tellChanges(v: View) {
        if (v.javaClass.simpleName == "AndroidComposeView") {
            val delegate = v.javaClass.declaredFields.single { it.type.simpleName.startsWith("AndroidComposeViewAccessibilityDelegate") }.apply { isAccessible = true }.get(v)!!
            delegate.javaClass.declaredFields.single { "ForceEnabled" in it.name }.apply { isAccessible = true }.setBoolean(delegate, true)
        }
        if (v is ViewGroup) for (i in 0 until v.childCount) tellChanges(v.getChildAt(i))
    }

    private fun words(node: AccessibilityNodeInfo): List<String> =
        listOfNotNull(node.text?.toString()) + (0 until node.childCount).flatMap { i -> node.getChild(i)?.let(::words).orEmpty() }

    suspend fun says(text: String) = withContext(Dispatchers.IO) {
        phone.runOnMainSync { WindowInspector.getGlobalWindowViews().forEach(::tellChanges) }
        if (Build.VERSION.SDK_INT >= 34) reader.clearCache()
        reader.rootInActiveWindow?.let { text in words(it) } == true
    }

    private var since = 0L
    /** What changes from now on counts. Until then a change can't have said it, though it is only looked into once the words are there. */
    fun listen() { since = SystemClock.uptimeMillis() }

    /** How often it was said without being asked, as a change to a live region. Changes within half a second of each other are one. */
    suspend fun heard(text: String): Int = withContext(Dispatchers.IO) {
        val times = synchronized(changes) { changes.toList() }.filter { it.eventTime > since }.filter { event ->
            var node = event.source
            while (node != null && node.liveRegion == View.ACCESSIBILITY_LIVE_REGION_NONE) node = node.parent
            node != null && text in words(node)
        }.map { it.eventTime }
        times.indices.count { it == 0 || times[it] - times[it - 1] > 500 }
    }

    /** Whether anything on screen keeps the screen from going dark. */
    fun awake(): Boolean {
        fun holds(v: View): Boolean = v.keepScreenOn || v is ViewGroup && (0 until v.childCount).any { holds(v.getChildAt(it)) }
        return WindowInspector.getGlobalWindowViews().any(::holds)
    }

    override fun close() {
        reader.setOnAccessibilityEventListener(null)
        activity.finish()
    }
}
