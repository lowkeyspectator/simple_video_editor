package local.simplevideoeditor

import android.app.Instrumentation
import android.content.Intent
import android.os.SystemClock
import android.provider.Settings
import android.view.View
import android.view.accessibility.AccessibilityEvent
import android.view.accessibility.AccessibilityManager
import androidx.activity.ComponentActivity
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.runtime.Composable
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.runtime.getValue
import androidx.compose.runtime.key
import androidx.compose.runtime.mutableFloatStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.toPixelMap
import androidx.compose.ui.platform.LocalView
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.semantics.LiveRegionMode
import androidx.compose.ui.semantics.SemanticsActions
import androidx.compose.ui.semantics.SemanticsProperties
import androidx.compose.ui.test.DeviceConfigurationOverride
import androidx.compose.ui.test.FontScale
import androidx.compose.ui.test.ForcedSize
import androidx.compose.ui.test.SemanticsMatcher
import androidx.compose.ui.test.assert
import androidx.compose.ui.test.assertCountEquals
import androidx.compose.ui.test.assertHeightIsAtLeast
import androidx.compose.ui.test.assertIsDisplayed
import androidx.compose.ui.test.assertTouchHeightIsEqualTo
import androidx.compose.ui.test.captureToImage
import androidx.compose.ui.test.hasAnyAncestor
import androidx.compose.ui.test.hasContentDescription
import androidx.compose.ui.test.hasScrollAction
import androidx.compose.ui.test.junit4.v2.createAndroidComposeRule
import androidx.compose.ui.test.onAllNodesWithText
import androidx.compose.ui.test.onNodeWithContentDescription
import androidx.compose.ui.test.onNodeWithTag
import androidx.compose.ui.test.onNodeWithText
import androidx.compose.ui.test.performClick
import androidx.compose.ui.test.performScrollTo
import androidx.compose.ui.test.then
import androidx.compose.ui.text.TextLayoutResult
import androidx.compose.ui.unit.DpSize
import androidx.compose.ui.unit.dp
import androidx.core.app.NotificationManagerCompat
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.LifecycleOwner
import androidx.lifecycle.LifecycleRegistry
import androidx.lifecycle.compose.LocalLifecycleOwner
import androidx.test.ext.junit.runners.AndroidJUnit4
import androidx.test.platform.app.InstrumentationRegistry
import java.util.Collections
import org.junit.After
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Rule
import org.junit.Test
import org.junit.runner.RunWith

/** What the export sheet says while the video is being made, also in small windows and in large letters. */
@RunWith(AndroidJUnit4::class)
class RunningTest {
    @get:Rule val rule = createAndroidComposeRule<ComponentActivity>()
    private val app = Look.app

    /** A window, and what it leaves for this between the system's bars, the sheet's handle or the dialog's edges. */
    private enum class Room(val window: DpSize, val size: DpSize) {
        TALL(DpSize(411.dp, 914.dp), DpSize(411.dp, 818.dp)),
        TALL_ASIDE(DpSize(914.dp, 411.dp), DpSize(760.dp, 331.dp)),
        USUAL(DpSize(360.dp, 780.dp), DpSize(360.dp, 647.dp)),
        SMALL(DpSize(360.dp, 640.dp), DpSize(360.dp, 520.dp)),
        SMALL_ASIDE(DpSize(640.dp, 360.dp), DpSize(592.dp, 256.dp)),
        /** Half of an upright screen. */
        HALF(DpSize(411.dp, 450.dp), DpSize(411.dp, 330.dp)),
        TABLET(DpSize(1280.dp, 800.dp), DpSize(520.dp, 640.dp)),
        SMALL_TABLET(DpSize(960.dp, 600.dp), DpSize(520.dp, 460.dp)),
    }

    private var room by mutableStateOf(Room.TALL)
    private var font by mutableFloatStateOf(1f)
    private var stage by mutableStateOf<Exports.Stage>(Exports.Stage.Running)
    private var cancelled = 0
    private lateinit var view: View
    private val reader by lazy { InstrumentationRegistry.getInstrumentation().uiAutomation }

    @After fun reset() = say(Exports.Leave.ASKING, left = null)

    private fun show(begins: Boolean = false) = rule.setContent {
        view = LocalView.current
        DeviceConfigurationOverride(DeviceConfigurationOverride.ForcedSize(room.size) then DeviceConfigurationOverride.FontScale(font)) {
            Still {
                Box(Modifier.fillMaxSize().testTag("room")) { key(room, font) { Making(stage, room.window, begins, { cancelled++ }, {}, {}, {}) } }
            }
        }
    }

    /** The app's theme, in which the readings stand still. They would change every second, and then the screen never comes to rest. */
    @Composable
    private fun Still(content: @Composable () -> Unit) {
        val hidden = remember { object : LifecycleOwner { override val lifecycle = LifecycleRegistry(this).apply { currentState = Lifecycle.State.CREATED } } }
        CompositionLocalProvider(LocalLifecycleOwner provides hidden) { HighlightsTheme(content = content) }
    }

    private fun say(leave: Exports.Leave, restarted: Boolean = false, left: Double? = 125.0) {
        rule.runOnUiThread { Exports.leave = leave; Exports.restarted = restarted; Exports.left = left }
        rule.waitForIdle()
    }

    private fun title(leave: Exports.Leave) = app.getString(if (leave == Exports.Leave.YES) R.string.leave_yes else R.string.leave_no)
    private fun text(leave: Exports.Leave, restarted: Boolean = false, notifies: Boolean = NotificationManagerCompat.from(app).areNotificationsEnabled()): String {
        val why = app.getString(when (leave) {
            Exports.Leave.RESTRICTED -> R.string.leave_restricted
            Exports.Leave.STOPPED -> R.string.leave_stopped
            Exports.Leave.TIME -> R.string.leave_time
            Exports.Leave.REFUSED -> R.string.leave_refused
            else -> if (notifies) R.string.leave_yes_told else R.string.leave_yes_untold
        })
        return if (restarted) app.getString(R.string.leave_restarted, why) else why
    }

    /** The card as a screen reader finds it: one thing, which it also tells without being asked. */
    private fun card(title: String, text: String) = rule.onNodeWithContentDescription("$title. $text")
        .assert(SemanticsMatcher.expectValue(SemanticsProperties.LiveRegion, LiveRegionMode.Polite))
    private fun cards() = rule.onAllNodes(hasContentDescription("${title(Exports.Leave.YES)}.", substring = true) or hasContentDescription("${title(Exports.Leave.TIME)}.", substring = true))
    private fun button(text: Int) = rule.onNodeWithText(app.getString(text))

    private val answers = Exports.Leave.entries - Exports.Leave.ASKING

    @Test fun saysWhetherTheAppCanBeLeft() {
        show()
        cards().assertCountEquals(0)
        for (restarted in listOf(false, true)) for (leave in answers) {
            say(leave, restarted)
            card(title(leave), text(leave, restarted))
            // Nothing is left of the answer before.
            cards().assertCountEquals(1)
            for (words in listOf(title(leave), text(leave, restarted))) rule.onNodeWithText(words, useUnmergedTree = true).assertExists()
            rule.onAllNodesWithText(app.getString(R.string.leave_settings)).assertCountEquals(if (leave == Exports.Leave.RESTRICTED) 1 else 0)
            rule.onNodeWithText(app.timeLeft(125.0)).assert(SemanticsMatcher.keyNotDefined(SemanticsProperties.LiveRegion))
        }
        say(Exports.Leave.ASKING)
        cards().assertCountEquals(0)
    }

    @Test fun promisesANotificationOnlyWhenThereCanBeOne() {
        var allowed by mutableStateOf(false)
        rule.setContent { Still { Column { Running(low = false, notifies = allowed) } } }
        say(Exports.Leave.YES)
        card(title(Exports.Leave.YES), text(Exports.Leave.YES, notifies = false))
        rule.runOnUiThread { allowed = true }
        card(title(Exports.Leave.YES), text(Exports.Leave.YES, notifies = true))
        say(Exports.Leave.TIME)
        card(title(Exports.Leave.TIME), text(Exports.Leave.TIME))
    }

    /** Whether all words are there in full, once they are scrolled to. Very large ones can be taller than the window. */
    private fun assertReadable(what: String) {
        val window = rule.onNodeWithTag("room").fetchSemanticsNode().boundsInRoot
        val texts = rule.onAllNodes(SemanticsMatcher.keyIsDefined(SemanticsProperties.Text), useUnmergedTree = true)
        for (i in texts.fetchSemanticsNodes().indices) {
            texts[i].fetchSemanticsNode().let { n -> val c = rule.onNode(hasScrollAction()).fetchSemanticsNode(); android.util.Log.i("scroll", "$what: ${n.config[SemanticsProperties.Text]} ${n.positionInRoot} ${n.size}, column ${c.positionInRoot} ${c.size}, at ${c.config[SemanticsProperties.VerticalScrollAxisRange].run { "${value()} of ${maxValue()}" }}, room $window") }
            if (hasAnyAncestor(hasScrollAction()).matches(texts[i].fetchSemanticsNode())) texts[i].performScrollTo()
            android.util.Log.i("scroll", "  there")
            val node = texts[i].fetchSemanticsNode()
            val name = "$what: ${node.config[SemanticsProperties.Text]}"
            val laid = ArrayList<TextLayoutResult>().also { node.config[SemanticsActions.GetTextLayoutResult].action!!(it) }.single()
            val lines = 0 until laid.lineCount
            // Not with hasVisualOverflow, which is also true for a short text in a wide place.
            assertFalse("$name is cut off", laid.multiParagraph.didExceedMaxLines || laid.getLineBottom(lines.last) > node.size.height + 1 ||
                lines.any { laid.getLineRight(it) - laid.getLineLeft(it) > node.size.width + 1 })
            val seen = node.boundsInRoot
            assertEquals("$name, its width", node.size.width.toFloat(), seen.width, 1f)
            assertEquals("$name, its height", minOf(node.size.height.toFloat(), window.height), seen.height, 1f)
            assertTrue("$name at $seen in $window", seen.left >= window.left && seen.top >= window.top && seen.right <= window.right && seen.bottom <= window.bottom)
        }
    }

    @Test fun everythingCanBeReadAndCancelled() {
        show()
        for (r in Room.entries) for (f in listOf(1f, 1.3f, 2f)) {
            rule.runOnUiThread { room = r; font = f }
            // The longest words, and the only button.
            for (leave in listOf(Exports.Leave.ASKING, Exports.Leave.YES, Exports.Leave.RESTRICTED)) {
                say(leave, restarted = true, left = null)
                assertReadable("$r at $f, $leave")
            }
            val before = cancelled
            button(R.string.cancel).assertIsDisplayed().assertHeightIsAtLeast(48.dp).performClick()
            assertEquals("Cancel in $r at $f", before + 1, cancelled)
        }
    }

    @Test fun allOfItIsSeenAtOnce() {
        show()
        for (r in listOf(Room.TALL, Room.USUAL, Room.TABLET, Room.SMALL_TABLET)) {
            rule.runOnUiThread { room = r }
            for (leave in answers) {
                say(leave)
                assertEquals("$r, $leave: what is below the edge", 0f, rule.onNode(hasScrollAction()).fetchSemanticsNode().config[SemanticsProperties.VerticalScrollAxisRange].maxValue())
            }
        }
    }

    /** Compose only sends events while a screen reader is on, which this test isn't to Android. */
    private fun sendEvents() {
        // Android switches this on a moment after the test asks for events, and doesn't take any before.
        reader.serviceInfo
        rule.waitUntil(5_000) { app.getSystemService(AccessibilityManager::class.java).isEnabled }
        rule.runOnUiThread {
            val sender = view.javaClass.declaredFields.single { it.type.simpleName.startsWith("AndroidComposeViewAccessibilityDelegate") }.apply { isAccessible = true }.get(view)!!
            sender.javaClass.declaredFields.single { "ForceEnabled" in it.name }.apply { isAccessible = true }.setBoolean(sender, true)
        }
    }

    /** What a screen reader tells by itself while something changes. */
    private fun told(change: () -> Unit): List<String> {
        val events = Collections.synchronizedList(ArrayList<AccessibilityEvent>())
        // Asked about while they come in, Android 10 stops the app for five seconds. So they are only looked into afterwards.
        reader.setOnAccessibilityEventListener { if (it.eventType == AccessibilityEvent.TYPE_WINDOW_CONTENT_CHANGED) events.add(@Suppress("DEPRECATION") AccessibilityEvent.obtain(it)) }
        // The clock goes on in small steps, because Compose looks for changes in between, on the main thread.
        rule.mainClock.autoAdvance = false
        try {
            change()
            repeat(30) { rule.mainClock.advanceTimeBy(50); InstrumentationRegistry.getInstrumentation().waitForIdleSync() }
            SystemClock.sleep(500)
        } finally { reader.setOnAccessibilityEventListener(null); rule.mainClock.autoAdvance = true }
        return events.toList().filter { it.source?.liveRegion == View.ACCESSIBILITY_LIVE_REGION_POLITE }.mapNotNull { it.contentDescription?.toString() }
    }

    @Test fun screenReaderTellsWhatChanges() {
        show()
        sendEvents()
        told { say(Exports.Leave.ASKING, left = 60.0) }     // events are about what differs from the time before
        for (leave in answers) assertEquals(listOf("${title(leave)}. ${text(leave)}"), told { say(leave) })
        assertEquals("the time left", emptyList<String>(), told { say(answers.last(), left = 60.0) })
        assertEquals("nothing known", emptyList<String>(), told { say(Exports.Leave.ASKING) })
        assertEquals(listOf("${title(Exports.Leave.YES)}. ${text(Exports.Leave.YES)}"), told { say(Exports.Leave.YES) })
        assertEquals(listOf(app.getString(R.string.export_failed)), told { rule.runOnUiThread { stage = Exports.Stage.Failed("It is over.") } })
    }

    @Test fun ringComesBackWhenItGoesOn() {
        show()
        val ring = rule.onNode(SemanticsMatcher.keyIsDefined(SemanticsProperties.ProgressBarRangeInfo))
        rule.runOnUiThread { stage = Exports.Stage.Failed("It is over.") }
        rule.waitForIdle()
        rule.runOnUiThread { stage = Exports.Stage.Running }
        rule.waitForIdle()
        val drawn = ring.captureToImage().toPixelMap()
        assertTrue("nothing to be seen", (0 until drawn.width).any { drawn[it, drawn.height / 2] != drawn[0, 0] })
    }

    @Test fun placeIsKeptUntilTheAnswerIsKnown() {
        show()
        fun below() = button(R.string.cancel).fetchSemanticsNode().boundsInRoot.top
        val before = below()
        say(Exports.Leave.YES)
        assertEquals(before, below(), 1f)
    }

    @Test fun comesInWhenTheExportBegins() {
        say(Exports.Leave.YES)
        rule.mainClock.autoAdvance = false
        show(begins = true)
        rule.mainClock.advanceTimeBy(100)
        cards().assertCountEquals(0)
        rule.mainClock.advanceTimeBy(1000)
        cards().assertCountEquals(1)
    }

    @Test fun leadsToAndroidsPageAboutTheApp() {
        val asked = ArrayList<Intent>()
        // Takes note of the page instead of opening it.
        val monitor = object : Instrumentation.ActivityMonitor() {
            override fun onStartActivity(intent: Intent) = Instrumentation.ActivityResult(0, null).also { asked += intent }
        }
        show()
        for (r in Room.entries) {
            rule.runOnUiThread { room = r }
            say(Exports.Leave.RESTRICTED)
            asked.clear()
            InstrumentationRegistry.getInstrumentation().addMonitor(monitor)
            try { button(R.string.leave_settings).performScrollTo().assertTouchHeightIsEqualTo(48.dp).performClick() }
            finally { InstrumentationRegistry.getInstrumentation().removeMonitor(monitor) }
            val page = asked.single()
            assertEquals(Settings.ACTION_APPLICATION_DETAILS_SETTINGS, page.action)
            assertEquals("package:${app.packageName}", page.dataString)
            assertTrue("Android has it", page.resolveActivity(app.packageManager) != null)
        }
    }

    @Test fun screenStaysOnWhileTheAppHasToStayOpen() {
        show()
        assertFalse(view.keepScreenOn)
        for (leave in Exports.Leave.entries) {
            say(leave)
            assertEquals("$leave", leave != Exports.Leave.ASKING && leave != Exports.Leave.YES, view.keepScreenOn)
        }
        assertTrue(view.keepScreenOn)
        rule.runOnUiThread { stage = Exports.Stage.Failed("It is over.") }
        rule.onNodeWithText("It is over.").assertIsDisplayed()
        assertFalse("afterwards", view.keepScreenOn)
        button(R.string.cancel).assertDoesNotExist()
    }
}
