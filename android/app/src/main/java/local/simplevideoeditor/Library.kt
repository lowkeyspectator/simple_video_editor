package local.simplevideoeditor

import android.icu.text.MeasureFormat
import android.icu.util.Measure
import android.icu.util.MeasureUnit
import android.net.Uri
import android.text.format.DateUtils
import androidx.activity.compose.BackHandler
import androidx.activity.compose.LocalActivity
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.PickVisualMediaRequest
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.animation.AnimatedVisibility
import androidx.compose.animation.Crossfade
import androidx.compose.animation.core.Animatable
import androidx.compose.animation.core.animateFloatAsState
import androidx.compose.animation.core.tween
import androidx.compose.animation.expandHorizontally
import androidx.compose.animation.expandVertically
import androidx.compose.animation.fadeIn
import androidx.compose.animation.fadeOut
import androidx.compose.animation.scaleIn
import androidx.compose.animation.shrinkHorizontally
import androidx.compose.animation.shrinkVertically
import androidx.compose.animation.slideInVertically
import androidx.compose.animation.slideOutVertically
import androidx.compose.foundation.Canvas
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.combinedClickable
import androidx.compose.foundation.draganddrop.dragAndDropTarget
import androidx.compose.foundation.indication
import androidx.compose.foundation.interaction.MutableInteractionSource
import androidx.compose.foundation.interaction.collectIsHoveredAsState
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.BoxScope
import androidx.compose.foundation.layout.BoxWithConstraints
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.ColumnScope
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.WindowInsets
import androidx.compose.foundation.layout.add
import androidx.compose.foundation.layout.asPaddingValues
import androidx.compose.foundation.layout.aspectRatio
import androidx.compose.foundation.layout.calculateEndPadding
import androidx.compose.foundation.layout.calculateStartPadding
import androidx.compose.foundation.layout.defaultMinSize
import androidx.compose.foundation.layout.displayCutout
import androidx.compose.foundation.layout.exclude
import androidx.compose.foundation.layout.fillMaxHeight
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.ime
import androidx.compose.foundation.layout.offset
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.systemBars
import androidx.compose.foundation.layout.union
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.layout.widthIn
import androidx.compose.foundation.layout.windowInsetsPadding
import androidx.compose.foundation.lazy.grid.GridCells
import androidx.compose.foundation.lazy.grid.GridItemSpan
import androidx.compose.foundation.lazy.grid.LazyGridState
import androidx.compose.foundation.lazy.grid.LazyVerticalGrid
import androidx.compose.foundation.lazy.grid.items
import androidx.compose.foundation.lazy.grid.rememberLazyGridState
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.text.BasicTextField
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.foundation.text.TextAutoSize
import androidx.compose.foundation.text.input.TextFieldLineLimits
import androidx.compose.foundation.text.input.TextFieldState
import androidx.compose.foundation.text.input.clearText
import androidx.compose.foundation.text.input.rememberTextFieldState
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.Icon
import androidx.compose.material3.LocalContentColor
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.material3.ripple
import androidx.compose.runtime.Composable
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.derivedStateOf
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableLongStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.runtime.snapshotFlow
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draganddrop.DragAndDropEvent
import androidx.compose.ui.draganddrop.DragAndDropTarget
import androidx.compose.ui.draganddrop.mimeTypes
import androidx.compose.ui.draganddrop.toAndroidDragEvent
import androidx.compose.ui.draw.clip
import androidx.compose.ui.draw.drawBehind
import androidx.compose.ui.focus.FocusRequester
import androidx.compose.ui.focus.focusRequester
import androidx.compose.ui.geometry.CornerRadius
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.geometry.Rect
import androidx.compose.ui.geometry.RoundRect
import androidx.compose.ui.geometry.Size
import androidx.compose.ui.graphics.BlendMode
import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.CompositingStrategy
import androidx.compose.ui.graphics.Path
import androidx.compose.ui.graphics.PathFillType
import androidx.compose.ui.graphics.SolidColor
import androidx.compose.ui.graphics.StrokeCap
import androidx.compose.ui.graphics.StrokeJoin
import androidx.compose.ui.graphics.TransformOrigin
import androidx.compose.ui.graphics.drawscope.DrawScope
import androidx.compose.ui.graphics.drawscope.Stroke
import androidx.compose.ui.graphics.drawscope.clipPath
import androidx.compose.ui.graphics.drawscope.clipRect
import androidx.compose.ui.graphics.drawscope.translate
import androidx.compose.ui.graphics.graphicsLayer
import androidx.compose.ui.input.pointer.PointerEventType
import androidx.compose.ui.input.pointer.isSecondaryPressed
import androidx.compose.ui.input.pointer.pointerInput
import androidx.compose.ui.keepScreenOn
import androidx.compose.ui.layout.layout
import androidx.compose.ui.layout.onSizeChanged
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.platform.LocalFocusManager
import androidx.compose.ui.platform.LocalLayoutDirection
import androidx.compose.ui.platform.LocalSoftwareKeyboardController
import androidx.compose.ui.platform.LocalUriHandler
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.CustomAccessibilityAction
import androidx.compose.ui.semantics.LiveRegionMode
import androidx.compose.ui.semantics.clearAndSetSemantics
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.customActions
import androidx.compose.ui.semantics.heading
import androidx.compose.ui.semantics.liveRegion
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.input.ImeAction
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.Dp
import androidx.compose.ui.unit.DpSize
import androidx.compose.ui.unit.LayoutDirection
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.compose.ui.util.lerp
import java.util.Locale
import kotlin.math.max
import kotlin.math.min
import kotlin.math.roundToInt
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.first

private val BAR = 64.dp
private val GAP = 12.dp
private val round = RoundedCornerShape(16.dp)

/** Every video that was added, the one most worth working on first and large, and the way to add more. */
@Composable
fun LibraryScreen(editor: Editor, spots: Spots, modifier: Modifier = Modifier) {
    val adding = adding(editor)
    var over by remember { mutableStateOf(false) }
    BoxWithConstraints(modifier.fillMaxSize().receives(editor) { over = it }) {
        val screen = DpSize(maxWidth, maxHeight)
        // The clips are at the bottom, or beside the videos where that leaves more room for both.
        val beside = screen.width >= 840.dp || screen.width >= 600.dp && screen.height < 480.dp
        val clips = editor.shots.isNotEmpty()
        val edges = WindowInsets.systemBars.union(WindowInsets.displayCutout).asPaddingValues()
        val direction = LocalLayoutDirection.current
        val panel = min(360f, screen.width.value * 0.42f).dp
        Row(Modifier.fillMaxSize()) {
            Box(Modifier.weight(1f).fillMaxHeight()) {
                var bar by remember { mutableIntStateOf(0) }
                val below = if (clips && !beside) with(LocalDensity.current) { bar.toDp() } else edges.calculateBottomPadding()
                val sides = PaddingValues(edges.calculateStartPadding(direction), edges.calculateTopPadding(),
                    if (clips && beside) 0.dp else edges.calculateEndPadding(direction), below)
                Crossfade(editor.videos.isEmpty(), label = "library") { empty ->
                    if (empty) Welcome(editor, adding, sides, short = screen.height < 480.dp)
                    else Videos(editor, spots, adding, sides, DpSize(screen.width - if (clips && beside) panel else 0.dp, screen.height))
                }
                Column(Modifier.align(Alignment.BottomCenter), horizontalAlignment = Alignment.CenterHorizontally) {
                    // Above the clips, and above the keyboard while there is one.
                    Column(Modifier.windowInsetsPadding(WindowInsets.ime.exclude(WindowInsets(bottom = below))).padding(bottom = if (clips && !beside) 0.dp else below),
                        horizontalAlignment = Alignment.CenterHorizontally) {
                        AddingPill(editor, Modifier.padding(bottom = 12.dp))
                        MessagePill(editor, Modifier.padding(bottom = 12.dp))
                    }
                    AnimatedVisibility(clips && !beside, enter = slideInVertically { it } + fadeIn(), exit = slideOutVertically { it } + fadeOut()) {
                        ReelBar(editor, spots, Modifier.fillMaxWidth().onSizeChanged { bar = it.height })
                    }
                }
            }
            AnimatedVisibility(clips && beside, enter = expandHorizontally(expandFrom = Alignment.Start) + fadeIn(),
                exit = shrinkHorizontally(shrinkTowards = Alignment.Start) + fadeOut()) {
                ReelList(editor, spots, Modifier.width(panel).fillMaxHeight()
                    .padding(top = edges.calculateTopPadding() + 8.dp, end = edges.calculateEndPadding(direction) + 12.dp, bottom = max(12.dp, edges.calculateBottomPadding()))
                    .clip(RoundedCornerShape(28.dp)).background(MaterialTheme.colorScheme.surfaceContainerLow))
            }
        }
        AnimatedVisibility(over, enter = fadeIn(), exit = fadeOut()) { DropHere() }
    }
}

// Finding a video

@Composable
private fun Videos(editor: Editor, spots: Spots, adding: Adding, sides: PaddingValues, room: DpSize) {
    val direction = LocalLayoutDirection.current
    val focus = LocalFocusManager.current
    val grid = rememberLazyGridState()
    val words = rememberTextFieldState()
    var searching by rememberSaveable { mutableStateOf(false) }
    val looking = searching && words.text.isNotBlank()
    fun search(on: Boolean) { searching = on; if (!on) words.clearText() }
    BackHandler(searching && editor.screen == Screen.Library) { search(false) }
    DisposableEffect(looking) { grid.requestScrollToItem(0); onDispose {} }     // what was found is at the top, and so is everything afterwards
    LaunchedEffect(grid) { snapshotFlow { grid.isScrollInProgress }.collect { if (it) focus.clearFocus() } }

    val star = remember(editor.videos, editor.gone) {
        editor.featured?.takeIf { it.uri !in editor.gone } ?: editor.videos.sortedByDescending { it.added }.firstOrNull { it.uri !in editor.gone }
    }.takeUnless { looking }
    val list = remember(editor.videos, editor.order, star, looking, words.text) {
        editor.listed(if (looking) words.text.toString() else "").filter { it.uri != star?.uri }
    }

    val margin = if (room.width < 600.dp) 16.dp else 24.dp
    val start = sides.calculateStartPadding(direction) + margin
    val end = sides.calculateEndPadding(direction) + margin
    val inner = room.width - start - end
    // Large letters need wider cards.
    val least = (if (room.width < 600.dp) 150.dp else 216.dp) * max(1f, LocalDensity.current.fontScale * 0.8f)
    val columns = max(1, ((inner + GAP) / (least + GAP)).toInt())
    val card = (inner - GAP * (columns - 1)) / columns
    val rtl = direction == LayoutDirection.Rtl
    val around = WindowInsets(if (rtl) end else start, sides.calculateTopPadding() + BAR + 8.dp, if (rtl) start else end, sides.calculateBottomPadding())
        .union(WindowInsets.ime).add(WindowInsets(bottom = 24.dp)).asPaddingValues()

    fun open(v: Video) { focus.clearFocus(); if (v.uri in editor.gone) editor.finder.seek(v) else editor.watch(v) }

    // Shows whatever was just added, wherever it went.
    val newest = remember(editor.videos) { editor.videos.maxOfOrNull { it.added } ?: 0 }
    var seen by remember { mutableLongStateOf(newest) }
    LaunchedEffect(newest) {
        if (newest > seen) grid.animateScrollToItem(list.indexOfFirst { it.added == newest }.let { if (it < columns) 0 else it + 2 })
        seen = newest
    }

    Box(Modifier.fillMaxSize()) {
        LazyVerticalGrid(GridCells.Fixed(columns), Modifier.fillMaxSize(), grid, around,
            verticalArrangement = Arrangement.spacedBy(8.dp), horizontalArrangement = Arrangement.spacedBy(GAP)) {
            if (star != null) item("star ${star.uri}", { GridItemSpan(maxLineSpan) }, "star") {
                Featured(editor, spots, star, DpSize(inner, room.height), alone = list.isEmpty(), Modifier.animateItem()) { open(star) }
            }
            if (list.isNotEmpty() && (looking || star != null)) item("title", { GridItemSpan(maxLineSpan) }, "title") {
                Heading(editor, looking, Modifier.animateItem())
            }
            items(list, { it.uri }, contentType = { "video" }) { v -> VideoCard(editor, spots, v, card, Modifier.animateItem()) { open(v) } }
            if (looking && list.isEmpty()) item("none", { GridItemSpan(maxLineSpan) }) { Nothing(words.text.toString(), Modifier.animateItem()) }
        }
        TopBar(editor, adding, grid, searching, words, start, end, sides.calculateTopPadding(), wide = room.width >= 600.dp, ::search)
    }
}

private fun max(a: Dp, b: Dp) = if (a > b) a else b

/** The title shrinks as the videos scroll away under it. */
@Composable
private fun BoxScope.TopBar(editor: Editor, adding: Adding, grid: LazyGridState, searching: Boolean, words: TextFieldState,
                            start: Dp, end: Dp, top: Dp, wide: Boolean, search: (Boolean) -> Unit) {
    val back = MaterialTheme.colorScheme.background
    val rtl = LocalLayoutDirection.current == LayoutDirection.Rtl
    val opened by animateFloatAsState(if (searching) 1f else 0f, MaterialTheme.motionScheme.slowEffectsSpec(), label = "search")
    fun scrolled(distance: Float) = if (grid.firstVisibleItemIndex > 0) 1f else (grid.firstVisibleItemScrollOffset / distance).coerceIn(0f, 1f)
    Box(Modifier.align(Alignment.TopCenter).fillMaxWidth().height(top + BAR + 12.dp).drawBehind {
        val solid = back.copy(alpha = scrolled(20.dp.toPx()))
        drawRect(Brush.verticalGradient(0f to solid, 1 - 18.dp.toPx() / size.height to solid, 1f to back.copy(alpha = 0f)))
    }) {
        if (opened < 1f) Row(Modifier.padding(start = start, end = end, top = top).height(BAR).fillMaxWidth().graphicsLayer { alpha = 1 - opened.coerceIn(0f, 1f) },
            Arrangement.spacedBy(4.dp), Alignment.CenterVertically) {
            Text(stringResource(R.string.videos_title), Modifier.weight(1f).semantics { heading() }.graphicsLayer {
                transformOrigin = TransformOrigin(if (rtl) 1f else 0f, 0.5f)
                lerp(1f, 0.68f, scrolled(56.dp.toPx())).let { scaleX = it; scaleY = it }
            }, MaterialTheme.colorScheme.onBackground, autoSize = TextAutoSize.StepBased(20.sp, 34.sp, 1.sp), maxLines = 1, softWrap = false,
                style = MaterialTheme.typography.displaySmall)
            if (editor.videos.size > 4) RoundButton(Icons.Search, stringResource(R.string.videos_search), { search(true) }, front = MaterialTheme.colorScheme.onBackground)
            MenuButton(Icons.More, stringResource(R.string.more), front = MaterialTheme.colorScheme.onBackground) {
                Item(Icons.Lock, stringResource(R.string.privacy), onClick = privacy(editor))
            }
            AddButton(adding, words = wide)
        }
        if (opened > 0f) SearchField(words, searching, { search(false) }, Modifier.align(Alignment.TopEnd).padding(start = start - 4.dp, end = end - 4.dp, top = top + 6.dp).height(52.dp)
            .layout { m, limits ->
                // Grows out of its button towards the other side.
                val w = lerp(limits.minHeight.toFloat(), limits.maxWidth.toFloat(), opened.coerceIn(0f, 1f)).roundToInt()
                val p = m.measure(limits.copy(minWidth = limits.maxWidth, maxWidth = limits.maxWidth))
                layout(w, p.height) { p.placeRelative(0, 0) }
            }.graphicsLayer { alpha = (opened * 2).coerceIn(0f, 1f); clip = true; shape = CircleShape })
    }
}

@Composable
private fun SearchField(words: TextFieldState, searching: Boolean, close: () -> Unit, modifier: Modifier) {
    val focus = remember { FocusRequester() }
    val keyboard = LocalSoftwareKeyboardController.current
    val color = MaterialTheme.colorScheme.onSurface
    LaunchedEffect(searching) { if (searching) focus.requestFocus() }
    Row(modifier.background(MaterialTheme.colorScheme.surfaceContainerHigh).padding(horizontal = 2.dp), verticalAlignment = Alignment.CenterVertically) {
        RoundButton(Icons.Back, stringResource(R.string.videos_search_close), close, front = color, tip = false)
        val hint = stringResource(R.string.videos_search)
        BasicTextField(words, Modifier.weight(1f).padding(horizontal = 4.dp).focusRequester(focus).semantics { contentDescription = hint },
            textStyle = MaterialTheme.typography.bodyLarge.copy(color = color), cursorBrush = SolidColor(MaterialTheme.colorScheme.primary),
            lineLimits = TextFieldLineLimits.SingleLine, keyboardOptions = KeyboardOptions(imeAction = ImeAction.Search),
            onKeyboardAction = { keyboard?.hide() },
            decorator = { field ->
                Box(contentAlignment = Alignment.CenterStart) {
                    if (words.text.isEmpty()) Text(hint, color = MaterialTheme.colorScheme.onSurfaceVariant, style = MaterialTheme.typography.bodyLarge, maxLines = 1, overflow = TextOverflow.Ellipsis)
                    field()
                }
            })
        if (words.text.isNotEmpty()) RoundButton(Icons.Close, stringResource(R.string.videos_search_clear), { words.clearText(); focus.requestFocus() }, front = color, tip = false)
    }
}

@Composable
private fun Heading(editor: Editor, looking: Boolean, modifier: Modifier) = Row(modifier.padding(top = 8.dp).heightIn(min = 48.dp), verticalAlignment = Alignment.CenterVertically) {
    Text(stringResource(if (looking) R.string.videos_found else R.string.videos_more), Modifier.weight(1f).semantics { heading() },
        MaterialTheme.colorScheme.onBackground, style = MaterialTheme.typography.titleLarge)
    if (editor.videos.size > 4) SortButton(editor)
}

@Composable
private fun SortButton(editor: Editor) = Box {
    var open by remember { mutableStateOf(false) }
    val now = named(editor.order)
    val said = stringResource(R.string.videos_sorted, now)
    TextButton({ open = true }, Modifier.offset(x = 12.dp).semantics { contentDescription = said }) {
        Icon(Icons.Sort, null, Modifier.size(20.dp), MaterialTheme.colorScheme.onSurfaceVariant)
        Text(now, Modifier.padding(start = 6.dp).clearAndSetSemantics {}, MaterialTheme.colorScheme.onSurfaceVariant)
    }
    Menu(open, { open = false }) { Options(Order.entries, editor.order, { named(it) }, editor::sort) }
}

@Composable
private fun named(o: Order) = stringResource(when (o) { Order.NEWEST -> R.string.videos_newest; Order.OLDEST -> R.string.videos_oldest; Order.NAME -> R.string.videos_name })

@Composable
private fun Nothing(words: String, modifier: Modifier) = Column(modifier.fillMaxWidth().padding(vertical = 48.dp), Arrangement.spacedBy(16.dp), Alignment.CenterHorizontally) {
    Icon(Icons.Search, null, Modifier.size(44.dp), MaterialTheme.colorScheme.outline)
    Text(stringResource(R.string.videos_none, words), color = MaterialTheme.colorScheme.onSurfaceVariant, style = MaterialTheme.typography.bodyLarge, textAlign = TextAlign.Center)
}

// One video

/** The big one at the top. Its words are on the picture, or next to it where the screen is low and wide. */
@Composable
private fun Featured(editor: Editor, spots: Spots, v: Video, room: DpSize, alone: Boolean, modifier: Modifier, open: () -> Unit) {
    val interaction = remember { MutableInteractionSource() }
    var menu by remember { mutableStateOf(false) }
    val shape = v.shape.coerceIn(0.8f, 1.8f)
    val wish = room.width.value / if (room.width >= 600.dp) 2.1f else if (alone || shape < 1) 0.8f else 1.15f
    val tall = min(wish, max(220f, room.height.value * if (alone) 0.6f else 0.5f)).dp
    val apart = room.width / tall > 2.7f
    val card = modifier.fillMaxWidth().springy(interaction, 0.98f).opens(editor, v, interaction, { menu = true }, open)
    if (apart) Row(card, Arrangement.spacedBy(24.dp), Alignment.CenterVertically) {
        Poster(editor, spots, v, interaction, DpSize(tall * shape, tall), Modifier.size(tall * shape, tall)) { Watched(v, Modifier.align(Alignment.BottomCenter)) }
        Column(Modifier.weight(1f)) { Words(editor, v, MaterialTheme.colorScheme.onBackground, MaterialTheme.colorScheme.onSurfaceVariant) }
        Box { MoreButton(v, { menu = true }, MaterialTheme.colorScheme.onSurfaceVariant); VideoMenu(editor, v, menu) { menu = false } }
    } else Box(card.heightIn(min = tall)) {
        Poster(editor, spots, v, interaction, DpSize(room.width, tall), Modifier.matchParentSize())
        Box(Modifier.align(Alignment.BottomCenter).fillMaxWidth().clip(round)) {
            // As dark as white words need it, however many lines they take.
            Column(Modifier.fillMaxWidth().drawBehind {
                drawRect(Brush.verticalGradient(0f to Color.Transparent, 96.dp.toPx() / size.height to Color.Black.copy(alpha = 0.5f), 1f to Color.Black.copy(alpha = 0.85f)))
            }.padding(start = 20.dp, end = 20.dp, top = 96.dp, bottom = 22.dp).widthIn(max = 640.dp)) { Words(editor, v, Color.White, Color.White.copy(alpha = 0.85f)) }
            Watched(v, Modifier.align(Alignment.BottomCenter))
        }
        Box(Modifier.align(Alignment.TopEnd).padding(6.dp)) {
            MoreButton(v, { menu = true }, Color.White, back = Color.Black.copy(alpha = 0.4f))
            VideoMenu(editor, v, menu) { menu = false }
        }
    }
}

/** Only looks like a button: the whole picture is one. */
@Composable
private fun ColumnScope.Words(editor: Editor, v: Video, strong: Color, soft: Color) {
    val used = editor.used[v.uri] ?: 0
    Text(v.title, color = strong, style = MaterialTheme.typography.headlineMedium, maxLines = 2, overflow = TextOverflow.Ellipsis)
    Text(listOfNotNull(about(v), clock(v.duration), if (used > 0) stringResource(R.string.video_added, used) else null).joinToString("  ·  "),
        Modifier.padding(top = 4.dp, bottom = 16.dp), soft, style = MaterialTheme.typography.bodyMedium.digits)
    Row(Modifier.clip(CircleShape).background(Tint.yellow).heightIn(min = 48.dp).padding(start = 16.dp, end = 22.dp), Arrangement.spacedBy(6.dp), Alignment.CenterVertically) {
        Icon(if (v.short) Icons.Cut else Icons.Play, null, Modifier.size(if (v.short) 20.dp else 24.dp), Tint.ink)
        Text(doing(v), color = Tint.ink, style = MaterialTheme.typography.labelLarge.copy(fontSize = 16.sp).digits, maxLines = 1, overflow = TextOverflow.Ellipsis)
    }
}

/** A video's picture, which the player grows out of. */
@Composable
private fun Poster(editor: Editor, spots: Spots, v: Video, interaction: MutableInteractionSource, size: DpSize, modifier: Modifier, content: @Composable BoxScope.() -> Unit = {}) {
    val near by interaction.collectIsHoveredAsState()
    val zoom by animateFloatAsState(if (near) 1.04f else 1f, MaterialTheme.motionScheme.slowSpatialSpec(), label = "near")
    val gone = v.uri in editor.gone
    Box(modifier.spot(spots, "video:${v.uri}").clip(round).background(MaterialTheme.colorScheme.surfaceContainerHigh).indication(interaction, ripple(color = Color.White))) {
        Picture(poster(editor.frames, v, pixels(v, size)), Modifier.fillMaxSize().graphicsLayer { scaleX = zoom; scaleY = zoom; alpha = if (gone) 0.28f else 1f })
        content()
    }
}

/** How far it was watched last time. */
@Composable
private fun Watched(v: Video, modifier: Modifier) {
    if (v.watched > 0 && v.duration > 0) Box(modifier.fillMaxWidth().height(4.dp).background(Color.White.copy(alpha = 0.35f))) {
        Box(Modifier.fillMaxWidth((v.watched / v.duration).toFloat()).fillMaxHeight().background(Tint.yellow))
    }
}

@Composable
private fun VideoCard(editor: Editor, spots: Spots, v: Video, width: Dp, modifier: Modifier, open: () -> Unit) {
    val interaction = remember { MutableInteractionSource() }
    var menu by remember { mutableStateOf(false) }
    val gone = v.uri in editor.gone
    val used = editor.used[v.uri] ?: 0
    val soft = MaterialTheme.colorScheme.onSurfaceVariant
    Column(modifier.padding(bottom = 12.dp).springy(interaction).opens(editor, v, interaction, { menu = true }, open)) {
        Poster(editor, spots, v, interaction, DpSize(width, width * 9 / 16), Modifier.fillMaxWidth().aspectRatio(16 / 9f)) {
            if (used > 0) Tag(stringResource(R.string.video_added, used), Modifier.align(Alignment.TopStart).padding(8.dp), Tint.clip, Color(0xFF00250D), Icons.Check)
            if (gone) Icon(Icons.Alert, null, Modifier.align(Alignment.Center).size(28.dp), soft)
            else {
                Tag(clock(v.duration), Modifier.align(Alignment.BottomEnd).padding(8.dp))
                Watched(v, Modifier.align(Alignment.BottomCenter))
            }
        }
        Box {
            Row(Modifier.padding(top = 8.dp)) {
                Column(Modifier.weight(1f).padding(start = 2.dp), Arrangement.spacedBy(2.dp)) {
                    Text(v.title, color = if (gone) soft else MaterialTheme.colorScheme.onBackground, style = MaterialTheme.typography.titleSmall, maxLines = 2, overflow = TextOverflow.Ellipsis)
                    Text(if (gone) stringResource(R.string.video_lost) else about(v), color = if (gone) MaterialTheme.colorScheme.error else soft,
                        style = MaterialTheme.typography.bodySmall.digits, maxLines = 1, overflow = TextOverflow.Ellipsis)
                }
                MoreButton(v, { menu = true }, soft, Modifier.offset(x = 14.dp, y = (-10).dp))
            }
            VideoMenu(editor, v, menu) { menu = false }
        }
    }
}

/** A tap opens the video, holding shows what else can be done. Screen readers get all of it in one piece. */
@Composable
private fun Modifier.opens(editor: Editor, v: Video, interaction: MutableInteractionSource, hold: () -> Unit, open: () -> Unit): Modifier {
    val gone = v.uri in editor.gone
    val used = editor.used[v.uri] ?: 0
    val said = listOfNotNull(v.title, if (gone) stringResource(R.string.video_lost) else spoken(v.duration), about(v),
        if (used > 0) stringResource(R.string.video_added, used) else null).joinToString(", ")
    val restart = stringResource(R.string.video_restart)
    val whole = stringResource(R.string.video_whole)
    val forget = stringResource(R.string.video_forget)
    return combinedClickable(interaction, null, onClickLabel = if (gone) stringResource(R.string.find_video) else doing(v),
        onLongClickLabel = stringResource(R.string.more), onLongClick = hold, onClick = open).pointerInput(v.uri) {
        // The other button of a mouse.
        awaitPointerEventScope {
            while (true) {
                val e = awaitPointerEvent()
                if (e.type == PointerEventType.Press && e.buttons.isSecondaryPressed) { e.changes.forEach { it.consume() }; hold() }
            }
        }
    }.semantics {
        contentDescription = said
        customActions = listOfNotNull(
            CustomAccessibilityAction(restart) { editor.watch(v, 0.0); true }.takeIf { !gone && v.watched > 0 },
            CustomAccessibilityAction(whole) { editor.addWhole(v); true }.takeIf { !gone },
            CustomAccessibilityAction(forget) { editor.forget(v); true })
    }
}

/** Screen readers don't need it: they offer the same things to do on the video itself. */
@Composable
private fun MoreButton(v: Video, open: () -> Unit, color: Color, modifier: Modifier = Modifier, back: Color = Color.Transparent) = Box(modifier.clearAndSetSemantics {}) {
    RoundButton(Icons.More, stringResource(R.string.video_more, v.title), open, size = 40.dp, iconSize = 20.dp, back = back, front = color, tip = false)
}

@Composable
private fun VideoMenu(editor: Editor, v: Video, open: Boolean, close: () -> Unit) = Menu(open, close) {
    if (v.uri !in editor.gone) {
        Item(if (v.short) Icons.Cut else Icons.Play, doing(v)) { editor.watch(v) }
        if (v.watched > 0) Item(Icons.Skip, stringResource(R.string.video_restart)) { editor.watch(v, 0.0) }
        Item(Icons.Clips, stringResource(R.string.video_whole)) { editor.addWhole(v) }
    } else Item(Icons.Search, stringResource(R.string.find_video)) { editor.finder.seek(v) }
    Item(Icons.Delete, stringResource(R.string.video_forget)) { editor.forget(v) }
}

// Words about a video

/** What a tap does. */
@Composable
private fun doing(v: Video) = when {
    v.short -> stringResource(R.string.video_trim)
    v.watched > 0 -> stringResource(R.string.video_continue, clock(v.watched))
    else -> stringResource(R.string.video_watch)
}

/** Which part of a longer video it is, or when it was filmed. */
@Composable
private fun about(v: Video): String {
    val context = LocalContext.current
    return v.clipLabel ?: remember(v.uri) {
        // Videos without a name of their own are called by their date already.
        if (v.title.take(4) !in v.name.replace('⧸', '/')) min(v.width, v.height).let { if (it >= 2100) "4K" else "${it}p" }
        else DateUtils.formatDateTime(context, v.recorded ?: v.added, DateUtils.FORMAT_SHOW_DATE or DateUtils.FORMAT_ABBREV_MONTH)
    }
}

/** "2 minutes, 5 seconds", which is easier to follow than "2:05". */
private fun spoken(seconds: Double): String {
    val s = max(1, seconds.roundToInt())
    val parts = listOf(s / 3600 to MeasureUnit.HOUR, s / 60 % 60 to MeasureUnit.MINUTE, s % 60 to MeasureUnit.SECOND).filter { it.first > 0 }
    return MeasureFormat.getInstance(Locale.getDefault(), MeasureFormat.FormatWidth.WIDE).formatMeasures(*parts.map { Measure(it.first, it.second) }.toTypedArray())
}

/** How high a poster has to be to fill its space. Only a few sizes, so turning the phone rarely loads them all again. */
@Composable
private fun pixels(v: Video, space: DpSize): Int {
    val need = with(LocalDensity.current) { max(space.height.toPx(), space.width.toPx() / v.shape) }
    return SIZES.firstOrNull { it >= need * 0.9f } ?: SIZES.last()
}

private val SIZES = listOf(180, 270, 360, 540, 720, 1080)

// Adding videos

private class Adding(val photos: () -> Unit, val files: () -> Unit)

@Composable
private fun adding(editor: Editor): Adding {
    val photos = rememberLauncherForActivityResult(ActivityResultContracts.PickMultipleVisualMedia()) { editor.bring(it) }
    val files = rememberLauncherForActivityResult(ActivityResultContracts.OpenMultipleDocuments()) { editor.bring(it) }
    return remember {
        Adding({ runCatching { photos.launch(PickVisualMediaRequest(ActivityResultContracts.PickVisualMedia.VideoOnly)) } },
            { runCatching { files.launch(arrayOf("video/*")) } })
    }
}

@Composable
private fun AddButton(adding: Adding, words: Boolean, modifier: Modifier = Modifier) = Box(modifier) {
    var open by remember { mutableStateOf(false) }
    val name = stringResource(R.string.videos_add)
    if (words) MainButton(name, { open = true }, icon = Icons.Add) else RoundButton(Icons.Add, name, { open = true }, back = Tint.yellow, front = Tint.ink)
    Menu(open, { open = false }) {
        Item(Icons.Photos, stringResource(R.string.videos_from_photos), onClick = adding.photos)
        Item(Icons.Files, stringResource(R.string.videos_from_files), onClick = adding.files)
    }
}

@Composable
private fun AddingPill(editor: Editor, modifier: Modifier) {
    val busy by remember { derivedStateOf { editor.importing != null } }
    var shown by remember { mutableStateOf(false) }
    // Most videos are there at once, and showing how far they are would only flicker.
    LaunchedEffect(busy) { if (busy) delay(250); shown = busy }
    // Videos that are only lent to the app are copied into it, and Android stops that once the app is out of sight.
    var long by remember { mutableStateOf(false) }
    LaunchedEffect(busy) {
        if (!busy) return@LaunchedEffect     // the line stays while the pill leaves
        long = false
        snapshotFlow { editor.importing?.copying == true }.first { it }
        delay(1500)
        long = true
    }
    val awake = if (busy && long) Modifier.keepScreenOn() else Modifier
    AnimatedVisibility(shown, enter = fadeIn() + scaleIn(initialScale = 0.9f) + expandVertically(expandFrom = Alignment.Top, clip = false),
        exit = fadeOut() + shrinkVertically(shrinkTowards = Alignment.Top, clip = false)) {
        var now by remember { mutableStateOf(editor.importing) }
        editor.importing?.let { now = it }         // it keeps its words while it leaves
        val n = now ?: return@AnimatedVisibility
        val done by animateFloatAsState((n.number - 1 + n.progress) / n.count, label = "adding")
        Surface(modifier.padding(horizontal = 16.dp).then(awake), RoundedCornerShape(26.dp), MaterialTheme.colorScheme.inverseSurface, MaterialTheme.colorScheme.inverseOnSurface, shadowElevation = 6.dp) {
            Row(Modifier.heightIn(min = 52.dp).padding(start = 14.dp, end = 2.dp), Arrangement.spacedBy(12.dp), Alignment.CenterVertically) {
                val color = MaterialTheme.colorScheme.inversePrimary
                val track = LocalContentColor.current.copy(alpha = 0.2f)
                if (n.count > 1 || n.progress > 0) CircularProgressIndicator({ done }, Modifier.size(24.dp), color, 3.dp, track)
                else CircularProgressIndicator(Modifier.size(24.dp), color, 3.dp, track)
                Column(Modifier.weight(1f, fill = false).padding(vertical = 6.dp)) {
                    Text(if (n.count > 1) stringResource(R.string.videos_adding, n.number, n.count) else stringResource(R.string.videos_adding_one),
                        style = MaterialTheme.typography.bodyMedium.digits)
                    // A screen reader only hears what appears in a region that was there before, and it isn't there without a size.
                    Column(Modifier.defaultMinSize(1.dp, 1.dp).semantics { liveRegion = LiveRegionMode.Polite }) {
                        AnimatedVisibility(long, enter = fadeIn(tween(500)) + expandVertically()) {
                            Text(stringResource(R.string.videos_adding_stay), color = LocalContentColor.current.copy(alpha = 0.75f), style = MaterialTheme.typography.bodySmall)
                        }
                    }
                }
                RoundButton(Icons.Close, stringResource(R.string.videos_adding_stop), editor::stopBringing, iconSize = 20.dp)
            }
        }
    }
}

/** Videos dragged here from another app. */
@Composable
private fun Modifier.receives(editor: Editor, over: (Boolean) -> Unit): Modifier {
    val activity = LocalActivity.current
    val target = remember(editor, activity) {
        object : DragAndDropTarget {
            override fun onEntered(event: DragAndDropEvent) = over(true)
            override fun onExited(event: DragAndDropEvent) = over(false)
            override fun onEnded(event: DragAndDropEvent) = over(false)
            override fun onDrop(event: DragAndDropEvent): Boolean {
                over(false)
                val drag = event.toAndroidDragEvent()
                activity?.requestDragAndDropPermissions(drag)
                val uris = drag.clipData?.let { c -> (0 until c.itemCount).mapNotNull<Int, Uri> { c.getItemAt(it).uri } }.orEmpty()
                editor.bring(uris)
                return uris.isNotEmpty()
            }
        }
    }
    return dragAndDropTarget({ e -> editor.screen == Screen.Library && e.mimeTypes().any { it.startsWith("video/") } }, target)
}

@Composable
private fun DropHere() = Box(Modifier.fillMaxSize().background(Color.Black.copy(alpha = 0.45f)).padding(20.dp).border(3.dp, Tint.yellow, RoundedCornerShape(28.dp)), Alignment.Center) {
    Row(Modifier.clip(CircleShape).background(Tint.yellow).padding(horizontal = 26.dp, vertical = 16.dp), Arrangement.spacedBy(10.dp), Alignment.CenterVertically) {
        Icon(Icons.Add, null, tint = Tint.ink)
        Text(stringResource(R.string.videos_drop), color = Tint.ink, style = MaterialTheme.typography.titleMedium)
    }
}

// Nothing here yet

@Composable
private fun Welcome(editor: Editor, adding: Adding, sides: PaddingValues, short: Boolean) {
    val words = @Composable { align: TextAlign ->
        Text(stringResource(R.string.welcome_title), Modifier.semantics { heading() }, MaterialTheme.colorScheme.onBackground, style = MaterialTheme.typography.displaySmall, textAlign = align)
        Text(stringResource(R.string.welcome_text), Modifier.padding(top = 12.dp, bottom = 28.dp).widthIn(max = 360.dp), MaterialTheme.colorScheme.onSurfaceVariant,
            style = MaterialTheme.typography.bodyLarge, textAlign = align)
        AddButton(adding, words = true)
        TextButton(privacy(editor), Modifier.padding(top = 12.dp).heightIn(min = 48.dp)) { Text(stringResource(R.string.privacy), color = MaterialTheme.colorScheme.onSurfaceVariant) }
    }
    Box(Modifier.fillMaxSize().padding(sides), Alignment.Center) {
        if (short) Row(Modifier.verticalScroll(rememberScrollState()).padding(horizontal = 28.dp, vertical = 16.dp), Arrangement.spacedBy(36.dp), Alignment.CenterVertically) {
            Film(Modifier.weight(1f, fill = false).widthIn(max = 420.dp))
            Column(Modifier.weight(1f, fill = false)) { words(TextAlign.Start) }
        } else Column(Modifier.verticalScroll(rememberScrollState()).padding(vertical = 16.dp), horizontalAlignment = Alignment.CenterHorizontally) {
            Film(Modifier.widthIn(max = 520.dp))
            Spacer(Modifier.height(36.dp))
            Column(Modifier.padding(horizontal = 28.dp), horizontalAlignment = Alignment.CenterHorizontally) { words(TextAlign.Center) }
        }
    }
}

/** Opens the policy in the browser, so the app itself needs no internet. */
@Composable
private fun privacy(editor: Editor): () -> Unit {
    val browser = LocalUriHandler.current
    val page = stringResource(R.string.privacy_page)
    val none = stringResource(R.string.no_browser, page)
    return { runCatching { browser.openUri(page) }.onFailure { editor.problem(none) } }
}

/** What the app is for: the best moment is picked out of a long film, and kept. */
@Composable
private fun Film(modifier: Modifier) {
    val slid = remember { Animatable(0f) }
    val kept = remember { Animatable(0f) }
    val motion = MaterialTheme.motionScheme
    LaunchedEffect(Unit) {
        delay(400)
        slid.animateTo(1f, motion.slowSpatialSpec())
        kept.animateTo(1f, motion.fastSpatialSpec())
    }
    Canvas(modifier.fillMaxWidth().aspectRatio(2.3f).graphicsLayer(compositingStrategy = CompositingStrategy.Offscreen)) {
        val t = slid.value
        val gap = size.width * 0.012f
        val w = size.width * 0.15f
        val tall = w * 1.7f
        val top = (size.height - tall) / 2
        val first = (size.width - 7 * w - 6 * gap) / 2
        fun left(i: Float) = first + i * (w + gap)
        val from = left(lerp(0.7f, 2f, t))
        val to = left(lerp(3.2f, 5f, t)) - gap
        val chosen = Rect(from, top, to, top + tall)
        fun frames() { for (i in 0 until 7) translate(left(i.toFloat()), top) { frame(i / 6f, Size(w, tall)) } }
        frames()
        // The rest is there, but what was chosen stands out.
        drawRect(Brush.horizontalGradient(0f to Color.Transparent, 0.3f to Color.Black.copy(alpha = 0.4f), 0.7f to Color.Black.copy(alpha = 0.4f), 1f to Color.Transparent), blendMode = BlendMode.DstIn)
        clipRect(chosen.left, chosen.top, chosen.right, chosen.bottom) { frames() }

        val grip = w * 0.28f
        val line = w * 0.07f
        drawPath(Path().apply {
            addRoundRect(RoundRect(from - grip, top - line, to + grip, top + tall + line, CornerRadius(grip * 0.75f)))
            addRoundRect(RoundRect(chosen, CornerRadius(line)))
            fillType = PathFillType.EvenOdd
        }, Tint.yellow)
        for (x in listOf(from - grip / 2, to + grip / 2))
            drawLine(Tint.ink, Offset(x, size.height / 2 - tall * 0.12f), Offset(x, size.height / 2 + tall * 0.12f), grip * 0.16f, StrokeCap.Round)

        // Kept: the same green tick as on videos with clips.
        val r = w * 0.3f * kept.value
        if (r > 0) {
            val c = Offset(to + grip * 0.35f, top)
            drawCircle(Tint.clip, r, c)
            drawPath(Path().apply { moveTo(c.x - r * 0.42f, c.y + r * 0.02f); lineTo(c.x - r * 0.1f, c.y + r * 0.34f); lineTo(c.x + r * 0.46f, c.y - r * 0.32f) },
                Color(0xFF00250D), style = Stroke(r * 0.2f, cap = StrokeCap.Round, join = StrokeJoin.Round))
        }
    }
}

/** One frame of the film: a ball on its way over the field. */
private fun DrawScope.frame(t: Float, size: Size) {
    val shape = Path().apply { addRoundRect(RoundRect(Rect(Offset.Zero, size), CornerRadius(size.width * 0.14f))) }
    clipPath(shape) {
        drawRect(Brush.verticalGradient(0f to Color(0xFF3F7FD6), 0.7f to Color(0xFFBFE0F5), startY = 0f, endY = size.height), size = size)
        drawCircle(Color(0xFF4C9A5B), size.width * 0.9f, Offset(size.width * (1.1f - t * 0.5f), size.height * 1.12f))
        drawRect(Color(0xFF5FB36A), Offset(0f, size.height * 0.76f), Size(size.width, size.height * 0.24f))
        val ball = Offset(size.width * lerp(0.18f, 0.82f, t), size.height * (0.7f - 2f * t * (1 - t)))
        drawCircle(Color.White, size.width * 0.11f, ball)
    }
}
