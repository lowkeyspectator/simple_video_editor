package local.simplevideoeditor

import androidx.compose.animation.AnimatedContent
import androidx.compose.animation.AnimatedVisibility
import androidx.compose.animation.Crossfade
import androidx.compose.animation.SizeTransform
import androidx.compose.animation.animateColorAsState
import androidx.compose.animation.core.Animatable
import androidx.compose.animation.core.FiniteAnimationSpec
import androidx.compose.animation.core.MutableTransitionState
import androidx.compose.animation.core.animateFloatAsState
import androidx.compose.animation.expandVertically
import androidx.compose.animation.fadeIn
import androidx.compose.animation.fadeOut
import androidx.compose.animation.shrinkVertically
import androidx.compose.animation.slideInVertically
import androidx.compose.animation.slideOutVertically
import androidx.compose.animation.togetherWith
import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.gestures.Orientation
import androidx.compose.foundation.gestures.awaitEachGesture
import androidx.compose.foundation.gestures.awaitFirstDown
import androidx.compose.foundation.gestures.awaitLongPressOrCancellation
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.BoxWithConstraints
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.FlowRow
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.WindowInsets
import androidx.compose.foundation.layout.WindowInsetsSides
import androidx.compose.foundation.layout.displayCutout
import androidx.compose.foundation.layout.fillMaxHeight
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.offset
import androidx.compose.foundation.layout.only
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.systemBars
import androidx.compose.foundation.layout.union
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.layout.widthIn
import androidx.compose.foundation.layout.windowInsetsPadding
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.LazyItemScope
import androidx.compose.foundation.lazy.LazyListState
import androidx.compose.foundation.lazy.LazyRow
import androidx.compose.foundation.lazy.itemsIndexed
import androidx.compose.foundation.lazy.rememberLazyListState
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.text.TextAutoSize
import androidx.compose.material3.DropdownMenuItem
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.HorizontalDivider
import androidx.compose.material3.Icon
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.ModalBottomSheet
import androidx.compose.material3.SheetValue
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.material3.rememberBottomSheetState
import androidx.compose.runtime.Composable
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.Stable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableFloatStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.runtime.withFrameNanos
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.draw.drawBehind
import androidx.compose.ui.draw.drawWithContent
import androidx.compose.ui.geometry.CornerRadius
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.geometry.Size
import androidx.compose.ui.graphics.BlendMode
import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.CompositingStrategy
import androidx.compose.ui.graphics.GraphicsLayerScope
import androidx.compose.ui.graphics.ImageBitmap
import androidx.compose.ui.graphics.PathEffect
import androidx.compose.ui.graphics.drawscope.Stroke
import androidx.compose.ui.graphics.graphicsLayer
import androidx.compose.ui.hapticfeedback.HapticFeedback
import androidx.compose.ui.hapticfeedback.HapticFeedbackType
import androidx.compose.ui.input.pointer.PointerEventPass
import androidx.compose.ui.input.pointer.isSecondaryPressed
import androidx.compose.ui.input.pointer.pointerInput
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.platform.LocalHapticFeedback
import androidx.compose.ui.platform.LocalLayoutDirection
import androidx.compose.ui.platform.LocalWindowInfo
import androidx.compose.ui.res.pluralStringResource
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.CustomAccessibilityAction
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.customActions
import androidx.compose.ui.semantics.heading
import androidx.compose.ui.semantics.onLongClick
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.semantics.stateDescription
import androidx.compose.ui.text.TextStyle
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.unit.Density
import androidx.compose.ui.unit.Dp
import androidx.compose.ui.unit.IntOffset
import androidx.compose.ui.unit.LayoutDirection
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.core.net.toUri
import kotlin.math.abs
import kotlin.math.max
import kotlin.math.min
import kotlin.math.roundToInt
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Job
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch

/** The same height everywhere, so a picture made for one place is ready for the others. */
private val THUMB = 60.dp
private val WIDE = 80.dp
private val ROW = 100.dp
private val corner = RoundedCornerShape(12.dp)

// The row at the bottom of the player

/** The clips in a row: tap one to trim it, hold it for more, hold and drag to move it. It is as tall without clips, so nothing jumps. */
@Composable
fun ReelStrip(editor: Editor, spots: Spots, modifier: Modifier = Modifier) {
    var open by rememberSaveable { mutableStateOf(false) }
    val some = editor.shots.isNotEmpty()
    Row(modifier.fillMaxWidth().height(THUMB), verticalAlignment = Alignment.CenterVertically) {
        Crossfade(some, Modifier.weight(1f), label = "strip") { if (it) Strip(editor, spots, true, 0.dp, faded = true) else Fixed { Hint() } }
        AnimatedVisibility(some, enter = fadeIn(), exit = fadeOut()) { Fixed { Count(editor, Modifier.padding(start = 8.dp)) { open = true } } }
    }
    if (open) ListSheet(editor) { open = false }
}

/** For words in little pictures of a fixed size, which can only grow a little. The full list has them in any size. */
@Composable
private fun Fixed(content: @Composable () -> Unit) {
    val d = LocalDensity.current
    CompositionLocalProvider(LocalDensity provides Density(d.density, min(d.fontScale, LARGE)), content)
}

@Composable
private fun Hint() {
    val line = MaterialTheme.colorScheme.outlineVariant
    Box(Modifier.fillMaxSize().drawBehind {
        drawRoundRect(line, Offset(1.dp.toPx(), 1.dp.toPx()), Size(size.width - 2.dp.toPx(), size.height - 2.dp.toPx()), CornerRadius(12.dp.toPx()),
            Stroke(1.5.dp.toPx(), pathEffect = PathEffect.dashPathEffect(floatArrayOf(6.dp.toPx(), 5.dp.toPx()))))
    }.padding(horizontal = 16.dp), Alignment.Center) {
        Text(stringResource(R.string.clips_hint), color = MaterialTheme.colorScheme.onSurfaceVariant, style = MaterialTheme.typography.bodyMedium, textAlign = TextAlign.Center)
    }
}

/** How many clips there are and how long they last. Opens the list. */
@Composable
private fun Count(editor: Editor, modifier: Modifier, open: () -> Unit) {
    val n = editor.shots.size
    val said = "${stringResource(R.string.clips_show)}, ${pluralStringResource(R.plurals.clips, n, n)}, ${clock(editor.total)}"
    Surface(open, modifier.width(68.dp).fillMaxHeight().semantics { contentDescription = said }, shape = corner, color = MaterialTheme.colorScheme.surfaceContainerHigh) {
        Column(verticalArrangement = Arrangement.Center, horizontalAlignment = Alignment.CenterHorizontally) {
            Row(horizontalArrangement = Arrangement.spacedBy(4.dp), verticalAlignment = Alignment.CenterVertically) {
                Icon(Icons.Clips, null, Modifier.size(16.dp), tint = Tint.yellow)
                Rolling("$n", MaterialTheme.typography.titleMedium.digits)
            }
            Text(clock(editor.total), style = MaterialTheme.typography.labelMedium.digits, color = MaterialTheme.colorScheme.onSurfaceVariant)
        }
    }
}

/** Rolls over to the new words when they change. */
@Composable
private fun Rolling(text: String, style: TextStyle, color: Color = Color.Unspecified) = AnimatedContent(text, transitionSpec = {
    (slideInVertically { it / 2 } + fadeIn()) togetherWith (slideOutVertically { -it / 2 } + fadeOut()) using SizeTransform(clip = false)
}, label = "words") { Text(it, color = color, autoSize = TextAutoSize.StepBased(10.sp, style.fontSize, 0.5.sp), maxLines = 1, softWrap = false, style = style) }

@Composable
private fun Strip(editor: Editor, spots: Spots, playing: Boolean, sides: Dp, modifier: Modifier = Modifier, faded: Boolean = false) {
    val now = current(editor)
    val window = LocalWindowInfo.current.containerSize.width
    // In the player it opens at the clip being worked on, or at the end, where new ones come in.
    val first = if (!playing) 0 else editor.shots.indexOfFirst { it.id == now }.takeIf { it >= 0 } ?: editor.shots.lastIndex
    val list = rememberLazyListState(max(0, first), if (first <= 0) 0 else -window / 3)
    val mover = rememberMover(editor, list)
    val shots = mover.sorted(editor.shots)
    val gone = gone(editor)
    val seen = (editor.screen == Screen.Library) != playing
    val haptics = LocalHapticFeedback.current
    val turned = LocalLayoutDirection.current == LayoutDirection.Rtl

    val look = editor.added ?: now
    LaunchedEffect(look) {
        val i = editor.shots.indexOfFirst { it.id == look }
        if (i < 0 || mover.held != null) return@LaunchedEffect
        if (seen) {
            if (look == editor.added) haptics.performHapticFeedback(HapticFeedbackType.SegmentTick)
            list.center(i, animated = true)
        } else if (list.layoutInfo.visibleItemsInfo.none { it.key == look }) list.center(i, animated = false)      // it is where the player will shrink to
    }

    Box(modifier.fillMaxWidth().height(THUMB)) {
        LazyRow(Modifier.fillMaxSize().then(if (faded) Modifier.faded(list) else Modifier).then(mover.touch(turned)), list,
            PaddingValues(horizontal = sides), horizontalArrangement = Arrangement.spacedBy(6.dp)) {
            itemsIndexed(shots, { _, s -> s.id }) { i, s ->
                val pop = remember { Animatable(if (seen && editor.added == s.id) 0.4f else 1f) }
                val bounce = MaterialTheme.motionScheme.slowSpatialSpec<Float>()
                LaunchedEffect(Unit) { pop.animateTo(1f, bounce) }
                Box(Modifier.animateItem(null, MaterialTheme.motionScheme.defaultSpatialSpec(), MaterialTheme.motionScheme.fastEffectsSpec())
                    .graphicsLayer { scaleX = pop.value; scaleY = pop.value; alpha = if (mover.held == s.id) 0f else 1f }) {
                    val edit = stringResource(if (s.id in gone) R.string.find_video else R.string.clip_edit)
                    Small(editor, s, i, s.id == now, s.id in gone, Modifier.spot(spots, "clip:${s.id}")
                        .clip(corner).clickable(onClickLabel = edit) { if (s.id in gone) editor.finder.seek(s) else editor.trim(s.id) }
                        .told(editor, s, i, shots.size, s.id == now, s.id in gone, mover))
                    ClipMenu(editor, s, i, shots.size, s.id in gone, mover) { it() }
                }
            }
        }
        mover.held?.let { id ->
            val i = shots.indexOfFirst { it.id == id }
            if (i >= 0) Small(editor, shots[i], i, id == now, id in gone, Modifier.offset { IntOffset(mover.place, 0) }.graphicsLayer { with(mover) { lifted(1.12f) } })
        }
    }
}

/** A clip as a small picture that tells how long it is. */
@Composable
private fun Small(editor: Editor, s: Shot, i: Int, now: Boolean, gone: Boolean, modifier: Modifier) {
    val ring by animateFloatAsState(if (now) 1f else 0f, MaterialTheme.motionScheme.fastSpatialSpec(), label = "ring")
    Box(modifier.size(WIDE, THUMB).clip(corner).drawWithContent {
        drawContent()
        if (ring <= 0) return@drawWithContent
        val line = 3.dp.toPx() * ring
        // How far the reel is into this clip.
        val part = if (editor.screen == Screen.Reel) editor.deck.parts.getOrNull(i) else null
        if (part != null) {
            val done = ((editor.deck.time - part.start) / part.length).toFloat().coerceIn(0f, 1f) * size.width
            drawRect(Tint.yellow, Offset(if (layoutDirection == LayoutDirection.Rtl) size.width - done else 0f, size.height - 7.dp.toPx()), Size(done, 7.dp.toPx()))
        }
        drawRoundRect(Tint.yellow, Offset(line / 2, line / 2), Size(size.width - line, size.height - line), CornerRadius(12.dp.toPx() - line / 2), Stroke(line))
    }) {
        Thumb(editor, s, gone, Modifier.fillMaxSize())
        val place = Modifier.align(Alignment.BottomStart).padding(5.dp)
        if (!gone) Fixed { Tag(length(s.duration), place, icon = if (s.loudness == 0.0) Icons.Muted else if (s.pace != 1.0) Icons.Speed else null) }
    }
}

/** A moment from inside the clip, where something is likely to be going on. */
@Composable
private fun Thumb(editor: Editor, s: Shot, gone: Boolean, modifier: Modifier) {
    val place = editor.found?.get(s.id)
    val uri = remember(place?.uri, s.path) { place?.uri ?: s.path.toUri() }
    val at = max(0.0, s.start - (place?.offset ?: 0.0) + min(4.0, s.length / 2))
    // Tall footage has to be made larger to be as sharp, because more of it is cut off.
    val shape = remember(editor.videos, s.path) { editor.videos.firstOrNull { it.uri == s.path }?.shape ?: 1f }
    val height = with(LocalDensity.current) { (THUMB * max(1f, ROW / THUMB / shape)).roundToPx() }
    val image = if (gone) null else still(editor.frames, uri, at, height)
    // After a change the old picture stays until the new one is there.
    val last = remember(s.id) { arrayOfNulls<ImageBitmap>(1) }
    if (image != null) last[0] = image
    Box(modifier.background(MaterialTheme.colorScheme.surfaceContainerHighest), Alignment.Center) {
        if (gone) Icon(Icons.Alert, stringResource(R.string.missing), Modifier.size(26.dp), tint = MaterialTheme.colorScheme.error)
        else Picture(image ?: last[0], Modifier.fillMaxSize())
    }
}

/** Clips fade out towards an end where there are more of them. */
private fun Modifier.faded(list: LazyListState) = graphicsLayer { compositingStrategy = CompositingStrategy.Offscreen }.drawWithContent {
    drawContent()
    val info = list.layoutInfo
    val room = 28.dp.toPx()
    val first = info.visibleItemsInfo.firstOrNull() ?: return@drawWithContent
    val last = info.visibleItemsInfo.last()
    val before = if (first.index > 0) 1f else ((info.viewportStartOffset - first.offset) / room).coerceIn(0f, 1f)
    val after = if (last.index < info.totalItemsCount - 1) 1f else ((last.offset + last.size - info.viewportEndOffset) / room).coerceIn(0f, 1f)
    val (left, right) = if (layoutDirection == LayoutDirection.Rtl) after to before else before to after
    fun hide(from: Float, to: Float, much: Float) { if (much > 0) drawRect(Brush.horizontalGradient(listOf(Color.Black.copy(alpha = 1 - much), Color.Black), from, to),
        Offset(min(from, to), 0f), Size(room, size.height), blendMode = BlendMode.DstIn) }
    hide(0f, room, left)
    hide(size.width, size.width - room, right)
}

// The bottom of the library

/** The highlights so far, with everything that can be done with them, down to the edge of the screen. */
@Composable
fun ReelBar(editor: Editor, spots: Spots, modifier: Modifier = Modifier) {
    val here = remember { MutableTransitionState(editor.shots.isNotEmpty()) }
    here.targetState = editor.shots.isNotEmpty()
    var open by rememberSaveable { mutableStateOf(false) }
    val motion = MaterialTheme.motionScheme
    AnimatedVisibility(here, modifier, enter = expandVertically(motion.defaultSpatialSpec(), Alignment.Top, clip = false),
        exit = shrinkVertically(motion.defaultSpatialSpec(), Alignment.Top, clip = false)) {
        Surface(Modifier.fillMaxWidth(), RoundedCornerShape(topStart = 28.dp, topEnd = 28.dp), MaterialTheme.colorScheme.surfaceContainer, shadowElevation = 8.dp) {
            BoxWithConstraints(Modifier.windowInsetsPadding(WindowInsets.systemBars.union(WindowInsets.displayCutout).only(WindowInsetsSides.Horizontal + WindowInsetsSides.Bottom))) {
                val wide = maxWidth >= 600.dp
                val scale = LocalDensity.current.fontScale
                val words = maxWidth >= 480.dp * scale
                val word = maxWidth >= 182.dp + 164.dp * scale
                val strip = @Composable { m: Modifier, sides: Dp -> Strip(editor, spots, false, sides, m, faded = wide) }
                Column(Modifier.padding(vertical = 12.dp), Arrangement.spacedBy(10.dp)) {
                    Row(Modifier.padding(start = 8.dp, end = 16.dp), Arrangement.spacedBy(8.dp), Alignment.CenterVertically) {
                        Summary(editor, if (wide) Modifier else Modifier.weight(1f)) { open = true }
                        if (wide) strip(Modifier.weight(1f), 0.dp)
                        val reel = Modifier.spot(spots, "reel")
                        if (words) QuietButton(stringResource(R.string.play_all), { editor.playReel() }, reel, Icons.Play)
                        else RoundButton(Icons.Play, stringResource(R.string.play_all), { editor.playReel() }, reel, 56.dp, 28.dp,
                            back = MaterialTheme.colorScheme.secondaryContainer, front = MaterialTheme.colorScheme.onSecondaryContainer)
                        if (word) MainButton(stringResource(R.string.export), editor::openExport, icon = Icons.Export)
                        else RoundButton(Icons.Export, stringResource(R.string.export), editor::openExport, size = 56.dp, iconSize = 26.dp, back = Tint.yellow, front = Tint.ink)
                    }
                    if (!wide) strip(Modifier, 16.dp)
                }
            }
        }
    }
    if (open) ListSheet(editor) { open = false }
}

/** The name of the reel and what is in it. Opens the list. */
@Composable
private fun Summary(editor: Editor, modifier: Modifier, open: () -> Unit) {
    val show = stringResource(R.string.clips_show)
    Column(modifier.clip(MaterialTheme.shapes.medium).clickable(onClickLabel = show, onClick = open).padding(horizontal = 12.dp, vertical = 4.dp)) {
        Row(verticalAlignment = Alignment.CenterVertically) {
            Text(stringResource(R.string.highlights), Modifier.weight(1f, fill = false), autoSize = TextAutoSize.StepBased(14.sp, 22.sp, 0.5.sp), maxLines = 1, softWrap = false,
                style = MaterialTheme.typography.titleLarge)
            Icon(Icons.Up, null, Modifier.padding(start = 2.dp).size(22.dp), tint = MaterialTheme.colorScheme.onSurfaceVariant)
        }
        Rolling(summed(editor), MaterialTheme.typography.bodyMedium.digits, MaterialTheme.colorScheme.onSurfaceVariant)
    }
}

@Composable
private fun summed(editor: Editor) = editor.shots.size.let { "${pluralStringResource(R.plurals.clips, it, it)} · ${clock(editor.total)}" }

// The full list

/** Every clip in order, with room for its details. */
@Composable
fun ReelList(editor: Editor, spots: Spots, modifier: Modifier = Modifier) = FullList(editor, spots, modifier, sheet = false) { it() }

@OptIn(ExperimentalMaterial3Api::class)
@Composable
private fun ListSheet(editor: Editor, closed: () -> Unit) {
    val sheet = rememberBottomSheetState(SheetValue.Hidden, setOf(SheetValue.Hidden, SheetValue.Expanded))
    val scope = rememberCoroutineScope()
    val most = with(LocalDensity.current) { (LocalWindowInfo.current.containerSize.height * 0.86f).toDp() }
    ModalBottomSheet(closed, sheetState = sheet) {
        // Whatever comes next already begins while the list goes away.
        FullList(editor, null, Modifier.heightIn(max = most), sheet = true) { next -> next(); scope.launch { sheet.hide() }.invokeOnCompletion { closed() } }
    }
}

@Composable
private fun FullList(editor: Editor, spots: Spots?, modifier: Modifier, sheet: Boolean, leave: (() -> Unit) -> Unit) = Column(modifier.fillMaxWidth()) {
    val now = current(editor)
    val row = with(LocalDensity.current) { 78.dp.roundToPx() }
    val first = editor.shots.indexOfFirst { it.id == now }.takeIf { it >= 0 } ?: if (editor.screen == Screen.Library) 0 else editor.shots.lastIndex
    val list = rememberLazyListState(max(0, first), if (first <= 0) 0 else -2 * row)
    val mover = rememberMover(editor, list)
    val shots = mover.sorted(editor.shots)
    val gone = gone(editor)
    val turned = LocalLayoutDirection.current == LayoutDirection.Rtl

    Row(Modifier.padding(start = 20.dp, top = if (sheet) 0.dp else 18.dp, end = 8.dp, bottom = 8.dp), verticalAlignment = Alignment.CenterVertically) {
        Column(Modifier.weight(1f)) {
            Text(stringResource(R.string.highlights), Modifier.semantics { heading() }, style = MaterialTheme.typography.headlineSmall)
            Rolling(summed(editor), MaterialTheme.typography.bodyMedium.digits, MaterialTheme.colorScheme.onSurfaceVariant)
        }
        if (editor.canUndo || editor.canRedo) {
            RoundButton(Icons.Undo, stringResource(R.string.undo), editor::undo, enabled = editor.canUndo)
            RoundButton(Icons.Redo, stringResource(R.string.redo), editor::redo, enabled = editor.canRedo)
        }
    }
    Saving(editor)
    if (shots.isEmpty()) return@Column Empty(editor, Modifier.weight(1f, fill = !sheet))

    val look = editor.added ?: now
    LaunchedEffect(look) {
        val i = editor.shots.indexOfFirst { it.id == look }
        if (i >= 0 && mover.held == null) list.show(i)
    }
    Box(Modifier.weight(1f, fill = !sheet)) {
        LazyColumn(mover.touch(turned, handles = true), list, PaddingValues(horizontal = 12.dp, vertical = 4.dp), verticalArrangement = Arrangement.spacedBy(4.dp)) {
            itemsIndexed(shots, { _, s -> s.id }) { i, s ->
                val motion = MaterialTheme.motionScheme
                ClipRow(editor, spots, s, i, shots.size, s.id == now, s.id in gone, mover, leave,
                    Modifier.animateItem(motion.defaultEffectsSpec(), motion.defaultSpatialSpec(), motion.fastEffectsSpec()).graphicsLayer { alpha = if (mover.held == s.id) 0f else 1f })
            }
        }
        mover.held?.let { id ->
            val i = shots.indexOfFirst { it.id == id }
            if (i >= 0) ClipRow(editor, null, shots[i], i, shots.size, id == now, id in gone, null, leave,
                Modifier.padding(horizontal = 12.dp).offset { IntOffset(0, mover.place) }.graphicsLayer { with(mover) { lifted(1.03f) } })
        }
    }
    Finishes(editor, Modifier.padding(16.dp, 12.dp, 16.dp, 0.dp))
    Row(Modifier.padding(16.dp, 12.dp, 16.dp, 16.dp), Arrangement.spacedBy(10.dp)) {
        QuietButton(stringResource(R.string.play_all), { leave { editor.playReel() } }, Modifier.weight(1f).then(if (spots != null) Modifier.spot(spots, "reel") else Modifier), Icons.Play)
        MainButton(stringResource(R.string.export), { leave(editor::openExport) }, Modifier.weight(1f), Icons.Export)
    }
}

@Composable
private fun ClipRow(
    editor: Editor, spots: Spots?, s: Shot, i: Int, n: Int, now: Boolean, gone: Boolean, mover: Mover?, leave: (() -> Unit) -> Unit, modifier: Modifier,
) {
    val colors = MaterialTheme.colorScheme
    val back by animateColorAsState(if (now) colors.primaryContainer else if (mover == null) colors.surfaceContainerHighest else colors.surfaceContainerHighest.copy(alpha = 0f),
        MaterialTheme.motionScheme.fastEffectsSpec(), label = "row")
    val quiet = if (now) colors.onPrimaryContainer else colors.onSurfaceVariant
    val edit = stringResource(if (gone) R.string.find_video else R.string.clip_edit)
    Row(modifier.fillMaxWidth().clip(RoundedCornerShape(18.dp)).background(back)
        .then(if (mover == null) Modifier else Modifier.clickable(onClickLabel = edit) { if (gone) editor.finder.seek(s) else leave { editor.trim(s.id) } }
            .told(editor, s, i, n, now, gone, mover))
        .padding(start = 6.dp, top = 6.dp, bottom = 6.dp), verticalAlignment = Alignment.CenterVertically) {
        Thumb(editor, s, gone, Modifier.size(ROW, THUMB).then(if (spots != null) Modifier.spot(spots, "clip:${s.id}") else Modifier).clip(corner))
        Column(Modifier.weight(1f).padding(start = 14.dp)) {
            Text(stringResource(R.string.clip, i + 1), color = if (now) colors.onPrimaryContainer else colors.onSurface, style = MaterialTheme.typography.titleMedium.digits)
            // Without enough room for both, the first word has to do.
            FlowRow(maxLines = 1) {
                Text(detail(s, gone), color = if (gone) colors.error else quiet, style = MaterialTheme.typography.bodyMedium.digits)
                if (gone) Text(" · $edit", color = colors.primary, style = MaterialTheme.typography.bodyMedium)
            }
        }
        Box {
            RoundButton(Icons.More, stringResource(R.string.clip_options, i + 1), { mover?.menu = s.id }, front = quiet, tip = false)
            if (mover != null) ClipMenu(editor, s, i, n, gone, mover, leave)
        }
        Icon(Icons.Drag, null, Modifier.size(HANDLE, 48.dp).padding(horizontal = (HANDLE - 24.dp) / 2), tint = quiet)
    }
}

/** "3.4 s · 0.5× · Muted" */
@Composable
private fun detail(s: Shot, gone: Boolean): String {
    if (gone) return stringResource(R.string.missing)
    return listOfNotNull(length(s.duration), times(s.pace).takeIf { s.pace != 1.0 }, level(s.loudness).takeIf { s.loudness < 1 }).joinToString(" · ")
}

@Composable
private fun level(v: Double) = if (v == 0.0) stringResource(R.string.muted) else stringResource(R.string.percent, (v * 100).roundToInt())

@Composable
private fun Saving(editor: Editor) {
    // Most copies are made in no time, and then there is nothing to say.
    var slow by remember { mutableStateOf(false) }
    val busy = editor.securing.isNotEmpty()
    LaunchedEffect(busy) { if (busy) delay(1200); slow = busy }
    AnimatedVisibility(slow) {
        Row(Modifier.padding(horizontal = 16.dp).padding(bottom = 8.dp).fillMaxWidth().clip(MaterialTheme.shapes.medium).background(MaterialTheme.colorScheme.secondaryContainer)
            .padding(14.dp, 10.dp), Arrangement.spacedBy(10.dp), Alignment.CenterVertically) {
            Icon(Icons.Lock, null, Modifier.size(20.dp), tint = MaterialTheme.colorScheme.onSecondaryContainer)
            Text(stringResource(R.string.clips_saving), color = MaterialTheme.colorScheme.onSecondaryContainer, style = MaterialTheme.typography.bodyMedium)
        }
    }
}

@Composable
private fun Empty(editor: Editor, modifier: Modifier) = Column(modifier.fillMaxWidth().padding(32.dp), Arrangement.Center, Alignment.CenterHorizontally) {
    Box(Modifier.size(72.dp).background(MaterialTheme.colorScheme.primaryContainer, CircleShape), Alignment.Center) {
        Icon(Icons.Clips, null, Modifier.size(34.dp), tint = MaterialTheme.colorScheme.onPrimaryContainer)
    }
    Text(stringResource(R.string.clips_none), Modifier.padding(top = 16.dp, bottom = 6.dp), style = MaterialTheme.typography.titleLarge)
    Text(stringResource(R.string.clips_none_how, plain(editor.quick)), Modifier.widthIn(max = 320.dp), MaterialTheme.colorScheme.onSurfaceVariant,
        style = MaterialTheme.typography.bodyMedium, textAlign = TextAlign.Center)
}

// One clip

/** What can be done with a clip. [leave] gets the list out of the way first, where there is one. */
@Composable
private fun ClipMenu(editor: Editor, s: Shot, i: Int, n: Int, gone: Boolean, mover: Mover, leave: (() -> Unit) -> Unit) = Menu(mover.menu == s.id, { mover.menu = null }) {
    val normal = stringResource(R.string.clip_normal)
    if (gone) Item(Icons.Search, stringResource(R.string.find_video)) { editor.finder.seek(s) }
    else if (editor.editing?.id != s.id) Item(Icons.Trim, stringResource(R.string.clip_edit)) { leave { editor.trim(s.id) } }
    Item(Icons.PlayAll, stringResource(R.string.clip_play_from)) { leave { editor.playFrom(s.id) } }
    Item(Icons.Copy, stringResource(R.string.clip_duplicate)) { editor.duplicate(s.id) }
    Choice(Icons.Speed, stringResource(R.string.clip_speed), Marks.paces, s.pace, { if (it == 1.0) normal else times(it) }) { editor.pace(s.id, it) }
    Choice(Icons.Sound, stringResource(R.string.clip_volume), Marks.levels.asReversed(), s.loudness, { level(it) }) { editor.loudness(s.id, it) }
    if (n > 1) Moves(i, n) { mover.send(s.id, it) }
    Item(Icons.Delete, stringResource(R.string.clip_remove), danger = true) { editor.remove(s.id) }
}

@Composable
private fun MenuScope.Moves(i: Int, n: Int, go: (Int) -> Unit) {
    val title = stringResource(R.string.clip_move)
    val words = MaterialTheme.typography.bodyLarge
    if (page == null) DropdownMenuItem({ Text(title, style = words) }, { page = title }, leadingIcon = { Icon(Icons.Drag, null) }, trailingIcon = { Icon(Icons.Right, null) })
    if (page != title) return
    DropdownMenuItem({ Text(title, style = MaterialTheme.typography.titleSmall) }, { page = null }, leadingIcon = { Icon(Icons.Left, stringResource(R.string.back)) })
    HorizontalDivider(Modifier.padding(horizontal = 12.dp, vertical = 4.dp))
    @Composable
    fun Way(label: Int, to: Int) = DropdownMenuItem({ Text(stringResource(label), style = words) }, { close(); go(to) }, enabled = to in 0..<n && to != i)
    Way(R.string.clip_to_start, 0)
    Way(R.string.clip_earlier, i - 1)
    Way(R.string.clip_later, i + 1)
    Way(R.string.clip_to_end, n - 1)
}

/** What a screen reader says about a clip, and the ways to change it without dragging. */
@Composable
private fun Modifier.told(editor: Editor, s: Shot, i: Int, n: Int, now: Boolean, gone: Boolean, mover: Mover): Modifier {
    val said = stringResource(R.string.clip_said, i + 1, n, s.title, detail(s, gone))
    val state = if (now) stringResource(R.string.clip_now) else null
    val options = stringResource(R.string.clip_options, i + 1)
    val names = listOf(R.string.clip_move_earlier, R.string.clip_move_later, R.string.clip_move_to_start, R.string.clip_move_to_end,
        R.string.clip_play_from, R.string.clip_duplicate, R.string.clip_remove).map { stringResource(it) }
    return semantics {
        contentDescription = said
        if (state != null) stateDescription = state
        onLongClick(options) { mover.menu = s.id; true }
        fun action(name: Int, possible: Boolean = true, run: () -> Unit) = if (possible) CustomAccessibilityAction(names[name]) { run(); true } else null
        customActions = listOfNotNull(
            action(0, i > 0) { mover.send(s.id, i - 1) }, action(1, i < n - 1) { mover.send(s.id, i + 1) },
            action(2, i > 1) { mover.send(s.id, 0) }, action(3, i < n - 2) { mover.send(s.id, n - 1) },
            action(4) { editor.playFrom(s.id) }, action(5) { editor.duplicate(s.id) }, action(6) { editor.remove(s.id) },
        )
    }
}

/** The clip being trimmed, or playing in the reel. While a changed reel opens again, the mark stays where it was. */
@Composable
private fun current(editor: Editor): String? {
    val last = remember { arrayOfNulls<String>(1) }
    return when (val s = editor.screen) {
        is Screen.Trim -> s.id
        Screen.Reel -> if (editor.deck.parts.size == editor.shots.size) editor.shots.getOrNull(editor.deck.index)?.id else last[0]
        else -> null
    }.also { last[0] = it }
}

/** Clips whose footage can't be found. New ones are being looked up at first, which doesn't mean that anything is wrong. */
@Composable
private fun gone(editor: Editor): Set<String> {
    val found = editor.found ?: return emptySet()
    val now = remember(found, editor.shots) { editor.shots.filter { it.id !in found }.map { it.id }.toSet() }
    var sure by remember { mutableStateOf(now) }
    LaunchedEffect(now) { if ((now - sure).isNotEmpty()) delay(700); sure = now }
    return sure intersect now
}

// Moving clips

private val HANDLE = 48.dp

private suspend fun LazyListState.center(i: Int, animated: Boolean) {
    val back = layoutInfo.run { ((visibleItemsInfo.firstOrNull()?.size ?: 0) - (viewportEndOffset + viewportStartOffset)) / 2 }
    if (animated) animateScrollToItem(i, back) else scrollToItem(i, back)
}

/** Scrolls no more than it takes to see all of clip [i]. */
private suspend fun LazyListState.show(i: Int) {
    val item = layoutInfo.visibleItemsInfo.firstOrNull { it.index == i }
    if (item == null || item.offset < 0 || item.offset + item.size > layoutInfo.viewportEndOffset) center(i, animated = true)
}

@Composable
private fun rememberMover(editor: Editor, list: LazyListState): Mover {
    val scope = rememberCoroutineScope()
    val haptics = LocalHapticFeedback.current
    val motion = MaterialTheme.motionScheme
    return remember(editor, list, haptics) { Mover(editor, list, scope, haptics, motion.fastSpatialSpec()) }
}

/** Lets a finger move clips in a row or a column. The others make room at once, but the highlights only change when it lets go. */
@Stable
private class Mover(
    private val editor: Editor, private val list: LazyListState, private val scope: CoroutineScope,
    private val haptics: HapticFeedback, private val motion: FiniteAnimationSpec<Float>,
) {
    /** The clip that is off its place. It is drawn on top of the list, which keeps a gap for it. */
    var held by mutableStateOf<String?>(null)
        private set
    /** The clip whose menu is open. */
    var menu by mutableStateOf<String?>(null)
    private var order by mutableStateOf<List<String>?>(null)
    private var at by mutableFloatStateOf(0f)       // where the held clip begins, measured like the list measures its items
    private val hand = Animatable(0f)               // 1 while it follows the finger, 0 in its place
    private val height = Animatable(0f)             // how far it is lifted
    private var grip = 0f
    private var finger = 0f
    private var settling: Job? = null
    private var pulling: Job? = null

    /** The clips in the order they would have now. */
    fun sorted(shots: List<Shot>): List<Shot> {
        val order = order ?: return shots
        val known = shots.associateBy { it.id }
        return if (order.size == shots.size && order.all(known::containsKey)) order.map(known::getValue) else shots
    }

    private fun slot(id: String?) = list.layoutInfo.visibleItemsInfo.firstOrNull { it.key == id }

    val place: Int get() {
        val home = slot(held)?.offset?.toFloat() ?: at
        return (home + (at - home) * hand.value).roundToInt() - list.layoutInfo.viewportStartOffset
    }

    fun GraphicsLayerScope.lifted(size: Float) {
        val up = height.value
        scaleX = 1 + (size - 1) * up
        scaleY = scaleX
        shadowElevation = 14.dp.toPx() * up.coerceIn(0f, 1f)
        shape = RoundedCornerShape(14.dp)
    }

    /** Moves a clip without a finger, and shows where it went. */
    fun send(id: String, to: Int) {
        editor.move(id, to)
        scope.launch { withFrameNanos {}; list.show(to) }
    }

    private fun lift(id: String, finger: Float): Boolean {
        val slot = slot(id) ?: return false
        settling?.cancel()
        this.finger = finger
        grip = finger - slot.offset
        at = slot.offset.toFloat()
        order = editor.shots.map { it.id }
        held = id
        settling = scope.launch { hand.snapTo(1f); height.animateTo(1f, motion) }
        haptics.performHapticFeedback(HapticFeedbackType.LongPress)
        return true
    }

    private fun drag(finger: Float, density: Density) {
        this.finger = finger
        at = finger - grip
        sort()
        if (pulling == null) pulling = scope.launch { pull(with(density) { 64.dp.toPx() }) }
    }

    /** Holding a clip near an end brings the ones beyond it into sight. */
    private suspend fun pull(zone: Float) {
        var last = withFrameNanos { it }
        while (true) {
            val now = withFrameNanos { it }
            val seconds = (now - last) / 1e9f
            last = now
            val info = list.layoutInfo
            val a = finger - info.viewportStartOffset
            val b = info.viewportEndOffset - finger
            val much = (if (a < zone) a / zone - 1 else if (b < zone) 1 - b / zone else 0f).coerceIn(-1.4f, 1.4f)
            if (much != 0f && list.dispatchRawDelta(much * abs(much) * zone * 14 * seconds) != 0f) sort()
        }
    }

    /** Puts the held clip where most of it is. */
    private fun sort() {
        val id = held ?: return
        val now = order ?: return
        val slots = list.layoutInfo.visibleItemsInfo
        val mine = slot(id)
        val size = (mine ?: slots.firstOrNull() ?: return).size
        fun away(offset: Int, size: Int) = abs(offset + size / 2f - at - (mine?.size ?: size) / 2f)
        val over = slots.minBy { away(it.offset, it.size) }
        val from = now.indexOf(id)
        if (over.index == from || from < 0) return
        // It takes a little more than half, so a trembling finger doesn't send it back and forth.
        if (mine != null && away(mine.offset, mine.size) - away(over.offset, over.size) < size * 0.15f) return
        // The list would rather follow whatever clip is first than stay where it is.
        list.requestScrollToItem(list.firstVisibleItemIndex, list.firstVisibleItemScrollOffset)
        order = now.toMutableList().apply { removeAt(from); add(over.index.coerceAtMost(lastIndex + 1), id) }
        haptics.performHapticFeedback(HapticFeedbackType.SegmentTick)
    }

    private fun drop(keep: Boolean) {
        val id = held ?: return
        val to = order?.indexOf(id) ?: -1
        pulling?.cancel()
        pulling = null
        order = null
        if (keep && to >= 0) editor.move(id, to)
        settling?.cancel()
        settling = scope.launch {
            launch { height.animateTo(0f, motion) }
            hand.animateTo(0f, motion)
            held = null
        }
    }

    /** Holding lifts a clip: moving on drags it, letting go leaves its menu open. With [handles], the end of each clip drags it at once. */
    fun touch(turned: Boolean, handles: Boolean = false) = Modifier.pointerInput(this, turned) {
        val upright = list.layoutInfo.orientation == Orientation.Vertical
        fun along(p: Offset) = list.layoutInfo.viewportStartOffset + if (upright) p.y else if (turned) size.width - p.x else p.x
        awaitEachGesture {
            val down = awaitFirstDown(requireUnconsumed = false)
            val start = along(down.position)
            val id = list.layoutInfo.visibleItemsInfo.firstOrNull { start >= it.offset && start < it.offset + it.size }?.key as? String ?: return@awaitEachGesture
            if (currentEvent.buttons.isSecondaryPressed) { menu = id; return@awaitEachGesture }
            val fromEnd = if (turned) down.position.x else size.width - down.position.x
            val grabbed = handles && fromEnd < (HANDLE + 16.dp).toPx()
            // The button for the menu is next to the handle, and has its own way with a finger.
            if (handles && !grabbed && fromEnd < (HANDLE * 2 + 12.dp).toPx()) return@awaitEachGesture
            if (!grabbed && awaitLongPressOrCancellation(down.id) == null || !lift(id, start)) return@awaitEachGesture
            var moved = grabbed
            var kept = false
            val soon = if (grabbed) null else scope.launch { delay(220); menu = id }
            try {
                while (true) {
                    // Taken before the list and the clip see it, so neither scrolls or counts it as a tap.
                    val event = awaitPointerEvent(PointerEventPass.Initial)
                    event.changes.forEach { it.consume() }
                    val change = event.changes.firstOrNull { it.id == down.id }
                    if (change == null || !change.pressed) break
                    if (!moved && abs(along(change.position) - start) > viewConfiguration.touchSlop) { moved = true; soon?.cancel(); menu = null }
                    if (moved) drag(along(change.position), this)
                }
                kept = true
                if (!moved) menu = id
            } finally {
                soon?.cancel()
                drop(kept)
            }
        }
    }
}
