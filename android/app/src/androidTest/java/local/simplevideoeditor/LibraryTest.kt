package local.simplevideoeditor

import android.app.Application
import android.content.Context
import androidx.core.net.toUri
import androidx.lifecycle.SavedStateHandle
import androidx.lifecycle.ViewModelStore
import androidx.test.ext.junit.runners.AndroidJUnit4
import java.io.File
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.delay
import kotlinx.coroutines.runBlocking
import kotlinx.coroutines.withContext
import kotlinx.coroutines.withTimeout
import org.junit.After
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Test
import org.junit.runner.RunWith

/** What happens to the list of videos between one start of the app and the next. */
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

    private suspend fun until(done: () -> Boolean) { while (!done()) delay(10) }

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
