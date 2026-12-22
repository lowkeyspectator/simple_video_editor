package local.simplevideoeditor

import android.app.Activity
import android.content.Intent
import android.graphics.Bitmap
import android.graphics.Rect
import android.os.SystemClock
import android.view.InputDevice
import android.view.MotionEvent
import android.view.View
import androidx.activity.ComponentActivity
import androidx.activity.compose.setContent
import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.offset
import androidx.compose.material3.MaterialTheme
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.toArgb
import androidx.compose.ui.unit.dp
import androidx.test.ext.junit.runners.AndroidJUnit4
import androidx.test.platform.app.InstrumentationRegistry
import org.junit.After
import org.junit.Before
import org.junit.Test
import org.junit.runner.RunWith

/**
 * Whether menus and tips can be seen. It touches and looks at the screen, as a person does: to a screen reader, and so to
 * Compose's own tests, a menu was all there that Android 10 never drew.
 */
@RunWith(AndroidJUnit4::class)
class MenuTest {
    private val phone = InstrumentationRegistry.getInstrumentation()
    private lateinit var activity: Activity
    private lateinit var page: View
    private var menu = 0
    private var tip = 0
    private val dp get() = page.resources.displayMetrics.density

    /** A white page with nothing on it but a button that opens a menu, 100 dp from its top. */
    @Before fun open() {
        activity = phone.startActivitySync(Intent(Look.app, ComponentActivity::class.java).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK))
        phone.runOnMainSync {
            (activity as ComponentActivity).setContent {
                HighlightsTheme(dark = false) {
                    menu = MaterialTheme.colorScheme.surfaceContainerHigh.toArgb()
                    tip = MaterialTheme.colorScheme.inverseSurface.toArgb()
                    Box(Modifier.fillMaxSize().background(Color.White), Alignment.TopCenter) {
                        MenuButton(Icons.More, "More", Modifier.offset(y = 100.dp)) {
                            Choice(Icons.Speed, "Speed", listOf(0.25, 0.5, 1.0, 1.5, 2.0), 1.0, { times(it) }) {}
                        }
                    }
                }
            }
        }
        phone.waitForIdleSync()
        page = activity.findViewById(android.R.id.content)
        until("something else has the menu's color") { find(menu) == null }
    }

    @After fun close() = phone.runOnMainSync { activity.finish() }

    /** Touches the screen here with a finger, and lifts it after [then]. */
    private fun touch(x: Int, y: Int, then: () -> Unit = {}) {
        val finger = arrayOf(MotionEvent.PointerProperties().also { it.id = 0; it.toolType = MotionEvent.TOOL_TYPE_FINGER })
        val at = arrayOf(MotionEvent.PointerCoords().also { it.x = x.toFloat(); it.y = y.toFloat(); it.pressure = 1f; it.size = 1f })
        val start = SystemClock.uptimeMillis()
        fun send(what: Int) {
            val event = MotionEvent.obtain(start, SystemClock.uptimeMillis(), what, 1, finger, at, 0, 0, 1f, 1f, 0, 0, InputDevice.SOURCE_TOUCHSCREEN, 0)
            phone.sendPointerSync(event)
            event.recycle()
        }
        send(MotionEvent.ACTION_DOWN)
        try { then() } finally { send(MotionEvent.ACTION_UP) }
    }

    /** On the page, this far down from its top, or from its bottom. */
    private fun onPage(down: Int, then: () -> Unit = {}) {
        val at = IntArray(2).also { page.getLocationOnScreen(it) }
        touch(at[0] + page.width / 2, at[1] + (down * dp).toInt() + if (down < 0) page.height else 0, then)
    }

    /** Where this color is on the screen now, if there's a good piece of it. */
    private fun find(color: Int): Rect? {
        val shot = phone.uiAutomation.takeScreenshot()?.copy(Bitmap.Config.ARGB_8888, false) ?: return null
        val all = IntArray(shot.width * shot.height).also { shot.getPixels(it, 0, shot.width, 0, 0, shot.width, shot.height) }
        val at = Rect(shot.width, shot.height, 0, 0)
        var n = 0
        for (y in 0 until shot.height) for (x in 0 until shot.width) if (all[y * shot.width + x] == color) { n++; at.union(x, y); at.union(x + 1, y + 1) }
        return at.takeIf { n > 30 * dp * 10 * dp }
    }

    private fun until(what: String, done: () -> Boolean) {
        repeat(20) { if (done()) return; Thread.sleep(200) }
        throw AssertionError(what)
    }

    /** The menu, once it's at least this high and stands still. */
    private fun menu(high: Float, what: String): Rect {
        var last: Rect? = null
        until(what) { val now = find(menu); (now == last && now != null && now.height() > high).also { last = now } }
        return last!!
    }

    @Test fun menusAndTheirPagesAreSeen() = repeat(3) {
        onPage(124)
        val whole = menu(40 * dp, "the menu can't be seen")
        touch(whole.centerX(), whole.centerY())
        menu(whole.height() + 200 * dp, "its page can't be seen")
        onPage(-80)
        until("the menu stays") { find(menu) == null }
    }

    @Test fun tipsAreSeen() = repeat(3) {
        onPage(124) { until("the tip can't be seen") { find(tip) != null } }
        until("the tip stays") { find(tip) == null }
    }
}
