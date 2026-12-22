package local.simplevideoeditor

import android.content.Intent
import android.net.Uri
import android.os.Bundle
import android.view.KeyEvent
import android.view.KeyboardShortcutGroup
import android.view.Menu
import androidx.activity.ComponentActivity
import androidx.activity.compose.setContent
import androidx.activity.enableEdgeToEdge
import androidx.activity.viewModels
import androidx.core.content.IntentCompat
import androidx.core.splashscreen.SplashScreen.Companion.installSplashScreen
import androidx.lifecycle.createSavedStateHandle
import androidx.lifecycle.viewmodel.initializer
import androidx.lifecycle.viewmodel.viewModelFactory

class MainActivity : ComponentActivity() {
    private val editor: Editor by viewModels { viewModelFactory { initializer { Editor(application, createSavedStateHandle()) } } }

    override fun onCreate(savedInstanceState: Bundle?) {
        installSplashScreen().setKeepOnScreenCondition { !editor.ready }
        super.onCreate(savedInstanceState)
        enableEdgeToEdge()
        // Opened again from the list of recent apps, it still carries what was shared with it the first time.
        if (savedInstanceState == null && intent.flags and Intent.FLAG_ACTIVITY_LAUNCHED_FROM_HISTORY == 0) receive(intent)
        setContent { if (editor.ready) App(editor) }
    }

    override fun onNewIntent(intent: Intent) {
        super.onNewIntent(intent)
        receive(intent)
    }

    /** Videos that another app shares or opens here. */
    private fun receive(intent: Intent) {
        val uris = when (intent.action) {
            Intent.ACTION_SEND -> listOfNotNull(IntentCompat.getParcelableExtra(intent, Intent.EXTRA_STREAM, Uri::class.java))
            Intent.ACTION_SEND_MULTIPLE -> IntentCompat.getParcelableArrayListExtra(intent, Intent.EXTRA_STREAM, Uri::class.java).orEmpty()
            Intent.ACTION_VIEW -> listOfNotNull(intent.data)
            else -> emptyList()
        }
        if (uris.isNotEmpty()) editor.bring(uris, open = true)
    }

    override fun onStart() {
        super.onStart()
        Exports.watched = true
        ExportService.seen(this)
        editor.wake()
    }

    override fun onStop() {
        editor.rest()
        Exports.watched = false
        super.onStop()
    }

    // Only keys that nothing on screen wanted, such as a search field, come here.
    override fun onKeyDown(code: Int, event: KeyEvent): Boolean {
        if (code == KeyEvent.KEYCODE_ESCAPE && editor.screen != Screen.Library) { onBackPressedDispatcher.onBackPressed(); return true }
        return editor.ready && press(editor, event) || super.onKeyDown(code, event)
    }

    override fun onProvideKeyboardShortcuts(data: MutableList<KeyboardShortcutGroup>, menu: Menu?, deviceId: Int) {
        data += shortcuts(this)
        super.onProvideKeyboardShortcuts(data, menu, deviceId)
    }
}
