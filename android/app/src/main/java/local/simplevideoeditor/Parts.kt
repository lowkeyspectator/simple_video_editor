package local.simplevideoeditor

import android.net.Uri
import android.os.Handler
import android.os.Looper
import android.view.PixelCopy
import android.view.SurfaceView
import androidx.activity.compose.LocalOnBackPressedDispatcherOwner
import androidx.compose.animation.AnimatedContent
import androidx.compose.animation.SizeTransform
import androidx.compose.animation.core.animateFloatAsState
import androidx.compose.animation.fadeIn
import androidx.compose.animation.fadeOut
import androidx.compose.animation.scaleIn
import androidx.compose.animation.scaleOut
import androidx.compose.animation.slideInHorizontally
import androidx.compose.animation.slideInVertically
import androidx.compose.animation.slideOutHorizontally
import androidx.compose.animation.slideOutVertically
import androidx.compose.animation.togetherWith
import androidx.compose.foundation.Image
import androidx.compose.foundation.interaction.InteractionSource
import androidx.compose.foundation.interaction.collectIsPressedAsState
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.layout.widthIn
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.text.TextAutoSize
import androidx.compose.material3.Button
import androidx.compose.material3.ButtonDefaults
import androidx.compose.material3.DropdownMenu
import androidx.compose.material3.DropdownMenuItem
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.FilledIconButton
import androidx.compose.material3.HorizontalDivider
import androidx.compose.material3.Icon
import androidx.compose.material3.IconButtonDefaults
import androidx.compose.material3.LocalContentColor
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.MenuDefaults
import androidx.compose.material3.PlainTooltip
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.material3.TooltipAnchorPosition
import androidx.compose.material3.TooltipBox
import androidx.compose.material3.TooltipDefaults
import androidx.compose.material3.rememberTooltipState
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberUpdatedState
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.scale
import androidx.compose.ui.geometry.Rect
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.ImageBitmap
import androidx.compose.ui.graphics.asImageBitmap
import androidx.compose.ui.graphics.graphicsLayer
import androidx.compose.ui.graphics.vector.ImageVector
import androidx.compose.ui.layout.ContentScale
import androidx.compose.ui.layout.LayoutCoordinates
import androidx.compose.ui.layout.onPlaced
import androidx.compose.ui.layout.onSizeChanged
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.LiveRegionMode
import androidx.compose.ui.semantics.liveRegion
import androidx.compose.ui.semantics.selected
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.Dp
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.core.graphics.createBitmap
import java.text.NumberFormat
import kotlin.coroutines.resume
import kotlin.math.max
import kotlin.math.roundToInt
import kotlinx.coroutines.delay
import kotlinx.coroutines.suspendCancellableCoroutine

/** Beyond this, letters are so large that things have to be arranged differently. */
const val LARGE = 1.3f

// Buttons

/** The one thing most people want to do next. */
@Composable
fun MainButton(text: String, onClick: () -> Unit, modifier: Modifier = Modifier, icon: ImageVector? = null, enabled: Boolean = true) =
    WordButton(text, onClick, modifier, icon, enabled, Tint.yellow, Tint.ink)

@Composable
fun QuietButton(text: String, onClick: () -> Unit, modifier: Modifier = Modifier, icon: ImageVector? = null, enabled: Boolean = true) =
    WordButton(text, onClick, modifier, icon, enabled, MaterialTheme.colorScheme.secondaryContainer, MaterialTheme.colorScheme.onSecondaryContainer)

@Composable
private fun WordButton(text: String, onClick: () -> Unit, modifier: Modifier, icon: ImageVector?, enabled: Boolean, back: Color, front: Color) =
    Button(onClick, ButtonDefaults.shapesFor(56.dp), modifier.heightIn(min = 56.dp), enabled,
        ButtonDefaults.buttonColors(containerColor = back, contentColor = front), elevation = null,
        contentPadding = PaddingValues(horizontal = 16.dp, vertical = 8.dp)) {
        if (icon != null) { Icon(icon, null, Modifier.size(22.dp)); Spacer(Modifier.width(8.dp)) }
        // Long words and large letters shrink a little rather than being cut off.
        Text(text, maxLines = 1, softWrap = false, overflow = TextOverflow.Ellipsis,
            autoSize = TextAutoSize.StepBased(11.sp, 16.sp, 0.5.sp), style = MaterialTheme.typography.labelLarge)
    }

/** A button without words. Holding a finger or the mouse on it tells what it does. */
@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun RoundButton(
    icon: ImageVector, label: String, onClick: () -> Unit, modifier: Modifier = Modifier, size: Dp = 48.dp, iconSize: Dp = 24.dp,
    enabled: Boolean = true, back: Color = Color.Transparent, front: Color = LocalContentColor.current, tip: Boolean = true,
) {
    val button = @Composable {
        FilledIconButton(onClick, IconButtonDefaults.shapes(CircleShape, RoundedCornerShape(size * 0.28f)), modifier.size(size), enabled,
            IconButtonDefaults.filledIconButtonColors(containerColor = back, contentColor = front,
                disabledContainerColor = if (back == Color.Transparent) back else back.copy(alpha = 0.4f), disabledContentColor = front.copy(alpha = 0.35f))) {
            Icon(icon, label, Modifier.size(iconSize))
        }
    }
    if (tip) TooltipBox(TooltipDefaults.rememberTooltipPositionProvider(TooltipAnchorPosition.Above), { PlainTooltip { Text(label) } },
        rememberTooltipState()) { button() }
    else button()
}

/** Calls [step] once for a tap, and again and again while held. [holding] tells when that begins and ends. */
@Composable
fun repeating(interaction: InteractionSource, holding: (Boolean) -> Unit = {}, step: () -> Unit): () -> Unit {
    val pressed by interaction.collectIsPressedAsState()
    val latest by rememberUpdatedState(step)
    var held by remember { mutableStateOf(false) }
    LaunchedEffect(pressed) {
        if (!pressed) return@LaunchedEffect
        held = false
        delay(420)
        held = true
        holding(true)
        try { while (true) { latest(); delay(70) } } finally { holding(false) }
    }
    return { if (!held) latest(); held = false }
}

// Numbers

/** A number without needless zeros: 0.5, 1, 1.25 */
fun plain(v: Number): String = NumberFormat.getNumberInstance().apply { maximumFractionDigits = 2; isGroupingUsed = false }.format(v)

fun times(speed: Number) = "${plain(speed)}×"

/** How long a clip is: "3.4 s", or "1:05" from a minute on. */
@Composable
fun length(seconds: Double) = if (seconds < 59.95) stringResource(R.string.seconds, plain((seconds * 10).roundToInt() / 10.0)) else clock(seconds)

// Menus

/** What a menu can show. Each of its pages is one of these: the first, or the choices behind the line called [page]. */
class MenuScope(private val page: String?, private val turn: (String?) -> Unit, val close: () -> Unit) {
    @Composable
    fun Item(icon: ImageVector?, text: String, enabled: Boolean = true, danger: Boolean = false, onClick: () -> Unit) {
        if (page != null) return
        val color = if (danger) MaterialTheme.colorScheme.error else MaterialTheme.colorScheme.onSurface
        DropdownMenuItem({ Text(text, style = MaterialTheme.typography.bodyLarge) }, { close(); onClick() },
            leadingIcon = icon?.let { { Icon(it, null) } }, enabled = enabled,
            colors = MenuDefaults.itemColors(textColor = color, leadingIconColor = if (danger) color else MaterialTheme.colorScheme.onSurfaceVariant))
    }

    /** One line that shows the current choice and opens the list of others. */
    @Composable
    fun <T> Choice(icon: ImageVector?, title: String, options: List<T>, now: T, label: @Composable (T) -> String, pick: (T) -> Unit) {
        if (page != null && page != title) return
        if (page == null) DropdownMenuItem({ Text(title, style = MaterialTheme.typography.bodyLarge) }, { turn(title) },
            leadingIcon = icon?.let { { Icon(it, null) } },
            trailingIcon = {
                Row(verticalAlignment = Alignment.CenterVertically) {
                    Text(label(now), color = MaterialTheme.colorScheme.onSurfaceVariant, style = MaterialTheme.typography.bodyMedium)
                    Icon(Icons.Right, null)
                }
            })
        else {
            DropdownMenuItem({ Text(title, style = MaterialTheme.typography.titleSmall) }, { turn(null) }, leadingIcon = { Icon(Icons.Left, stringResource(R.string.back)) })
            HorizontalDivider(Modifier.padding(horizontal = 12.dp, vertical = 4.dp))
            Options(options, now, label, pick)
        }
    }

    @Composable
    fun <T> Options(options: List<T>, now: T, label: @Composable (T) -> String, pick: (T) -> Unit) = options.forEach {
        DropdownMenuItem({ Text(label(it), style = MaterialTheme.typography.bodyLarge.digits) }, { close(); pick(it) },
            modifier = Modifier.semantics { selected = it == now },
            leadingIcon = { if (it == now) Icon(Icons.Check, null, tint = MaterialTheme.colorScheme.primary) })
    }
}

@Composable
fun Menu(open: Boolean, onClose: () -> Unit, modifier: Modifier = Modifier, content: @Composable MenuScope.() -> Unit) {
    DropdownMenu(open, onClose, modifier.widthIn(min = 200.dp), shape = MaterialTheme.shapes.large, containerColor = MaterialTheme.colorScheme.surfaceContainerHigh) {
        var page by remember { mutableStateOf<String?>(null) }
        // No page is narrower than those before it, or the menu would twitch when one of them is gone.
        var wide by remember { mutableStateOf(0.dp) }
        val density = LocalDensity.current
        // This has to turn them. With animateContentSize, Android 10 never draws the menu.
        AnimatedContent(page, Modifier.widthIn(min = wide).onSizeChanged { wide = max(wide, with(density) { it.width.toDp() }) }, {
            val way = if (targetState == null) -1 else 1
            (fadeIn() + slideInHorizontally { way * it / 3 }) togetherWith (fadeOut() + slideOutHorizontally { -way * it / 3 }) using SizeTransform(clip = false)
        }, label = "page") { p -> Column { MenuScope(p, { page = it }, onClose).content() } }
    }
}

/** A button that opens a menu. */
@Composable
fun MenuButton(icon: ImageVector, label: String, modifier: Modifier = Modifier, front: Color = LocalContentColor.current, content: @Composable MenuScope.() -> Unit) = Box(modifier) {
    var open by remember { mutableStateOf(false) }
    RoundButton(icon, label, { open = true }, front = front)
    Menu(open, { open = false }, content = content)
}

// Messages

/** Says what just happened, with a way to take it back. */
@Composable
fun MessagePill(editor: Editor, modifier: Modifier = Modifier) = AnimatedContent(editor.message, modifier, {
    val motion = 24
    (fadeIn() + slideInVertically { motion * 3 } + scaleIn(initialScale = 0.9f)) togetherWith (fadeOut() + slideOutVertically { motion } + scaleOut(targetScale = 0.95f)) using
        SizeTransform(clip = false)
}, Alignment.BottomCenter, label = "message") { m ->
    if (m != null) Surface(shape = RoundedCornerShape(26.dp), color = MaterialTheme.colorScheme.inverseSurface, contentColor = MaterialTheme.colorScheme.inverseOnSurface,
        shadowElevation = 6.dp, modifier = Modifier.padding(horizontal = 16.dp).semantics { liveRegion = LiveRegionMode.Polite }) {
        Row(Modifier.heightIn(min = 48.dp).padding(start = 20.dp, end = if (m.actions.isEmpty()) 20.dp else 6.dp), Arrangement.spacedBy(2.dp), Alignment.CenterVertically) {
            Text(m.text, Modifier.weight(1f, fill = false).padding(vertical = 10.dp), style = MaterialTheme.typography.bodyMedium)
            for (a in m.actions) TextButton(a.run, colors = ButtonDefaults.textButtonColors(contentColor = MaterialTheme.colorScheme.inversePrimary)) { Text(stringResource(a.label)) }
        }
    }
}

// Pictures

/** One frame of a video, as soon as it is there. */
@Composable
fun still(frames: Frames, uri: Uri?, seconds: Double, height: Int, exact: Boolean = true): ImageBitmap? {
    var image by remember(uri, seconds, height) { mutableStateOf(uri?.let { frames.known(it, seconds, height, exact) }) }
    if (image == null && uri != null) LaunchedEffect(uri, seconds, height) { image = frames.at(uri, seconds, height, exact) }
    return image
}

@Composable
fun poster(frames: Frames, v: Video, height: Int): ImageBitmap? {
    val uri = remember(v.uri) { Uri.parse(v.uri) }
    var image by remember(v.uri, height) { mutableStateOf(frames.knownPoster(uri, height)) }
    if (image == null) LaunchedEffect(v.uri, height) { image = frames.poster(uri, v.size, v.duration, height) }
    return image
}

/** Fills its space with a picture, which fades in unless it was there already. */
@Composable
fun Picture(image: ImageBitmap?, modifier: Modifier = Modifier, label: String? = null) {
    val before = remember { image != null }
    val shown by animateFloatAsState(if (image != null) 1f else 0f, MaterialTheme.motionScheme.defaultEffectsSpec(), label = "picture")
    if (image != null) Image(image, label, modifier.graphicsLayer { alpha = if (before) 1f else shown }, contentScale = ContentScale.Crop)
    else Box(modifier)
}

/** A few words on top of a picture. */
@Composable
fun Tag(text: String, modifier: Modifier = Modifier, back: Color = Color.Black.copy(alpha = 0.62f), front: Color = Color.White, icon: ImageVector? = null) =
    Surface(modifier, RoundedCornerShape(8.dp), back, front) {
        Row(Modifier.padding(horizontal = 6.dp, vertical = 2.dp), Arrangement.spacedBy(3.dp), Alignment.CenterVertically) {
            if (icon != null) Icon(icon, null, Modifier.size(13.dp))
            Text(text, style = MaterialTheme.typography.labelMedium.digits, maxLines = 1)
        }
    }

/** What the back button of the phone does. */
@Composable
fun goBack(): () -> Unit {
    val owner = LocalOnBackPressedDispatcherOwner.current
    return { owner?.onBackPressedDispatcher?.onBackPressed() }
}

// Touch

/** Gives a little under the finger. */
@Composable
fun Modifier.springy(interaction: InteractionSource, down: Float = 0.96f): Modifier {
    val pressed by interaction.collectIsPressedAsState()
    val scale by animateFloatAsState(if (pressed) down else 1f, MaterialTheme.motionScheme.fastSpatialSpec(), label = "press")
    return graphicsLayer { scaleX = scale; scaleY = scale }
}

/** Remembers where things are on screen, so that one can grow out of another. */
class Spots {
    private val places = HashMap<String, LayoutCoordinates>()
    /** Where the video plays, for taking a picture of what is on screen. */
    var video: SurfaceView? = null

    fun put(key: String, place: LayoutCoordinates) { places[key] = place }

    private fun place(key: String): LayoutCoordinates? {
        val place = places[key] ?: return null
        if (!place.isAttached) { places.remove(key); return null }
        return place
    }

    /** Where [key] is inside [frame], as if nothing around them was moved or scaled. */
    fun rect(key: String, frame: String): Rect? {
        val inner = place(key) ?: return null
        return place(frame)?.localBoundingBoxOf(inner, clipBounds = false)?.takeIf { it.width > 0 && it.height > 0 }
    }

    /** What the video shows right now. */
    suspend fun picture(height: Int): ImageBitmap? {
        val view = video?.takeIf { it.isAttachedToWindow && it.holder.surface.isValid && it.width > 0 && it.height > 0 } ?: return null
        val image = createBitmap(max(1, view.width * height / view.height), height)
        return suspendCancellableCoroutine { waiting ->
            runCatching {
                PixelCopy.request(view, image, { waiting.resume(if (it == PixelCopy.SUCCESS) image.asImageBitmap() else null) }, Handler(Looper.getMainLooper()))
            }.onFailure { waiting.resume(null) }
        }
    }
}

fun Modifier.spot(spots: Spots, key: String) = onPlaced { spots.put(key, it) }
