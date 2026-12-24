package local.simplevideoeditor

import android.Manifest
import android.accessibilityservice.AccessibilityService
import android.content.Intent
import android.content.pm.PackageManager
import android.graphics.Bitmap
import android.graphics.Color
import android.os.Build
import android.os.SystemClock
import android.os.health.SystemHealthManager
import androidx.activity.ComponentActivity
import androidx.activity.compose.setContent
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.width
import androidx.compose.material3.MaterialTheme
import androidx.compose.runtime.Composable
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableFloatStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Modifier
import androidx.compose.ui.MotionDurationScale
import androidx.compose.ui.geometry.Rect
import androidx.compose.ui.graphics.asAndroidBitmap
import androidx.compose.ui.layout.onSizeChanged
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.platform.LocalWindowInfo
import androidx.compose.ui.platform.WindowInfo
import androidx.compose.ui.test.assertCountEquals
import androidx.compose.ui.test.captureToImage
import androidx.compose.ui.test.hasClickAction
import androidx.compose.ui.test.hasContentDescription
import androidx.compose.ui.test.junit4.v2.createComposeRule
import androidx.compose.ui.test.onNodeWithContentDescription
import androidx.compose.ui.test.onNodeWithText
import androidx.compose.ui.text.rememberTextMeasurer
import androidx.compose.ui.unit.Density
import androidx.compose.ui.unit.IntSize
import androidx.compose.ui.unit.dp
import androidx.lifecycle.Lifecycle
import androidx.test.ext.junit.runners.AndroidJUnit4
import androidx.test.platform.app.InstrumentationRegistry
import java.util.concurrent.atomic.AtomicBoolean
import kotlin.concurrent.thread
import kotlin.math.max
import org.junit.After
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Rule
import org.junit.Test
import org.junit.runner.RunWith

/** What the app says it takes of the phone: whether the numbers are right, and when they are read. */
@RunWith(AndroidJUnit4::class)
class UsageTest {
    private val phone = InstrumentationRegistry.getInstrumentation()

    private fun stretch(seconds: Int, meter: Meter = Meter()): Usage { meter.begin(); Thread.sleep(seconds * 1000L); return meter.read() }

    @Test fun memoryIsTheAppsOwn() {
        val before = stretch(1).memory
        assertTrue("$before", before in 10_000_000..4_000_000_000)
        val picture = Bitmap.createBitmap(4000, 3000, Bitmap.Config.ARGB_8888).apply { eraseColor(Color.RED) }       // 48 MB
        val after = stretch(1).memory
        picture.recycle()
        assertTrue("$before, and with 48 MB more $after", after - before in 30_000_000..90_000_000)
    }

    @Test fun workShowsUpInTheProcessor() {
        val meter = Meter()
        val core = 1f / Runtime.getRuntime().availableProcessors()
        // Right after its start, the app still has this and that to do.
        val before = (1..15).firstNotNullOf { stretch(1, meter).processor.takeIf { it < core / 4 } }
        val busy = AtomicBoolean(true)
        val worker = thread { while (busy.get()) {} }
        val during = stretch(2, meter).processor
        busy.set(false)
        worker.join()
        val after = stretch(2, meter).processor
        assertTrue("one core is $core: $before before, $during during, $after after", during in before + core * 0.6f..before + core * 1.5f && after < during - core * 0.5f)
    }

    @Test fun theNetworkIsNeverUsed() {
        val asked = Look.app.packageManager.getPackageInfo(Look.app.packageName, PackageManager.GET_PERMISSIONS).requestedPermissions.orEmpty().toList()
        assertTrue("$asked", asked.isNotEmpty() && Manifest.permission.INTERNET !in asked)
        assertEquals(0, stretch(1).network)
    }

    private fun until(what: String, done: () -> Boolean) {
        repeat(100) { if (done()) return; Thread.sleep(100) }
        throw AssertionError(what)
    }

    private fun open(content: @Composable () -> Unit) = (phone.startActivitySync(Intent(Look.app, ComponentActivity::class.java).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)) as ComponentActivity)
        .also { phone.runOnMainSync { it.setContent { HighlightsTheme(content = content) } } }

    @Test fun nothingIsReadOutOfSight() {
        val meter = Meter()
        val window = open { Readings(meter) }
        until("nothing is read") { meter.past.count >= 3 }
        phone.uiAutomation.performGlobalAction(AccessibilityService.GLOBAL_ACTION_HOME)
        until("the app stays in sight") { !window.lifecycle.currentState.isAtLeast(Lifecycle.State.STARTED) }
        val count = meter.past.count
        Thread.sleep(Meter.LATE + 1000)
        assertEquals("it went on out of sight", count, meter.past.count)
        Look.app.startActivity(Intent(Look.app, ComponentActivity::class.java).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK or Intent.FLAG_ACTIVITY_REORDER_TO_FRONT))
        until("nothing is read any more") { meter.past.count >= count + 2 }
        meter.past.run { assertEquals("the hills begin anew after so long", this.count - count, memory.size) }
        phone.runOnMainSync { window.finish() }
    }

    /** As they are for a moment while one sheet fades into the next. */
    @Test fun twoAtOnceReadNoMoreOftenThanOne() {
        val meter = Meter()
        var both by mutableStateOf(true)
        val window = open { if (both) Readings(meter); Readings(meter) }
        until("nothing is read") { meter.past.count > 0 }
        val times = mutableSetOf<Long>()
        // By the clock, because short naps get longer when the computer is busy.
        val began = SystemClock.elapsedRealtime()
        while (SystemClock.elapsedRealtime() - began < 4000) { times += meter.past.at; Thread.sleep(20) }
        phone.runOnMainSync { both = false }
        val count = meter.past.count
        until("the other one doesn't go on") { meter.past.count >= count + 2 }
        phone.runOnMainSync { window.finish() }
        assertTrue("${times.size} readings in four seconds", times.size in 3..5)
    }

    @Test fun theGpusFigureComesFromAndroid() {
        val meter = Meter()
        val window = open { Readings(meter) }
        until("nothing is read") { meter.past.count >= 4 }
        val free = meter.past.now!!.free
        phone.runOnMainSync { window.finish() }
        val told = if (Build.VERSION.SDK_INT < 36) null else runCatching { Look.app.getSystemService(SystemHealthManager::class.java).getGpuHeadroom(null) }.getOrNull()
        if (told == null) assertNull("this phone can't tell", free) else assertTrue("$free, and Android says $told", free == null || free in 0f..100f)
    }
}

/** How the readings are shown. */
@RunWith(AndroidJUnit4::class)
class ReadingsTest {
    /** Android's setting for the speed of animations, without changing it for the whole phone. */
    private val motion = object : MotionDurationScale { override var scaleFactor = 1f }
    @get:Rule val page = createComposeRule(motion)

    private var past by mutableStateOf(Past())
    private var graphics by mutableStateOf<Worker?>(null)
    private var video by mutableStateOf<Worker?>(null)
    private var wide by mutableStateOf(328.dp)
    private var font by mutableFloatStateOf(1f)
    private var low by mutableStateOf(false)
    private var high = 0
    private lateinit var measure: (name: String, value: String) -> Int

    private fun show() = page.setContent {
        HighlightsTheme {
            val info = LocalWindowInfo.current
            val window = remember(low) { object : WindowInfo by info { override val containerSize = IntSize(1280, if (low) 720 else 1600) } }
            // At this density, even a wide window fits on the screen of a phone.
            CompositionLocalProvider(LocalDensity provides Density(2f, font), LocalWindowInfo provides window) {
                val ruler = rememberTextMeasurer()
                val type = MaterialTheme.typography
                measure = { name, value -> max(ruler.measure(name, type.bodySmall).size.width, ruler.measure(value, type.titleMedium.digits).size.width) }
                Column(Modifier.width(wide).onSizeChanged { high = it.height }) { Tiles(past, graphics); Encoder(video) }
            }
        }
    }

    private fun read(memory: Int = 212, processor: Float = 0.34f, free: Float? = null) { past = past.plus(Usage(memory * 1_000_000L, processor, 0, free), 0) }

    private fun place(name: String): Rect = page.onNode(hasContentDescription(name, substring = true)).fetchSemanticsNode().boundsInRoot
    private fun places() = listOf("Memory", "Processor", "GPU", "Network").map(::place)

    @Test fun everyTileIsSaidAsOneThing() {
        show()
        for (name in listOf("Memory", "Processor", "GPU", "Network")) page.onNodeWithContentDescription(name).assertExists()
        read()
        for (said in listOf("Memory, 212 MB", "Processor, 34%", "GPU", "Network, Not used")) page.onNodeWithContentDescription(said).assertExists()
        for ((who, said) in listOf(Worker.CHIP to "GPU, In use", Worker.PROCESSOR to "GPU, No GPU", Worker.NOBODY to "GPU, Not needed")) {
            graphics = who
            page.onNodeWithContentDescription(said).assertExists()
        }
        read(processor = 0.043f, free = 63.4f)
        page.onNodeWithContentDescription("Phone’s GPU, 63% free").assertExists()
        page.onNodeWithContentDescription("Processor, 4%").assertExists()
        page.onAllNodes(hasClickAction()).assertCountEquals(0)
    }

    @Test fun screenReadersAreNotToldAboutEveryChange() {
        show()
        read(212)
        page.onNodeWithContentDescription("Memory, 212 MB").assertExists()
        for (memory in 213..220) { read(memory); page.onNodeWithContentDescription("Memory, 212 MB").assertExists() }
        read(221)
        page.onNodeWithContentDescription("Memory, 221 MB").assertExists()
    }

    /** One row, two or four, for the width in dp and the size of the letters. */
    private fun rows(w: Int, f: Float, inLowWindow: Boolean = false): Int {
        wide = w.dp
        font = f
        low = inLowWindow
        past = Past()
        return places().map { it.top }.distinct().size
    }

    @Test fun tilesStandWhereTheirWordsFit() {
        motion.scaleFactor = 0f
        show()
        assertEquals("a small phone", 2, rows(312, 1f))
        assertEquals("a large phone", 2, rows(400, 1f))
        assertEquals("a tablet", 1, rows(472, 1f))
        assertEquals("a small phone on its side", 1, rows(300, 1f, true))
        assertEquals("a large phone on its side", 1, rows(504, 1f, true))
        assertEquals("larger letters", 2, rows(328, 1.3f))
        assertEquals("the largest letters on a small phone", 2, rows(312, 2f))
        assertEquals("the largest letters in half of a screen", 4, rows(200, 2f))
    }

    @Test fun nothingMovesAndEveryWordFits() {
        motion.scaleFactor = 0f       // or each of the many changes would take its time
        show()
        for ((w, l) in listOf(200 to false, 312 to false, 300 to true, 336 to true, 400 to false, 472 to false, 504 to true)) for (f in listOf(1f, 1.3f, 2f)) {
            rows(w, f, l)
            graphics = null
            video = null
            val empty = places()
            val whole = high
            val what = "$w dp${if (l) " in a low window" else ""} at font size $f"
            assertTrue("$what: $empty", empty.first().run { left == 0f && top == 0f } && empty.maxOf { it.right } in w * 2 - 1f..w * 2f && empty.map { it.height }.distinct().size == 1)
            for ((who, free) in Worker.entries.map { it to null } + listOf(null to 7f, null to 100f)) {
                past = Past()
                read(888, 1f, free)
                graphics = who
                video = who ?: Worker.CHIP
                assertEquals("$what with $who and $free", empty, places())
                assertEquals("$what with $who and $free", whole, high)
                val gpu = when (who) { Worker.CHIP -> "In use"; Worker.PROCESSOR -> "No GPU"; Worker.NOBODY -> "Not needed"; null -> "${free!!.toInt()}% free" }
                val all = listOf("Memory" to "888 MB", "Processor" to "100%", (if (free == null) "GPU" else "Phone’s GPU") to gpu, "Network" to "Not used")
                for ((at, words) in empty zip all) assertTrue("$what: $words in $at", at.width > measure(words.first, words.second) + 6)
            }
        }
    }

    @Test fun oneLineSaysWhoEncodes() {
        show()
        val lines = mapOf(Worker.CHIP to "This phone’s video chip encodes your video.",
            Worker.PROCESSOR to "No video chip can do this here, so the processor encodes your video. That takes longer.",
            Worker.NOBODY to "Your clips are joined as they are, so there is little to compute.")
        for (line in lines.values) page.onNodeWithText(line).assertDoesNotExist()
        for ((who, line) in lines) {
            video = who
            page.onNodeWithText(line).assertExists()
            for (other in lines.values - line) page.onNodeWithText(other).assertDoesNotExist()
        }
    }

    /** Reading takes real time, but the pauses in between are the rule's. */
    private fun frames(count: Int = 5) = repeat(count) { page.mainClock.advanceTimeByFrame(); Thread.sleep(10) }
    private fun Meter.next(more: Int = 1) { val goal = past.count + more; repeat(1000) { if (past.count < goal) frames(1) }; frames() }

    @Test fun readingsFollowTheHardware() {
        val meter = Meter()
        page.mainClock.autoAdvance = false
        page.setContent { HighlightsTheme { Readings(meter) } }
        meter.next()
        page.runOnUiThread { Hardware.graphics = Worker.CHIP; Hardware.video = Worker.PROCESSOR }
        frames(30)
        // Where Android has a figure, the tile shows that instead.
        page.onNode(hasContentDescription("GPU, In use") or hasContentDescription("Phone’s GPU, ", substring = true)).assertExists()
        page.onNodeWithText("No video chip can do this here", substring = true).assertExists()
    }

    @After fun forget() { Hardware.graphics = null; Hardware.video = null }

    @Test fun turningThePhoneKeepsThemButAnotherExportBeginsAnew() {
        val meter = Meter()
        var open by mutableStateOf(true)
        fun reopen() { for (now in listOf(false, true)) { page.runOnUiThread { open = now }; frames() } }
        page.mainClock.autoAdvance = false
        page.setContent { HighlightsTheme { if (open) Readings(meter) } }
        val empty = hasContentDescription("Memory")
        page.onNode(empty).assertExists()
        meter.next(2)
        page.onNode(empty).assertDoesNotExist()
        reopen()
        page.onNode(empty).assertDoesNotExist()
        Thread.sleep(Meter.LATE + 500)
        reopen()
        page.onNode(empty).assertExists()
        meter.next()
        page.onNode(empty).assertDoesNotExist()
        assertEquals("only the new values", 1, meter.past.memory.size)
    }

    @Test fun hillsGlideUnlessAnimationsAreOff() {
        repeat(40) { read(processor = if (it % 8 < 4) 0.2f else 0.9f) }
        show()
        for (speed in listOf(1f, 0f)) {
            motion.scaleFactor = speed
            page.mainClock.autoAdvance = true
            page.waitForIdle()
            page.mainClock.autoAdvance = false
            fun picture() = page.onNode(hasContentDescription("Processor", substring = true)).captureToImage().asAndroidBitmap()
            val before = picture()
            read(processor = 0.9f)
            page.mainClock.advanceTimeBy(100)
            val pictures = listOf(picture()) + List(2) { page.mainClock.advanceTimeBy(600); picture() }
            assertTrue("it moves on", !before.sameAs(pictures.last()))
            for ((a, b) in pictures.zipWithNext()) assertEquals("at speed $speed", speed == 0f, a.sameAs(b))
        }
    }
}
