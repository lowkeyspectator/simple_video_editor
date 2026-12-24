package local.simplevideoeditor

import androidx.activity.compose.LocalActivity
import androidx.activity.compose.PredictiveBackHandler
import androidx.compose.animation.core.Animatable
import androidx.compose.animation.core.FiniteAnimationSpec
import androidx.compose.foundation.background
import androidx.compose.foundation.focusGroup
import androidx.compose.foundation.isSystemInDarkTheme
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.Icon
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.SideEffect
import androidx.compose.runtime.Stable
import androidx.compose.runtime.derivedStateOf
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.setValue
import androidx.compose.runtime.withFrameNanos
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.drawBehind
import androidx.compose.ui.draw.drawWithContent
import androidx.compose.ui.focus.focusProperties
import androidx.compose.ui.geometry.CornerRadius
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.geometry.Rect
import androidx.compose.ui.geometry.RoundRect
import androidx.compose.ui.geometry.Size
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.GraphicsLayerScope
import androidx.compose.ui.graphics.ImageBitmap
import androidx.compose.ui.graphics.Outline
import androidx.compose.ui.graphics.Path
import androidx.compose.ui.graphics.Shape
import androidx.compose.ui.graphics.TransformOrigin
import androidx.compose.ui.graphics.drawscope.DrawScope
import androidx.compose.ui.graphics.drawscope.clipPath
import androidx.compose.ui.graphics.graphicsLayer
import androidx.compose.ui.input.pointer.PointerEventPass
import androidx.compose.ui.input.pointer.pointerInput
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.clearAndSetSemantics
import androidx.compose.ui.unit.Density
import androidx.compose.ui.unit.IntOffset
import androidx.compose.ui.unit.IntSize
import androidx.compose.ui.unit.LayoutDirection
import androidx.compose.ui.unit.dp
import androidx.compose.ui.util.lerp
import androidx.core.net.toUri
import androidx.core.view.WindowCompat
import kotlin.math.max
import kotlin.math.roundToInt
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.coroutineScope
import kotlinx.coroutines.launch
import kotlinx.coroutines.withTimeoutOrNull

/** The library, the player that grows out of it, and whatever has to be said on top of both. */
@Composable
fun App(editor: Editor) = HighlightsTheme {
    // Both screens can show the same clips, so each remembers its own places.
    val shelf = remember { Spots() }
    val spots = remember { Spots() }
    val stage = remember { Stage(editor, shelf, spots) }
    val scope = rememberCoroutineScope()
    val covered = editor.screen != Screen.Library
    val motion = MaterialTheme.motionScheme.slowSpatialSpec<Float>()

    LaunchedEffect(covered) { stage.follow(covered, motion) }
    val playing = covered && editor.deck.playing
    LaunchedEffect(playing) { if (playing) while (true) withFrameNanos { editor.deck.tick() } }
    PredictiveBackHandler(covered) { touches ->
        val leaving = editor.leaving
        if (leaving) stage.aim()
        try {
            touches.collect { if (leaving) stage.open.snapTo(1 - 0.3f * it.progress) }
        } catch (e: CancellationException) {
            if (leaving) scope.launch { stage.open.animateTo(1f, motion) }
            throw e
        }
        if (leaving) scope.launch { stage.close(motion) } else editor.back()
    }

    val dark = isSystemInDarkTheme()
    val filled by remember { derivedStateOf { stage.open.value > 0.6f } }
    val light = !dark && !filled
    val window = LocalActivity.current?.window
    if (window != null) SideEffect {
        // The clock and battery are always white over the player.
        WindowCompat.getInsetsController(window, window.decorView).run {
            isAppearanceLightStatusBars = light
            isAppearanceLightNavigationBars = light
        }
    }

    Box(Modifier.fillMaxSize().background(MaterialTheme.colorScheme.background)) {
        Box(Modifier.fillMaxSize().behind(covered).drawWithContent {
            if (stage.open.value >= 1 && covered) return@drawWithContent       // nothing of it can be seen
            drawContent()
            drawRect(Color.Black, alpha = 0.5f * stage.open.value.coerceIn(0f, 1f))
        }.graphicsLayer { (1 - 0.05f * stage.open.value).let { scaleX = it; scaleY = it } }) {
            LibraryScreen(editor, shelf, Modifier.spot(shelf, "library"))
        }
        if (covered) CinemaTheme {
            Box(Modifier.fillMaxSize().graphicsLayer { with(stage) { place() } }.background(Color.Black)) {
                PlayerScreen(editor, spots, { ((stage.open.value - 0.45f) / 0.55f).coerceIn(0f, 1f) }, Modifier.spot(spots, "player"))
                Box(Modifier.fillMaxSize().drawBehind { with(stage) { poster() } })
                Flight(editor, spots)
            }
        }
    }
    ExportSheet(editor, light)
    editor.trouble?.let { text ->
        val missing = editor.missing
        val close = @Composable { TextButton({ editor.problem(null) }) { Text(stringResource(if (missing == null) R.string.ok else R.string.close)) } }
        val find = @Composable { TextButton({ editor.problem(null); editor.finder.seek(missing!!) }) { Text(stringResource(R.string.find_video)) } }
        AlertDialog({ editor.problem(null) }, if (missing == null) close else find, dismissButton = if (missing == null) null else close,
            icon = { Icon(Icons.Alert, null) }, text = { Text(text, style = MaterialTheme.typography.bodyLarge) })
    }
    FindVideo(editor)
}

/** A picture of a new clip flies from the video to its place among the others, to show where it went. */
@Composable
private fun Flight(editor: Editor, spots: Spots) {
    val id = editor.added ?: return
    val way = remember(id) { Animatable(0f) }
    var image by remember(id) { mutableStateOf<ImageBitmap?>(null) }
    val spec = MaterialTheme.motionScheme.slowSpatialSpec<Float>()
    LaunchedEffect(id) {
        image = withTimeoutOrNull(300) { spots.picture(240) } ?: return@LaunchedEffect
        way.animateTo(1f, spec)
        image = null
    }
    Box(Modifier.fillMaxSize().drawBehind {
        val picture = image ?: return@drawBehind
        val from = spots.rect("picture", "player") ?: return@drawBehind
        val to = spots.rect("clip:$id", "player") ?: return@drawBehind
        val t = way.value
        // Down first and then across, like something that was let go of.
        val middle = Offset(lerp(from.center.x, to.center.x, t), lerp(from.center.y, to.center.y, t * t * (3 - 2 * t)))
        val height = lerp(from.height, to.height, t)
        val width = lerp(from.width, to.width, t)
        val corner = 12.dp.toPx() * t
        val shown = ((1 - t) * 5).coerceIn(0f, 1f) * (0.4f + 0.6f * (1 - t))
        val place = RoundRect(Rect(middle - Offset(width / 2, height / 2), Size(width, height)), CornerRadius(corner))
        clipPath(Path().apply { addRoundRect(place) }) {
            // Fills its frame, whatever the shapes of the video and the thumbnail are.
            val scale = max(width / picture.width, height / picture.height)
            val w = picture.width * scale
            val h = picture.height * scale
            drawImage(picture, dstOffset = IntOffset((middle.x - w / 2).roundToInt(), (middle.y - h / 2).roundToInt()), dstSize = IntSize(w.roundToInt(), h.roundToInt()), alpha = shown)
        }
    })
}

/** While something covers it, a screen can't be touched, and neither keys nor screen readers find their way into it. */
private fun Modifier.behind(covered: Boolean) = this
    .then(if (covered) Modifier.clearAndSetSemantics {} else Modifier)
    .focusProperties { onEnter = { if (covered) cancelFocusChange() } }.focusGroup()
    .pointerInput(covered) {
        if (covered) awaitPointerEventScope { while (true) awaitPointerEvent(PointerEventPass.Initial).changes.forEach { it.consume() } }
    }

/** The player grows out of the picture that was tapped, and shrinks back into it. */
@Stable
private class Stage(private val editor: Editor, private val shelf: Spots, private val spots: Spots) {
    /** 0 is closed, 1 is open. */
    val open = Animatable(if (editor.screen == Screen.Library) 0f else 1f)
    private var target: Rect? = null
    /** The poster it grows out of and turns back into. */
    private var picture by mutableStateOf<ImageBitmap?>(null)

    private val key get() = when (val s = editor.screen) {
        is Screen.Watch -> "video:${s.uri}"
        is Screen.Trim -> "clip:${s.id}"
        Screen.Reel -> "reel"
        Screen.Library -> ""
    }

    suspend fun follow(covered: Boolean, spec: FiniteAnimationSpec<Float>) = coroutineScope {
        if (!covered) { picture = null; open.snapTo(0f); return@coroutineScope }
        if (open.value > 0) { open.animateTo(1f, spec); return@coroutineScope }
        aim()
        val showing = launch { if (target != null) picture = poster(editor.screen) }
        // The first frames have the most to do. Moving starts once that is over.
        repeat(2) { withFrameNanos {} }
        open.animateTo(1f, spec)
        showing.cancel()
        picture = null
    }

    suspend fun close(spec: FiniteAnimationSpec<Float>) = coroutineScope {
        editor.deck.pause()
        aim()
        // It is needed only towards the end, so nothing waits for it.
        val showing = launch { if (target != null) picture = poster(editor.screen) }
        open.animateTo(0f, spec)
        showing.cancel()
        editor.back()
    }

    private suspend fun poster(s: Screen) = when (s) {
        is Screen.Watch -> editor.watching?.let { editor.frames.poster(it.uri.toUri(), it.size, it.duration, 300) }
        is Screen.Trim -> editor.deck.uri?.let { uri -> editor.selection?.let { editor.frames.at(uri, it.start, 120, exact = true) } }
        else -> null
    }

    /** Finds out where in the library the video belongs. */
    fun aim() { target = shelf.rect(key, "library") }

    fun GraphicsLayerScope.place() {
        val t = open.value
        if (t == 1f) return
        val from = target
        if (from == null || !from.overlaps(Rect(Offset.Zero, size))) {
            translationY = (1 - t) * size.height
            shape = Window(Rect(Offset.Zero, size), 28.dp.toPx())
            clip = true
            return
        }
        val picture = spots.rect("picture", "player") ?: Rect(Offset.Zero, size)
        val scale = lerp(max(from.width / picture.width, from.height / picture.height), 1f, t)
        transformOrigin = TransformOrigin(0f, 0f)
        scaleX = scale
        scaleY = scale
        translationX = lerp(from.center.x, picture.center.x, t) - picture.center.x * scale
        translationY = lerp(from.center.y, picture.center.y, t) - picture.center.y * scale
        fun x(v: Float) = (v - translationX) / scale
        fun y(v: Float) = (v - translationY) / scale
        shape = Window(Rect(x(lerp(from.left, 0f, t)), y(lerp(from.top, 0f, t)), x(lerp(from.right, size.width, t)), y(lerp(from.bottom, size.height, t))),
            lerp(16.dp.toPx(), 28.dp.toPx(), t) / scale)
        clip = true
    }

    /** The poster fades into the video while it grows, and back while it shrinks, so nothing jumps or starts out black. */
    fun DrawScope.poster() {
        val image = picture ?: return
        val place = spots.rect("picture", "player") ?: return
        val shown = if (editor.deck.visible) (1.2f - open.value * 2).coerceIn(0f, 1f) else ((1 - open.value) * 8).coerceIn(0f, 1f)
        if (shown > 0) drawImage(image, dstOffset = IntOffset(place.left.roundToInt(), place.top.roundToInt()),
            dstSize = IntSize(place.width.roundToInt(), place.height.roundToInt()), alpha = shown)
    }

    private class Window(private val rect: Rect, private val radius: Float) : Shape {
        override fun createOutline(size: Size, layoutDirection: LayoutDirection, density: Density) = Outline.Rounded(RoundRect(rect, CornerRadius(radius)))
    }
}
