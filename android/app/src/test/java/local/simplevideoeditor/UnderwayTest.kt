package local.simplevideoeditor

import android.app.ApplicationExitInfo
import java.io.File
import local.simplevideoeditor.Exports.Leave
import local.simplevideoeditor.Rules.Next
import local.simplevideoeditor.Rules.Who
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Rule
import org.junit.Test
import org.junit.rules.TemporaryFolder

/** What becomes of an export that is cut short, and what is written down about it. */
class UnderwayTest {
    @get:Rule val folder = TemporaryFolder()

    @Test fun knowsWhoEndedTheApp() {
        fun who(reason: Int?) = Rules.who(reason, updated = false)
        for (r in listOf(ApplicationExitInfo.REASON_USER_REQUESTED, ApplicationExitInfo.REASON_USER_STOPPED)) assertEquals("$r", Who.PERSON, who(r))
        for (r in listOf(ApplicationExitInfo.REASON_CRASH, ApplicationExitInfo.REASON_CRASH_NATIVE, ApplicationExitInfo.REASON_ANR, ApplicationExitInfo.REASON_EXIT_SELF,
            ApplicationExitInfo.REASON_PERMISSION_CHANGE, ApplicationExitInfo.REASON_PACKAGE_UPDATED)) assertEquals("$r", Who.APP, who(r))
        // Android 10 gives no reason, and a later version may have a new one.
        for (r in listOf(null, ApplicationExitInfo.REASON_UNKNOWN, ApplicationExitInfo.REASON_SIGNALED, ApplicationExitInfo.REASON_LOW_MEMORY,
            ApplicationExitInfo.REASON_EXCESSIVE_RESOURCE_USAGE, ApplicationExitInfo.REASON_OTHER, 99)) assertEquals("$r", Who.SYSTEM, who(r))
        assertEquals("an update isn't the person's doing", Who.APP, Rules.who(ApplicationExitInfo.REASON_USER_REQUESTED, updated = true))
    }

    @Test fun beginsAgainTwiceAndThenGivesUp() {
        for (who in listOf(Who.SYSTEM, Who.APP)) assertEquals(listOf(Next.AGAIN, Next.AGAIN, Next.GIVE_UP, Next.GIVE_UP), (1..4).map { Rules.next(who, it) })
        for (starts in 1..4) assertEquals("the person has stopped it", Next.DROP, Rules.next(Who.PERSON, starts))
    }

    @Test fun tellsWhetherTheAppCanBeLeft() {
        for (s in listOf(Leave.ASKING, Leave.YES, Leave.TIME, Leave.REFUSED)) {
            assertEquals(s, Rules.leave(s, restricted = false, stops = false))
            assertEquals(if (s == Leave.YES) Leave.STOPPED else s, Rules.leave(s, restricted = false, stops = true))
            for (stops in listOf(false, true)) assertEquals("what the person can change comes first", Leave.RESTRICTED, Rules.leave(s, restricted = true, stops = stops))
        }
        assertEquals(listOf(Leave.RESTRICTED, Leave.STOPPED, Leave.TIME, Leave.REFUSED), Leave.entries.filter { it.stay })
    }

    @Test fun remembersForAMonthThatTheSystemKills() {
        val now = 1_800_000_000_000
        val month = 30 * 24 * 60 * 60 * 1000L
        assertTrue(Rules.stops(now, now) && Rules.stops(now - month, now))
        assertFalse(Rules.stops(now - month - 1, now))
        assertFalse(Rules.stops(null, now))
        assertFalse("somebody has set the clock back", Rules.stops(now + 1, now))
    }

    @Test fun readsWhyAndroidRefuses() {
        assertEquals(Leave.TIME, Rules.refusal("Time limit already exhausted for foreground service type mediaProcessing"))
        assertEquals(Leave.REFUSED, Rules.refusal("startForegroundService() not allowed due to mAllowStartForeground false: service local/.ExportService"))
        assertEquals(Leave.REFUSED, Rules.refusal(null))
    }

    @Test fun beginsAgainWhenTheVideoChipMayHaveBeenTaken() {
        assertFalse("not from an app on screen", Rules.again(away = false, at = 0.4f, before = null))
        assertTrue(Rules.again(away = true, at = 0.4f, before = null) && Rules.again(away = true, at = 0.4f, before = 0.7f))
        assertTrue("another app still has it", Rules.again(away = true, at = 0f, before = 0f))
        assertFalse("the footage is broken there", Rules.again(away = true, at = 0.402f, before = 0.4f))
    }

    private val clip = Shot(path = "content://videos/1", title = "Zürich “1/2”", start = 0.1 + 0.2, end = 9.0, sourceDuration = 100.0, sourceSize = 1000)

    @Test fun writesDownEverythingAnExportNeeds() {
        val all = Underway(listOf(clip.copy(copy = SafeCopy("a.mp4", 1.5, 12.0), speed = 0.5, volume = 0.0), clip), Choice(1080, 30, Shape.TALL, fill = true, compatible = true),
            Finish(Fade.CROSS, Music("music.mp3", "Song", 0.4)), "/data/Shots", began = 1_800_000_000_000, starts = 2, alone = 7)
        val plain = Underway(listOf(clip), Choice(), Finish(), "/data/Shots")
        assertNull(Diary(folder.root).underway)
        for (u in listOf(all, plain)) {
            Diary(folder.root).underway = u
            assertEquals(u, Diary(folder.root).underway)
        }
        Diary(folder.root).underway = null
        assertNull(Diary(folder.root).underway)
        assertTrue("nothing is left behind", folder.root.list()!!.isEmpty())
    }

    @Test fun remembersHowItEndedAndWhenTheSystemKilled() {
        val diary = Diary(folder.root)
        assertNull(diary.end)
        assertNull(diary.killed)
        diary.end = Exports.Stage.Failed("Can’t find it", clip)
        diary.killed = 1_800_000_000_000
        val end = Diary(folder.root).end as Exports.Stage.Failed
        assertEquals("Can’t find it" to clip, end.message to end.missing)
        assertEquals(1_800_000_000_000, Diary(folder.root).killed)
        diary.end = null
        diary.killed = null
        assertTrue("nothing is left behind", folder.root.list()!!.isEmpty())
    }

    @Test fun ignoresWhatCannotBeRead() {
        for (text in listOf("", "{", "[]", """{ "shots": [] }""", "soon")) {
            for (name in listOf("export.json", "export-end.json", "export-killed")) File(folder.root, name).writeText(text)
            Diary(folder.root).run { assertNull(text, underway); assertNull(text, end); assertNull(text, killed) }
        }
    }
}
