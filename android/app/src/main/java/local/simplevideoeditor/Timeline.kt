package local.simplevideoeditor

import android.net.Uri
import androidx.compose.animation.core.Animatable
import androidx.compose.animation.core.AnimationSpec
import androidx.compose.animation.core.animate
import androidx.compose.animation.core.animateFloatAsState
import androidx.compose.animation.core.tween
import androidx.compose.foundation.gestures.awaitEachGesture
import androidx.compose.foundation.gestures.awaitFirstDown
import androidx.compose.foundation.gestures.calculateCentroid
import androidx.compose.foundation.gestures.calculatePan
import androidx.compose.foundation.gestures.calculateZoom
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.BoxScope
import androidx.compose.foundation.layout.fillMaxHeight
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.offset
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.systemGestureExclusion
import androidx.compose.material3.MaterialTheme
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.Stable
import androidx.compose.runtime.derivedStateOf
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableFloatStateOf
import androidx.compose.runtime.mutableStateMapOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.setValue
import androidx.compose.runtime.snapshotFlow
import androidx.compose.runtime.withFrameNanos
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.drawBehind
import androidx.compose.ui.geometry.CornerRadius
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.geometry.Rect
import androidx.compose.ui.geometry.RoundRect
import androidx.compose.ui.geometry.Size
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.ImageBitmap
import androidx.compose.ui.graphics.Path
import androidx.compose.ui.graphics.StrokeCap
import androidx.compose.ui.graphics.drawscope.DrawScope
import androidx.compose.ui.graphics.drawscope.Stroke
import androidx.compose.ui.graphics.drawscope.clipPath
import androidx.compose.ui.graphics.drawscope.clipRect
import androidx.compose.ui.graphics.graphicsLayer
import androidx.compose.ui.hapticfeedback.HapticFeedback
import androidx.compose.ui.hapticfeedback.HapticFeedbackType
import androidx.compose.ui.input.pointer.PointerInputScope
import androidx.compose.ui.input.pointer.changedToUpIgnoreConsumed
import androidx.compose.ui.input.pointer.pointerInput
import androidx.compose.ui.input.pointer.positionChanged
import androidx.compose.ui.layout.onSizeChanged
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.platform.LocalHapticFeedback
import androidx.compose.ui.platform.LocalResources
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.ProgressBarRangeInfo
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.progressBarRangeInfo
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.semantics.setProgress
import androidx.compose.ui.semantics.stateDescription
import androidx.compose.ui.unit.Dp
import androidx.compose.ui.unit.IntOffset
import androidx.compose.ui.unit.IntSize
import androidx.compose.ui.unit.dp
import kotlin.math.abs
import kotlin.math.ceil
import kotlin.math.exp
import kotlin.math.floor
import kotlin.math.ln
import kotlin.math.max
import kotlin.math.min
import kotlin.math.roundToInt
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Job
import kotlinx.coroutines.coroutineScope
import kotlinx.coroutines.flow.collectLatest
import kotlinx.coroutines.flow.first
import kotlinx.coroutines.launch
import kotlinx.coroutines.withTimeoutOrNull

/** Room at both ends, so that the grips of a clip that fills the strip can still be reached. */
private val EDGE = 24.dp
private val GRIP = 18.dp

/** The stretch of time that the film strip shows. It zooms smoothly from one to the next. */
@Stable
private class Lens(first: Span) {
    var now by mutableStateOf(first)
    /** While a finger is on the strip, it follows at once. */
    var touched by mutableStateOf(false)

    suspend fun go(to: Span, spec: AnimationSpec<Float>) {
        val from = now
        if (touched || from.length <= 0 || to.length <= 0) { now = to; return }
        if (from == to) return
        // Every step of the zoom feels the same, whether it starts at two hours or at ten seconds.
        val a = ln(from.length)
        val b = ln(to.length)
        animate(0f, 1f, animationSpec = spec) { p, _ ->
            val length = exp(a + (b - a) * p)
            val part = if (abs(b - a) < 0.01) p.toDouble() else (from.length - length) / (from.length - to.length)
            val start = from.start + (to.start - from.start) * part
            now = Span(start, start + length)
        }
        now = to
    }
}

/**
 * Which frames of a video of this [length] are in [view], when there is one every [step] seconds. The view can swing a
 * little past both ends, and a video that was just closed has no length at all.
 */
internal fun frames(view: Span, length: Double, step: Double): IntRange =
    if (length <= 0 || step <= 0) IntRange.EMPTY
    else max(0, floor(view.start / step).toInt()) until min(ceil(view.end / step), ceil(length / step - 1e-6)).toInt()

/** Where a moment on the timeline comes from. */
private class Spot(val uri: Uri, val seconds: Double)

private fun Editor.source(t: Double): Spot? {
    val part = deck.parts.lastOrNull { it.start <= t + 1e-6 } ?: return deck.uri?.let { Spot(it, t) }
    return Spot(part.piece.uri, part.piece.start + (t - part.start) * part.pace)
}

/** The frames of the whole video, or of the part around the clip being chosen, with its two edges to drag. */
@Composable
fun FilmStrip(editor: Editor, height: Dp, modifier: Modifier = Modifier, touching: (Boolean) -> Unit = {}) {
    val deck = editor.deck
    val density = LocalDensity.current
    val haptics = LocalHapticFeedback.current
    val motion = MaterialTheme.motionScheme.defaultSpatialSpec<Float>()
    var width by remember { mutableFloatStateOf(0f) }
    val edge = with(density) { EDGE.toPx() }
    val inner = width - 2 * edge
    val whole = Span(0.0, deck.duration)
    val target = if (editor.close) editor.view else whole
    val lens = remember(deck.uri, deck.parts) { Lens(target) }
    LaunchedEffect(lens, target) { lens.go(target, motion) }
    val trimming by remember(editor) { derivedStateOf { editor.selection != null && editor.screen != Screen.Reel } }

    // Frames are laid out on a grid that halves with every zoom step, so those already loaded stay useful.
    val pixels = with(density) { height.roundToPx() }
    val cells = max(1, (inner / (pixels * deck.shape.coerceIn(0.6f, 1.8f))).roundToInt())
    val loaded = remember(deck.uri, deck.parts) { mutableStateMapOf<Long, Cell>() }
    fun step(): Double {
        val base = deck.duration / cells
        val zoom = max(1.0, base / (lens.now.length / cells))
        return base / (1 shl min(24, floor(ln(zoom) / ln(2.0) + 0.3).toInt()))
    }
    val fading = rememberCoroutineScope()
    LaunchedEffect(deck.uri, deck.parts, cells, deck.duration) {
        if (width <= 0 || deck.duration <= 0) return@LaunchedEffect
        // The player gets its decoder first. After that the video chip has time for these.
        withTimeoutOrNull(800) { snapshotFlow { deck.visible || deck.playing }.first { it } }
        snapshotFlow {
            val step = step()
            step to frames(lens.now, deck.duration, step)
        }.collectLatest { (step, places) ->
            coroutineScope {
                for (i in places) {
                    val t = i * step
                    val key = (t * 1000).toLong()
                    if (key in loaded) continue
                    launch {
                        val spot = editor.source(t) ?: return@launch
                        // Close together, only the exact frames differ from each other.
                        val image = editor.frames.at(spot.uri, spot.seconds, pixels, exact = step < 3) ?: return@launch
                        val cell = Cell(image)
                        loaded[key] = cell
                        fading.launch { cell.shown.animateTo(1f, tween(200)) }
                    }
                }
            }
            if (loaded.size > 150) for (k in loaded.keys.sortedByDescending { abs(it / 1000.0 - lens.now.start) }.take(loaded.size - 110)) loaded.remove(k)
        }
    }

    // The sound under the frames, to cut by ear as well.
    val sound = remember(deck.uri) { deck.uri?.let { Waveform(editor.waves, it) } }
    if (sound != null && trimming && inner > 0 && deck.duration > 0) LaunchedEffect(sound, inner, deck.duration) {
        val least = with(density) { Waveform.LEAST.toPx() }
        sound.follow(deck.duration, { if (editor.close) editor.view else Span(0.0, deck.duration) }) { Levels.grain(inner / (lens.now.length * Levels.RATE), least) }
    }

    fun x(t: Double) = edge + ((t - lens.now.start) / lens.now.length * inner).toFloat()
    fun time(x: Float) = lens.now.start + (x - edge) / inner * lens.now.length

    val framed by animateFloatAsState(if (trimming) 1f else 0f, MaterialTheme.motionScheme.defaultEffectsSpec(), label = "frame")
    val dark = MaterialTheme.colorScheme.surfaceContainerHigh
    Box(modifier.fillMaxWidth().height(height + 8.dp).onSizeChanged { width = it.width.toFloat() }.systemGestureExclusion()
        .pointerInput(editor, lens, inner) { if (inner > 0) coroutineScope { touch(editor, lens, haptics, this, ::x, ::time, inner, touching) } }) {
        Box(Modifier.fillMaxSize().graphicsLayer().drawBehind {
            if (inner <= 0 || deck.duration <= 0) return@drawBehind
            val top = 4.dp.toPx()
            val tall = size.height - 2 * top
            val left = max(edge - 1, x(0.0))
            val right = min(size.width - edge + 1, x(deck.duration))
            val round = CornerRadius(12.dp.toPx())
            val slight = CornerRadius(4.dp.toPx())
            val outline = Path().apply {
                // In the reel every clip is a piece of its own.
                val joints = deck.parts.drop(1).map { x(it.start) }.filter { it > left && it < right }
                for ((i, a) in (listOf(left) + joints).withIndex()) {
                    val first = i == 0
                    val last = i == joints.size
                    val from = if (first) a else a + 1.5.dp.toPx()
                    val to = max(from, if (last) right else joints[i] - 1.5.dp.toPx())
                    addRoundRect(RoundRect(Rect(from, top, to, top + tall), if (first) round else slight, if (last) round else slight, if (last) round else slight, if (first) round else slight))
                }
            }
            clipPath(outline) {
                drawRect(dark, Offset(left, top), Size(right - left, tall))
                val step = step()
                for (i in frames(lens.now, deck.duration, step)) {
                    val a = x(i * step)
                    val b = x((i + 1) * step)
                    val place = Rect(a, top, b + 0.5f, top + tall)
                    val cell = loaded[(i * step * 1000).toLong()]
                    // Until the right frame is there, the nearest one stands in for it.
                    if (cell == null || cell.shown.value < 1) loaded.filter { it.value !== cell && it.value.shown.value == 1f }.minByOrNull { abs(it.key - i * step * 1000) }?.let { fill(it.value.image, place, 1f) }
                    if (cell != null) fill(cell.image, place, cell.shown.value)
                }
                sound?.run { draw(lens.now, edge, size.width - edge, top + tall, framed) }
                // What is already in the highlights.
                for (r in editor.taken) {
                    val a = x(r.start)
                    val b = x(r.end)
                    if (b > left && a < right) drawRect(Tint.clip, Offset(a, top + tall - 3.dp.toPx()), Size(max(2.dp.toPx(), b - a), 3.dp.toPx()))
                }
                val range = editor.selection
                if (range != null && framed > 0) {
                    val shade = Color.Black.copy(alpha = 0.62f * framed)
                    drawRect(shade, Offset(left, top), Size(max(0f, x(range.start) - left), tall))
                    drawRect(shade, Offset(x(range.end), top), Size(max(0f, right - x(range.end)), tall))
                }
            }
            val range = editor.selection
            if (range != null && framed > 0) clipRect(edge - GRIP.toPx() - 1, 0f, size.width - edge + GRIP.toPx() + 1, size.height) { frame(x(range.start), x(range.end), top, tall, framed) }
        })
        Playhead { x(deck.time).takeIf { inner > 0 && it in edge - 2..size.width - edge + 2 } }
        if (trimming) {
            Edge(editor, start = true) { x(it) }
            Edge(editor, start = false) { x(it) }
        }
    }
}

/** A frame on the strip. It fades in once it is loaded. */
private class Cell(val image: ImageBitmap) { val shown = Animatable(0f) }

private fun DrawScope.fill(image: ImageBitmap, place: Rect, shown: Float) {
    val scale = max(place.width / image.width, place.height / image.height)
    val w = min(image.width.toFloat(), place.width / scale)
    val h = min(image.height.toFloat(), place.height / scale)
    drawImage(image, IntOffset(((image.width - w) / 2).toInt(), ((image.height - h) / 2).toInt()), IntSize(max(1, w.toInt()), max(1, h.toInt())),
        IntOffset(place.left.roundToInt(), place.top.roundToInt()), IntSize(ceil(place.width).toInt() + 1, place.height.roundToInt()), shown)
}

/** The yellow frame around the clip. Its grips are outside, so they never cover the clip's own frames. */
private fun DrawScope.frame(a: Float, b: Float, top: Float, tall: Float, shown: Float) {
    val grip = GRIP.toPx() * shown
    val line = 3.dp.toPx()
    val round = CornerRadius(12.dp.toPx())
    val color = Tint.yellow
    val path = Path().apply {
        addRoundRect(RoundRect(a - grip, top - line, b + grip, top + tall + line, round))
        addRoundRect(RoundRect(a, top, b, top + tall, CornerRadius(3.dp.toPx())))
        fillType = androidx.compose.ui.graphics.PathFillType.EvenOdd
    }
    drawPath(path, color, alpha = shown)
    val mark = tall * 0.32f
    val middle = top + tall / 2
    for (x in listOf(a - grip / 2, b + grip / 2)) drawLine(Tint.ink, Offset(x, middle - mark / 2), Offset(x, middle + mark / 2), 2.5.dp.toPx(), StrokeCap.Round, alpha = shown)
}

/** Drawn on its own, so nothing else has to be redrawn while the video plays. */
@Composable
private fun BoxScope.Playhead(at: DrawScope.() -> Float?) = Box(Modifier.matchParentSize().graphicsLayer().drawBehind {
    val x = at() ?: return@drawBehind
    drawLine(Color.Black.copy(alpha = 0.45f), Offset(x, 1.dp.toPx()), Offset(x, size.height - 1.dp.toPx()), 5.dp.toPx(), StrokeCap.Round)
    drawLine(Color.White, Offset(x, 2.dp.toPx()), Offset(x, size.height - 2.dp.toPx()), 3.dp.toPx(), StrokeCap.Round)
})

/** An edge of the clip, for people who don't see or can't drag it. */
@Composable
private fun Edge(editor: Editor, start: Boolean, x: (Double) -> Float) {
    val deck = editor.deck
    val name = stringResource(if (start) R.string.clip_start else R.string.clip_end)
    fun at() = editor.selection?.let { if (start) it.start else it.end } ?: 0.0
    Box(Modifier.offset { IntOffset((x(at()) - if (start) 32.dp.toPx() else 0f).roundToInt(), 0) }.width(32.dp).fillMaxHeight().semantics {
        val at = at()
        contentDescription = name
        stateDescription = clock(at, tenths = true)
        progressBarRangeInfo = ProgressBarRangeInfo(at.toFloat(), 0f..deck.duration.toFloat().coerceAtLeast(0.1f), 0)
        setProgress { to ->
            val range = editor.selection ?: return@setProgress false
            // Screen readers ask for a twentieth of the video at a time, which is far too much here.
            val by = if (to > at) 0.1 else -0.1
            if (start) editor.select(at + by, range.end) else editor.select(range.start, at + by)
            deck.seek(if (start) editor.selection!!.start else editor.selection!!.end - 1 / deck.fps)
            editor.follow()
            true
        }
    })
}

/** One finger scrubs or drags an edge, two zoom. Near the ends, the strip moves along. */
private suspend fun PointerInputScope.touch(
    editor: Editor, lens: Lens, haptics: HapticFeedback, scope: CoroutineScope, x: (Double) -> Float, time: (Float) -> Double, inner: Float,
    touching: (Boolean) -> Unit,
) = awaitEachGesture {
    val deck = editor.deck
    val edge = EDGE.toPx()
    val down = awaitFirstDown()
    if (deck.duration <= 0) return@awaitEachGesture
    val range = editor.selection.takeIf { editor.screen != Screen.Reel }
    val a = range?.let { x(it.start) } ?: 0f
    val b = range?.let { x(it.end) } ?: 0f
    val inside = min(14.dp.toPx(), (b - a) / 3)
    val grip = when {
        range == null -> 0
        down.position.x in a - 30.dp.toPx()..a + inside -> -1
        down.position.x in b - inside..b + 30.dp.toPx() -> 1
        else -> 0
    }
    val held = down.position.x - if (grip < 0) a else b
    val before = deck.moment
    val wasPlaying = deck.playing
    var finger = down.position.x
    var pinching = false
    var limit = false
    lens.touched = true
    touching(true)
    deck.scrub(true)
    if (grip != 0) haptics.performHapticFeedback(HapticFeedbackType.GestureThresholdActivate)

    fun update() {
        if (pinching) return
        if (grip == 0) return deck.seek(time(finger.coerceIn(edge, edge + inner)), slack = min(2.0, lens.now.length / inner * 4).takeIf { it > 0.05 } ?: 0.0)
        val now = editor.selection ?: return
        val t = time(finger - held)
        if (grip < 0) editor.select(min(t, now.end - Marks.SHORTEST), now.end, final = false)
        else editor.select(now.start, max(t, now.start + Marks.SHORTEST), final = false)
        val r = editor.selection!!
        // The end isn't part of the clip any more, so its last frame is the one to look at.
        val edgeTime = if (grip < 0) r.start else r.end - 1 / deck.fps
        deck.seek(edgeTime)
        val stuck = if (grip < 0) r.start <= 0.0 || r.length <= Marks.SHORTEST + 1e-6 else r.end >= deck.duration - 1e-6 || r.length <= Marks.SHORTEST + 1e-6
        if (stuck && !limit) haptics.performHapticFeedback(HapticFeedbackType.SegmentTick)
        limit = stuck
    }
    update()
    // Holding a finger near an end carries on in that direction.
    val drift: Job? = if (!editor.close) null else scope.launch {
        var last = withFrameNanos { it }
        while (true) {
            val now = withFrameNanos { it }
            val seconds = (now - last) / 1e9
            last = now
            val zone = 30.dp.toPx()
            val over = when {
                finger < edge + zone -> (finger - edge - zone) / zone
                finger > edge + inner - zone -> (finger - edge - inner + zone) / zone
                else -> 0f
            }.coerceIn(-1.5f, 1.5f)
            if (over == 0f || pinching || finger == down.position.x) continue
            editor.pan(over * abs(over) * seconds * editor.view.length * 0.9)
            lens.now = editor.view
            update()
        }
    }
    try {
        while (true) {
            val event = awaitPointerEvent()
            val touching = event.changes.filter { it.pressed }
            if (touching.isEmpty() || event.changes.any { it.id == down.id && it.changedToUpIgnoreConsumed() } && touching.size < 1) break
            if (touching.size > 1 && grip == 0) {
                // The first finger was only the beginning of this, not a wish to go there.
                if (!pinching) { pinching = true; lens.touched = false; deck.seek(before) }
                val middle = time(event.calculateCentroid(useCurrent = false).x)
                editor.zoom(event.calculateZoom().toDouble(), middle)
                editor.pan(-event.calculatePan().x / inner * editor.view.length)
                // From a whole match to a close-up is a long way, so that one is shown.
                val next = if (editor.close) editor.view else Span(0.0, deck.duration)
                if (abs(ln(next.length / lens.now.length)) < 0.7) lens.now = next
                event.changes.forEach { it.consume() }
            } else if (!pinching) {
                val change = touching[0]
                if (change.positionChanged()) { finger = change.position.x; update(); change.consume() }
            }
        }
    } finally {
        drift?.cancel()
        lens.touched = false
        touching(false)
        deck.scrub(false)
        val r = editor.selection
        when {
            grip != 0 && r != null -> {
                editor.select(r.start, r.end)
                deck.seek(if (grip < 0) r.start else r.end - 1 / deck.fps)
                editor.follow()
                haptics.performHapticFeedback(HapticFeedbackType.GestureEnd)
            }
            pinching -> if (wasPlaying) deck.play()
            else -> { deck.seek(deck.time); if (wasPlaying) deck.play() }
        }
    }
}

/** The whole video at a glance: how loud it is, where the clips and loud moments are, and what is on screen now. */
@Composable
fun PositionBar(editor: Editor, height: Dp, modifier: Modifier = Modifier, touching: (Boolean) -> Unit = {}) {
    val deck = editor.deck
    val haptics = LocalHapticFeedback.current
    val density = LocalDensity.current
    val risen by animateFloatAsState(if (editor.levels?.isNotEmpty() == true) 1f else 0f, MaterialTheme.motionScheme.slowSpatialSpec(), label = "sound")
    var touched by remember { mutableStateOf(false) }
    val thick by animateFloatAsState(if (touched) 1f else 0f, MaterialTheme.motionScheme.fastSpatialSpec(), label = "touch")
    val name = stringResource(R.string.position)
    val words = LocalResources.current
    val second by remember(deck) { derivedStateOf { deck.time.roundToInt() } }
    var size by remember { mutableStateOf(Size.Zero) }
    val edge = with(density) { EDGE.toPx() }
    fun x(t: Double) = edge + (t / deck.duration * (size.width - 2 * edge)).toFloat()

    // The shape only changes with the sound and the size. It is drawn in several colours, but never again for every frame of the video.
    val heights by remember(editor, density) { derivedStateOf { loudness(editor.levels, ((size.width - 2 * edge) / (4 * density.density)).toInt()) } }
    val shape by remember(editor, density) {
        derivedStateOf {
            val track = (5 + 2 * thick) * density.density
            if (size.width <= 2 * edge || deck.duration <= 0) Path()
            else if (risen > 0.01f && heights.isNotEmpty()) bars(heights, risen, edge, size, track, 2.5f * density.density)
            else pieces(deck.parts.drop(1).map { x(it.start) }, edge, size, track, 1.5f * density.density)
        }
    }

    Box(modifier.fillMaxWidth().height(height).onSizeChanged { size = Size(it.width.toFloat(), it.height.toFloat()) }.systemGestureExclusion()
        .semantics {
            contentDescription = name
            stateDescription = words.getString(R.string.player_time, clock(second.toDouble()), clock(deck.duration))
            progressBarRangeInfo = ProgressBarRangeInfo(second.toFloat(), 0f..deck.duration.toFloat().coerceAtLeast(0.1f), 0)
            setProgress { deck.seek(it.toDouble()); true }
        }
        .pointerInput(editor) {
            awaitEachGesture {
                val down = awaitFirstDown()
                val inner = this.size.width - 2 * EDGE.toPx()
                if (deck.duration <= 0 || inner <= 0) return@awaitEachGesture
                val wasPlaying = deck.playing
                touched = true
                touching(true)
                deck.scrub(true)
                var before = deck.time
                val marks = editor.landmarks
                fun to(x: Float) {
                    val t = ((x - EDGE.toPx()) / inner).coerceIn(0f, 1f) * deck.duration
                    if (marks.any { it in min(before, t)..max(before, t) }) haptics.performHapticFeedback(HapticFeedbackType.SegmentFrequentTick)
                    before = t
                    deck.seek(t, slack = min(2.0, deck.duration / inner * 2.dp.toPx()).takeIf { it > 0.05 } ?: 0.0)
                }
                to(down.position.x)
                down.consume()
                try {
                    while (true) {
                        val change = awaitPointerEvent().changes.firstOrNull { it.id == down.id } ?: break
                        if (!change.pressed) break
                        if (change.positionChanged()) { to(change.position.x); change.consume() }
                    }
                } finally {
                    touched = false
                    touching(false)
                    deck.scrub(false)
                    deck.seek(deck.time)
                    if (wasPlaying) deck.play()
                    editor.lookAt(deck.time)
                }
            }
        }) {
        Box(Modifier.fillMaxSize().graphicsLayer().drawBehind { drawPath(shape, Color.White.copy(alpha = 0.26f)) })
        // The same in white, for what has been played. Its window moves along, and the drawing stays where it is.
        fun left() = if (deck.duration > 0) size.width - x(deck.time) else size.width
        Box(Modifier.fillMaxSize().graphicsLayer { clip = true; translationX = -left() }) {
            Box(Modifier.fillMaxSize().graphicsLayer { translationX = left() }.drawBehind { drawPath(shape, Color.White.copy(alpha = 0.92f)) })
        }
        Box(Modifier.fillMaxSize().graphicsLayer().drawBehind {
            if (deck.duration <= 0) return@drawBehind
            fun paint(r: Span, color: Color) = clipRect(x(r.start), 0f, max(x(r.end), x(r.start) + 3.dp.toPx())) { drawPath(shape, color) }
            for (r in editor.taken) paint(r, Tint.clip)
            if (deck.parts.isEmpty()) editor.selection?.let { paint(it, Tint.yellow) }
            if (editor.close && editor.view.length < deck.duration * 0.95) {
                // Which part the strip shows.
                val a = x(editor.view.start)
                val b = max(x(editor.view.end), a + 8.dp.toPx())
                drawRoundRect(Color.White.copy(alpha = 0.55f), Offset(a, 1.dp.toPx()), Size(b - a, this.size.height - 2.dp.toPx()), CornerRadius(6.dp.toPx()), Stroke(1.5.dp.toPx()))
            }
            for (m in editor.moments) drawCircle(Tint.yellow, 2.5.dp.toPx(), Offset(x(m), 3.dp.toPx()))
        })
        Playhead { x(deck.time).takeIf { deck.duration > 0 } }
    }
}

/** The loudest sound in each of [n] parts, from 0 to 1. */
private fun loudness(levels: FloatArray?, n: Int): FloatArray {
    if (levels == null || levels.isEmpty() || n < 1) return FloatArray(0)
    return FloatArray(n) { i ->
        val from = (i.toLong() * levels.size / n).toInt()
        val to = max(from + 1, ((i + 1).toLong() * levels.size / n).toInt()).coerceAtMost(levels.size)
        var most = -80f
        for (j in from until to) most = max(most, levels[j])
        ((most + 55) / 45).coerceIn(0f, 1f).let { it * it }
    }
}

private fun bars(heights: FloatArray, risen: Float, edge: Float, size: Size, track: Float, wide: Float) = Path().apply {
    val middle = size.height / 2
    for (i in heights.indices) {
        val h = max(track, track + (size.height * 0.78f - track) * heights[i] * risen)
        val x = edge + (i + 0.5f) * (size.width - 2 * edge) / heights.size
        addRoundRect(RoundRect(x - wide / 2, middle - h / 2, x + wide / 2, middle + h / 2, CornerRadius(wide / 2)))
    }
}

/** A plain line, with gaps where one clip ends and the next begins. */
private fun pieces(joints: List<Float>, edge: Float, size: Size, track: Float, room: Float) = Path().apply {
    val middle = size.height / 2
    val end = size.width - edge
    var a = edge
    for (j in joints + end) {
        val b = if (j == end) j else j - room
        if (b > a) addRoundRect(RoundRect(a, middle - track / 2, b, middle + track / 2, CornerRadius(track / 2)))
        a = j + room
    }
}
