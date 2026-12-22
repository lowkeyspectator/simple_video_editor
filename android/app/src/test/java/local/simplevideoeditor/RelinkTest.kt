package local.simplevideoeditor

import local.simplevideoeditor.Relink.Fit
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNotEquals
import org.junit.Assert.assertNull
import org.junit.Assert.assertSame
import org.junit.Assert.assertTrue
import org.junit.Test

class RelinkTest {
    private fun video(uri: String = "content://media/7", name: String = "Final.mp4", size: Long = 1000, duration: Double = 100.0, width: Int = 1920, height: Int = 1080,
        added: Long = 5, recorded: Long? = null, watched: Double = 0.0) =
        Video(uri, name, VideoName(name).title, null, size, added, recorded, duration, width, height, watched = watched)
    private fun lost(path: String = "content://media/1", size: Long = 1000, duration: Double = 100.0, name: String? = "Final.mp4", picture: Pair<Int, Int>? = 1920 to 1080, recorded: Long? = null) =
        Lost(path, size, duration, "Final", name, picture, recorded)
    private fun shot(start: Double, end: Double, path: String = "content://media/1", size: Long = 1000, copy: SafeCopy? = null) =
        Shot(path = path, title = "Final", start = start, end = end, sourceDuration = 100.0, sourceSize = size, copy = copy)

    @Test fun theSameVideoNeedsNoQuestion() {
        assertEquals(Fit.SAME, Relink.fit(video(), lost()))
        assertEquals("renamed", Fit.SAME, Relink.fit(video(name = "Other.mp4"), lost()))
        assertEquals("other bytes, but the same length and picture", Fit.SAME, Relink.fit(video(size = 900), lost()))
        assertEquals("systems don't agree on lengths to the last frame", Fit.SAME, Relink.fit(video(duration = 100.4), lost()))
        assertEquals(Fit.SAME, Relink.fit(video(), lost(picture = null)))
    }

    @Test fun doubtsAreAskedAbout() {
        assertEquals(Fit.OTHER_FILE, Relink.fit(video(size = 900), lost(picture = null)))
        assertEquals(Fit.OTHER_PICTURE, Relink.fit(video(size = 900, width = 1280, height = 720), lost()))
        assertEquals("upright isn't the same as lying", Fit.OTHER_PICTURE, Relink.fit(video(size = 900, width = 1080, height = 1920), lost()))
        assertEquals(Fit.ROUGHLY, Relink.fit(video(size = 900, duration = 100.5), lost()))
        assertEquals("a size that nobody knows proves nothing", Fit.OTHER_FILE, Relink.fit(video(size = 0), lost(size = 0, picture = null)))
    }

    @Test fun otherVideosAreRefused() {
        assertEquals(Fit.OTHER_LENGTH, Relink.fit(video(size = 900, duration = 160.0), lost()))
        assertEquals("also with the same number of bytes", Fit.OTHER_LENGTH, Relink.fit(video(duration = 160.0), lost()))
        assertEquals(Fit.TOO_SHORT, Relink.fit(video(size = 900, duration = 99.1), lost(), listOf(5.0, 99.05)))
        assertEquals("the clips begin early enough", Fit.ROUGHLY, Relink.fit(video(size = 900, duration = 99.1), lost(), listOf(5.0, 98.9)))
    }

    @Test fun onlyTheVerySameFileComesBackByItself() {
        assertTrue(Relink.certain(video(), lost()))
        assertTrue("whatever the case", Relink.certain(video(name = "FINAL.MP4"), lost()))
        assertTrue("however it is written", Relink.certain(video(name = "Caf\u00e9.mov"), lost(name = "Cafe\u0301.mov")))
        assertFalse("renamed", Relink.certain(video(name = "Other.mp4"), lost()))
        assertFalse("another version", Relink.certain(video(size = 900), lost()))
        assertFalse("another length", Relink.certain(video(duration = 160.0), lost()))
        assertFalse("nothing is known about its size", Relink.certain(video(size = 0), lost(size = 0)))
    }

    @Test fun numbersFromThePhotoPickerAreNoNames() {
        val picked = video(name = "1000000033.mp4", recorded = 5_000_000)
        fun lost(name: String? = "1000000012.mp4", recorded: Long? = 5_000_900, duration: Double = 100.0, picture: Pair<Int, Int>? = 1920 to 1080) =
            lost(name = name, recorded = recorded, duration = duration, picture = picture, size = 1000)
        assertTrue("another number on another phone", Relink.certain(picked, lost()))
        assertTrue("first from Files, then from Photos", Relink.certain(picked, lost(name = "Final.mp4")))
        assertTrue("nobody knows its picture", Relink.certain(picked, lost(picture = null)))
        assertFalse("filmed right after it", Relink.certain(picked, lost(recorded = 5_060_000)))
        assertFalse("nobody knows when it was filmed", Relink.certain(picked, lost(recorded = null)))
        assertFalse("nothing left but its address", Relink.certain(picked, lost(name = null, recorded = null)))
        assertFalse(Relink.certain(picked, lost(picture = 1280 to 720)))
        assertFalse(Relink.certain(picked, lost(duration = 100.4)))
    }

    @Test fun clipsMoveTogether() {
        val copy = SafeCopy("a.mp4", 0.0, 100.0)
        val shots = listOf(shot(1.0, 5.0).copy(speed = 0.5, volume = 0.25), shot(96.0, 100.0), shot(7.0, 9.0, copy = copy), shot(1.0, 5.0, path = "content://media/2"), shot(1.0, 5.0, size = 7))
        val missing = setOf(shots[0].id, shots[1].id, shots[3].id, shots[4].id)
        val new = Relink.apply(video(duration = 99.5), lost(), missing, shots)
        for (i in 0..1) {
            assertNotEquals("a copy made by mistake must not come back", shots[i].id, new[i].id)
            assertEquals("content://media/7", new[i].path)
            assertEquals(99.5, new[i].sourceDuration, 0.0)
            assertNull(new[i].copy)
        }
        assertEquals("everything else about it stays", shots[0].copy(id = new[0].id, path = new[0].path, sourceDuration = 99.5), new[0])
        assertEquals("nothing past the end", 99.5, new[1].end, 0.0)
        assertEquals("it still has its copy, but belongs to the video again", shots[2].copy(path = "content://media/7"), new[2])
        assertSame("another video", shots[3], new[3])
        assertSame("another version of it", shots[4], new[4])
    }

    @Test fun clipsWithACopyOnlyTrustTheVerySameFile() {
        val s = shot(7.0, 9.0, copy = SafeCopy("a.mp4", 0.0, 100.0))
        assertSame(s, Relink.apply(video(size = 900), lost(), emptySet(), listOf(s)).single())
    }

    @Test fun theSameAddressAgainChangesNothing() {
        val s = shot(1.0, 5.0)
        assertSame("access to it was lost, and is back", s, Relink.apply(video(uri = s.path), lost(), setOf(s.id), listOf(s)).single())
        val other = Relink.apply(video(uri = s.path, size = 900), lost(), setOf(s.id), listOf(s)).single()
        assertTrue("another version took its place", other.id != s.id && other.sourceSize == 900L)
    }

    @Test fun theLibraryKeepsItsOrder() {
        val a = video("content://media/1", added = 30, watched = 42.0).copy(title = "My final")
        val b = video("content://media/2", "Other.mp4", added = 20)
        val found = video(added = 99)
        assertEquals(listOf(found.copy(added = 30, watched = 42.0), b), Relink.shelve(found, lost(), listOf(a, b), front = false))
        assertEquals("added again, it goes in front", 99, Relink.shelve(found, lost(), listOf(found, a, b), front = true).single { it.uri == found.uri }.added)
        assertEquals("never twice", 2, Relink.shelve(found, lost(), listOf(found, a, b), front = false).size)
        // A number is no name.
        val picked = video(name = "1000000033.mp4")
        assertEquals("Final.mp4" to "My final", Relink.shelve(picked, lost().copy(title = "My final"), listOf(a), front = false).single().run { name to title })
        val far = lost("/Users/me/x.mp4", name = "Final [clip 1m0s-2m30s].mp4")
        assertEquals("the clip knows what it was called", listOf(far.name, "Final", "1:00 – 2:30"), Relink.shelve(picked, far, listOf(b), front = false).first().run { listOf(name, title, clipLabel) })
        assertEquals("the person has seen it under this one", picked, Relink.shelve(picked, far, listOf(picked), front = false).single())
        assertEquals("a video that was taken off the list joins it again", listOf(found, b), Relink.shelve(found, lost(), listOf(b), front = false))
        assertEquals("one that was there already stays where it is", 7, Relink.shelve(found, lost(), listOf(b, found.copy(added = 7)), front = false).single { it.uri == found.uri }.added)
        assertEquals("the file at that address is another one now", 3, Relink.shelve(found, lost(), listOf(a.copy(size = 7), b), front = false).size)
    }

    @Test fun namesInAddresses() {
        assertEquals("My match.mov", Relink.name("/Users/me/Movies/My match.mov"))
        assertEquals("50% off #1?.mp4", Relink.name("/Users/me/50% off #1?.mp4"))
        assertEquals("a\\b.mp4", Relink.name("/Users/me/a\\b.mp4"))
        assertEquals("My match.mp4", Relink.name("C:\\Users\\me\\Videos\\My match.mp4"))
        assertEquals("Über 1.mp4", Relink.name("file:///data/user/0/app/files/Videos/%C3%9Cber%201.mp4"))
        assertNull(Relink.name("content://media/picker/0/com.android.providers.media.photopicker/media/1000000033"))
        assertNull(Relink.name(""))
    }
}
