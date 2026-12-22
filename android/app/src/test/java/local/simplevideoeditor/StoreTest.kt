package local.simplevideoeditor

import java.io.File
import java.io.IOException
import kotlinx.serialization.json.JsonArray
import kotlinx.serialization.json.JsonElement
import kotlinx.serialization.json.JsonObject
import kotlinx.serialization.json.JsonPrimitive
import kotlinx.serialization.json.jsonObject
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Assert.fail
import org.junit.Assume.assumeFalse
import org.junit.Before
import org.junit.Rule
import org.junit.Test
import org.junit.rules.TemporaryFolder

/** What is kept between one visit and the next, and what happens when something is wrong with it. */
class StoreTest {
    @get:Rule val folder = TemporaryFolder()
    private lateinit var home: File
    private lateinit var store: Store
    private val list get() = File(home, "highlights.json")
    private val backup get() = File(home, "highlights-backup.json")

    @Before fun prepare() {
        home = File(folder.root, "Highlights")
        store = Store(home)
    }

    private fun copyName(n: Int) = "3F2504E0-4F89-41D3-9A0C-%012X-%d-%d.mp4".format(n, n * 100, n * 100 + 1200)
    private fun clip(n: Int, copied: Boolean = true) = Shot(path = "content://videos/$n", title = "Clip $n", start = n.toDouble(), end = n + 8.0,
        sourceDuration = 100.0, sourceSize = 1000, copy = if (copied) SafeCopy(copyName(n), n.toDouble(), 12.0) else null)
    private fun copied(vararg names: String) = names.map { File(store.copies.apply { mkdirs() }, it).apply { writeText("footage") } }

    @Test fun beginsEmpty() {
        val o = store.open()
        assertTrue(o.shots.isEmpty() && o.used.isEmpty() && store.videos().isEmpty())
        assertNull(o.setAside)
        store.tidy(o.used)
        assertFalse("nothing is made before it is needed", home.exists())
    }

    @Test fun clipsComeBackAsTheyWere() {
        val shots = listOf(clip(1).copy(title = "Zürich “1/2” – ⚽️", speed = 0.5, volume = 0.0), clip(2, copied = false).copy(start = 0.1 + 0.2, end = 1 / 3.0 + 8))
        store.save(shots)
        assertEquals(shots, Store(home).open().shots)
        store.save(shots.reversed())
        assertEquals(shots.reversed(), store.open().shots)
        assertEquals("nothing else is left behind", setOf("highlights.json", "highlights-backup.json"), home.list()!!.toSet())
    }

    @Test fun videosComeBackAsTheyWere() {
        val videos = listOf(Video("content://videos/1", "a.mp4", "A", "39:37 – 41:37", 1, 2, 3, 4.5, 1080, 1920, 59.94, owned = true, watched = 1.5),
            Video(uri = "content://videos/2", name = "b.mp4", title = "B", size = 1, added = 2))
        store.save(Shelf(videos))
        assertEquals(videos, Store(home).videos())
    }

    // The first is a clip with everything in it, the second one has never been changed. Written by the Mac app's own code.
    private val fromTheMac = """
        {
          "shots" : [
            {
              "copy" : {
                "duration" : 12.04,
                "file" : "3F2504E0-4F89-41D3-9A0C-0305E82C3301-35200-36404.mov",
                "offset" : 352
              },
              "end" : 362.04,
              "id" : "3F2504E0-4F89-41D3-9A0C-0305E82C3301",
              "path" : "\/Users\/me\/Movies\/Final [dQw4w9WgXcQ] 1080p [clip 39m37s-1h7m0s].mp4",
              "sourceDuration" : 1643,
              "sourceSize" : 5368709120,
              "speed" : 0.5,
              "start" : 354,
              "title" : "Final “1\/2” – Zürich ⚽️",
              "volume" : 0
            },
            {
              "end" : 8.00001,
              "id" : "9B2D7E11-0C4A-4E57-8B1F-2A6C5D3E4F50",
              "path" : "\/Users\/me\/Movies\/Party.mov",
              "sourceDuration" : 60.5,
              "sourceSize" : 12,
              "start" : 0.30000000000000004,
              "title" : "Party"
            }
          ]
        }
    """.trimIndent()

    @Test fun opensAListFromTheMac() {
        home.mkdirs()
        list.writeText(fromTheMac)
        val (a, b) = store.open().shots
        assertEquals(Shot("3F2504E0-4F89-41D3-9A0C-0305E82C3301", "/Users/me/Movies/Final [dQw4w9WgXcQ] 1080p [clip 39m37s-1h7m0s].mp4",
            "Final “1/2” – Zürich ⚽️", 354.0, 362.04, 1643.0, 5_368_709_120, SafeCopy("3F2504E0-4F89-41D3-9A0C-0305E82C3301-35200-36404.mov", 352.0, 12.04), 0.5, 0.0), a)
        assertEquals(16.08, a.duration, 1e-9)
        assertEquals(Shot("9B2D7E11-0C4A-4E57-8B1F-2A6C5D3E4F50", "/Users/me/Movies/Party.mov", "Party", 0.1 + 0.2, 8.00001, 60.5, 12), b)
        assertFalse(b.adjusted)
    }

    @Test fun writesWhatTheMacWrites() {
        store.save(Store.json.decodeFromString<Project>(fromTheMac).shots)
        // The same names, and nothing for what isn't set. 354 and 354.0 are the same number to both.
        fun plain(e: JsonElement): Any = when (e) {
            is JsonObject -> e.mapValues { plain(it.value) }
            is JsonArray -> e.map(::plain)
            is JsonPrimitive -> if (e.isString) e.content else e.content.toDouble()
        }
        assertEquals(plain(Store.json.parseToJsonElement(fromTheMac)), plain(Store.json.parseToJsonElement(list.readText())))
    }

    @Test fun opensListsFromOtherVersions() {
        home.mkdirs()
        list.writeText("""{"shots": [{"id": "A", "path": "p", "title": "t", "start": 1, "end": 5, "sourceDuration": 9, "sourceSize": 3, "colour": "red"}], "version": 7}""")
        assertEquals(listOf(Shot("A", "p", "t", 1.0, 5.0, 9.0, 3)), store.open().shots)
    }

    @Test fun keepsWhatOnlyOtherVersionsKnow() {
        home.mkdirs()
        val name = "music-3F2504E0-4F89-41D3-9A0C-0305E82C3301.m4a"
        val finish = """"fade": "crossfade", "music": {"file": "$name", "title": "Summer", "volume": 0.5}"""
        list.writeText("""{"shots": [], $finish}""")
        val music = copied(name).single()
        store.tidy(store.open().used)
        val clip = clip(1)
        store.save(listOf(clip))
        val now = Store.json.parseToJsonElement(list.readText()).jsonObject
        assertEquals(Store.json.parseToJsonElement("{$finish}"), JsonObject(now - "shots"))
        assertEquals(listOf(clip), store.open().shots)
        assertTrue(music.exists())
    }

    @Test fun theBackupIsTheListAsItWasAtTheStart() {
        store.save(listOf(clip(1)))
        store.open()
        store.save(listOf(clip(2)))
        assertEquals("Clip 1", Store.json.decodeFromString<Project>(backup.readText()).shots.single().title)
        store.open()
        assertEquals("Clip 2", Store.json.decodeFromString<Project>(backup.readText()).shots.single().title)
        // Removing everything and coming back later doesn't lose what there was.
        store.save(emptyList())
        store.open()
        assertEquals("Clip 2", Store.json.decodeFromString<Project>(backup.readText()).shots.single().title)
    }

    @Test fun anUnreadableListIsSetAside() {
        store.save(listOf(clip(1)))
        store.open()
        store.save(listOf(clip(1), clip(2)))
        val broken = list.readText().dropLast(4)
        list.writeText(broken)
        copied(copyName(1), copyName(2), copyName(3))

        val o = store.open(now = 1_790_000_000_123)
        assertEquals("highlights-unreadable-1790000000.json", o.setAside)
        assertTrue(o.shots.isEmpty())
        assertFalse(list.exists())
        assertEquals("not a letter of it is lost", broken, File(home, o.setAside!!).readText())
        assertEquals("the backup is kept", "Clip 1", Store.json.decodeFromString<Project>(backup.readText()).shots.single().title)
        store.tidy(o.used)
        assertEquals("and so is all the footage they name", setOf(copyName(1), copyName(2)), store.copies.list()!!.toSet())

        // A new list begins, and still nothing of the old one is thrown away.
        store.save(listOf(clip(4)))
        copied(copyName(4))
        val again = store.open()
        assertNull(again.setAside)
        store.tidy(again.used)
        assertEquals(setOf(copyName(1), copyName(2), copyName(4)), store.copies.list()!!.toSet())
    }

    @Test fun anUnreadableLibraryIsSetAside() {
        store.save(Shelf(listOf(Video("file:///Videos/a.mp4", "a.mp4", "A", size = 1, added = 2))))
        val broken = File(home, "library.json").run { readText().replace("\"size\"", "\"length\"").also(::writeText) }
        assertTrue(store.videos(now = 1_790_000_000_123).isEmpty())
        assertEquals(broken, File(home, "library-unreadable-1790000000.json").readText())
        assertTrue("its videos are still wanted", "\"file:///Videos/a.mp4\"" in store.lists())
        assertTrue(store.videos().isEmpty())
    }

    @Test fun tidyingOnlyRemovesTheAppsOwnLeftovers() {
        val (wanted, left, unfinished) = copied(copyName(1), copyName(2), ".tmp-3F2504E0")
        val others = copied("holiday.mp4", "notes.txt", copyName(6).lowercase(), "x" + copyName(2), copyName(2) + ".bak", copyName(2).replace(".mp4", ".mov"))
        val inside = File(store.copies, "Folder").apply { mkdirs() }.resolve(copyName(2)).apply { writeText("footage") }
        store.save(listOf(clip(1), clip(5, copied = false)))
        store.tidy(store.open().used)
        assertTrue(wanted.exists())
        assertFalse(left.exists())
        assertFalse(unfinished.exists())
        for (f in others + inside) assertTrue("${f.name} isn't ours to remove", f.exists())
    }

    @Test fun footageOfRemovedClipsStaysForAnotherVisit() {
        store.save(listOf(clip(1), clip(2)))
        store.open()
        store.save(listOf(clip(1)))
        copied(copyName(1), copyName(2))
        store.tidy(store.open().used)
        assertEquals("the backup still names it", setOf(copyName(1), copyName(2)), store.copies.list()!!.toSet())
        store.tidy(store.open().used)
        assertEquals(setOf(copyName(1)), store.copies.list()!!.toSet())
    }

    @Test fun aFailedSaveKeepsTheOldList() {
        store.save(listOf(clip(1)))
        val before = list.readText()
        home.setWritable(false)
        try {
            assumeFalse("an administrator can write anywhere", home.canWrite())
            store.save(listOf(clip(2)))
            fail("Nothing could be written")
        } catch (_: IOException) {
        } finally { home.setWritable(true) }
        assertEquals(before, list.readText())
    }
}

class HistoryTest {
    private fun reel(n: Int) = List(n) { Shot("$it", "p", "t", 0.0, 1.0, 9.0, 3) }

    @Test fun goesBackAndForth() {
        val h = History()
        assertFalse(h.canUndo || h.canRedo)
        assertNull(h.undo(reel(0)))
        assertNull(h.redo(reel(0)))
        var now = reel(0)
        for (n in 1..3) { h.changed(now); now = reel(n) }
        now = h.undo(now)!!
        now = h.undo(now)!!
        assertEquals(reel(1), now)
        assertTrue(h.canUndo && h.canRedo)
        now = h.redo(now)!!
        assertEquals(reel(2), now)
        // Doing something else ends what could be done again.
        h.changed(now)
        now = reel(7)
        assertFalse(h.canRedo)
        now = h.undo(now)!!
        assertEquals(reel(2), now)
        now = h.undo(now)!!
        now = h.undo(now)!!
        assertEquals(reel(0), now)
        assertFalse(h.canUndo)
    }

    @Test fun remembersTheLatestHundred() {
        val h = History(limit = 100)
        for (n in 0 until 130) h.changed(reel(n))
        var now = reel(130)
        var steps = 0
        while (h.canUndo) { now = h.undo(now)!!; steps++ }
        assertEquals(100, steps)
        assertEquals("the oldest are gone", reel(30), now)
        while (h.canRedo) now = h.redo(now)!!
        assertEquals("and all of them can be done again", reel(130), now)
    }
}
