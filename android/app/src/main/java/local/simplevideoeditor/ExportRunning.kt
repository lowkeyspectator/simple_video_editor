package local.simplevideoeditor

import android.app.NotificationManager
import android.content.Context
import android.content.Intent
import android.net.Uri
import android.provider.Settings
import androidx.compose.animation.AnimatedContent
import androidx.compose.animation.AnimatedContentTransitionScope
import androidx.compose.animation.EnterTransition
import androidx.compose.animation.SizeTransform
import androidx.compose.animation.animateColor
import androidx.compose.animation.core.animateFloatAsState
import androidx.compose.animation.core.snap
import androidx.compose.animation.core.tween
import androidx.compose.animation.core.updateTransition
import androidx.compose.animation.fadeIn
import androidx.compose.animation.fadeOut
import androidx.compose.animation.scaleIn
import androidx.compose.animation.togetherWith
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.BoxWithConstraints
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.material3.Button
import androidx.compose.material3.ButtonDefaults
import androidx.compose.material3.Icon
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.runtime.snapshotFlow
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.draw.drawBehind
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.graphicsLayer
import androidx.compose.ui.keepScreenOn
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.platform.LocalWindowInfo
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.LiveRegionMode
import androidx.compose.ui.semantics.clearAndSetSemantics
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.liveRegion
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.TextStyle
import androidx.compose.ui.text.style.LineBreak
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.unit.dp
import androidx.core.app.NotificationManagerCompat
import androidx.lifecycle.compose.LocalLifecycleOwner
import androidx.lifecycle.compose.currentStateAsState
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.first
import kotlinx.coroutines.withTimeoutOrNull

/** What the export sheet says while the video is being made: how long it still takes, whether the app can be left alone, and what it takes of the phone. */
@Composable
internal fun Running(low: Boolean, begins: Boolean = false, notifies: Boolean = notifies()) {
    // At the beginning the card comes in after the words, and the readings after the card. Later all of it is simply there.
    var parts by remember { mutableIntStateOf(if (begins) 0 else 2) }
    LaunchedEffect(Unit) {
        if (!begins) return@LaunchedEffect
        delay(220)
        withTimeoutOrNull(800) { snapshotFlow { Exports.leave }.first { it != Exports.Leave.ASKING } }
        parts = 1
        delay(110)
        parts = 2
    }
    Title(stringResource(R.string.exporting))
    Left()
    Advice(parts > 0, notifies, Modifier.padding(top = if (low) 14.dp else 20.dp))
    Readings(Modifier.padding(top = 10.dp).arriving(parts > 1))
}

/** The time left. It changes too often for a screen reader to tell each time. */
@Composable
private fun Left() = AnimatedContent(LocalContext.current.timeLeft(Exports.left), Modifier.padding(top = 6.dp),
    { fadeIn(tween(220)) togetherWith fadeOut(tween(220)) using SizeTransform(clip = false) }, Alignment.TopCenter, "left") {
    Text(it, color = MaterialTheme.colorScheme.onSurfaceVariant, style = MaterialTheme.typography.bodyLarge.digits.even, textAlign = TextAlign.Center)
}

/** What the card says, and whether it says it yet. */
private data class Answer(val leave: Exports.Leave, val notifies: Boolean, val restarted: Boolean, val said: Boolean) {
    val free get() = leave == Exports.Leave.YES
}

/** Whether the app can be left alone. Until that is known the card can't be seen, but its place is kept. */
@Composable
private fun Advice(here: Boolean, notifies: Boolean, modifier: Modifier) {
    val leave = Exports.leave
    val known = leave != Exports.Leave.ASKING
    var last by remember { mutableStateOf(Exports.Leave.YES) }      // the most likely answer, to begin with
    if (known) last = leave
    val answer = Answer(last, last == Exports.Leave.YES && notifies, Exports.restarted, here && known)
    val change = updateTransition(answer, "advice")

    val colors = MaterialTheme.colorScheme
    val motion = MaterialTheme.motionScheme
    val soft = motion.slowEffectsSpec<Color>()
    val grow = motion.defaultSpatialSpec<Float>()
    @Composable fun tint(free: Color, stay: Color) = change.animateColor({ if (initialState.said) soft else snap() }, "tint") { if (it.free) free else stay }
    val back by tint(colors.surfaceContainerHigh, colors.primaryContainer)
    val front by tint(colors.onSurface, colors.onPrimaryContainer)
    val quiet by tint(colors.onSurfaceVariant, colors.onPrimaryContainer.copy(alpha = 0.84f))
    val disc by tint(colors.tertiary.copy(alpha = 0.16f), Tint.yellow)
    val mark by tint(colors.tertiary, Tint.ink)

    val icon = @Composable {
        Box(Modifier.size(40.dp).drawBehind { drawCircle(disc) }, Alignment.Center) {
            change.AnimatedContent(transitionSpec = { swap(scaleIn(grow, 0.5f)) }, contentKey = { it.free }) {
                Icon(if (it.free) Icons.Check else Icons.Alert, null, Modifier.size(24.dp), mark)
            }
        }
    }
    val title = @Composable {
        change.AnimatedContent(transitionSpec = { swap() }, contentKey = { it.free }) {
            Text(titled(it), Modifier.fillMaxWidth(), front, style = MaterialTheme.typography.titleMedium.even)
        }
    }
    val text = @Composable { wide: Boolean, m: Modifier ->
        change.AnimatedContent(m, { swap() }, contentKey = { it.copy(said = true) }) {
            val words = @Composable { m: Modifier -> Text(told(it), m, quiet, style = MaterialTheme.typography.bodyMedium.even) }
            if (it.leave != Exports.Leave.RESTRICTED) words(Modifier.fillMaxWidth())
            else if (wide) Row(horizontalArrangement = Arrangement.spacedBy(14.dp)) { words(Modifier.weight(1f)); ToSettings(front, Modifier.align(Alignment.CenterVertically)) }
            else Column(Modifier.fillMaxWidth()) { words(Modifier); ToSettings(front, Modifier.padding(top = 6.dp)) }
        }
    }

    val said = "${titled(answer)}. ${told(answer)}"
    // A screen reader tells what changes here, so this is there before the words, and never faded out itself.
    BoxWithConstraints(modifier.fillMaxWidth().semantics(mergeDescendants = answer.said) { liveRegion = LiveRegionMode.Polite; if (answer.said) contentDescription = said }
        .then(if (known && leave != Exports.Leave.YES) Modifier.keepScreenOn() else Modifier)
        .arriving(answer.said).clip(MaterialTheme.shapes.large).drawBehind { drawRect(back) }
        .then(if (answer.said) Modifier else Modifier.clearAndSetSemantics {}).padding(16.dp)) {
        // Large letters and a narrow card need the whole width.
        if (LocalDensity.current.fontScale > LARGE || maxWidth < 240.dp) Column {
            Row(horizontalArrangement = Arrangement.spacedBy(14.dp), verticalAlignment = Alignment.CenterVertically) { icon(); title() }
            text(false, Modifier.padding(top = 10.dp))
        } else Row(horizontalArrangement = Arrangement.spacedBy(14.dp)) {
            icon()
            Column { title(); text(this@BoxWithConstraints.maxWidth >= 420.dp, Modifier.padding(top = 2.dp)) }
        }
    }
}

@Composable
private fun ToSettings(color: Color, modifier: Modifier) {
    val context = LocalContext.current
    Button({ context.startActivity(about(context)) }, ButtonDefaults.shapesFor(40.dp), modifier, elevation = null,
        colors = ButtonDefaults.buttonColors(color.copy(alpha = 0.12f), color), contentPadding = PaddingValues(18.dp, 8.dp)) {
        Text(stringResource(R.string.leave_settings), style = MaterialTheme.typography.labelLarge)
    }
}

@Composable
private fun titled(a: Answer) = stringResource(if (a.free) R.string.leave_yes else R.string.leave_no)

@Composable
private fun told(a: Answer): String {
    val why = stringResource(when (a.leave) {
        Exports.Leave.RESTRICTED -> R.string.leave_restricted
        Exports.Leave.STOPPED -> R.string.leave_stopped
        Exports.Leave.TIME -> R.string.leave_time
        Exports.Leave.REFUSED -> R.string.leave_refused
        else -> if (a.notifies) R.string.leave_yes_told else R.string.leave_yes_untold
    })
    return if (a.restarted) stringResource(R.string.leave_restarted, why) else why
}

/** Breaks into lines of about the same length, so that no word stands alone in the last one. */
private val TextStyle.even get() = copy(lineBreak = LineBreak.Heading)

/** New words fade in where the old ones were. Before the first answer nobody has seen any, so they are simply there. */
private fun AnimatedContentTransitionScope<Answer>.swap(more: EnterTransition = EnterTransition.None) =
    (if (initialState.said) fadeIn(tween(240, 90)) + more togetherWith fadeOut(tween(90)) else fadeIn(snap()) togetherWith fadeOut(snap())) using SizeTransform(clip = false)

/** Comes into sight from a little below, once it is [here]. */
@Composable
private fun Modifier.arriving(here: Boolean): Modifier {
    val seen by animateFloatAsState(if (here) 1f else 0f, MaterialTheme.motionScheme.slowEffectsSpec(), label = "seen")
    val up by animateFloatAsState(if (here) 1f else 0f, MaterialTheme.motionScheme.defaultSpatialSpec(), label = "up")
    return graphicsLayer { alpha = seen; translationY = (1 - up) * 16.dp.toPx() }
}

/** Whether a notification can tell that the video is ready. */
@Composable
private fun notifies(): Boolean {
    val context = LocalContext.current
    // Either changes when something else was in front, such as Android's question whether the app may show notifications.
    val focus = LocalWindowInfo.current.isWindowFocused
    val state by LocalLifecycleOwner.current.lifecycle.currentStateAsState()
    return remember(focus, state) {
        NotificationManagerCompat.from(context).run { areNotificationsEnabled() && getNotificationChannel(Notices.DONE)?.importance != NotificationManager.IMPORTANCE_NONE }
    }
}

/** Android's own page about this app, where the person can allow it to work in the background. */
private fun about(context: Context) = Intent(Settings.ACTION_APPLICATION_DETAILS_SETTINGS, Uri.fromParts("package", context.packageName, null))
