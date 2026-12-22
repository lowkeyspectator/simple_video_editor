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
    private val marker get() = File(home, "highlights-emptied")

    @Before fun prepare() {
        home = File(folder.root, "Highlights")
        store = Store(home)
    }

    private fun copyName(n: Int) = "3F2504E0-4F89-41D3-9A0C-%012X-%d-%d.mp4".format(n, n * 100, n * 100 + 1200)
    private fun clip(n: Int, copied: Boolean = true) = Shot(path = "content://videos/$n", title = "Clip $n", start = n.toDouble(), end = n + 8.0,
        sourceDuration = 100.0, sourceSize = 1000, copy = if (copied) SafeCopy(copyName(n), n.toDouble(), 12.0) else null)
    private fun Store.save(shots: List<Shot>) = save(shots, Finish())
    private fun copied(vararg names: String) = names.map { File(store.copies.apply { mkdirs() }, it).apply { writeText("footage") } }

    @Test fun beginsEmpty() {
        val o = store.open()
        assertTrue(o.shots.isEmpty() && o.used.isEmpty() && store.videos().isEmpty())
        assertEquals(Finish(), o.finish)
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

    private fun musicName(n: Int, kind: String = "m4a") = "music-3F2504E0-4F89-41D3-9A0C-%012X.%s".format(n, kind)

    // Written by the Mac app, which puts the parts in alphabetical order.
    private val withMusic = """{
        "fade" : "crossfade",
        "music" : { "file" : "${musicName(1)}", "title" : "Summer “1\/2”", "volume" : 0.25 },
        "shots" : []
    }"""

    @Test fun musicAndFadesAreTheSameOnTheMac() {
        home.mkdirs()
        list.writeText(withMusic)
        val o = store.open()
        assertEquals(Finish(Fade.CROSS, Music(musicName(1), "Summer “1/2”", 0.25)), o.finish)
        store.save(o.shots, o.finish)
        assertEquals(Store.json.parseToJsonElement(withMusic), Store.json.parseToJsonElement(list.readText()))
        // What isn't used isn't mentioned.
        store.save(o.shots, Finish(music = Music(musicName(1), "Loud")))
        assertEquals("""{"shots":[],"music":{"file":"${musicName(1)}","title":"Loud"}}""", Store.json.parseToJsonElement(list.readText()).toString())
        store.save(o.shots, Finish(Fade.BLACK))
        assertEquals("""{"shots":[],"fade":"black"}""", Store.json.parseToJsonElement(list.readText()).toString())
        assertEquals(Finish(Fade.BLACK), Store(home).open().finish)
        store.save(o.shots, Finish())
        assertEquals("""{"shots":[]}""", Store.json.parseToJsonElement(list.readText()).toString())
    }

    @Test fun nothingUnexpectedCostsAnyoneTheirClips() {
        val clips = listOf(clip(1), clip(2))
        for (odd in listOf(""""fade": "sparkle", "music": 7""", """"fade": 3, "music": {"title": "No file"}""", """"fade": null, "music": null""",
            """"fade": ["black"], "music": {"file": "f", "title": "t", "volume": "loud"}""")) {
            store.save(clips)
            list.writeText("{$odd, " + list.readText().trimStart().drop(1))
            val o = store.open()
            assertNull(odd, o.setAside)
            assertEquals(odd, Finish(), o.finish)
            assertEquals(odd, clips, o.shots)
            // It stays as it is for the version that knows what to do with it.
            store.save(clips.take(1))
            assertEquals(Store.json.parseToJsonElement("{$odd}"), JsonObject(Store.json.parseToJsonElement(list.readText()).jsonObject - "shots"))
            // Unless something else is chosen here.
            store.save(clips, Finish(Fade.BLACK, Music(musicName(1), "Song")))
            assertEquals(Finish(Fade.BLACK, Music(musicName(1), "Song")), store.open().finish)
        }
    }

    @Test fun keepsWhatOnlyOtherVersionsKnow() {
        home.mkdirs()
        val more = """"titles": {"font": "Round", "file": "${musicName(3)}"}, "version": 3"""
        list.writeText("""{"shots": [], $more}""")
        val (theirs, nobodys) = copied(musicName(3), musicName(4))
        store.tidy(store.open().used)
        val clip = clip(1)
        store.save(listOf(clip), Finish(Fade.BLACK))
        val now = Store.json.parseToJsonElement(list.readText()).jsonObject
        assertEquals(Store.json.parseToJsonElement("{$more}"), JsonObject(now - "shots" - "fade"))
        assertEquals(listOf(clip), store.open().shots)
        assertTrue(theirs.exists())
        assertFalse(nobodys.exists())
    }

    @Test fun musicStaysForAsLongAsSomethingNamesIt() {
        val (first, second) = copied(musicName(1), musicName(2, "mp3"))
        val other = copied("music.mp3", "music-1.m4a", musicName(1) + ".bak", "Summer.m4a")
        store.save(listOf(clip(1)), Finish(music = Music(first.name, "One")))
        store.tidy(store.open().used)
        assertTrue(first.exists())
        assertFalse("nobody wanted it", second.exists())
        // Replaced, but the backup still knows the old one.
        copied(second.name)
        store.save(listOf(clip(1)), Finish(music = Music(second.name, "Two")))
        store.tidy(store.open().used)
        assertTrue(first.exists() && second.exists())
        store.tidy(store.open().used)
        assertFalse(first.exists())
        assertTrue(second.exists())
        for (f in other) assertTrue("${f.name} isn't ours to remove", f.exists())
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

    @Test fun copiesGoAtTheSecondEmptiedStart() {
        store.save(listOf(clip(1), clip(2)))
        store.open()
        store.save(emptyList())
        copied(copyName(1), copyName(2))
        store.tidy(store.open().used)
        assertEquals("the backup still names them", setOf(copyName(1), copyName(2)), store.copies.list()!!.toSet())
        assertTrue(backup.exists() && marker.exists())
        store.tidy(store.open().used)
        assertEquals(setOf<String>(), store.copies.list()!!.toSet())
        assertFalse(backup.exists())
        assertFalse(marker.exists())
    }

    @Test fun aListWithoutShotsNeverFreesAnything() {
        store.save(listOf(clip(1), clip(2)))
        store.open()
        copied(copyName(1), copyName(2))
        list.writeText("""{"version": 4}""")
        repeat(3) {
            val o = store.open()
            assertTrue(o.shots.isEmpty())
            assertNull(o.setAside)
            store.tidy(o.used)
        }
        assertEquals(setOf(copyName(1), copyName(2)), store.copies.list()!!.toSet())
        assertTrue(backup.exists() && list.exists())
        assertFalse(marker.exists())
    }

    @Test fun aDamagedListKeepsTheBackupForGood() {
        store.save(listOf(clip(1), clip(2)))
        store.open()
        copied(copyName(1), copyName(2))
        list.writeText("not json")
        assertTrue(store.open().setAside!!.startsWith("highlights-unreadable-"))
        store.save(emptyList())
        repeat(3) { store.tidy(store.open().used) }
        assertEquals("the backup still names them", setOf(copyName(1), copyName(2)), store.copies.list()!!.toSet())
        assertTrue(backup.exists())
        assertFalse(marker.exists())
    }

    @Test fun aClipBeginsTheEmptiedCountAgain() {
        store.save(listOf(clip(1)))
        store.open()
        copied(copyName(1), copyName(2))
        store.save(emptyList())
        store.open()
        store.save(listOf(clip(2)))
        store.tidy(store.open().used)
        assertEquals(setOf(copyName(1), copyName(2)), store.copies.list()!!.toSet())
        store.save(emptyList())
        store.tidy(store.open().used)
        assertEquals("the count began again", setOf(copyName(2)), store.copies.list()!!.toSet())
        assertTrue(backup.exists())
        store.tidy(store.open().used)
        assertEquals(setOf<String>(), store.copies.list()!!.toSet())
        assertFalse(backup.exists())
    }

    @Test fun musicNamedByAnEmptiedListStays() {
        val (song, footage) = copied(musicName(1), copyName(1))
        store.save(listOf(clip(1)), Finish(music = Music(song.name, "Song")))
        store.open()
        store.save(emptyList(), Finish(music = Music(song.name, "Song")))
        store.tidy(store.open().used)
        assertTrue(song.exists() && footage.exists())
        store.tidy(store.open().used)
        assertTrue(song.exists())
        assertFalse(footage.exists())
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
        val h = History<List<Shot>>()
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
        val h = History<List<Shot>>(limit = 100)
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
