package local.simplevideoeditor

import android.content.Context
import android.provider.DocumentsContract
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.animation.animateColorAsState
import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.interaction.MutableInteractionSource
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.widthIn
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.text.TextAutoSize
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.HorizontalDivider
import androidx.compose.material3.Icon
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.material3.ripple
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.vector.ImageVector
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.semantics.clearAndSetSemantics
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.semantics.stateDescription
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import kotlin.math.roundToInt

/** Music and fades for all of the clips, side by side under the list of them. */
@Composable
fun Finishes(editor: Editor, modifier: Modifier = Modifier) {
    val choose = musicPicker(editor)
    // Very large words need the whole width.
    if (LocalDensity.current.fontScale < 1.5f) Row(modifier.fillMaxWidth(), Arrangement.spacedBy(8.dp)) {
        MusicChip(editor, choose, Modifier.weight(1f))
        FadesChip(editor, Modifier.weight(1f))
    } else Column(modifier.fillMaxWidth(), Arrangement.spacedBy(8.dp)) {
        MusicChip(editor, choose, Modifier.fillMaxWidth())
        FadesChip(editor, Modifier.fillMaxWidth())
    }
}

/** Opens the system's list of files. Nothing else of the phone can be seen by the app. */
@Composable
fun musicPicker(editor: Editor): () -> Unit {
    val files = rememberLauncherForActivityResult(OpenMusic) { if (it != null) editor.addMusic(it) }
    return remember(files) { { runCatching { files.launch(arrayOf("audio/*", "application/ogg", "application/x-flac")) } } }
}

private object OpenMusic : ActivityResultContracts.OpenDocument() {
    override fun createIntent(context: Context, input: Array<String>) = super.createIntent(context, input)
        // It would begin with recent files, among which there never is any music.
        .putExtra(DocumentsContract.EXTRA_INITIAL_URI, DocumentsContract.buildRootUri("com.android.providers.media.documents", "audio_root"))
}

@Composable
private fun MusicChip(editor: Editor, choose: () -> Unit, modifier: Modifier) {
    val music = editor.finish.music
    when {
        editor.tuning -> Chip(null, stringResource(R.string.music_adding), false, stringResource(R.string.music_adding_said), null, modifier)
        music == null -> Chip(Icons.Music, stringResource(R.string.music_add), false, stringResource(R.string.music_add), null, modifier, onClick = choose)
        else -> Chip(if (music.loudness == 0.0) Icons.Muted else Icons.Music, music.title, true, stringResource(R.string.music),
            stringResource(R.string.music_said, music.title, level(music.loudness)), modifier, shrinks = false) {
            if (page == null) Explained(music.title, stringResource(R.string.music_is))
            MusicItems(editor, choose)
        }
    }
}

@Composable
private fun FadesChip(editor: Editor, modifier: Modifier) {
    val fade = editor.finish.fade
    val short = stringResource(when (fade) { Fade.NONE -> R.string.fades_none; Fade.BLACK -> R.string.fades_black; Fade.CROSS -> R.string.fades_cross })
    Chip(Icons.Fades, short, fade != Fade.NONE, stringResource(R.string.fades_said), named(fade), modifier) {
        Explained(stringResource(R.string.fades), stringResource(R.string.fades_is))
        Options(Fade.entries, fade, { named(it) }, editor::fade)
    }
}

@Composable
fun named(fade: Fade) = stringResource(when (fade) { Fade.NONE -> R.string.fades_choose_none; Fade.BLACK -> R.string.fades_choose_black; Fade.CROSS -> R.string.fades_cross })

@Composable
private fun level(v: Double) = if (v == 0.0) stringResource(R.string.muted) else stringResource(R.string.percent, (v * 100).roundToInt())

/** What can be done with the music, or a way to add some. */
@Composable
fun MenuScope.MusicItems(editor: Editor, choose: () -> Unit, apart: Boolean = false) {
    val music = editor.finish.music ?: return Item(Icons.Music, stringResource(R.string.music_add), enabled = !editor.tuning, onClick = choose)
    // Also a level set by another version, so something is always ticked.
    val levels = remember(music.loudness) { (LEVELS + music.loudness).distinct().sortedDescending() }
    Choice(if (music.loudness == 0.0) Icons.Muted else Icons.Sound, stringResource(R.string.music_volume), levels, music.loudness, { level(it) }, editor::musicLevel)
    Item(Icons.Music, stringResource(R.string.music_replace), enabled = !editor.tuning, onClick = choose)
    if (page == null && !apart) HorizontalDivider(Modifier.padding(horizontal = 12.dp, vertical = 4.dp))
    Item(Icons.Delete, stringResource(R.string.music_remove), danger = true, onClick = editor::removeMusic)
    if (page == null && apart) HorizontalDivider(Modifier.padding(horizontal = 12.dp, vertical = 4.dp))
}

private val LEVELS = listOf(0.0, 0.1, 0.25, 0.5, 0.75, 1.0)

/** What a menu is about, on top of it. */
@Composable
private fun Explained(title: String, text: String) = Column(Modifier.widthIn(max = 280.dp).padding(16.dp, 8.dp, 16.dp, 8.dp)) {
    Text(title, style = MaterialTheme.typography.titleSmall, maxLines = 3, overflow = TextOverflow.Ellipsis)
    Text(text, Modifier.padding(top = 2.dp), MaterialTheme.colorScheme.onSurfaceVariant, style = MaterialTheme.typography.bodySmall)
}

/** A button that is lit while there is something to it. Without an [icon] it is busy, and with a [menu] it opens that. */
@Composable
private fun Chip(
    icon: ImageVector?, text: String, on: Boolean, name: String, value: String?, modifier: Modifier, shrinks: Boolean = true,
    onClick: () -> Unit = {}, menu: (@Composable MenuScope.() -> Unit)? = null,
) = Box(modifier, propagateMinConstraints = true) {
    var open by remember { mutableStateOf(false) }
    val touch = remember { MutableInteractionSource() }
    val colors = MaterialTheme.colorScheme
    val motion = MaterialTheme.motionScheme.fastEffectsSpec<Color>()
    // Not as bright as the button below, which is what comes next.
    val back by animateColorAsState(if (on) colors.primaryContainer else colors.onSurface.copy(alpha = 0.07f), motion, label = "chip")
    val front by animateColorAsState(if (on) colors.onPrimaryContainer else colors.onSurface, motion, label = "words")
    Row(Modifier.springy(touch).heightIn(min = 48.dp).clip(RoundedCornerShape(12.dp)).background(back)
        .clickable(touch, ripple(), enabled = icon != null, role = if (menu != null) Role.DropdownList else Role.Button) { if (menu != null) open = true else onClick() }
        .semantics { contentDescription = name; if (value != null) stateDescription = value }
        .padding(horizontal = 12.dp, vertical = 8.dp), Arrangement.spacedBy(8.dp, Alignment.CenterHorizontally), Alignment.CenterVertically) {
        if (icon != null) Icon(icon, null, Modifier.size(20.dp), tint = front)
        else CircularProgressIndicator(Modifier.size(18.dp), front, 2.dp)
        val style = MaterialTheme.typography.labelLarge.copy(fontWeight = FontWeight.SemiBold)
        Text(text, Modifier.weight(1f, fill = false).clearAndSetSemantics {}, front, maxLines = 1, softWrap = false, overflow = TextOverflow.Ellipsis,
            autoSize = if (shrinks) TextAutoSize.StepBased(11.sp, style.fontSize, 0.5.sp) else null, style = style)
    }
    if (menu != null) Menu(open, { open = false }, content = menu)
}
