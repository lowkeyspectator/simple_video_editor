package local.simplevideoeditor

import android.content.Context
import android.net.Uri
import android.os.Bundle
import androidx.core.net.toUri
import androidx.lifecycle.SavedStateHandle
import androidx.lifecycle.ViewModelStore
import androidx.test.ext.junit.runners.AndroidJUnit4
import java.io.File
import kotlin.math.abs
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.cancel
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch
import kotlinx.coroutines.runBlocking
import kotlinx.coroutines.withContext
import kotlinx.coroutines.withTimeout
import org.junit.After
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test
import org.junit.runner.RunWith

/** Everything the app does, without its screens. */
@RunWith(AndroidJUnit4::class)
class EditorTest {
    // Never the real list: these tests may run on a phone somebody uses.
    private val home = File(Look.app.cacheDir, "editor-test-${System.nanoTime()}")
    private val list get() = Store.json.decodeFromString<Project>(File(home, "highlights.json").readText()).shots

    private val settings = Look.app.getSharedPreferences("editor-test", Context.MODE_PRIVATE).apply { edit().clear().commit() }

    @After fun tidy() { home.deleteRecursively(); Look.app.deleteSharedPreferences("editor-test") }

    private suspend fun until(what: String, seconds: Double = 15.0, check: () -> Boolean) {
        val end = System.nanoTime() + (seconds * 1e9).toLong()
        while (!check()) { if (System.nanoTime() > end) throw AssertionError("Never happened: $what"); delay(10) }
    }

    private fun run(state: Bundle? = null, test: suspend (Editor, SavedStateHandle) -> Unit) = runBlocking {
        withContext(Dispatchers.Main) {
            val saved = SavedStateHandle.createHandle(state, null)
            val editor = Editor(Look.app.applicationContext as android.app.Application, saved, home, settings)
            val store = ViewModelStore().apply { put("editor", editor) }
            val clock = CoroutineScope(Dispatchers.Main)
            clock.launch { while (true) { editor.deck.tick(); delay(8) } }
            try {
                withTimeout(60_000) {
                    until("the list is read") { editor.ready }
                    test(editor, saved)
                }
            } finally { clock.cancel(); store.clear() }
        }
    }

    /** A minute and a half. Android 10's own decoder gets stuck on a picture as small as that of cheers.mp4. */
    private fun long(): Uri {
        val file = File(Look.app.cacheDir, "long.mp4")
        Look.write(file) { out -> Splice(Look.app).use { it.join(List(5) { Piece(Look.uri("camera.mp4"), 0.0, 18.0, "") }, out) } }
        return file.toUri()
    }

    private suspend fun Editor.open(name: String, uri: Uri = Look.uri(name)): Video {
        bring(listOf(uri), open = true)
        until("$name opens") { trouble != null || screen is Screen.Watch && watching?.name == name && deck.duration > 0 }
        assertNull(trouble)
        return watching!!
    }

    private suspend fun Editor.settled(at: Double) = until("the picture for $at") { abs(deck.moment - at) < 0.001 && deck.time == deck.moment }

    @Test fun watchesCloselyAndFindsItsWayBack() = run { e, _ ->
        assertFalse(e.leaving)
        val v = e.open("long.mp4", long())
        assertTrue("the library is one step back", e.leaving)
        e.changeRate(1)
        e.changeRate(1)
        assertEquals(1.5f, e.rate)
        // The strip shows everything until something is chosen or the person looks closer.
        assertFalse(e.close)
        e.zoom(3.0, around = 30.0)
        assertTrue(e.close && 30.0 in e.view && abs(e.view.length - v.duration / 3) < 0.01)
        e.lookAt(1.0)
        assertTrue(1.0 in e.view && e.view.start == 0.0)
        e.zoom(0.01)
        assertFalse(e.close)
        e.deck.seek(20.0)
        e.settled(20.0)
        e.take(3.0)
        e.markStart()
        assertTrue(e.close && 20.0 in e.view && 23.0 in e.view)
        assertFalse("going back gives up the selection first", e.leaving)
        e.addSelection()
        assertEquals(listOf(Span(20.0, 23.0)), e.taken)
        assertTrue(e.landmarks.containsAll(listOf(20.0, 23.0)))
        val id = e.shots.single().id
        e.trim(id)
        until("the clip opens") { e.deck.duration > 0 }
        assertTrue("its own footage isn't marked", e.taken.isEmpty())
        assertFalse("back leads to the video", e.leaving)
        assertEquals("clips play as they will be exported", 1.5f, e.rate)
        e.back()
        assertTrue(e.leaving)
        e.back()
        assertEquals(Screen.Library, e.screen)
        // A video that was deleted elsewhere is still listed, but known to be gone.
        until("the clip is safe") { e.shots.single().copy != null && e.securing.isEmpty() }
        assertTrue(e.gone.isEmpty())
        File(home, "Videos/long.mp4").delete()
        e.wake()
        until("the video is missed") { e.gone == setOf(v.uri) }
        until("its clip plays from the copy") { e.found?.get(id)?.safe == true }
    }

    @Test fun pickTrimAndRearrange() = run { e, _ ->
        val v = e.open("long.mp4", long())
        assertTrue("videos lent by another app are kept", v.owned && File(home, "Videos/long.mp4").isFile)
        assertTrue("long videos start playing", e.deck.playing)
        assertNull(e.selection)
        val frame = 1 / v.fps

        // Add the last seconds, while the video plays on.
        e.take(5.0)
        e.deck.seek(30.0)
        until("the player catches up") { e.deck.playing && e.deck.time > 30.2 }
        e.grab()
        assertTrue(e.deck.playing)
        val first = e.shots.single()
        assertEquals(5.0, first.length, 0.001)
        assertTrue(first.end in 30.1..31.5)
        assertEquals(first.id, e.added)
        assertEquals(2, e.message!!.actions.size)
        e.deck.pause()

        // Mark a start and an end.
        e.deck.seek(40.0)
        e.settled(40.0)
        e.markStart()
        assertEquals(Span(40.0, 45.0), e.selection)
        e.deck.seek(42.0)
        e.settled(42.0)
        e.markEnd()
        assertEquals(42 + frame, e.selection!!.end, 1e-6)
        assertTrue(e.view.start <= 40 && e.view.end >= 42)
        e.preview()
        until("the preview plays") { e.deck.playing && e.deck.time > 40.3 }
        until("the preview stops") { !e.deck.playing }
        e.settled(42.0)
        e.addSelection()
        assertNull(e.selection)
        assertEquals(2, e.shots.size)
        val second = e.shots[1]

        // The footage of both is copied.
        until("both clips are safe") { e.securing.isEmpty() && e.shots.all { it.copy != null } }
        for (s in e.shots) {
            assertTrue("${s.copy} covers ${s.start}-${s.end}", s.copy!!.covers(s) && File(home, "Shots/${s.copy.file}").length() > 1000)
        }
        until("the list is saved") { runCatching { list == e.shots }.getOrDefault(false) }

        // Trim one, and take it back.
        e.trim(second.id)
        until("the clip opens") { e.deck.duration > 0 }
        e.settled(40.0)
        assertFalse(e.deck.playing)
        e.deck.step(-12)
        e.settled(40 - 12 * frame)
        e.select(40 - 12 * frame, e.selection!!.end, final = false)
        assertEquals("nothing changes while dragging", 40.0, e.editing!!.start, 1e-6)
        e.markStart()
        assertEquals(40 - 12 * frame, e.editing!!.start, 1e-6)
        e.undo()
        assertEquals(40.0, e.editing!!.start, 1e-6)
        assertEquals(40.0, e.selection!!.start, 1e-6)
        e.redo()
        assertEquals(40 - 12 * frame, e.selection!!.start, 1e-6)

        // Speed, volume, split, copy, move, remove.
        e.pace(second.id, 2.0)
        assertEquals((2 + 13 * frame) / 2, e.editing!!.duration, 1e-6)
        e.loudness(second.id, 0.0)
        assertTrue(e.editing!!.adjusted)
        e.pace(second.id, 1.0)
        assertNull("normal speed isn't stored", e.editing!!.speed)
        e.deck.seek(41.0)
        e.settled(41.0)
        e.split()
        assertEquals(listOf(first.id, second.id), e.shots.take(2).map { it.id })
        assertEquals(41.0, e.shots[1].end, 1e-6)
        assertEquals(41.0, e.shots[2].start, 1e-6)
        assertEquals(41.0, e.selection!!.end, 1e-6)
        e.split()
        assertEquals("nothing left to split here", 3, e.shots.size)
        e.back()
        assertTrue("back to the video", e.screen is Screen.Watch)
        until("the video is at the same place") { abs(e.deck.time - 42) < 0.001 }
        val third = e.shots[2].id
        e.move(third, 0)
        assertEquals(third, e.shots[0].id)
        e.duplicate(third)
        assertEquals(4, e.shots.size)
        e.remove(third)
        assertEquals(3, e.shots.size)
        e.undo(); e.undo(); e.undo()
        assertEquals(listOf(first.id, second.id, third), e.shots.map { it.id })
        assertTrue("copies are found again", e.shots.all { it.copy?.covers(it) == true })

        // The whole reel, and leaving it.
        e.playReel()
        until("the reel plays") { e.deck.playing && e.deck.parts.size == 3 }
        assertEquals(e.total, e.deck.duration, 1e-6)
        e.remove(first.id)
        until("the reel goes on without it") { e.deck.parts.size == 2 }
        e.back()
        assertTrue(e.screen is Screen.Watch)
        e.home()
        assertEquals(Screen.Library, e.screen)
        until("saved") { runCatching { list == e.shots }.getOrDefault(false) }
        val watched = e.videos.single().watched
        assertEquals("the video opens there next time", 42.0, watched, 0.01)
    }

    /** A sound file under the name someone gave it. */
    private fun sound(name: String, seconds: Double) = Look.wav(name, 44_100, ShortArray((seconds * 44_100).toInt()) { (it % 100 * 200 - 10_000).toShort() }).toUri()

    private suspend fun Editor.choose(music: Uri) {
        addMusic(music)
        until("the music is there, or refused") { !tuning }
    }

    @Test fun musicAndFades() {
        fun copies() = File(home, "Shots").list().orEmpty().filter { "music" in it }.toSet()
        var first = ""
        var second = ""
        run { e, _ ->
            e.open("camera.mp4")
            for ((from, to) in listOf(1.0 to 4.0, 7.0 to 10.0)) { e.select(from, to); e.addSelection() }
            assertEquals(6.0, e.total, 1e-6)
            e.fade(Fade.CROSS)
            assertEquals("they overlap", 5.5, e.total, 1e-6)
            e.fade(Fade.BLACK)
            assertEquals(6.0, e.total, 1e-6)
            e.undo()
            assertEquals(Fade.CROSS, e.finish.fade)

            e.choose(sound("Evening drive.wav", 3.0))
            assertNull(e.trouble)
            first = e.finish.music!!.file
            assertEquals(Music(first, "Evening drive", 0.5), e.finish.music)
            assertTrue(first, first.matches(Regex("music-[0-9A-F-]{36}\\.wav")) && File(home, "Shots/$first").length() == 44_100L * 6 + 44)
            e.musicLevel(0.25)
            e.choose(sound("Morning run.wav", 2.0))
            second = e.finish.music!!.file
            assertEquals("a new song is as loud as the one before", Music(second, "Morning run", 0.25), e.finish.music)
            assertEquals("undo still needs the other", setOf(first, second), copies())
            e.undo()
            assertEquals(Music(first, "Evening drive", 0.25), e.finish.music)
            e.redo()
            e.musicLevel(1.0)
            assertNull("as recorded isn't stored", e.finish.music!!.volume)
            e.removeMusic()
            assertNull(e.finish.music)
            e.message!!.actions.single().run()
            assertEquals("Morning run", e.finish.music!!.title)

            // What can't be used changes nothing.
            val before = e.finish
            val notes = File(Look.app.cacheDir, "Shopping.mp3").apply { writeText("Milk, bread, and something nice. ".repeat(300)) }
            for ((music, says) in listOf(sound("Doorbell.wav", 0.6) to R.string.music_short, notes.toUri() to R.string.music_unusable, Uri.parse("content://nowhere/song.mp3") to R.string.music_unusable)) {
                e.choose(music)
                assertEquals(Look.app.getString(says, music.lastPathSegment!!.substringBeforeLast('.')), e.trouble)
                e.problem(null)
                assertEquals(before, e.finish)
            }
            assertEquals("nothing is left of it", setOf(first, second), copies())

            // It plays, and changes don't stop it.
            e.playReel(1.0)
            until("the reel plays") { e.deck.playing && e.deck.parts.size == 2 && e.deck.time > 1.2 }
            assertEquals(5.5, e.deck.duration, 1e-6)
            for (change in listOf({ e.fade(Fade.BLACK) }, { e.musicLevel(0.5) }, { e.removeMusic() }, { e.undo() })) {
                val at = e.deck.time
                change()
                until("it goes on") { e.deck.playing && e.deck.time > at + 0.05 }
                assertTrue("from the same place: $at, ${e.deck.time}", e.deck.time < at + 0.6)
            }
            e.home()
            until("saved") { File(home, "highlights.json").readText().let { second in it && "\"black\"" in it } && e.securing.isEmpty() }
        }
        run { e, _ ->
            assertEquals(Finish(Fade.BLACK, Music(second, "Morning run", 0.5)), e.finish)
            until("the copy nothing needs is gone") { copies() == setOf(second) }
            // Without its file, nothing goes on as if there were no music.
            assertTrue(File(home, "Shots/$second").delete())
            e.playReel()
            until("it says so") { e.trouble != null }
            assertEquals(Look.app.getString(R.string.music_missing, "Morning run"), e.trouble)
            until("and goes back") { e.screen == Screen.Library }
        }
    }

    @Test fun loudMoments() = run { e, _ ->
        File(Look.app.cacheDir, "levels").deleteRecursively()
        e.open("cheers.mp4")
        e.moment(1)
        assertNotNull("shows that it is listening", e.listening)
        for (at in listOf(20.0, 45.0, 70.0)) {
            until("the moment at $at") { e.selection?.let { at in it.start..it.end } == true }
            assertEquals(8.0, e.selection!!.length, 0.01)
            until("it plays") { e.deck.playing }
            e.moment(1)
        }
        assertEquals(Look.app.getString(R.string.no_later_moments), e.message?.text)
        e.moment(-1)
        assertTrue(45.0 in e.selection!!.start..e.selection!!.end)
        assertTrue(e.choosing)
        e.back()
        assertNull(e.selection)
        assertTrue(e.screen is Screen.Watch)
        // Everything it heard is kept for next time.
        assertTrue(e.levels!!.size > 200)
    }

    @Test fun shortVideosOpenSelected() = run { e, _ ->
        val v = e.open("upright.mp4")
        assertFalse(e.deck.playing)
        assertEquals(Span(0.0, v.duration), e.selection)
        assertTrue("shown upright", v.shape < 1)
        assertFalse(e.choosing)
        // Nothing to give up yet, so back goes back.
        e.back()
        assertEquals(Screen.Library, e.screen)
        // The same video again doesn't become a second one.
        e.bring(listOf(Look.uri("upright.mp4")))
        until("added") { e.importing == null }
        delay(300)
        assertEquals(1, e.videos.size)
        assertEquals(1, File(home, "Videos").list()!!.size)
        e.addWhole(e.videos[0])
        assertEquals(v.duration, e.total, 1e-6)
    }

    @Test fun clipsOutliveTheVideo() {
        var saved: Bundle? = null
        run { e, handle ->
            val v = e.open("open.mp4")
            e.select(6.0, 8.0)
            e.addSelection()
            until("safe") { e.shots.single().copy != null && e.securing.isEmpty() }
            assertTrue(File(home, "Videos/open.mp4").delete())
            e.playReel(0.5)
            until("plays from the copy") { e.deck.playing && e.deck.time > 0.8 }
            e.deck.pause()
            e.back(); e.home()
            e.trim(e.shots.single().id)
            until("opens the copy") { e.deck.duration > 0 }
            assertEquals(6.0 - e.shots.single().copy!!.offset, e.selection!!.start, 1e-6)
            e.settled(e.selection!!.start)
            // Room was kept on both sides, so it can still be made longer.
            e.select(e.selection!!.start - 2, e.selection!!.end + 2)
            assertEquals(6.0, e.shots.single().length, 0.001)
            assertEquals(4.0, e.shots.single().start, 0.001)
            until("saved") { runCatching { list == e.shots }.getOrDefault(false) }
            saved = handle.savedStateProvider().saveState()
            assertEquals(v.uri, e.shots.single().path)
        }
        // The phone closed the app in the meantime.
        run(saved) { e, _ ->
            until("opens the same clip") { e.screen is Screen.Trim && e.deck.duration > 0 }
            assertEquals(4.0, e.editing!!.start, 0.001)
            assertTrue(e.found!!.values.all { it.safe })
        }
        File(home, "Shots").deleteRecursively()
        run { e, _ ->
            until("notices") { e.found?.isEmpty() == true }
            e.playReel()
            until("says so") { e.trouble != null }
            assertEquals(Screen.Library, e.screen)
            assertEquals("the clip isn't thrown away", 1, e.shots.size)
        }
    }

    @Test fun goesOnWithoutASafeCopy() {
        // A file is where the folder for the copies should be, so none can be written. A full phone does the same.
        home.mkdirs()
        File(home, "Shots").writeText("")
        run { e, _ ->
            e.open("open.mp4")
            e.select(6.0, 8.0)
            e.addSelection()
            val warning = Look.app.getString(R.string.not_safe, e.shots.single().title)
            until("tells") { e.message?.text == warning && e.securing.isEmpty() }
            e.playReel(0.5)
            until("plays from the video itself") { e.deck.playing && e.deck.time > 0.8 }
            assertNull(e.trouble)
        }
        // Nor does it keep the app from opening the next time.
        run { e, _ ->
            until("tells again") { e.message != null && e.securing.isEmpty() }
            assertEquals(1, e.shots.size)
        }
    }

    @Test fun saysWhatWentWrong() {
        run { e, _ ->
            val text = File(Look.app.cacheDir, "notes.mp4").apply { writeText("Not a video") }
            e.bring(listOf(android.net.Uri.fromFile(text), Look.uri("silent.mp4")))
            until("tells") { e.trouble != null }
            assertTrue(e.trouble!!, e.trouble!!.contains("notes.mp4"))
            assertEquals(listOf("silent.mp4"), e.videos.map { it.name })
            assertEquals("nothing is left behind", listOf("silent.mp4"), File(home, "Videos").list()!!.toList())
        }
        File(home, "highlights.json").writeText("{ broken")
        run { e, _ ->
            assertTrue(e.trouble!!.contains("highlights-unreadable-"))
            assertTrue(e.shots.isEmpty())
            assertEquals(1, e.videos.size)
        }
    }
}
