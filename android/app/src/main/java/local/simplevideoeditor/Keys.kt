package local.simplevideoeditor

import android.view.KeyEvent
import android.view.KeyEvent.*
import android.view.KeyboardShortcutGroup
import android.view.KeyboardShortcutInfo
import android.content.Context

/** The same keys as in the Mac app, for tablets and laptops with a keyboard. Tells whether the key meant something. */
fun press(editor: Editor, e: KeyEvent): Boolean {
    val deck = editor.deck
    val again = e.repeatCount > 0
    if (editor.exporting || editor.trouble != null || editor.finder.search != null) return false
    if (e.isCtrlPressed || e.isMetaPressed) {
        when (e.keyCode) {
            KEYCODE_Z -> if (e.isShiftPressed) editor.redo() else editor.undo()
            KEYCODE_Y -> editor.redo()
            KEYCODE_E -> editor.openExport()
            else -> return false
        }
        return true
    }
    if (e.isAltPressed) return false
    if (editor.screen == Screen.Library) return false
    val marking = editor.screen != Screen.Reel
    when (e.keyCode) {
        KEYCODE_SPACE, KEYCODE_K, KEYCODE_MEDIA_PLAY_PAUSE -> if (!again) deck.toggle()
        KEYCODE_MEDIA_PLAY -> deck.play()
        KEYCODE_MEDIA_PAUSE, KEYCODE_MEDIA_STOP -> deck.pause()
        KEYCODE_DPAD_LEFT -> if (e.isShiftPressed) deck.step(-1) else editor.nudge(-1)
        KEYCODE_DPAD_RIGHT -> if (e.isShiftPressed) deck.step(1) else editor.nudge(1)
        KEYCODE_COMMA -> deck.step(-1)
        KEYCODE_PERIOD -> deck.step(1)
        KEYCODE_J, KEYCODE_MEDIA_REWIND -> deck.skip(-5.0)
        KEYCODE_L, KEYCODE_MEDIA_FAST_FORWARD -> deck.skip(5.0)
        KEYCODE_LEFT_BRACKET -> editor.changeRate(-1)
        KEYCODE_RIGHT_BRACKET -> editor.changeRate(1)
        KEYCODE_MINUS -> editor.zoom(1 / 1.5)
        KEYCODE_EQUALS, KEYCODE_PLUS -> editor.zoom(1.5)
        KEYCODE_I -> if (marking) editor.markStart()
        KEYCODE_O -> if (marking) editor.markEnd()
        KEYCODE_P -> editor.preview()
        KEYCODE_G -> if (!again) editor.grab()
        KEYCODE_ENTER, KEYCODE_NUMPAD_ENTER -> if (!again) { if (editor.selection != null && editor.watching != null) editor.addSelection() else editor.grab() }
        KEYCODE_E -> if (!again) editor.playEnding()
        KEYCODE_N -> editor.moment(1)
        KEYCODE_B -> editor.moment(-1)
        KEYCODE_S -> if (!again) editor.split()
        KEYCODE_DEL, KEYCODE_FORWARD_DEL -> editor.editing?.let { if (!again) editor.remove(it.id) }
        else -> return false
    }
    return true
}

fun shortcuts(context: Context): KeyboardShortcutGroup {
    fun key(label: Int, code: Int, with: Int = 0) = KeyboardShortcutInfo(context.getString(label), code, with)
    return KeyboardShortcutGroup(context.getString(R.string.app_name), listOf(
        key(R.string.key_play, KEYCODE_SPACE),
        key(R.string.key_earlier, KEYCODE_DPAD_LEFT), key(R.string.key_later, KEYCODE_DPAD_RIGHT),
        key(R.string.key_frame_earlier, KEYCODE_DPAD_LEFT, META_SHIFT_ON), key(R.string.key_frame_later, KEYCODE_DPAD_RIGHT, META_SHIFT_ON),
        key(R.string.key_last, KEYCODE_G),
        key(R.string.key_start, KEYCODE_I), key(R.string.key_end, KEYCODE_O), key(R.string.key_preview, KEYCODE_P), key(R.string.key_add, KEYCODE_ENTER),
        key(R.string.key_next, KEYCODE_N), key(R.string.key_previous, KEYCODE_B),
        key(R.string.key_slower, KEYCODE_LEFT_BRACKET), key(R.string.key_faster, KEYCODE_RIGHT_BRACKET),
        key(R.string.key_split, KEYCODE_S), key(R.string.key_ending, KEYCODE_E),
        key(R.string.undo, KEYCODE_Z, META_CTRL_ON), key(R.string.redo, KEYCODE_Z, META_CTRL_ON or META_SHIFT_ON),
        key(R.string.key_export, KEYCODE_E, META_CTRL_ON),
    ))
}
