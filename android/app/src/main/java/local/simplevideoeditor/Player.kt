package local.simplevideoeditor

import android.app.Activity
import android.content.Context
import android.content.pm.ActivityInfo
import android.os.Build
import android.provider.Settings
import android.view.OrientationEventListener
import android.view.SurfaceView
import android.view.TextureView
import android.view.View
import android.view.accessibility.AccessibilityManager
import androidx.activity.compose.BackHandler
import androidx.activity.compose.LocalActivity
import androidx.compose.animation.AnimatedContent
import androidx.compose.animation.AnimatedVisibility
import androidx.compose.animation.core.Animatable
import androidx.compose.animation.core.AnimationSpec
import androidx.compose.animation.core.LinearOutSlowInEasing
import androidx.compose.animation.core.animate
import androidx.compose.animation.core.animateFloatAsState
import androidx.compose.animation.core.tween
import androidx.compose.animation.expandHorizontally
import androidx.compose.animation.fadeIn
import androidx.compose.animation.fadeOut
import androidx.compose.animation.scaleIn
import androidx.compose.animation.scaleOut
import androidx.compose.animation.shrinkHorizontally
import androidx.compose.animation.slideInVertically
import androidx.compose.animation.togetherWith
import androidx.compose.foundation.Canvas
import androidx.compose.foundation.Image
import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.gestures.awaitEachGesture
import androidx.compose.foundation.gestures.awaitFirstDown
import androidx.compose.foundation.interaction.MutableInteractionSource
import androidx.compose.foundation.interaction.collectIsPressedAsState
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.BoxScope
import androidx.compose.foundation.layout.BoxWithConstraints
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.ExperimentalLayoutApi
import androidx.compose.foundation.layout.MutableWindowInsets
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.RowScope
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.WindowInsets
import androidx.compose.foundation.layout.WindowInsetsSides
import androidx.compose.foundation.layout.displayCutout
import androidx.compose.foundation.layout.fillMaxHeight
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.only
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.systemBarsIgnoringVisibility
import androidx.compose.foundation.layout.union
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.layout.widthIn
import androidx.compose.foundation.layout.windowInsetsPadding
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.text.BasicText
import androidx.compose.foundation.text.TextAutoSize
import androidx.compose.material3.Button
import androidx.compose.material3.ButtonDefaults
import androidx.compose.material3.ButtonShapes
import androidx.compose.material3.CircularWavyProgressIndicator
import androidx.compose.material3.ExperimentalMaterial3ExpressiveApi
import androidx.compose.material3.FilledIconButton
import androidx.compose.material3.HorizontalDivider
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButtonDefaults
import androidx.compose.material3.LoadingIndicator
import androidx.compose.material3.LocalContentColor
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.material3.minimumInteractiveComponentSize
import androidx.compose.material3.ripple
import androidx.compose.runtime.Composable
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.Stable
import androidx.compose.runtime.derivedStateOf
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableFloatStateOf
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.rememberUpdatedState
import androidx.compose.runtime.setValue
import androidx.compose.runtime.snapshotFlow
import androidx.compose.runtime.snapshots.Snapshot
import androidx.compose.runtime.withFrameNanos
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.draw.clipToBounds
import androidx.compose.ui.draw.drawBehind
import androidx.compose.ui.draw.drawWithContent
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.geometry.Rect
import androidx.compose.ui.geometry.Size
import androidx.compose.ui.geometry.lerp
import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.GraphicsLayerScope
import androidx.compose.ui.graphics.ImageBitmap
import androidx.compose.ui.graphics.Path
import androidx.compose.ui.graphics.Shape
import androidx.compose.ui.graphics.StrokeJoin
import androidx.compose.ui.graphics.TransformOrigin
import androidx.compose.ui.graphics.drawscope.Stroke
import androidx.compose.ui.graphics.drawscope.clipPath
import androidx.compose.ui.graphics.graphicsLayer
import androidx.compose.ui.graphics.vector.ImageVector
import androidx.compose.ui.hapticfeedback.HapticFeedback
import androidx.compose.ui.hapticfeedback.HapticFeedbackType
import androidx.compose.ui.input.InputMode
import androidx.compose.ui.input.key.Key
import androidx.compose.ui.input.key.KeyEventType
import androidx.compose.ui.input.key.key
import androidx.compose.ui.input.key.onPreviewKeyEvent
import androidx.compose.ui.input.key.type
import androidx.compose.ui.input.pointer.AwaitPointerEventScope
import androidx.compose.ui.input.pointer.PointerEventPass
import androidx.compose.ui.input.pointer.PointerEventType
import androidx.compose.ui.input.pointer.PointerInputChange
import androidx.compose.ui.input.pointer.PointerInputScope
import androidx.compose.ui.input.pointer.PointerType
import androidx.compose.ui.input.pointer.changedToUp
import androidx.compose.ui.input.pointer.pointerInput
import androidx.compose.ui.input.pointer.positionChanged
import androidx.compose.ui.input.pointer.util.VelocityTracker
import androidx.compose.ui.input.pointer.util.addPointerInputChange
import androidx.compose.ui.keepScreenOn
import androidx.compose.ui.layout.ContentScale
import androidx.compose.ui.layout.Layout
import androidx.compose.ui.layout.layout
import androidx.compose.ui.platform.LocalConfiguration
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.LocalHapticFeedback
import androidx.compose.ui.platform.LocalInputModeManager
import androidx.compose.ui.platform.LocalLayoutDirection
import androidx.compose.ui.res.pluralStringResource
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.CustomAccessibilityAction
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.semantics.clearAndSetSemantics
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.customActions
import androidx.compose.ui.semantics.onClick
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.Constraints
import androidx.compose.ui.unit.Dp
import androidx.compose.ui.unit.IntRect
import androidx.compose.ui.unit.IntSize
import androidx.compose.ui.unit.LayoutDirection
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.em
import androidx.compose.ui.unit.round
import androidx.compose.ui.unit.sp
import androidx.compose.ui.unit.toOffset
import androidx.compose.ui.unit.toRect
import androidx.compose.ui.util.lerp
import androidx.compose.ui.viewinterop.AndroidView
import androidx.core.net.toUri
import androidx.core.view.ViewCompat
import androidx.core.view.WindowCompat
import androidx.core.view.WindowInsetsCompat
import androidx.core.view.WindowInsetsControllerCompat
import java.util.Locale
import kotlin.math.abs
import kotlin.math.floor
import kotlin.math.max
import kotlin.math.min
import kotlin.math.roundToInt
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Job
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.collectLatest
import kotlinx.coroutines.launch

/** What the person is doing. It decides what the buttons are. */
private enum class Mode { WATCH, CHOOSE, TRIM, REEL }

private val Editor.mode get() = when {
    screen == Screen.Reel -> Mode.REEL
    screen is Screen.Trim -> Mode.TRIM
    selection != null -> Mode.CHOOSE
    else -> Mode.WATCH
}

/** Where things are: [low] on a phone on its side, [over] with the buttons on top of the picture, [beside] with the clips
 *  in a panel of their own, [wide] with all buttons in one row. */
private data class Form(val low: Boolean, val over: Boolean, val beside: Boolean, val wide: Boolean)

private class Skipped(val side: Int, val seconds: Int, val at: Offset)
private class Flash(val playing: Boolean)

/** How the player looks at the moment, apart from what it plays. */
@Stable
private class Look {
    /** The picture has the whole screen because the person asked for it. */
    var full by mutableStateOf(false)
    /** Which way the screen was turned for the person: sideways, upright, or however they hold it. */
    var turned by mutableStateOf<Boolean?>(null)
    /** The buttons on top of the picture are out of the way. */
    var hidden by mutableStateOf(false)
    /** A finger on the picture moves the video. */
    var stepping by mutableStateOf(false)
    /** A finger on the timeline does. */
    var scrubbing by mutableStateOf(false)
    /** The picture is held down, to play faster. */
    var fast by mutableStateOf(false)
    var pressed by mutableStateOf(false)
    var touches by mutableIntStateOf(0)
    var menus by mutableIntStateOf(0)
    var skipped by mutableStateOf<Skipped?>(null)
    var flash by mutableStateOf<Flash?>(null)
    /** Where a finger finds the picture. */
    var area = IntRect.Zero

    val away get() = full || turned == true
    fun wake() { hidden = false; touches++ }
}

/** Where people watch a video, choose clips from it, trim them and play them all. */
@Composable
fun PlayerScreen(editor: Editor, spots: Spots, chrome: () -> Float, modifier: Modifier = Modifier) = BoxWithConstraints(modifier.fillMaxSize()) {
    val deck = editor.deck
    val look = remember { Look() }
    val scope = rememberCoroutineScope()
    val haptics = LocalHapticFeedback.current
    val glide = remember { Glide(scope) }
    glide.spec = MaterialTheme.motionScheme.defaultSpatialSpec()
    val mode by remember(editor) { derivedStateOf { editor.mode } }
    val marking = mode == Mode.CHOOSE || mode == Mode.TRIM
    val low = maxHeight < 480.dp
    val over = low || look.full
    val beside = !over && maxWidth >= 840.dp
    val form = Form(low, over, beside, (if (beside) maxWidth - SIDE else maxWidth) >= 600.dp)
    // Nothing is ever on top of the picture while choosing exact frames.
    val covering = over && !marking

    // The buttons change places while they can't be seen.
    val window = IntSize(constraints.maxWidth, constraints.maxHeight)
    val worn = remember(window) { mutableStateOf(form) }
    val dress = remember(window) { Animatable(1f) }
    LaunchedEffect(worn, form) {
        if (worn.value != form) { dress.animateTo(0f, tween(90)); worn.value = form }
        dress.animateTo(1f, tween(240))
    }
    val dressed = worn.value
    val shown = animateFloatAsState(if (covering && (look.hidden || look.stepping || look.fast)) 0f else 1f, tween(230), label = "buttons")
    val open by rememberUpdatedState(chrome)
    val stays = remember(dress) { { open() * dress.value * glide.calm } }
    val fades = remember(dress) { { stays() * shown.value } }

    val back = goBack()
    val covers by rememberUpdatedState(covering)
    BackHandler(look.away && editor.leaving) { look.restore(low) }
    FullScreen(look, over)
    Resting(editor, look, covering)

    val edges = edges(dressed.over)
    val hands = Modifier.pointerInput(editor) {
        hands(editor, look, glide, haptics,
            tap = {
                if (!covers) { deck.toggle(); look.flash = Flash(deck.playing) }
                else if (look.hidden) look.wake() else look.hidden = true
            },
            leave = {
                val closing = editor.leaving && !look.away
                back()
                closing
            })
    }.pointerInput(Unit) {
        // A mouse that moves brings the buttons back.
        awaitPointerEventScope {
            while (true) {
                val e = awaitPointerEvent(PointerEventPass.Initial)
                if (covers && e.type == PointerEventType.Move && e.changes.all { it.type == PointerType.Mouse && !it.pressed && it.positionChanged() }) look.wake()
            }
        }
    }
    val awake = if (deck.playing) Modifier.keepScreenOn() else Modifier
    // These are always about the video, also when another key has moved to a button.
    val keys = Modifier.onPreviewKeyEvent { e ->
        look.wake()
        val ours = e.key == Key.Spacebar || e.key == Key.DirectionLeft || e.key == Key.DirectionRight
        if (ours && e.type == KeyEventType.KeyDown) press(editor, e.nativeKeyEvent)
        ours
    }

    Layout(
        listOf(
            { Picture(editor, spots, mode) },
            { Leaving(deck, if (beside) 16.dp else 0.dp) },
            { Answers(editor, look, covering) },
            { TopBar(editor, look, mode, dressed, covering, edges, Modifier.fades(fades)) },
            { Controls(editor, spots, look, mode, dressed, covering, edges, stays, fades) },
            { Panel(editor, spots, beside, edges, open) },
            { Notes(editor, mode, Modifier.fades(stays)) },
        ), Modifier.fillMaxSize().then(awake).then(keys).then(hands)
    ) { slots, limits ->
        val (video, before, answers, top, controls) = slots.map { it.single() }
        val panel = slots[5].single()
        val w = limits.maxWidth
        val h = limits.maxHeight
        val side = panel.measure(Constraints(minHeight = h, maxHeight = h))
        val room = if (beside) w - side.width else w
        val left = if (beside && layoutDirection == LayoutDirection.Rtl) side.width else 0
        val bar = top.measure(Constraints(minWidth = room, maxWidth = room))
        val desk = controls.measure(Constraints(minWidth = room, maxWidth = room))
        val gap = 8.dp.roundToPx()
        val margin = if (beside) 16.dp.roundToPx() else 0
        val area = when {
            covering -> IntRect(0, 0, w, h)
            low -> IntRect(0, edges.getTop(this) + gap, w, h - desk.height)
            else -> IntRect(left, bar.height, left + room, h - desk.height - if (beside) 12.dp.roundToPx() else gap)
        }
        look.area = area
        // Under a clip that still covers it, a picture of another shape is in its place at once.
        glide.go(fit(deck.shape, area, margin), if (beside) 16.dp.toPx() else 0f, window, Snapshot.withoutReadObservation { max(deck.leaving.opacity, deck.dark) > 0.5f })
        val place = glide.goal
        val picture = video.measure(Constraints.fixed(place.width, place.height))
        val old = before.measure(Constraints.fixed(max(1, area.width), max(1, area.height)))
        val signs = answers.measure(Constraints.fixed(max(1, area.width), max(1, area.height)))
        val note = slots[6].single().measure(Constraints(maxWidth = min(room - 2 * gap, 560.dp.roundToPx())))
        layout(w, h) {
            picture.placeWithLayer(place.left, place.top) { with(glide) { move() } }
            old.placeWithLayer(area.left, area.top) { with(glide) { follow(area) } }
            signs.place(area.left, area.top)
            bar.place(left, 0)
            desk.place(left, h - desk.height)
            side.place(if (layoutDirection == LayoutDirection.Rtl) 0 else w - side.width, 0)
            // With the buttons out of the way, only the yellow one is left to stay clear of.
            val clear = if (covering) lerp(88.dp.roundToPx(), desk.height, shown.value) else desk.height
            note.place(left + (room - note.width) / 2, h - clear - gap - note.height)
        }
    }
}

private val SIDE = 360.dp

private fun fit(shape: Float, area: IntRect, margin: Int): IntRect {
    val w = max(1f, min((area.width - 2 * margin).toFloat(), area.height * shape))
    val h = max(1f, w / shape)
    val x = area.left + ((area.width - w) / 2).roundToInt()
    val y = area.top + ((area.height - h) / 2).roundToInt()
    return IntRect(x, y, x + w.roundToInt(), y + h.roundToInt())
}

/** What the phone itself draws at the edges. In full screen that is only the camera. */
@Composable
private fun edges(over: Boolean) = if (over) WindowInsets.displayCutout else bars().union(WindowInsets.displayCutout)

/** The phone's own bars, as large as they are when they can be seen. */
@OptIn(ExperimentalLayoutApi::class)
@Composable
private fun bars(): WindowInsets {
    val page = LocalActivity.current?.findViewById<View>(android.R.id.content)
    if (Build.VERSION.SDK_INT >= 30 || page == null) return WindowInsets.systemBarsIgnoringVisibility
    // Compose moves them itself before Android 11. It does so twice at once when the phone is turned, and then often ends up with none at all.
    val bars = remember(page) { MutableWindowInsets() }
    DisposableEffect(page) {
        fun take(all: WindowInsetsCompat) {
            bars.insets = all.getInsetsIgnoringVisibility(WindowInsetsCompat.Type.systemBars()).run { WindowInsets(left, top, right, bottom) }
        }
        ViewCompat.getRootWindowInsets(page)?.let(::take)
        ViewCompat.setOnApplyWindowInsetsListener(page) { _, all -> all.also(::take) }
        onDispose { ViewCompat.setOnApplyWindowInsetsListener(page, null) }
    }
    return bars
}

/** Moves the picture from where it was to where it belongs now. Its surface changes size only once, because that is slow. */
@Stable
private class Glide(private val scope: CoroutineScope) {
    var spec: AnimationSpec<Float>? = null
    /** Where the picture is laid out. Until it gets there, it is only drawn somewhere else. */
    var goal = IntRect.Zero
        private set
    private var from = Rect.Zero
    private var corner = 0f
    private var corners = 0f
    private var window = IntSize.Zero
    private var way by mutableFloatStateOf(1f)
    /** How far a finger has dragged it down. */
    var pulled by mutableStateOf(Offset.Zero)
        private set
    private var moving: Job? = null
    private var letting: Job? = null

    /** The buttons fade as the picture is dragged away. */
    val calm get() = (1 - pulled.y / max(1f, window.height * 0.22f)).coerceIn(0f, 1f)

    private val now: Rect
        get() {
            val r = lerp(from, goal.toRect(), way)
            if (pulled == Offset.Zero) return r
            val scale = 1 - 0.3f * (pulled.y / max(1, window.height)).coerceIn(0f, 1f)
            val half = Size(r.width * scale / 2, r.height * scale / 2)
            val center = r.center + pulled
            return Rect(center.x - half.width, center.y - half.height, center.x + half.width, center.y + half.height)
        }

    fun go(place: IntRect, round: Float, frame: IntSize, now: Boolean) {
        if (place == goal && frame == window) return
        val jump = now || frame != window || goal.isEmpty
        from = if (jump) place.toRect() else this.now
        corner = if (jump) round else lerp(corner, corners, way)
        corners = round
        goal = place
        window = frame
        moving?.cancel()
        letting?.cancel()
        if (!jump) pulled = Offset.Zero
        way = if (jump) 1f else 0f
        if (!jump) moving = scope.launch { animate(0f, 1f, animationSpec = spec!!) { v, _ -> way = v } }
    }

    fun pull(by: Offset) { letting?.cancel(); pulled = by }

    fun letGo() {
        val start = pulled
        letting = scope.launch { animate(1f, 0f, animationSpec = spec!!) { v, _ -> pulled = start * v } }
    }

    /** Moves everything in [area] along with a picture that is dragged. */
    fun GraphicsLayerScope.follow(area: IntRect) {
        val scale = 1 - 0.3f * (pulled.y / max(1, window.height)).coerceIn(0f, 1f)
        val middle = goal.toRect().center - area.topLeft.toOffset()
        transformOrigin = TransformOrigin(middle.x / max(1, area.width), middle.y / max(1, area.height))
        scaleX = scale
        scaleY = scale
        translationX = pulled.x
        translationY = pulled.y
    }

    fun GraphicsLayerScope.move() {
        val r = now
        transformOrigin = TransformOrigin(0f, 0f)
        scaleX = r.width / goal.width
        scaleY = r.height / goal.height
        translationX = r.left - goal.left
        translationY = r.top - goal.top
        val round = lerp(corner, corners, way) + 20.dp.toPx() * (1 - calm)
        clip = round > 0.5f
        if (clip) shape = RoundedCornerShape(round / scaleX)
    }
}

/** See-through by [alpha], and out of reach for fingers and screen readers once nothing of it is left. */
@Composable
private fun Modifier.fades(alpha: () -> Float): Modifier {
    val there by remember(alpha) { derivedStateOf { alpha() > 0.01f } }
    return layout { content, limits ->
        val p = content.measure(limits)
        layout(p.width, p.height) { if (there) p.placeWithLayer(0, 0) { this.alpha = alpha() } }
    }
}

// The screen

/** Hides what the phone draws around the picture, and turns the screen for a sideways video. */
@Composable
private fun FullScreen(look: Look, over: Boolean) {
    val activity = LocalActivity.current ?: return
    DisposableEffect(over) {
        val page = activity.window.decorView
        val bars = WindowCompat.getInsetsController(activity.window, page)
        // Turning the phone decides this while the screen is laid out, and what is asked of Android 10 just then gets lost now and then.
        if (over) page.post {
            bars.systemBarsBehavior = WindowInsetsControllerCompat.BEHAVIOR_SHOW_TRANSIENT_BARS_BY_SWIPE
            bars.hide(WindowInsetsCompat.Type.systemBars())
        }
        onDispose { if (over) page.post { bars.show(WindowInsetsCompat.Type.systemBars()) } }
    }
    val turned = look.turned
    DisposableEffect(turned) {
        activity.requestedOrientation = when (turned) {
            true -> ActivityInfo.SCREEN_ORIENTATION_USER_LANDSCAPE
            false -> ActivityInfo.SCREEN_ORIENTATION_USER_PORTRAIT
            null -> ActivityInfo.SCREEN_ORIENTATION_UNSPECIFIED
        }
        // As soon as the phone is held that way too, the screen follows it again.
        val hold = object : OrientationEventListener(activity) {
            override fun onOrientationChanged(degrees: Int) {
                if (degrees == ORIENTATION_UNKNOWN) return
                if (if (turned == true) degrees % 180 in 60..120 else degrees % 180 !in 30..150) look.turned = null
            }
        }
        if (turned != null && activity.follows) hold.enable()
        onDispose { hold.disable() }
    }
    DisposableEffect(Unit) { onDispose { activity.requestedOrientation = ActivityInfo.SCREEN_ORIENTATION_UNSPECIFIED } }
}

/** Whether the screen turns along with the phone. */
private val Context.follows get() = Settings.System.getInt(contentResolver, Settings.System.ACCELEROMETER_ROTATION, 0) == 1

/** Back to the layout with everything around the picture. */
private fun Look.restore(low: Boolean, activity: Activity? = null) {
    full = false
    turned = if (low && activity?.follows == true) false else null
}

/** Puts the buttons away when nobody has needed them for a while. */
@Composable
private fun Resting(editor: Editor, look: Look, covering: Boolean) {
    val manager = LocalContext.current.getSystemService(AccessibilityManager::class.java)
    var reader by remember { mutableStateOf(manager.isTouchExplorationEnabled) }
    DisposableEffect(manager) {
        val listen = AccessibilityManager.TouchExplorationStateChangeListener { reader = it }
        manager.addTouchExplorationStateChangeListener(listen)
        onDispose { manager.removeTouchExplorationStateChangeListener(listen) }
    }
    LaunchedEffect(covering) {
        val deck = editor.deck
        snapshotFlow { (covering && deck.playing && deck.visible && !reader && !look.pressed && look.menus == 0 && !editor.exporting) to look.touches }.collectLatest { (alone, _) ->
            look.hidden = false
            if (!alone) return@collectLatest
            delay(manager.getRecommendedTimeoutMillis(2600, AccessibilityManager.FLAG_CONTENT_CONTROLS).toLong())
            look.hidden = true
        }
    }
}

/** Notices when the buttons are used. */
private fun Modifier.noticed(look: Look) = pointerInput(look) {
    awaitPointerEventScope {
        while (true) {
            val e = awaitPointerEvent(PointerEventPass.Initial)
            if (e.type == PointerEventType.Press || e.type == PointerEventType.Release) look.touches++
            look.pressed = e.changes.any { it.pressed }
        }
    }
}

// The picture

/** The video, and a still of the same frame until it is there. */
@Composable
private fun Picture(editor: Editor, spots: Spots, mode: Mode) {
    val deck = editor.deck
    val name = stringResource(R.string.player_picture)
    val toggle = stringResource(if (deck.playing) R.string.pause else R.string.play)
    val marks = listOf(R.string.player_start_here to editor::markStart, R.string.player_end_here to editor::markEnd).filter { mode != Mode.REEL }
    val steps = listOf(R.string.player_frame_back to { deck.step(-1) }, R.string.player_frame_forward to { deck.step(1) })
    val actions = (marks + steps).map { (label, act) -> CustomAccessibilityAction(stringResource(label)) { act(); true } }
    Box(Modifier.spot(spots, "picture").semantics {
        contentDescription = name
        onClick(toggle) { deck.toggle(); true }
        customActions = actions
    }) {
        // Clipped, because Android 10 would otherwise make its hole for the video as big as the window.
        AndroidView({ context -> SurfaceView(context).also { deck.show(it); spots.video = it; it.takesKeys() } }, Modifier.fillMaxSize().clipToBounds(),
            onRelease = { deck.hide(it); spots.video = null })
        // Without anything to receive it, the first key would only move to the first button.
        val touch = LocalInputModeManager.current.inputMode == InputMode.Touch
        LaunchedEffect(Unit) { spots.video?.requestFocus() }
        LaunchedEffect(touch) { if (touch) spots.video?.requestFocus() }
        Cover(editor)
        Box(Modifier.fillMaxSize().drawBehind { deck.dark.let { if (it > 0) drawRect(Color.Black, alpha = it) } })
    }
}

/** A clip that is still there while the next one comes in. It is black around it, because the next one may be wider or taller. */
@Composable
private fun Leaving(deck: Deck, margin: Dp) = Layout({
    val leaving = deck.leaving
    if (leaving.needed) AndroidView({ context -> TextureView(context).also { leaving.show(it); it.importantForAccessibility = View.IMPORTANT_FOR_ACCESSIBILITY_NO } },
        Modifier.clip(RoundedCornerShape(margin)), onRelease = { leaving.hide(it) })
}, Modifier.graphicsLayer { alpha = max(deck.leaving.opacity, if (deck.leaving.awake) 0.004f else 0f) }.background(if (deck.leaving.needed) Color.Black else Color.Transparent)) { views, limits ->
    val place = fit(deck.leaving.shape, IntRect(0, 0, limits.maxWidth, limits.maxHeight), margin.roundToPx())
    val view = views.firstOrNull()?.measure(Constraints.fixed(place.width, place.height))
    layout(limits.maxWidth, limits.maxHeight) { view?.place(place.left, place.top) }
}

private fun View.takesKeys() {
    isFocusableInTouchMode = true
    defaultFocusHighlightEnabled = false
    importantForAccessibility = View.IMPORTANT_FOR_ACCESSIBILITY_NO
}

@Composable
private fun Cover(editor: Editor) {
    val deck = editor.deck
    val gone by animateFloatAsState(if (deck.visible) 1f else 0f, tween(if (deck.visible) 180 else 0), label = "cover")
    if (deck.visible && gone == 1f) return
    val image = first(editor)
    if (image != null) Image(image, null, Modifier.fillMaxSize().graphicsLayer { alpha = if (deck.visible) 1 - gone else 1f }, contentScale = ContentScale.FillBounds)
}

/** The frame that the video is about to begin with. */
@Composable
private fun first(editor: Editor): ImageBitmap? {
    val frames = editor.frames
    when (val screen = editor.screen) {
        is Screen.Watch -> {
            val v = editor.watching ?: return null
            val uri = remember(v.uri) { v.uri.toUri() }
            // Whatever the library showed is there at once.
            return remember(uri) { listOf(1080, 720, 540, 360, 300, 270, 180).firstNotNullOfOrNull { frames.knownPoster(uri, it) } } ?: poster(frames, v, 360)
        }
        is Screen.Trim -> {
            val s = remember(screen.id) { editor.editing } ?: return null
            val place = editor.found?.get(s.id) ?: return null
            return still(frames, place.uri, max(0.0, s.start - place.offset), 360)
        }
        else -> {
            val s = editor.shots.getOrNull(editor.deck.index) ?: return null
            val place = editor.found?.get(s.id) ?: return null
            return still(frames, place.uri, max(0.0, s.start - place.offset), 360)
        }
    }
}

private enum class Touch { TAP, HOLD, ACROSS, DOWN, NOTHING }

/** What fingers do on the picture. [leave] tells whether the player closes. */
private suspend fun PointerInputScope.hands(
    editor: Editor, look: Look, glide: Glide, haptics: HapticFeedback, tap: () -> Unit, leave: () -> Boolean,
) = awaitEachGesture {
    val down = awaitFirstDown()
    val deck = editor.deck
    if (!look.area.contains(down.position.round()) || deck.duration <= 0) return@awaitEachGesture
    val at = down.position - Offset(look.area.left.toFloat(), look.area.top.toFloat())
    fun side(x: Float) = when { x < look.area.width * 0.36f -> -1; x > look.area.width * 0.64f -> 1; else -> 0 }

    val touch = withTimeoutOrNull(viewConfiguration.longPressTimeoutMillis) {
        var found: Touch? = null
        while (found == null) {
            val event = awaitPointerEvent()
            val c = event.changes.firstOrNull { it.id == down.id }
            val way = (c?.position ?: down.position) - down.position
            found = when {
                c == null || c.isConsumed || event.changes.size > 1 -> Touch.NOTHING
                c.changedToUp() -> { c.consume(); Touch.TAP }
                way.getDistance() < viewConfiguration.touchSlop -> null
                abs(way.x) > abs(way.y) -> Touch.ACROSS
                way.y > 0 && !editor.choosing -> Touch.DOWN
                else -> Touch.NOTHING
            }
        }
        found
    } ?: Touch.HOLD

    when (touch) {
        Touch.TAP -> {
            // In the middle nothing else can be meant, so there is nothing to wait for.
            val side = side(at.x)
            var next = if (side == 0) null else withTimeoutOrNull(viewConfiguration.doubleTapTimeoutMillis) { awaitFirstDown() }
            if (next == null || side(next.position.x - look.area.left) != side) return@awaitEachGesture tap()
            var seconds = 0
            while (next != null) {
                next.consume()
                seconds += 5
                deck.skip(side * 5.0)
                look.skipped = Skipped(side, seconds, next.position - Offset(look.area.left.toFloat(), look.area.top.toFloat()))
                haptics.performHapticFeedback(HapticFeedbackType.SegmentTick)
                untilUp {}
                // From here on every tap counts.
                next = withTimeoutOrNull(700) { awaitFirstDown() }?.takeIf { side(it.position.x - look.area.left) == side }
            }
        }
        Touch.HOLD -> {
            val was = deck.playing
            haptics.performHapticFeedback(HapticFeedbackType.LongPress)
            look.fast = true
            deck.go(2f)
            if (!was) deck.play()
            try { untilUp {} } finally {
                look.fast = false
                deck.go(if (editor.screen is Screen.Watch) editor.rate else 1f)
                if (!was) deck.pause()
            }
        }
        Touch.ACROSS -> {
            var from = Float.NaN
            var done = 0
            look.stepping = true
            deck.scrub(true)
            try {
                untilUp(down) {
                    if (from.isNaN()) from = it.position.x
                    val frames = ((it.position.x - from) / 8.dp.toPx()).toInt()
                    if (frames != done) {
                        deck.step(frames - done)
                        done = frames
                        haptics.performHapticFeedback(HapticFeedbackType.SegmentFrequentTick)
                    }
                }
            } finally { deck.scrub(false); look.stepping = false }
        }
        Touch.DOWN -> {
            val speed = VelocityTracker()
            var from: Offset? = null
            var ended = false
            try {
                untilUp(down) {
                    speed.addPointerInputChange(it)
                    val start = from ?: it.position.also { p -> from = p }
                    glide.pull(Offset((it.position.x - start.x) * 0.5f, max(0f, it.position.y - start.y)))
                }
                ended = true
            } finally {
                val far = glide.pulled.y
                val quick = speed.calculateVelocity().y
                // Swept away, or dragged far enough and not on its way back up.
                val closing = ended && (far > 24.dp.toPx() && quick > 900.dp.toPx() || far > 110.dp.toPx() && quick > -200.dp.toPx()) && leave()
                if (!closing) glide.letGo()
            }
        }
        Touch.NOTHING -> {}
    }
}

/** Follows a finger until it is lifted. Nothing else gets to see it meanwhile. */
private suspend fun AwaitPointerEventScope.untilUp(finger: PointerInputChange? = null, move: (PointerInputChange) -> Unit) {
    while (true) {
        val event = awaitPointerEvent()
        val c = event.changes.firstOrNull { it.id == finger?.id } ?: event.changes[0]
        if (c.pressed && c.positionChanged()) move(c)
        event.changes.forEach { it.consume() }
        if (!c.pressed) return
    }
}

// What the picture answers

@Composable
private fun Answers(editor: Editor, look: Look, covering: Boolean) = Box {
    val deck = editor.deck
    look.skipped?.let { Wave(look, it) }
    look.flash?.let { Pulse(it) }
    val high = if (covering) 64.dp else 12.dp
    Pill(look.fast, Modifier.align(Alignment.TopCenter).padding(top = high)) {
        Icon(Icons.Fast, null, Modifier.size(20.dp))
        Text(times(2), style = MaterialTheme.typography.titleMedium.digits)
    }
    Pill(look.stepping || look.scrubbing, Modifier.align(Alignment.TopCenter).padding(top = high)) {
        Text(exact(deck.time), style = MaterialTheme.typography.titleMedium.digits)
        val part = deck.parts.getOrNull(deck.index)
        Text(if (part != null) stringResource(R.string.clip, deck.index + 1) else stringResource(R.string.player_frame, plain((deck.time * deck.fps + 0.01).toInt() + 1)),
            color = Color.White.copy(alpha = 0.66f), style = MaterialTheme.typography.bodyMedium.digits)
    }
    // Most videos are there sooner than a sign of waiting could be read.
    var late by remember(deck.visible) { mutableStateOf(false) }
    LaunchedEffect(deck.visible) { if (!deck.visible) { delay(600); late = true } }
    AnimatedVisibility(late, Modifier.align(Alignment.Center), fadeIn() + scaleIn(initialScale = 0.7f), fadeOut()) { Waiting(editor) }
}

@OptIn(ExperimentalMaterial3ExpressiveApi::class)
@Composable
private fun Waiting(editor: Editor) {
    val said = stringResource(if (editor.screen == Screen.Reel) R.string.player_preparing else R.string.player_opening)
    LoadingIndicator(Modifier.size(64.dp).semantics { contentDescription = said }, color = Tint.yellow)
}

@Composable
private fun Pill(shown: Boolean, modifier: Modifier, content: @Composable RowScope.() -> Unit) =
    AnimatedVisibility(shown, modifier, fadeIn(tween(120)) + scaleIn(initialScale = 0.85f), fadeOut(tween(220)) + scaleOut(targetScale = 0.95f)) {
        Surface(shape = CircleShape, color = Color.Black.copy(alpha = 0.7f), contentColor = Color.White) {
            Row(Modifier.padding(horizontal = 16.dp, vertical = 8.dp).clearAndSetSemantics {}, Arrangement.spacedBy(10.dp), Alignment.CenterVertically, content)
        }
    }

/** A wave that starts at the finger and fills its side, with how far the video has gone. */
@Composable
private fun BoxScope.Wave(look: Look, s: Skipped) {
    val wave = remember { Animatable(0f) }
    val light = remember { Animatable(0f) }
    LaunchedEffect(s) {
        launch { wave.snapTo(0f); wave.animateTo(1f, tween(480, easing = LinearOutSlowInEasing)) }
        light.animateTo(1f, tween(70))
        delay(480)
        light.animateTo(0f, tween(260))
        look.skipped = null
    }
    Box(Modifier.matchParentSize().graphicsLayer { alpha = light.value }.drawBehind {
        val w = size.width * 0.42f
        val bulge = size.width * 0.09f
        val part = Path().apply {
            // The edge towards the middle is round, like the wave itself.
            if (s.side < 0) { moveTo(0f, 0f); lineTo(w - bulge, 0f); quadraticTo(w + bulge, size.height / 2, w - bulge, size.height); lineTo(0f, size.height) }
            else { moveTo(size.width, 0f); lineTo(size.width - w + bulge, 0f); quadraticTo(size.width - w - bulge, size.height / 2, size.width - w + bulge, size.height); lineTo(size.width, size.height) }
            close()
        }
        clipPath(part) {
            drawRect(Color.White.copy(alpha = 0.1f))
            drawCircle(Color.White.copy(alpha = 0.16f * (1.2f - wave.value)), (w * 1.7f) * wave.value, s.at)
        }
    })
    Column(Modifier.align(if (s.side < 0) Alignment.CenterStart else Alignment.CenterEnd).fillMaxWidth(0.36f).graphicsLayer { alpha = light.value }, horizontalAlignment = Alignment.CenterHorizontally) {
        Icon(Icons.Fast, null, Modifier.size(36.dp).graphicsLayer { scaleX = s.side.toFloat(); translationX = s.side * 10.dp.toPx() * (wave.value - 0.5f) }, tint = Color.White)
        Text(pluralStringResource(R.plurals.player_seconds, s.seconds, plain(s.seconds)), color = Color.White, style = MaterialTheme.typography.titleSmall.digits)
    }
}

/** Shows for a moment that a tap was understood. */
@Composable
private fun BoxScope.Pulse(flash: Flash) {
    val way = remember(flash) { Animatable(0f) }
    LaunchedEffect(flash) { way.animateTo(1f, tween(520, easing = LinearOutSlowInEasing)) }
    Box(Modifier.align(Alignment.Center).size(76.dp).graphicsLayer {
        alpha = (1.4f - 1.4f * way.value).coerceIn(0f, 1f)
        val s = 0.8f + 0.35f * way.value
        scaleX = s
        scaleY = s
    }.background(Color.Black.copy(alpha = 0.5f), CircleShape), Alignment.Center) {
        Icon(if (flash.playing) Icons.Play else Icons.Pause, null, Modifier.size(40.dp), tint = Color.White)
    }
}

// Above the picture

@Composable
private fun TopBar(editor: Editor, look: Look, mode: Mode, form: Form, covering: Boolean, edges: WindowInsets, modifier: Modifier) {
    Row(modifier.fillMaxWidth().then(if (covering) Modifier.drawBehind {
        // Dark enough to read the title on top of a scoreboard.
        fun shade(v: Float) = Color.Black.copy(alpha = v)
        drawRect(Brush.verticalGradient(0f to shade(0.75f), 0.3f to shade(0.62f), 0.55f to shade(0.36f), 0.78f to shade(0.12f), 1f to shade(0f), endY = size.height * 2),
            size = Size(size.width, size.height * 2))
    } else Modifier).noticed(look).windowInsetsPadding(edges.only(WindowInsetsSides.Top + if (form.beside) WindowInsetsSides.Start else WindowInsetsSides.Horizontal))
        .heightIn(min = 56.dp).padding(horizontal = if (form.over) 12.dp else 4.dp), verticalAlignment = Alignment.CenterVertically) {
        val choosing = editor.choosing
        RoundButton(if (choosing) Icons.Close else Icons.Back,
            stringResource(if (choosing) R.string.player_stop_choosing else if (mode == Mode.WATCH || mode == Mode.CHOOSE) R.string.player_videos else R.string.back), goBack())
        Column(Modifier.weight(1f).padding(horizontal = 8.dp)) { Title(editor, mode, form) }
        AnimatedVisibility(editor.canUndo || editor.canRedo, enter = fadeIn() + expandHorizontally(), exit = fadeOut() + shrinkHorizontally()) {
            RoundButton(Icons.Undo, stringResource(R.string.undo), editor::undo, enabled = editor.canUndo)
        }
        AnimatedVisibility(editor.canRedo, enter = fadeIn() + expandHorizontally(), exit = fadeOut() + shrinkHorizontally()) {
            RoundButton(Icons.Redo, stringResource(R.string.redo), editor::redo)
        }
        More(editor, look, mode, form, musicPicker(editor))
    }
}

@Composable
private fun Title(editor: Editor, mode: Mode, form: Form) {
    val shots = editor.shots
    val (title, more) = when (mode) {
        Mode.WATCH, Mode.CHOOSE -> (editor.watching?.title ?: "") to null
        Mode.TRIM -> stringResource(R.string.player_trimming, shots.indexOfFirst { it.id == (editor.screen as? Screen.Trim)?.id } + 1) to editor.editing?.title
        Mode.REEL -> stringResource(R.string.highlights) to stringResource(R.string.player_which, min(editor.deck.index + 1, shots.size), shots.size)
    }
    Text(title, style = MaterialTheme.typography.titleMedium, maxLines = 1, overflow = TextOverflow.Ellipsis)
    // On a phone on its side this is the only place left for the exact time.
    if (form.low && (mode == Mode.CHOOSE || mode == Mode.TRIM)) Clock(editor.deck, MaterialTheme.typography.bodyMedium.digits, MaterialTheme.colorScheme.onSurfaceVariant)
    else if (more != null) Text(more, color = MaterialTheme.colorScheme.onSurfaceVariant, style = MaterialTheme.typography.bodySmall.digits, maxLines = 1, overflow = TextOverflow.Ellipsis)
}

@Composable
private fun More(editor: Editor, look: Look, mode: Mode, form: Form, choose: () -> Unit) = Choices(look, { open -> RoundButton(Icons.More, stringResource(R.string.more), open) }) {
    if (mode == Mode.REEL) {
        MusicItems(editor, choose, apart = true)
        Choice(Icons.Fades, stringResource(R.string.fades), Fade.entries, editor.finish.fade, { named(it) }, editor::fade)
        if (page == null) HorizontalDivider(Modifier.padding(horizontal = 12.dp, vertical = 4.dp))
    }
    if (mode == Mode.TRIM && form.low) editor.editing?.let { s ->
        Item(Icons.Cut, stringResource(R.string.player_split), onClick = editor::split)
        Choice(Icons.Speed, stringResource(R.string.player_speed), Marks.paces, s.pace, { times(it) }) { editor.pace(s.id, it) }
        Choice(Icons.Sound, stringResource(R.string.player_volume), Marks.levels.reversed(), s.loudness, { level(it) }) { editor.loudness(s.id, it) }
        Item(Icons.Delete, stringResource(R.string.player_remove), danger = true) { editor.remove(s.id) }
    }
    Choice(Icons.Skip, stringResource(R.string.player_skip_by), Marks.jumps, editor.jump, { seconds(it) }, editor::jumpBy)
    Choice(Icons.Add, stringResource(R.string.player_last_by), Marks.quickLengths, editor.quick, { seconds(it) }, editor::take)
}

/** A button with choices. The buttons stay on screen while its menu is open. */
@Composable
private fun Choices(look: Look, button: @Composable (open: () -> Unit) -> Unit, modifier: Modifier = Modifier, content: @Composable MenuScope.() -> Unit) = Box(modifier, propagateMinConstraints = true) {
    var open by remember { mutableStateOf(false) }
    button { open = true }
    Menu(open, { open = false }, content = content)
    if (open) DisposableEffect(Unit) { look.menus++; onDispose { look.menus-- } }
}

@Composable
private fun seconds(s: Double) = pluralStringResource(R.plurals.player_seconds, if (s == 1.0) 1 else 2, plain(s))

@Composable
private fun level(v: Double) = if (v == 0.0) stringResource(R.string.muted) else stringResource(R.string.percent, (v * 100).roundToInt())

// Below the picture

@Composable
private fun Controls(
    editor: Editor, spots: Spots, look: Look, mode: Mode, form: Form, covering: Boolean, edges: WindowInsets, stays: () -> Float, fades: () -> Float,
) = Box(Modifier.fillMaxWidth()) {
    if (covering) Box(Modifier.matchParentSize().fades(fades).drawBehind {
        val top = -size.height * 0.35f
        drawRect(Brush.verticalGradient(0f to Color.Transparent, 0.45f to Color.Black.copy(alpha = 0.5f), 1f to Color.Black.copy(alpha = 0.78f), startY = top, endY = size.height),
            Offset(0f, top), Size(size.width, size.height - top))
    })
    // A finger that just misses a button shouldn't do something else instead.
    val firm = Modifier.pointerInput(look) { awaitPointerEventScope { while (true) { val e = awaitPointerEvent(); if (!look.hidden) e.changes.forEach { it.consume() } } } }
    val sides = WindowInsetsSides.Bottom + if (form.beside) WindowInsetsSides.Start else WindowInsetsSides.Horizontal
    Column(Modifier.fillMaxWidth().noticed(look).then(firm).windowInsetsPadding(edges.only(sides)).padding(bottom = if (form.over) 12.dp else 8.dp)) {
        LeftToRight { Timeline(editor, look, mode, form, Modifier.fades(fades)) }
        if (form.wide || form.low) Centered(if (form.low) 336.dp else 360.dp, Modifier.fillMaxWidth().padding(horizontal = 16.dp).height(64.dp),
            { Swap(mode, Alignment.CenterStart, Modifier.fades(fades)) { Quiet(editor, look, it, form, Modifier.widthIn(max = 220.dp)) } },
            { LeftToRight { Transport(editor, look, mode, Modifier.fades(fades)) } },
            { Swap(mode, Alignment.CenterEnd, Modifier.fades(if (mode == Mode.WATCH) stays else fades)) { Main(editor, look, it, Modifier.widthIn(max = if (form.low) 236.dp else 280.dp)) } })
        else {
            LeftToRight { Transport(editor, look, mode, Modifier.fillMaxWidth().padding(horizontal = 12.dp).fades(fades)) }
            Spacer(Modifier.height(8.dp))
            Box(Modifier.fades(if (mode == Mode.WATCH) stays else fades)) {
                Swap(mode, Alignment.Center) { m ->
                    Row(Modifier.fillMaxWidth().padding(horizontal = 16.dp), Arrangement.spacedBy(8.dp)) {
                        Quiet(editor, look, m, form, if (m == Mode.TRIM) Modifier.weight(2.3f) else Modifier.weight(if (m == Mode.REEL) 1f else 0.6f).then(if (covering) Modifier.fades(fades) else Modifier))
                        Main(editor, look, m, Modifier.weight(1f))
                    }
                }
            }
        }
        if (!form.beside && !form.over) Strip(editor, spots, Modifier.fades(fades))
    }
}

/** Three groups of buttons in a row. The middle one is in the middle of the screen, unless the others leave it too little room. */
@Composable
private fun Centered(wanted: Dp, modifier: Modifier, start: @Composable () -> Unit, middle: @Composable () -> Unit, end: @Composable () -> Unit) =
    Layout(listOf(start, middle, end), modifier) { slots, limits ->
        val w = limits.maxWidth
        val h = limits.maxHeight
        val gap = 12.dp.roundToPx()
        val last = slots[2].single().measure(Constraints(maxWidth = w, maxHeight = h))
        val first = slots[0].single().measure(Constraints(maxWidth = max(0, w - last.width), maxHeight = h))
        val room = max(0, w - first.width - last.width - 2 * gap)
        val center = slots[1].single().measure(Constraints(min(wanted.roundToPx(), room), min(wanted.roundToPx(), room), maxHeight = h))
        layout(w, h) {
            first.placeRelative(0, (h - first.height) / 2)
            center.placeRelative(max(first.width + gap, min((w - center.width) / 2, w - last.width - gap - center.width)), (h - center.height) / 2)
            last.placeRelative(w - last.width, (h - last.height) / 2)
        }
    }

/** The timeline and the buttons that move through it run from left to right in every language, like the video itself. */
@Composable
private fun LeftToRight(content: @Composable () -> Unit) = CompositionLocalProvider(LocalLayoutDirection provides LayoutDirection.Ltr, content = content)

/** Buttons turn into others where they are. */
@Composable
private fun Swap(mode: Mode, side: Alignment, modifier: Modifier = Modifier, content: @Composable (Mode) -> Unit) = AnimatedContent(mode, modifier, {
    (fadeIn(tween(200, 60)) + scaleIn(tween(260, 60), 0.94f)) togetherWith fadeOut(tween(90)) using null
}, side, label = "buttons") { content(it) }

@Composable
private fun Timeline(editor: Editor, look: Look, mode: Mode, form: Form, modifier: Modifier) = Column(modifier) {
    val touching: (Boolean) -> Unit = remember(look) { { look.scrubbing = it } }
    val marking = mode == Mode.CHOOSE || mode == Mode.TRIM
    if (form.low) {
        if (marking) FilmStrip(editor, 52.dp, touching = touching)
        else Row(Modifier.fillMaxWidth().padding(start = 16.dp, end = 8.dp), verticalAlignment = Alignment.CenterVertically) {
            Clock(editor.deck, MaterialTheme.typography.titleSmall.digits)
            PositionBar(editor, 40.dp, Modifier.weight(1f), touching)
            Total(editor.deck)
            FullButton(editor, look, form)
        }
    } else {
        FilmStrip(editor, 56.dp, touching = touching)
        PositionBar(editor, 32.dp, touching = touching)
        Row(Modifier.fillMaxWidth().height(48.dp).padding(start = 24.dp, end = 12.dp), verticalAlignment = Alignment.CenterVertically) {
            Clock(editor.deck, MaterialTheme.typography.titleMedium.digits)
            if (!marking) { Text(" / ", Modifier.clearAndSetSemantics {}, color = MaterialTheme.colorScheme.onSurfaceVariant, style = MaterialTheme.typography.bodyMedium); Total(editor.deck) }
            Spacer(Modifier.weight(1f))
            AnimatedVisibility(marking, enter = fadeIn() + scaleIn(initialScale = 0.8f), exit = fadeOut() + scaleOut(targetScale = 0.9f)) { Preview(editor) }
            Spacer(Modifier.weight(1f))
            FullButton(editor, look, form)
        }
    }
}

/** Whole seconds while playing, and the exact time while standing still. Only this text changes with it. */
@Composable
private fun Clock(deck: Deck, style: androidx.compose.ui.text.TextStyle, color: Color = LocalContentColor.current) {
    val second by remember(deck) { derivedStateOf { if (deck.playing) floor(deck.time + 0.001).toInt() else -1 } }
    val time = if (second >= 0) clock(second.toDouble()) else exact(deck.time)
    val said = stringResource(R.string.player_time, time, clock(deck.duration))
    Text(time, Modifier.semantics { contentDescription = said }, color, maxLines = 1, softWrap = false, style = style)
}

@Composable
private fun Total(deck: Deck) = Text(clock(deck.duration), Modifier.clearAndSetSemantics {}, MaterialTheme.colorScheme.onSurfaceVariant, maxLines = 1, softWrap = false,
    style = MaterialTheme.typography.bodyMedium.digits)

/** To the hundredth of a second, for finding an exact moment. */
private fun exact(t: Double): String {
    val n = floor(max(0.0, t) * 100 + 1e-4).toLong()
    return clock((n / 100).toDouble()) + String.format(Locale.ROOT, ".%02d", n % 100)
}

/** Plays just the clip, and says how long it is. */
@Composable
private fun Preview(editor: Editor, modifier: Modifier = Modifier) {
    val tenths by remember(editor) { derivedStateOf { ((editor.selection?.length ?: 0.0) / (editor.editing?.pace ?: 1.0) * 10).roundToInt() } }
    Surface(editor::preview, modifier.minimumInteractiveComponentSize(), shape = CircleShape, color = Tint.yellow.copy(alpha = 0.16f), contentColor = Tint.yellow) {
        Row(Modifier.heightIn(min = 36.dp).padding(start = 10.dp, end = 14.dp), Arrangement.spacedBy(4.dp, Alignment.CenterHorizontally), Alignment.CenterVertically) {
            Icon(Icons.Play, null, Modifier.size(20.dp))
            Text(stringResource(R.string.player_preview_length, length(tenths / 10.0)), maxLines = 1, softWrap = false, style = MaterialTheme.typography.labelLarge.digits)
        }
    }
}

@Composable
private fun FullButton(editor: Editor, look: Look, form: Form) {
    val activity = LocalActivity.current
    if (form.low && activity?.isInMultiWindowMode == true) return
    val phone = LocalConfiguration.current.smallestScreenWidthDp < 600
    RoundButton(if (form.over) Icons.Window else Icons.Full, stringResource(if (form.over) R.string.player_full_leave else R.string.player_full), {
        when {
            form.over -> look.restore(form.low, activity)
            phone && editor.deck.shape > 1.1f -> look.turned = true
            else -> look.full = true
        }
    })
}

// Moving through the video

@Composable
private fun Transport(editor: Editor, look: Look, mode: Mode, modifier: Modifier) = Row(modifier.height(64.dp), Arrangement.spacedBy(4.dp), Alignment.CenterVertically) {
    val deck = editor.deck
    // Choosing and trimming have the same buttons here.
    val kind = if (mode == Mode.TRIM) Mode.CHOOSE else mode
    Swap(kind, Alignment.Center, Modifier.weight(1f)) {
        when (it) {
            Mode.WATCH -> Rate(editor, look)
            Mode.REEL -> Slot(stringResource(R.string.player_clip_previous), { hop(deck, -1) }, Modifier.fillMaxWidth(), icon = Icons.Previous)
            else -> Slot(stringResource(R.string.player_start_here), editor::markStart, Modifier.fillMaxWidth(), icon = Icons.First)
        }
    }
    SkipButton(editor, -1)
    PlayButton(deck)
    SkipButton(editor, 1)
    Swap(kind, Alignment.Center, Modifier.weight(1f)) {
        when (it) {
            Mode.WATCH -> Loud(editor)
            Mode.REEL -> Slot(stringResource(R.string.player_clip_next), { hop(deck, 1) }, Modifier.fillMaxWidth(), icon = Icons.Next)
            else -> Slot(stringResource(R.string.player_end_here), editor::markEnd, Modifier.fillMaxWidth(), icon = Icons.Last)
        }
    }
}

/** Back goes to the start of the clip first, and to the one before it from there. */
private fun hop(deck: Deck, direction: Int) {
    val part = deck.parts.getOrNull(deck.index) ?: return
    val to = if (direction > 0) deck.index + 1 else if (deck.moment - part.start > 1) deck.index else deck.index - 1
    deck.seek(deck.parts.getOrNull(to)?.start ?: if (direction > 0) deck.duration else 0.0)
}

/** A small button with its name under it. */
@Composable
private fun Slot(
    label: String, onClick: () -> Unit, modifier: Modifier = Modifier, said: String = label, enabled: Boolean = true, icon: ImageVector? = null,
    shape: Shape = MaterialTheme.shapes.medium, back: Color = Color.Transparent, content: @Composable () -> Unit = { if (icon != null) Icon(icon, null, Modifier.size(24.dp)) },
) {
    val touch = remember { MutableInteractionSource() }
    val front = MaterialTheme.colorScheme.onSurface
    Column(modifier.springy(touch).clip(shape).background(back).clickable(touch, ripple(), enabled, role = Role.Button, onClick = onClick)
        .semantics { contentDescription = said }.heightIn(min = 56.dp).padding(horizontal = 2.dp, vertical = 6.dp),
        Arrangement.spacedBy(3.dp, Alignment.CenterVertically), Alignment.CenterHorizontally) {
        CompositionLocalProvider(LocalContentColor provides if (enabled) front else front.copy(alpha = 0.38f)) {
            Box(Modifier.heightIn(min = 24.dp), Alignment.Center) { content() }
            if (LocalDensity.current.fontScale <= LARGE) Label(label)
        }
    }
}

/** What is set, in place of an icon. */
@Composable
private fun Setting(text: String, usual: Boolean) = Text(text, color = if (usual) LocalContentColor.current else Tint.yellow, maxLines = 1, softWrap = false,
    autoSize = TextAutoSize.StepBased(10.sp, 16.sp, 0.5.sp), style = MaterialTheme.typography.titleMedium.digits.copy(lineHeight = 1.15.em))

/** Shrinks rather than being cut off, and stays away where even that isn't enough. */
@Composable
private fun Label(text: String) {
    val color = LocalContentColor.current
    var cut by remember(text) { mutableStateOf(false) }
    BasicText(text, Modifier.clearAndSetSemantics {}.drawWithContent { if (!cut) drawContent() }, MaterialTheme.typography.labelMedium, { cut = it.hasVisualOverflow },
        maxLines = 1, softWrap = false, color = { color.copy(alpha = color.alpha * 0.78f) }, autoSize = TextAutoSize.StepBased(9.sp, 12.sp, 0.25.sp))
}

@Composable
private fun Rate(editor: Editor, look: Look) = Choices(look, { open ->
    Slot(stringResource(R.string.player_speed), open, Modifier.fillMaxWidth(), stringResource(R.string.player_speed_said, plain(editor.rate))) {
        Setting(times(editor.rate), editor.rate == 1f)
    }
}, Modifier.fillMaxWidth()) { Options(Marks.rates.reversed(), editor.rate, { times(it) }, editor::play) }

@Composable
private fun Loud(editor: Editor) {
    val listening = editor.listening
    val label = stringResource(if (listening != null) R.string.player_listening else R.string.player_loud)
    val said = if (listening != null) stringResource(R.string.player_listening_said, (listening * 100).roundToInt()) else stringResource(R.string.player_loud_next)
    Slot(label, { editor.moment(1) }, Modifier.fillMaxWidth(), said) {
        AnimatedContent(listening != null, label = "listening") {
            if (it) CircularWavyProgressIndicator({ editor.listening ?: 1f }, Modifier.size(24.dp), color = Tint.yellow, trackColor = Color.White.copy(alpha = 0.2f))
            else Icon(Icons.Loud, null, Modifier.size(24.dp))
        }
    }
}

@Composable
private fun SkipButton(editor: Editor, direction: Int) {
    val deck = editor.deck
    val touch = remember { MutableInteractionSource() }
    val scope = rememberCoroutineScope()
    val turn = remember { Animatable(0f) }
    val spec = MaterialTheme.motionScheme.defaultSpatialSpec<Float>()
    var was by remember { mutableStateOf(false) }
    val step = repeating(touch, { holding ->
        // While it is held, only the newest picture is worth waiting for.
        if (holding) { was = deck.playing; deck.scrub(true) } else { deck.scrub(false); if (was) deck.play() }
    }) { editor.nudge(direction) }
    val label = pluralStringResource(if (direction < 0) R.plurals.player_back_by else R.plurals.player_forward_by, if (editor.jump == 1.0) 1 else 2, plain(editor.jump))
    FilledIconButton({ step(); scope.launch { turn.snapTo(0f); turn.animateTo(1f, tween(110)); turn.animateTo(0f, spec) } },
        IconButtonDefaults.shapes(CircleShape, RoundedCornerShape(16.dp)), Modifier.size(52.dp).semantics { contentDescription = label },
        colors = IconButtonDefaults.filledIconButtonColors(containerColor = Color.Transparent, contentColor = LocalContentColor.current), interactionSource = touch) {
        Box(contentAlignment = Alignment.Center) {
            Icon(Icons.Skip, null, Modifier.size(38.dp).graphicsLayer { scaleX = -direction.toFloat(); rotationZ = 38f * turn.value * direction })
            BasicText(plain(editor.jump), Modifier.width(19.dp).padding(top = 5.dp).clearAndSetSemantics {}, MaterialTheme.typography.labelMedium.digits.copy(textAlign = TextAlign.Center),
                maxLines = 1, softWrap = false, color = { Color.White }, autoSize = TextAutoSize.StepBased(6.sp, 11.sp, 0.25.sp))
        }
    }
}

/** Round while the video stands still, squarer while it plays. */
@Composable
private fun PlayButton(deck: Deck) {
    val touch = remember { MutableInteractionSource() }
    val pressed by touch.collectIsPressedAsState()
    val spec = MaterialTheme.motionScheme.fastSpatialSpec<Float>()
    val round = animateFloatAsState(if (pressed) 0.22f else if (deck.playing) 0.32f else 0.5f, spec, label = "shape")
    val way = animateFloatAsState(if (deck.playing) 1f else 0f, spec, label = "icon")
    val label = stringResource(if (deck.playing) R.string.pause else R.string.play)
    val back = MaterialTheme.colorScheme.onSurface
    Box(Modifier.size(64.dp).graphicsLayer { shape = RoundedCornerShape(size.minDimension * round.value); clip = true }.background(back)
        .clickable(touch, ripple(color = Color.Black), role = Role.Button, onClick = deck::toggle).semantics { contentDescription = label }, Alignment.Center) {
        Canvas(Modifier.size(36.dp)) {
            // A triangle, cut in two, turns into two bars.
            val u = size.width / 24
            val t = way.value
            fun Path.shape(vararg p: Float) {
                for (i in 0 until 4) {
                    val x = lerp(p[i * 4], p[i * 4 + 2], t) * u
                    val y = lerp(p[i * 4 + 1], p[i * 4 + 3], t) * u
                    if (i == 0) moveTo(x, y) else lineTo(x, y)
                }
                close()
            }
            val path = Path().apply {
                shape(8.2f, 6.2f, 6.9f, 6f, 13f, 9.1f, 9.3f, 6f, 13f, 14.9f, 9.3f, 18f, 8.2f, 17.8f, 6.9f, 18f)
                shape(12.9f, 9.1f, 14.7f, 6f, 17.8f, 12f, 17.1f, 6f, 17.8f, 12f, 17.1f, 18f, 12.9f, 14.9f, 14.7f, 18f)
            }
            drawPath(path, Color.Black)
            drawPath(path, Color.Black, style = Stroke(1.8f * u, join = StrokeJoin.Round))
        }
    }
}

// What to do with it

@Composable
private fun Quiet(editor: Editor, look: Look, mode: Mode, form: Form, modifier: Modifier) = when {
    mode == Mode.WATCH -> QuietButton(stringResource(R.string.player_start_here), editor::markStart, modifier)
    mode == Mode.REEL -> {
        val s = editor.shots.getOrNull(editor.deck.index)
        QuietButton(stringResource(R.string.player_edit, editor.deck.index + 1), { s?.let { editor.trim(it.id) } }, modifier, Icons.Trim, s != null)
    }
    form.low -> Preview(editor)
    mode == Mode.CHOOSE -> QuietButton(stringResource(R.string.cancel), editor::drop, modifier)
    else -> Tools(editor, look, if (form.wide) Modifier.width(248.dp) else modifier)
}

@Composable
private fun Main(editor: Editor, look: Look, mode: Mode, modifier: Modifier) {
    val back = goBack()
    val scope = rememberCoroutineScope()
    when (mode) {
        Mode.WATCH -> AddLast(editor, look, modifier)
        Mode.CHOOSE -> MainButton(stringResource(R.string.player_add), editor::addSelection, modifier, Icons.Add)
        // Going back would first leave full screen, but this is about the clip.
        Mode.TRIM -> MainButton(stringResource(R.string.done), {
            if (!look.away) back() else scope.launch { look.full = false; look.turned = null; repeat(2) { withFrameNanos {} }; back() }
        }, modifier)
        Mode.REEL -> MainButton(stringResource(R.string.export), editor::openExport, modifier, Icons.Export)
    }
}

/** One press takes the last few seconds. The part at the end changes how many. */
@Composable
private fun AddLast(editor: Editor, look: Look, modifier: Modifier) = Row(modifier.height(56.dp), Arrangement.spacedBy(3.dp)) {
    val n by remember(editor) { derivedStateOf { min(editor.quick, editor.deck.time + 0.02).toInt() } }
    val words = pluralStringResource(R.plurals.player_add_last, if (n > 0) n else editor.quick.toInt(), if (n > 0) n else editor.quick.toInt())
    val how = stringResource(R.string.player_add_last_how)
    val choose = stringResource(R.string.player_add_last_choose)
    val colors = ButtonDefaults.buttonColors(containerColor = Tint.yellow, contentColor = Tint.ink)
    val round = 28.dp
    val slight = 6.dp
    val tight = 14.dp
    Button(editor::grab, ButtonShapes(RoundedCornerShape(round, slight, slight, round), RoundedCornerShape(tight, slight, slight, tight)),
        Modifier.weight(1f).fillMaxHeight().semantics { onClick(how) { editor.grab(); true } }, n > 0, colors, null,
        contentPadding = PaddingValues(start = 18.dp, end = 12.dp)) {
        val large = LocalDensity.current.fontScale > LARGE
        Text(words, textAlign = TextAlign.Center, maxLines = if (large) 2 else 1, softWrap = large, autoSize = TextAutoSize.StepBased(10.sp, 16.sp, 0.5.sp),
            style = MaterialTheme.typography.labelLarge.digits.copy(lineHeight = 1.15.em))
    }
    Choices(look, { open ->
        Button(open, ButtonShapes(RoundedCornerShape(slight, round, round, slight), RoundedCornerShape(slight, tight, tight, slight)),
            Modifier.width(48.dp).fillMaxHeight().semantics { contentDescription = choose }, colors = colors, elevation = null, contentPadding = PaddingValues(end = 4.dp)) {
            Icon(Icons.Up, null, Modifier.size(24.dp))
        }
    }) { Options(Marks.quickLengths, editor.quick, { seconds(it) }, editor::take) }
}

/** What can be changed about the open clip. */
@Composable
private fun Tools(editor: Editor, look: Look, modifier: Modifier) {
    val s = editor.editing ?: return
    val back = MaterialTheme.colorScheme.secondaryContainer
    val inner = 6.dp
    val outer = 20.dp
    Row(modifier.height(56.dp), Arrangement.spacedBy(3.dp)) {
        val each = Modifier.weight(1f)
        val all = Modifier.fillMaxSize()
        Slot(stringResource(R.string.player_split), editor::split, each.fillMaxHeight(), stringResource(R.string.player_split_said), icon = Icons.Cut,
            shape = RoundedCornerShape(outer, inner, inner, outer), back = back)
        Choices(look, { open ->
            Slot(stringResource(R.string.player_speed), open, all, stringResource(R.string.player_speed_clip_said, plain(s.pace)), shape = RoundedCornerShape(inner), back = back) {
                Setting(times(s.pace), s.pace == 1.0)
            }
        }, each) { Options(Marks.paces.reversed(), s.pace, { times(it) }) { editor.pace(s.id, it) } }
        Choices(look, { open ->
            Slot(if (s.loudness == 1.0) stringResource(R.string.player_volume) else level(s.loudness), open, all, stringResource(R.string.player_volume_said, level(s.loudness)),
                shape = RoundedCornerShape(inner), back = back) {
                Icon(if (s.loudness == 0.0) Icons.Muted else Icons.Sound, null, Modifier.size(24.dp), if (s.loudness == 1.0) LocalContentColor.current else Tint.yellow)
            }
        }, each) { Options(Marks.levels.reversed(), s.loudness, { level(it) }) { editor.loudness(s.id, it) } }
        Slot(stringResource(R.string.player_remove), { editor.remove(s.id) }, each.fillMaxHeight(), stringResource(R.string.player_remove_said), icon = Icons.Delete,
            shape = RoundedCornerShape(inner, outer, outer, inner), back = back)
    }
}

// The clips

/** The clips so far. Their place is kept free from the start, so nothing jumps when the first one comes. */
@Composable
private fun Strip(editor: Editor, spots: Spots, modifier: Modifier) = AnimatedContent(editor.shots.isEmpty(), modifier.padding(top = 12.dp).fillMaxWidth().height(72.dp),
    { fadeIn() togetherWith fadeOut() using null }, label = "strip") { empty ->
    if (!empty) ReelStrip(editor, spots, Modifier.fillMaxSize().padding(horizontal = 16.dp))
    else Row(Modifier.fillMaxSize().padding(horizontal = 16.dp), Arrangement.Center, Alignment.CenterVertically) {
        val color = MaterialTheme.colorScheme.onSurfaceVariant.copy(alpha = 0.7f)
        Icon(Icons.Clips, null, Modifier.size(18.dp), color)
        Spacer(Modifier.width(8.dp))
        Text(stringResource(R.string.player_empty), color = color, style = MaterialTheme.typography.bodyMedium)
    }
}

/** The clips in a panel at the side, on large screens. */
@Composable
private fun Panel(editor: Editor, spots: Spots, there: Boolean, edges: WindowInsets, open: () -> Float) {
    val shown = animateFloatAsState(if (there) 1f else 0f, MaterialTheme.motionScheme.defaultSpatialSpec(), label = "panel")
    val gone by remember { derivedStateOf { shown.value <= 0f } }
    if (!there && gone) return Box {}
    val way = if (LocalLayoutDirection.current == LayoutDirection.Rtl) -1 else 1
    Surface(Modifier.graphicsLayer { translationX = way * size.width * (1 - min(1f, shown.value)); alpha = open() }.fillMaxHeight(),
        RoundedCornerShape(topStart = 28.dp, bottomStart = 28.dp), MaterialTheme.colorScheme.surfaceContainerLow) {
        ReelList(editor, spots, Modifier.windowInsetsPadding(edges.only(WindowInsetsSides.End + WindowInsetsSides.Vertical)).width(SIDE).fillMaxHeight())
    }
}

// Notes

/** What just happened, or which loud moment this is. */
@Composable
private fun Notes(editor: Editor, mode: Mode, modifier: Modifier) = Box(modifier, Alignment.BottomCenter) {
    val which by remember(editor) { derivedStateOf {
        val r = editor.selection
        if (r == null || r.length > editor.deck.duration * 0.9) -1 else editor.moments.indexOfFirst { it in r }
    } }
    AnimatedVisibility(mode == Mode.CHOOSE && which >= 0 && editor.message == null, enter = fadeIn() + slideInVertically { it / 2 }, exit = fadeOut()) {
        val i = remember { mutableIntStateOf(which) }
        if (which >= 0) i.intValue = which
        Surface(shape = CircleShape, color = MaterialTheme.colorScheme.surfaceContainerHigh, contentColor = MaterialTheme.colorScheme.onSurface) {
            Row(verticalAlignment = Alignment.CenterVertically) {
                RoundButton(Icons.Left, stringResource(R.string.player_loud_previous), { editor.moment(-1) }, enabled = i.intValue > 0)
                Text(stringResource(R.string.player_loud_which, i.intValue + 1, editor.moments.size), style = MaterialTheme.typography.labelLarge.digits)
                RoundButton(Icons.Right, stringResource(R.string.player_loud_next), { editor.moment(1) }, enabled = i.intValue < editor.moments.size - 1)
            }
        }
    }
    MessagePill(editor)
}
