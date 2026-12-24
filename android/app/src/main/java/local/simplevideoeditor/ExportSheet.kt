package local.simplevideoeditor

import android.Manifest
import android.content.ComponentName
import android.content.Context
import android.content.Intent
import android.content.pm.PackageManager
import android.net.Uri
import android.os.Build
import android.text.format.Formatter
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.animation.AnimatedContent
import androidx.compose.animation.AnimatedVisibility
import androidx.compose.animation.SizeTransform
import androidx.compose.animation.animateColorAsState
import androidx.compose.animation.core.Animatable
import androidx.compose.animation.core.animateDpAsState
import androidx.compose.animation.core.animateFloatAsState
import androidx.compose.animation.core.tween
import androidx.compose.animation.expandVertically
import androidx.compose.animation.fadeIn
import androidx.compose.animation.fadeOut
import androidx.compose.animation.shrinkVertically
import androidx.compose.animation.togetherWith
import androidx.compose.foundation.Canvas
import androidx.compose.foundation.ScrollState
import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.interaction.MutableInteractionSource
import androidx.compose.foundation.isSystemInDarkTheme
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.BoxWithConstraints
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.IntrinsicSize
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.RowScope
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.WindowInsets
import androidx.compose.foundation.layout.fillMaxHeight
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.statusBars
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.layout.widthIn
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.selection.selectableGroup
import androidx.compose.foundation.selection.toggleable
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.BottomSheetDefaults
import androidx.compose.material3.CircularWavyProgressIndicator
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.ExperimentalMaterial3ExpressiveApi
import androidx.compose.material3.Icon
import androidx.compose.material3.LoadingIndicator
import androidx.compose.material3.MaterialShapes
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.ModalBottomSheet
import androidx.compose.material3.ModalBottomSheetProperties
import androidx.compose.material3.SheetValue
import androidx.compose.material3.Surface
import androidx.compose.material3.Switch
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.material3.rememberBottomSheetState
import androidx.compose.material3.toShape
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.derivedStateOf
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.draw.drawWithContent
import androidx.compose.ui.geometry.CornerRadius
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.geometry.Size
import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.Path
import androidx.compose.ui.graphics.PathEffect
import androidx.compose.ui.graphics.PathMeasure
import androidx.compose.ui.graphics.StrokeCap
import androidx.compose.ui.graphics.StrokeJoin
import androidx.compose.ui.graphics.drawscope.Stroke
import androidx.compose.ui.graphics.graphicsLayer
import androidx.compose.ui.graphics.vector.ImageVector
import androidx.compose.ui.hapticfeedback.HapticFeedbackType
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.platform.LocalHapticFeedback
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.LiveRegionMode
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.semantics.clearAndSetSemantics
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.heading
import androidx.compose.ui.semantics.liveRegion
import androidx.compose.ui.semantics.role
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.semantics.traversalIndex
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.unit.Dp
import androidx.compose.ui.unit.DpSize
import androidx.compose.ui.unit.dp
import androidx.compose.ui.window.Dialog
import androidx.compose.ui.window.DialogProperties
import androidx.core.content.edit
import androidx.lifecycle.compose.LocalLifecycleOwner
import androidx.lifecycle.withResumed
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch

/** Makes the finished video: what it should be like, how far it is, and what to do with it. [light] is the page behind it. */
@Composable
fun ExportSheet(editor: Editor, light: Boolean) {
    if (!editor.exporting) return
    val context = LocalContext.current
    val haptics = LocalHapticFeedback.current
    val options = editor.options
    val stage = Exports.stage
    val running = stage == Exports.Stage.Running
    val settings = remember { context.getSharedPreferences("settings", Context.MODE_PRIVATE) }
    var picked by rememberSaveable { mutableStateOf<String?>(null) }
    val choice = remember(options, picked) { options?.run { read(picked) ?: read(settings.getString(KEPT, null))?.let(::again) ?: first } }
    val owner = LocalLifecycleOwner.current
    // Only so that a notification can tell how it went. The export doesn't wait for the answer, and many are done before it is worth asking.
    val ask = rememberLauncherForActivityResult(ActivityResultContracts.RequestPermission()) {}
    LaunchedEffect(running) {
        if (!running || Build.VERSION.SDK_INT < 33 || context.checkSelfPermission(Manifest.permission.POST_NOTIFICATIONS) == PackageManager.PERMISSION_GRANTED) return@LaunchedEffect
        delay(1500)
        owner.withResumed { ask.launch(Manifest.permission.POST_NOTIFICATIONS) }
    }

    var before by remember { mutableStateOf(stage) }
    LaunchedEffect(stage) {
        if (before == Exports.Stage.Running) when (stage) {
            is Exports.Stage.Done -> haptics.performHapticFeedback(HapticFeedbackType.Confirm)
            is Exports.Stage.Failed -> haptics.performHapticFeedback(HapticFeedbackType.Reject)
            // Cancelled, and this was opened when the export was running already, so there is nothing to go back to.
            Exports.Stage.None -> if (editor.options == null) editor.closeExport()
            Exports.Stage.Running -> {}
        }
        before = stage
    }

    fun go() {
        if (options == null || choice == null) return
        // Only a wish that differs from what is suggested anyway is kept for next time.
        settings.edit { if (choice == options.first || choice.original) remove(KEPT) else putString(KEPT, choice.written) }
        editor.export(choice)
    }

    Holder(running, light, editor::closeExport) { window, leave ->
        val step = if (stage != Exports.Stage.None) 2 else if (options != null) 1 else 0
        AnimatedContent(step, transitionSpec = { fadeIn(tween(220, 60)) togetherWith fadeOut(tween(90)) using SizeTransform(clip = false) },
            contentAlignment = Alignment.TopCenter, label = "step") {
            when (it) {
                0 -> Looking()
                1 -> if (options != null && choice != null) Choosing(options, choice, window.low, { c -> picked = c.written }, leave, ::go) else Looking()
                else -> Making(stage, window, remember { before == Exports.Stage.None }, Exports::cancel, leave, { s -> leave(); editor.finder.seek(s) }) {
                    // Another size may be what helps, so this leads back to the choices.
                    if (options != null) Exports.clear() else { editor.closeExport(); editor.openExport() }
                }
            }
        }
    }
}

private const val KEPT = "export"
private val Choice.written get() = "$lines,$fps,$shape,$fill,$compatible"
private fun read(s: String?) = runCatching { s!!.split(",").let { Choice(it[0].toInt(), it[1].toInt(), Shape.valueOf(it[2]), it[3].toBoolean(), it[4].toBoolean()) } }.getOrNull()

/** What was chosen last time, as far as it makes sense for these clips. */
private fun Options.again(c: Choice) = c.takeIf { it.lines in plan.heights }?.run { copy(fps = fps.takeIf { it in plan.rates } ?: 0) }

/** Whether there is only room for things next to each other, and whether this comes as a sheet. */
private val DpSize.low get() = height < 480.dp
private val DpSize.narrow get() = width < 600.dp

/** A sheet on phones, a window in the middle where there is room. While the export runs, only Cancel ends it. */
@OptIn(ExperimentalMaterial3Api::class)
@Composable
private fun Holder(running: Boolean, light: Boolean, close: () -> Unit, content: @Composable (window: DpSize, leave: () -> Unit) -> Unit) = BoxWithConstraints(Modifier.fillMaxSize()) {
    // On Android 10, LocalWindowInfo can still have the size from before the phone was turned. And maxWidth stays as it was when only the density changes.
    val window = with(LocalDensity.current) { DpSize(constraints.maxWidth.toDp(), constraints.maxHeight.toDp()) }
    if (!window.narrow) Dialog(close, DialogProperties(!running, !running, usePlatformDefaultWidth = false)) {
        Surface(Modifier.padding(24.dp).widthIn(max = if (window.low) 760.dp else 520.dp), MaterialTheme.shapes.extraLarge, MaterialTheme.colorScheme.surfaceContainerLow, shadowElevation = 12.dp) {
            Box(Modifier.padding(top = if (window.low) 8.dp else 20.dp)) { content(window, close) }
        }
    } else {
        val sheet = rememberBottomSheetState(SheetValue.Hidden, setOf(SheetValue.Hidden, SheetValue.Expanded)) { it != SheetValue.Hidden || Exports.stage != Exports.Stage.Running }
        val scope = rememberCoroutineScope()
        // The clock is on the page behind, unless the sheet is so tall that it comes up to there.
        val clock = WindowInsets.statusBars.getTop(LocalDensity.current)
        val tall by remember(sheet, clock) { derivedStateOf { runCatching(sheet::requireOffset).getOrDefault(Float.MAX_VALUE) < clock / 2 } }
        val bright = !isSystemInDarkTheme()
        ModalBottomSheet(close, sheetState = sheet, sheetGesturesEnabled = !running,
            // Only out of sight, a keyboard or a screen reader would still come to it.
            dragHandle = if (running) null else { { BottomSheetDefaults.DragHandle() } },
            properties = ModalBottomSheetProperties(if (tall) bright else light, bright, shouldDismissOnBackPress = !running, shouldDismissOnClickOutside = !running)) {
            if (running) Spacer(Modifier.height(48.dp))       // its room, so nothing moves when it comes back
            content(window) { scope.launch { sheet.hide() }.invokeOnCompletion { close() } }
        }
    }
}

@OptIn(ExperimentalMaterial3ExpressiveApi::class)
@Composable
private fun Looking() {
    // Mostly it takes no time at all, and then there is no need to mention it.
    var slow by remember { mutableStateOf(false) }
    LaunchedEffect(Unit) { delay(350); slow = true }
    Box(Modifier.fillMaxWidth().height(260.dp), Alignment.Center) {
        AnimatedVisibility(slow, enter = fadeIn(), exit = fadeOut()) {
            Column(horizontalAlignment = Alignment.CenterHorizontally) {
                LoadingIndicator(Modifier.size(64.dp), Tint.yellow)
                Text(stringResource(R.string.export_looking), Modifier.padding(top = 16.dp), color = MaterialTheme.colorScheme.onSurfaceVariant, style = MaterialTheme.typography.bodyLarge)
            }
        }
    }
}

// Choosing

@Composable
private fun Choosing(o: Options, c: Choice, low: Boolean, pick: (Choice) -> Unit, leave: () -> Unit, go: () -> Unit) {
    val scroll = rememberScrollState()
    val buttons = @Composable { m: Modifier ->
        Row(m, Arrangement.spacedBy(10.dp)) {
            QuietButton(stringResource(R.string.cancel), leave, Modifier.weight(1f))
            MainButton(stringResource(R.string.export_go), go, Modifier.weight(1f))
        }
    }
    if (low) Row(Modifier.padding(horizontal = 20.dp), Arrangement.spacedBy(24.dp)) {
        Column(Modifier.weight(0.8f).padding(top = 12.dp)) {
            Head(o, c)
            Column(Modifier.weight(1f, fill = false).verticalScroll(rememberScrollState()).padding(vertical = 12.dp)) { Notes(o, c) }
            buttons(Modifier.padding(bottom = 20.dp))
        }
        Column(Modifier.weight(1f).verticalScroll(scroll).padding(top = 12.dp, bottom = 20.dp)) { Sizes(o, c, pick); Details(o, c, pick) }
    } else Column {
        Column(Modifier.weight(1f, fill = false).verticalScroll(scroll).padding(horizontal = 20.dp)) {
            Head(o, c)
            Sizes(o, c, pick, Modifier.padding(top = 18.dp))
            Details(o, c, pick)
            Notes(o, c, Modifier.padding(top = 14.dp))
        }
        buttons(Modifier.padding(horizontal = 20.dp).padding(top = 18.dp, bottom = 16.dp))
    }
}

@Composable
private fun Head(o: Options, c: Choice) = Column {
    val context = LocalContext.current
    val size = remember(o, c) { Formatter.formatShortFileSize(context, o.bytes(c)) }
    Text(stringResource(R.string.export_title), Modifier.semantics { heading() }, style = MaterialTheme.typography.headlineSmall)
    AnimatedContent("${clock(o.plan.seconds)} · ${stringResource(if (c.original) R.string.export_about else R.string.export_up_to, size)}",
        transitionSpec = { fadeIn(tween(180)) togetherWith fadeOut(tween(120)) using SizeTransform(clip = false) }, label = "size") {
        Text(it, color = MaterialTheme.colorScheme.onSurfaceVariant, style = MaterialTheme.typography.bodyLarge.digits)
    }
}

@Composable
private fun Sizes(o: Options, c: Choice, pick: (Choice) -> Unit, modifier: Modifier = Modifier) {
    val all = listOf(0).filter { o.original } + o.plan.heights
    val across = if (LocalDensity.current.fontScale > LARGE) 2 else when (all.size) { 1 -> 1; 2, 4 -> 2; else -> 3 }
    Column(modifier.selectableGroup(), Arrangement.spacedBy(8.dp)) {
        for (row in all.chunked(across)) Row(Modifier.fillMaxWidth().height(IntrinsicSize.Max), Arrangement.spacedBy(8.dp)) {
            for (h in row) Tile(
                if (h == 0) stringResource(R.string.export_original) else if (h == 2160) stringResource(R.string.export_4k) else stringResource(R.string.export_lines, h),
                stringResource(when (h) { 0 -> R.string.export_original_is; 2160 -> R.string.export_2160_is; 1440 -> R.string.export_1440_is
                    1080 -> R.string.export_1080_is; 720 -> R.string.export_720_is; else -> R.string.export_480_is }),
                c.lines == h,
            ) { pick(c.copy(lines = h)) }
        }
    }
}

@Composable
private fun RowScope.Tile(title: String, text: String, on: Boolean, pick: () -> Unit) {
    val round by animateDpAsState(if (on) 26.dp else 14.dp, MaterialTheme.motionScheme.fastSpatialSpec(), label = "round")
    Pick(on, RoundedCornerShape(round), pick) {
        Column(Modifier.padding(horizontal = 14.dp, vertical = 11.dp), Arrangement.Center) {
            Text(title, style = MaterialTheme.typography.titleMedium, maxLines = 1)
            Text(text, style = MaterialTheme.typography.bodySmall)
        }
    }
}

/** One of several choices. The chosen one is yellow. */
@Composable
private fun RowScope.Pick(on: Boolean, shape: androidx.compose.ui.graphics.Shape, pick: () -> Unit, name: String? = null, content: @Composable () -> Unit) {
    val colors = MaterialTheme.colorScheme
    val spec = MaterialTheme.motionScheme.fastEffectsSpec<Color>()
    val back by animateColorAsState(if (on) Tint.yellow else colors.surfaceContainerHigh, spec, label = "back")
    val front by animateColorAsState(if (on) Tint.ink else colors.onSurface, spec, label = "front")
    val interaction = remember { MutableInteractionSource() }
    Surface(on, pick, Modifier.weight(1f).fillMaxHeight().springy(interaction).semantics { role = Role.RadioButton; if (name != null) contentDescription = name },
        shape = shape, color = back, contentColor = front, interactionSource = interaction, content = content)
}

/** What only matters when the video is made anew. */
@Composable
private fun Details(o: Options, c: Choice, pick: (Choice) -> Unit) = AnimatedVisibility(!c.original,
    enter = expandVertically(MaterialTheme.motionScheme.defaultSpatialSpec()) + fadeIn(), exit = shrinkVertically(MaterialTheme.motionScheme.defaultSpatialSpec()) + fadeOut()) {
    Column(Modifier.padding(top = 12.dp)) {
        Row(Modifier.selectableGroup().fillMaxWidth().height(IntrinsicSize.Max), Arrangement.spacedBy(3.dp)) {
            for (s in Shape.entries) {
                val on = s == c.shape
                val spec = MaterialTheme.motionScheme.fastSpatialSpec<Dp>()
                val left by animateDpAsState(if (on || s == Shape.entries.first()) 18.dp else 6.dp, spec, label = "start")
                val right by animateDpAsState(if (on || s == Shape.entries.last()) 18.dp else 6.dp, spec, label = "end")
                val label = when (s) { Shape.AUTO -> stringResource(R.string.export_auto); Shape.WIDE -> "16:9"; Shape.TALL -> "9:16"; Shape.SQUARE -> "1:1"; Shape.PORTRAIT -> "4:5" }
                Pick(on, RoundedCornerShape(left, right, right, left), { pick(c.copy(shape = s)) }, stringResource(R.string.export_shape, label)) {
                    Column(Modifier.padding(vertical = 9.dp), Arrangement.spacedBy(5.dp, Alignment.CenterVertically), Alignment.CenterHorizontally) {
                        Frame(s.ratio ?: o.plan.ratio, dashed = s == Shape.AUTO)
                        Text(label, style = MaterialTheme.typography.labelLarge, maxLines = 1, softWrap = false)
                    }
                }
            }
        }
        Column(Modifier.padding(top = 12.dp).clip(RoundedCornerShape(18.dp)), Arrangement.spacedBy(2.dp)) {
            AnimatedVisibility(c.shape != Shape.AUTO) { OnOff(R.string.export_fill, Icons.Crop, c.fill) { pick(c.copy(fill = it)) } }
            if (o.plan.rates.isNotEmpty()) Rate(o.plan, c, pick)
            // Many phones can only make H.264. Then there is nothing to choose.
            val both = remember(o, c) { c.original || o.plan.both(c) }
            AnimatedVisibility(both) { OnOff(R.string.export_older, Icons.Phone, c.compatible) { pick(c.copy(compatible = it)) } }
        }
    }
}

/** The outline of a picture of this shape. */
@Composable
private fun Frame(ratio: Double, dashed: Boolean) {
    val color = androidx.compose.material3.LocalContentColor.current
    Canvas(Modifier.size(24.dp)) {
        val line = 2.dp.toPx()
        val room = size.width - line
        val w = if (ratio >= 1) room else (room * ratio).toFloat()
        val h = if (ratio >= 1) (room / ratio).toFloat() else room
        drawRoundRect(color, Offset((size.width - w) / 2, (size.height - h) / 2), Size(w, h), CornerRadius(3.dp.toPx()),
            Stroke(line, pathEffect = if (dashed) PathEffect.dashPathEffect(floatArrayOf(3.5.dp.toPx(), 2.5.dp.toPx())) else null))
    }
}

@Composable
private fun Setting(icon: ImageVector, text: String, modifier: Modifier, end: @Composable () -> Unit = {}, below: @Composable () -> Unit = {}) =
    Row(Modifier.fillMaxWidth().clip(RoundedCornerShape(5.dp)).background(MaterialTheme.colorScheme.surfaceContainerHigh).then(modifier).heightIn(min = 54.dp)
        .padding(start = 14.dp, end = 12.dp), Arrangement.spacedBy(12.dp), Alignment.CenterVertically) {
        Icon(icon, null, Modifier.size(22.dp), tint = MaterialTheme.colorScheme.onSurfaceVariant)
        Column(Modifier.weight(1f).padding(vertical = 8.dp)) { Text(text, style = MaterialTheme.typography.bodyLarge); below() }
        end()
    }

@Composable
private fun OnOff(text: Int, icon: ImageVector, on: Boolean, change: (Boolean) -> Unit) =
    Setting(icon, stringResource(text), Modifier.toggleable(on, role = Role.Switch, onValueChange = change), { Switch(on, null) })

@Composable
private fun Rate(plan: Plan, c: Choice, pick: (Choice) -> Unit) {
    var open by remember { mutableStateOf(false) }
    val name = @Composable { fps: Int ->
        when {
            fps > 0 -> stringResource(R.string.export_rate_is, fps)
            plan.fps > 60 -> stringResource(R.string.export_rate_is, 60)
            else -> stringResource(R.string.export_rate_same, plan.fps)
        }
    }
    val value = @Composable {
        Box {
            Row(verticalAlignment = Alignment.CenterVertically) {
                Text(name(c.fps), color = MaterialTheme.colorScheme.onSurfaceVariant, style = MaterialTheme.typography.bodyMedium.digits)
                Icon(Icons.Down, null, Modifier.size(22.dp), tint = MaterialTheme.colorScheme.onSurfaceVariant)
            }
            Menu(open, { open = false }) { Options(listOf(0) + plan.rates.asReversed(), c.fps, { name(it) }) { pick(c.copy(fps = it)) } }
        }
    }
    val change = Modifier.clickable(role = Role.DropdownList) { open = true }
    if (LocalDensity.current.fontScale > LARGE) Setting(Icons.Fast, stringResource(R.string.export_rate), change, below = value)
    else Setting(Icons.Fast, stringResource(R.string.export_rate), change, value)
}

/** What is good to know before pressing Export. */
@Composable
private fun Notes(o: Options, c: Choice, modifier: Modifier = Modifier) {
    val older = remember(o, c) { !c.original && c.compatible && o.plan.both(c) }
    val why = o.check?.let { check ->
        when (check.problem) {
            null -> null
            Splice.Problem.SHAPE -> stringResource(R.string.export_why_shape, check.title)
            Splice.Problem.PICTURE -> stringResource(R.string.export_why_picture, check.title)
            Splice.Problem.SOUND -> stringResource(R.string.export_why_sound, check.title)
            else -> stringResource(R.string.export_why_format, check.title)
        }
    } ?: o.adjusted.firstOrNull()?.let { if (o.adjusted.size == 1) stringResource(R.string.export_why_adjusted, it) else stringResource(R.string.export_why_adjusted_more, it, o.adjusted.size - 1) }
    val notes = listOfNotNull(
        stringResource(if (o.early < 0.1) R.string.export_note_original else R.string.export_note_copied).takeIf { c.original },
        stringResource(R.string.export_note_early, length(o.early)).takeIf { c.original && o.early >= 0.1 },
        stringResource(R.string.export_note_older).takeIf { older },
        stringResource(R.string.export_note_hdr).takeIf { !c.original && o.plan.hdr },
        why,
        o.extras?.let { stringResource(if (why == null) untouched(it) else either(it)) },
    )
    Column(modifier) {
        for (note in notes) Row(Modifier.padding(vertical = 4.dp), Arrangement.spacedBy(10.dp)) {
            Icon(Icons.Info, null, Modifier.padding(top = 1.dp).size(18.dp), tint = MaterialTheme.colorScheme.onSurfaceVariant)
            Text(note, color = MaterialTheme.colorScheme.onSurfaceVariant, style = MaterialTheme.typography.bodyMedium)
        }
    }
}

private fun untouched(extras: Finish.Extras) = when (extras) {
    Finish.Extras.MUSIC -> R.string.export_why_music
    Finish.Extras.FADES -> R.string.export_why_fades
    Finish.Extras.BOTH -> R.string.export_why_both
}

private fun either(extras: Finish.Extras) = when (extras) {
    Finish.Extras.MUSIC -> R.string.export_nor_music
    Finish.Extras.FADES -> R.string.export_nor_fades
    Finish.Extras.BOTH -> R.string.export_nor_both
}

// Making it

/** [begins] says that the person has just started it, rather than opened this again meanwhile. */
@Composable
internal fun Making(stage: Exports.Stage, window: DpSize, begins: Boolean, cancel: () -> Unit, leave: () -> Unit, find: (Shot) -> Unit, again: () -> Unit) {
    // Once the export is over for good, the last picture of it stays while the sheet goes away.
    var last by remember { mutableStateOf(stage) }
    if (stage != Exports.Stage.None) last = stage
    val running = last == Exports.Stage.Running
    val scroll = rememberScrollState()
    LaunchedEffect(running) { if (!running) scroll.animateScrollTo(0) }        // to the tick
    val low = window.low
    val sheet = window.narrow
    // One below the other would be too high for a small tablet on its side. Next to each other, all of it is seen at once.
    val aside = low || !sheet && window.height < 760.dp
    val tight = if (sheet) window.height < 840.dp else aside
    // A sheet has the room of its handle above.
    val top = if (low && !sheet) 12.dp else if (sheet || aside) 4.dp else 20.dp
    val size by animateDpAsState(if (tight && (running || low && sheet)) 120.dp else 152.dp, MaterialTheme.motionScheme.defaultSpatialSpec(), label = "ring")
    val words = @Composable { m: Modifier ->
        AnimatedContent(last, m, transitionSpec = { fadeIn(tween(260, 120)) togetherWith fadeOut(tween(120)) using SizeTransform(clip = false) },
            contentAlignment = Alignment.TopCenter, contentKey = { it::class }, label = "stage") {
            Column(Modifier.fillMaxWidth(), horizontalAlignment = Alignment.CenterHorizontally) {
                when (it) {
                    is Exports.Stage.Done -> Finished(it.video, leave)
                    is Exports.Stage.Failed -> Failed(it, leave, find, again)
                    else -> Running(low, begins)
                }
            }
        }
    }
    // Always in reach, however much there is to read. A screen reader comes to it last.
    val stop = @Composable { m: Modifier ->
        AnimatedVisibility(running, exit = fadeOut(tween(120)) + shrinkVertically()) { QuietButton(stringResource(R.string.cancel), cancel, m.semantics { traversalIndex = 1f }) }
    }
    if (aside) {
        val gap = if (sheet) 16.dp else if (low) 36.dp else 24.dp
        Row(Modifier.padding(horizontal = gap), Arrangement.spacedBy(gap), Alignment.CenterVertically) {
            Column(Modifier.width(if (sheet) 120.dp else 152.dp).padding(top = top, bottom = 20.dp), horizontalAlignment = Alignment.CenterHorizontally) {
                Ring(last, size)
                stop(Modifier.padding(top = 14.dp).fillMaxWidth())
            }
            words(Modifier.weight(1f).fading(scroll).verticalScroll(scroll).padding(top = top, bottom = 20.dp))
        }
    } else Column(Modifier.fillMaxWidth(), horizontalAlignment = Alignment.CenterHorizontally) {
        Column(Modifier.weight(1f, fill = false).fading(scroll).verticalScroll(scroll).padding(24.dp, top, 24.dp, 16.dp), horizontalAlignment = Alignment.CenterHorizontally) {
            Ring(last, size)
            words(Modifier.padding(top = 20.dp))
        }
        stop(Modifier.padding(bottom = 16.dp).widthIn(min = 180.dp))
    }
}

/** What goes on above or below fades out at that edge, for as long as there is more of it. */
@Composable
private fun Modifier.fading(scroll: ScrollState): Modifier {
    val back = MaterialTheme.colorScheme.surfaceContainerLow
    return drawWithContent {
        drawContent()
        val high = 28.dp.toPx()
        fun fade(more: Int, edge: Float, inside: Float) {
            if (more > 0) drawRect(Brush.verticalGradient(listOf(back.copy(alpha = (more / high).coerceAtMost(1f)), back.copy(alpha = 0f)), edge, inside), Offset(0f, minOf(edge, inside)), Size(size.width, high))
        }
        fade(scroll.value, 0f, high)
        fade(scroll.maxValue - scroll.value, size.height, size.height - high)
    }
}

/** How far the export is. It closes into a tick when the video is ready. */
@OptIn(ExperimentalMaterial3ExpressiveApi::class)
@Composable
private fun Ring(stage: Exports.Stage, size: Dp) {
    val over = stage != Exports.Stage.Running
    val done = stage is Exports.Stage.Done
    val far by animateFloatAsState(if (done) 1f else Exports.progress, tween(450), label = "progress")
    val motion = MaterialTheme.motionScheme
    val disc = remember { Animatable(if (over) 1f else 0f) }
    val tick = remember { Animatable(if (over) 1f else 0f) }
    val bouncy = motion.slowSpatialSpec<Float>()
    LaunchedEffect(over) {
        // It can go on from here, when the person tries again at once.
        if (!over) { disc.snapTo(0f); tick.snapTo(0f); return@LaunchedEffect }
        launch { disc.animateTo(1f, bouncy) }
        tick.animateTo(1f, tween(380, 220))
    }
    Box(Modifier.size(size), Alignment.Center) {
        if (disc.value < 1f || !over) {
            CircularWavyProgressIndicator({ far }, Modifier.fillMaxSize().graphicsLayer { alpha = (1 - disc.value * 1.5f).coerceIn(0f, 1f) }, Tint.yellow, MaterialTheme.colorScheme.surfaceContainerHighest,
                Stroke(with(LocalDensity.current) { 10.dp.toPx() }, cap = StrokeCap.Round), Stroke(with(LocalDensity.current) { 10.dp.toPx() }, cap = StrokeCap.Round), gapSize = 6.dp, wavelength = 36.dp)
            Text(stringResource(R.string.percent, (far * 100).toInt()), Modifier.graphicsLayer { alpha = (1 - disc.value * 2).coerceIn(0f, 1f) }.clearAndSetSemantics {},
                style = MaterialTheme.typography.headlineMedium.digits)
        }
        if (over) {
            val shape = (if (done) MaterialShapes.Cookie12Sided else MaterialShapes.Cookie4Sided).toShape()
            Box(Modifier.size(if (done) 136.dp else 104.dp).graphicsLayer { val s = 0.4f + 0.6f * disc.value; scaleX = s; scaleY = s; alpha = (disc.value * 3).coerceIn(0f, 1f); rotationZ = (disc.value - 1) * 60 }
                .background(if (done) Tint.yellow else MaterialTheme.colorScheme.errorContainer, shape))
            if (done) Tick { tick.value } else Icon(Icons.Alert, null, Modifier.size(52.dp).graphicsLayer { alpha = tick.value }, tint = MaterialTheme.colorScheme.onErrorContainer)
        }
    }
}

@Composable
private fun Tick(drawn: () -> Float) = Canvas(Modifier.size(72.dp)) {
    val path = Path().apply { moveTo(size.width * 0.14f, size.height * 0.53f); lineTo(size.width * 0.4f, size.height * 0.78f); lineTo(size.width * 0.87f, size.height * 0.25f) }
    val measure = PathMeasure().apply { setPath(path, false) }
    val part = Path()
    if (measure.getSegment(0f, measure.length * drawn(), part)) drawPath(part, Tint.ink, style = Stroke(9.dp.toPx(), cap = StrokeCap.Round, join = StrokeJoin.Round))
}

/** A screen reader only tells what changes after it has been there. So it gets the words once more, a moment after they came. */
@Composable
internal fun Title(text: String) {
    var again by remember { mutableStateOf(false) }
    LaunchedEffect(Unit) { delay(300); again = true }
    Text(text, Modifier.semantics { heading(); liveRegion = LiveRegionMode.Polite; if (again) contentDescription = text }, style = MaterialTheme.typography.headlineSmall, textAlign = TextAlign.Center)
}

@Composable
internal fun Below(text: String) = Text(text, Modifier.padding(top = 6.dp), color = MaterialTheme.colorScheme.onSurfaceVariant, style = MaterialTheme.typography.bodyLarge, textAlign = TextAlign.Center)

@Composable
private fun Finished(video: Finished, leave: () -> Unit) {
    val context = LocalContext.current
    Title(stringResource(R.string.ready))
    Below("${video.name} · ${Formatter.formatShortFileSize(context, video.bytes)}")
    Text(stringResource(R.string.export_where), Modifier.padding(top = 2.dp), color = MaterialTheme.colorScheme.onSurfaceVariant, style = MaterialTheme.typography.bodyMedium, textAlign = TextAlign.Center)
    if (video.early >= 0.1) Text(stringResource(R.string.export_early, length(video.early)), Modifier.padding(top = 10.dp), color = MaterialTheme.colorScheme.onSurfaceVariant, style = MaterialTheme.typography.bodyMedium, textAlign = TextAlign.Center)
    Row(Modifier.padding(top = 24.dp).fillMaxWidth(), Arrangement.spacedBy(10.dp)) {
        QuietButton(stringResource(R.string.export_open), { context.startActivity(opening(context, video.uri)) }, Modifier.weight(1f), Icons.Play)
        MainButton(stringResource(R.string.share), { context.startActivity(sharing(context, video.uri)) }, Modifier.weight(1f), Icons.Share)
    }
    TextButton(leave, Modifier.padding(top = 4.dp).heightIn(min = 48.dp)) { Text(stringResource(R.string.done), style = MaterialTheme.typography.labelLarge) }
}

/** Plays a finished video in the gallery, or whichever app the person likes for that. */
private fun opening(context: Context, uri: Uri): Intent = Intent.createChooser(
    Intent(Intent.ACTION_VIEW).setDataAndType(uri, "video/mp4").addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION), null)
    .putExtra(Intent.EXTRA_EXCLUDE_COMPONENTS, arrayOf(ComponentName(context, MainActivity::class.java))).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)

@Composable
private fun Failed(why: Exports.Stage.Failed, leave: () -> Unit, find: (Shot) -> Unit, again: () -> Unit) {
    val title = stringResource(R.string.export_failed)
    Title(title)
    if (why.message != title) Below(why.message)
    Row(Modifier.padding(top = 24.dp).fillMaxWidth(), Arrangement.spacedBy(10.dp)) {
        QuietButton(stringResource(R.string.close), leave, Modifier.weight(1f))
        if (why.missing != null) MainButton(stringResource(R.string.find_video), { find(why.missing) }, Modifier.weight(1f))
        else MainButton(stringResource(R.string.export_again), again, Modifier.weight(1f))
    }
}
