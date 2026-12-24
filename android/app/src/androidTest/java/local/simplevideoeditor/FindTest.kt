package local.simplevideoeditor

import android.app.Application
import android.content.Context
import android.net.Uri
import android.os.Bundle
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
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNotEquals
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test
import org.junit.runner.RunWith

/** Videos that aren't where they were, and how their clips come back. */
@RunWith(AndroidJUnit4::class)
class FindTest {
    private val app = Look.app
    private val home = File(app.cacheDir, "find-test-${System.nanoTime()}")
    private val settings = app.getSharedPreferences("find-test", Context.MODE_PRIVATE).apply { edit().clear().commit() }

    @After fun tidy() { home.deleteRecursively(); app.deleteSharedPreferences("find-test") }

    /** Opens the app with these lists, unless it goes on with those it has. */
    private fun run(shots: List<Shot>? = null, videos: List<Video>? = null, state: Bundle? = null, test: suspend (Editor, SavedStateHandle) -> Unit) = runBlocking {
        home.mkdirs()
        Store(home).run { shots?.let { save(it, Finish()) }; videos?.let { save(Shelf(it)) } }
        withContext(Dispatchers.Main) {
            val saved = SavedStateHandle.createHandle(state, null)
            val editor = Editor(app.applicationContext as Application, saved, home, settings)
            val store = ViewModelStore().apply { put("editor", editor) }
            try { withTimeout(50_000) { test(editor, saved) } } finally { store.clear() }
        }
        Thread.sleep(200)       // the lists are written
    }

    private suspend fun until(what: String, seconds: Double = 15.0, check: () -> Boolean) {
        val end = System.nanoTime() + (seconds * 1e9).toLong()
        while (!check()) { if (System.nanoTime() > end) throw AssertionError("Never happened: $what"); delay(5) }
    }

    /** How a list from a Mac remembers one of the test videos. */
    private fun clip(name: String, start: Double, end: Double, path: String = "/Users/me/Movies/$name", size: Long? = null, length: Double? = null) =
        Shot(path = path, title = "Clip of $name", start = start, end = end, sourceSize = size ?: Look.asset(name).length(), sourceDuration = length ?: Media.facts(app, Look.uri(name)).duration)

    private fun video(name: String, uri: String, added: Long, watched: Double = 0.0, width: Int? = null) = Media.facts(app, Look.uri(name)).let {
        Video(uri, name, "My $name", null, Look.asset(name).length(), added, null, it.duration, width ?: it.width, it.height, it.fps, watched = watched)
    }

    private fun said(clips: Int) = app.resources.getQuantityString(R.plurals.find_footage, clips, clips)

    private suspend fun Editor.seek(s: Shot): Search { finder.seek(s); until("the search begins") { finder.search != null }; return finder.search!! }

    /** What the app makes of a chosen video. Null once it uses it. */
    private suspend fun Editor.choose(uri: Uri): Search.Step? {
        finder.check(uri)
        assertEquals(Search.Step.Wait, finder.search!!.step)
        until("there is an answer") { finder.search?.step != Search.Step.Wait }
        return finder.search?.step
    }

    @Test fun addingAVideoBringsItsClipsBack() {
        val list = listOf(clip("camera.mp4", 2.0, 4.0), clip("open.mp4", 1.0, 3.0), clip("camera.mp4", 10.0, 12.0).copy(speed = 0.5))
        run(list) { e, _ ->
            until("all are missed") { e.found?.isEmpty() == true }
            e.bring(listOf(Look.uri("silent.mp4"), Look.uri("camera.mp4")))
            until("two are back") { e.found?.size == 2 }
            val v = e.videos.first { it.name == "camera.mp4" }
            assertEquals(listOf(v.uri, list[1].path, v.uri), e.shots.map { it.path })
            assertEquals("the rest is as it was", list[2].copy(id = e.shots[2].id, path = v.uri, sourceDuration = v.duration), e.shots[2].copy(copy = null))
            assertEquals(said(2), e.message?.text)
            val undo = e.message!!.actions.single()
            until("they have footage of their own") { listOf(0, 2).all { e.shots[it].copy != null } && e.securing.isEmpty() }

            undo.run()
            assertEquals(list, e.shots)
            assertEquals(2, e.videos.size)
            assertNull(e.message)
            until("they are missed again") { e.found?.isEmpty() == true }
            e.wake()
            delay(500)
            assertEquals("not again without being asked", list, e.shots)

            assertEquals(2, e.seek(list[0]).clips)
            assertNull("the same number of bytes", e.choose(Look.uri("camera.mp4")))
            assertEquals(listOf(v.uri, list[1].path, v.uri), e.shots.map { it.path })
            assertEquals("it stays where it was in the library", v, e.videos.single { it.uri == v.uri })
            e.redo()
            assertTrue(e.canUndo)
        }
        run { e, _ ->
            until("it is remembered") { e.found?.size == 2 }
            assertEquals(1, e.shots.count { it.path.startsWith("/Users") })
        }
    }

    @Test fun asksWhenItMayBeAnotherVersion() {
        val other = clip("camera.mp4", 2.0, 4.0, size = 12345)
        run(listOf(other, clip("open.mp4", 1.0, 2.0))) { e, _ ->
            until("they are missed") { e.found?.isEmpty() == true }
            e.bring(listOf(Look.uri("camera.mp4")))
            until("it is there") { e.importing == null && e.videos.size == 1 }
            delay(300)
            assertEquals("a name alone doesn't prove anything", other, e.shots[0])

            assertEquals("Clip of camera.mp4", e.seek(other).lost.title)
            assertEquals(Search.Step.Ask(Look.uri("camera.mp4"), app.getString(R.string.find_other_file, "camera")), e.choose(Look.uri("camera.mp4")))
            assertEquals(other, e.shots[0])
            e.finder.useAnyway(Look.uri("camera.mp4"))
            until("it is used") { e.finder.search == null && e.found?.size == 1 }
            assertEquals(said(1), e.message?.text)
            assertNotEquals("a new identity", other.id, e.shots[0].id)
            assertEquals(Look.asset("camera.mp4").length(), e.shots[0].sourceSize)
            e.undo()
            assertEquals(other, e.shots[0])
        }
    }

    @Test fun knowsThePictureOfWhatItLooksFor() {
        val other = clip("camera.mp4", 2.0, 4.0, size = 12345)
        fun entry(width: Int?) = video("camera.mp4", other.path, 5, width = width).copy(size = 12345)
        run(listOf(other), listOf(entry(1920))) { e, _ ->
            until("it is missed") { e.found?.isEmpty() == true && e.gone.size == 1 }
            e.seek(other)
            val f = Media.facts(app, Look.uri("camera.mp4"))
            assertEquals(Search.Step.Ask(Look.uri("camera.mp4"), app.getString(R.string.find_other_picture, "camera", "${f.width} × ${f.height}", "1920 × ${f.height}")), e.choose(Look.uri("camera.mp4")))
            e.finder.stop()
        }
        run(listOf(other), listOf(entry(null))) { e, _ ->
            until("it is missed") { e.found?.isEmpty() == true && e.gone.size == 1 }
            e.seek(other)
            assertNull("as long and as large", e.choose(Look.uri("camera.mp4")))
            until("the clip is back") { e.found?.size == 1 && e.gone.isEmpty() }
        }
    }

    @Test fun refusesWhatCannotBeIt() {
        val late = clip("camera.mp4", 20.55, 20.8, size = 1, length = 20.8)
        val list = listOf(clip("camera.mp4", 2.0, 4.0), late)
        val text = File(app.cacheDir, "words.mp4").apply { writeText("not a video") }
        run(list) { e, _ ->
            until("they are missed") { e.found?.isEmpty() == true }
            e.seek(list[0])
            val length = clock(Media.facts(app, Look.uri("open.mp4")).duration, tenths = true)
            assertEquals(Search.Step.No(R.string.find_different, app.getString(R.string.find_other_length, "open", length, clock(list[0].sourceDuration, tenths = true)) + " " +
                app.getString(R.string.find_other_length_clips)), e.choose(Look.uri("open.mp4")))
            e.finder.again()
            assertEquals(Search.Step.Where, e.finder.search!!.step)
            assertEquals(R.string.find_unusable, (e.choose(text.toUri()) as Search.Step.No).title)
            assertEquals(R.string.find_unusable, (e.choose("content://nowhere/1".toUri()) as Search.Step.No).title)
            e.seek(late)
            assertEquals(Search.Step.No(R.string.find_different, app.getString(R.string.find_too_short, "camera")), e.choose(Look.uri("camera.mp4")))
            e.finder.stop()
            assertEquals(list, e.shots)
            assertTrue(e.videos.isEmpty() && !e.canUndo)
            assertTrue("nothing was copied", File(home, "Videos").list().isNullOrEmpty())
        }
    }

    @Test fun theLibraryKeepsThePlaceOfALostVideo() {
        val old = listOf(video("open.mp4", "content://nowhere/1", 30), video("camera.mp4", "content://nowhere/2", 20, watched = 7.0), video("silent.mp4", "content://nowhere/3", 10))
        run(videos = old) { e, _ ->
            until("they are missed") { e.gone.size == 3 }
            e.finder.seek(old[1])
            until("the search begins") { e.finder.search != null }
            assertEquals(0, e.finder.search!!.clips)
            assertEquals(old[1], e.finder.search!!.video)
            assertNull(e.choose(Look.uri("camera.mp4")))
            assertEquals(app.getString(R.string.find_found), e.message?.text)
            until("it is there") { e.gone.size == 2 }
            assertEquals(listOf("open.mp4", "camera.mp4", "silent.mp4"), e.listed("").map { it.name })
            val v = e.listed("")[1]
            assertTrue(v.uri != old[1].uri && v.owned)
            assertEquals(20L to 7.0, v.added to v.watched)
            assertFalse("no clips have changed", e.canUndo)

            // Added like any other, it goes to the front, and isn't there twice.
            e.bring(listOf(Look.uri("silent.mp4")))
            until("only one is missed") { e.gone.size == 1 }
            assertEquals(listOf("silent.mp4", "open.mp4", "camera.mp4"), e.listed("").map { it.name })
        }
    }

    @Test fun clipsWithACopyBelongToTheirVideoAgain() {
        run { e, _ ->
            e.bring(listOf(Look.uri("camera.mp4")), open = true)
            until("it opens") { e.screen is Screen.Watch && e.deck.duration > 0 }
            e.select(3.0, 5.0)
            e.addSelection()
            until("the clip is safe") { e.shots.singleOrNull()?.copy != null && e.securing.isEmpty() }
        }
        // As on a new phone: the copies came along, but the videos have other addresses now.
        val before = File(home, "Videos/camera.mp4").toUri().toString()
        for (name in listOf("highlights.json", "library.json")) File(home, name).run { writeText(readText().replace(before, "content://nowhere/1")) }
        assertTrue(File(home, "Videos").deleteRecursively())
        run { e, _ ->
            until("the video is missed") { e.gone.size == 1 }
            val s = e.shots.single()
            assertTrue("the clip isn't", e.found!!.getValue(s.id).safe)
            e.bring(listOf(Look.uri("camera.mp4")))
            until("they are together again") { e.gone.isEmpty() && e.found?.get(s.id)?.offset == 0.0 }
            val v = e.videos.single()
            assertEquals(s.copy(path = v.uri), e.shots.single())
            assertEquals(1, e.used[v.uri])
            assertNull("nothing to tell", e.message)
            assertFalse("nothing to undo", e.canUndo)
        }
    }

    @Test fun anAnswerSurvivesTheAppBeingClosed() {
        val list = listOf(clip("camera.mp4", 2.0, 4.0))
        var state: Bundle? = null
        run(list) { e, saved ->
            until("it is missed") { e.found?.isEmpty() == true }
            e.seek(list[0])
            state = saved.savedStateProvider().saveState()
        }
        run(state = state) { e, _ ->
            assertFalse(e.ready)
            e.finder.check(Look.uri("camera.mp4"))
            until("the clip is back") { e.found?.size == 1 }
            assertNull(e.finder.search)
        }
        run(list, emptyList(), state) { e, _ ->
            until("it asks again") { e.finder.search?.step == Search.Step.Where }
            e.finder.check(Look.uri("camera.mp4"))
            e.finder.stop()
            delay(800)
            assertNull(e.finder.search)
            assertEquals("stopping leaves everything as it was", list, e.shots)
            assertTrue(e.videos.isEmpty())
        }
    }

    @Test fun longCopyAsksToKeepTheAppOpen() {
        val list = listOf(clip("camera.mp4", 2.0, 4.0))
        run(list) { e, _ ->
            until("it is missed") { e.found?.isEmpty() == true }
            Page.open { FindVideo(e) }.use { page ->
                val words = app.getString(R.string.find_stay)
                val search = e.seek(list[0])
                val step = state<Search?>(e.finder, "search")
                val copied = state<Float?>(e.finder, "copied")
                step.value = search.copy(step = Search.Step.Wait)
                delay(2500)
                assertTrue("it is only looked at", page.says(app.getString(R.string.find_checking)))
                assertFalse(page.says(words) || page.awake())

                copied.value = 0.2f
                delay(700)
                assertFalse("too soon", page.awake())      // the line comes with it, and takes longer to look for
                page.listen()
                delay(1500)
                assertTrue(page.says(words) && page.awake())
                copied.value = 0.7f
                delay(700)
                assertEquals("a screen reader hears it once", 1, page.heard(words))
                picture("find-copying")

                copied.value = null                     // it is all there
                delay(700)
                assertFalse(page.says(words) || page.awake())
                copied.value = 0.5f                     // a quick one
                delay(900)
                assertFalse(page.awake())
                copied.value = null

                copied.value = 0.1f
                delay(2300)
                assertTrue(page.awake())
                e.finder.stop()
                delay(700)
                assertFalse("stopped", page.says(words) || page.awake())
            }
        }
    }

    @Test fun missingFootageLeadsToTheSearch() {
        val list = listOf(clip("camera.mp4", 2.0, 4.0), clip("open.mp4", 1.0, 3.0))
        run(list) { e, _ ->
            until("they are missed") { e.found?.isEmpty() == true }
            val both = app.getString(R.string.missing_footage, "Clip of camera.mp4, Clip of open.mp4")
            for ((words, open) in listOf<Pair<String, () -> Unit>>(app.getString(R.string.missing_footage, "Clip of open.mp4") to { e.trim(list[1].id) },
                both to { e.playReel() }, both to { e.openExport() })) {
                open()
                until("it says so") { e.trouble != null }
                assertEquals(words, e.trouble)
                assertEquals(if (words == both) list[0] else list[1], e.missing)
                e.problem("Something else")
                assertNull(e.missing)
                e.problem(null)
                until("it is where it was") { e.screen == Screen.Library && !e.exporting }
            }
        }
    }
}
