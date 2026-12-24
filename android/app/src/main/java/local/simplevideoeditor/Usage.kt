package local.simplevideoeditor

import android.content.Context
import android.net.TrafficStats
import android.os.Build
import android.os.Debug
import android.os.Process
import android.os.SystemClock
import android.os.health.SystemHealthManager
import android.text.format.Formatter
import androidx.compose.animation.Crossfade
import androidx.compose.animation.core.Animatable
import androidx.compose.animation.core.Easing
import androidx.compose.animation.core.animateFloatAsState
import androidx.compose.animation.core.tween
import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.BoxScope
import androidx.compose.foundation.layout.BoxWithConstraints
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.Immutable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.Stable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.alpha
import androidx.compose.ui.draw.clip
import androidx.compose.ui.draw.drawBehind
import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.graphics.Path
import androidx.compose.ui.graphics.graphicsLayer
import androidx.compose.ui.graphics.luminance
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.platform.LocalWindowInfo
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.clearAndSetSemantics
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.text.TextStyle
import androidx.compose.ui.text.rememberTextMeasurer
import androidx.compose.ui.text.style.LineBreak
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.unit.Dp
import androidx.compose.ui.unit.dp
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.compose.LocalLifecycleOwner
import androidx.lifecycle.repeatOnLifecycle
import kotlin.math.floor
import kotlin.math.max
import kotlin.math.roundToInt
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.coroutineScope
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock
import kotlinx.coroutines.withContext

/** What the app takes of the phone right now. */
class Usage(
    /** Bytes. */
    val memory: Long,
    /** Of all processor cores together, from 0 to 1. Android's own video encoder works outside of the app and isn't in it. */
    val processor: Float,
    /** Bytes sent and received since the export began. */
    val network: Long,
    /** How much of the GPU is free on the whole phone, from 0 to 100, or null where Android doesn't say. What the app takes of it, nobody can tell. */
    val free: Float? = null,
)

/** Shows it, and follows it for as long as it can be seen. */
@Composable
fun Readings(modifier: Modifier = Modifier) = Readings(meter, modifier)

// Turning the phone makes the sheet anew. The last minute should still be there then.
private val meter = Meter()

@Composable
internal fun Readings(meter: Meter, modifier: Modifier = Modifier) {
    val app = LocalContext.current.applicationContext
    val owner = LocalLifecycleOwner.current
    val opened = remember { SystemClock.elapsedRealtime() }
    LaunchedEffect(meter, owner) { owner.repeatOnLifecycle(Lifecycle.State.STARTED) { meter.follow(app) } }
    Column(modifier) {
        // What an earlier export left behind isn't shown.
        Tiles(meter.past.run { if (at < opened - Meter.LATE) anew() else this }, Hardware.graphics)
        Encoder(Hardware.video, Modifier.padding(top = 6.dp))
    }
}

// Reading

/** Reads once a second what the app takes. */
@Stable
internal class Meter {
    var past by mutableStateOf(Past())
        private set
    private var clock = 0L          // when it last read, and how long the app had worked by then
    private var worked = 0L
    private var sent = -1L
    private var memory = 0L
    private var slow = false
    private val gpu = Held()
    private val turn = Mutex()

    /** Keeps [past] up to date until it is cancelled. While one sheet fades into the next, both are there, and the second waits for the first. */
    suspend fun follow(app: Context) = turn.withLock {
        coroutineScope {
            launch { ask(app) }
            withContext(Dispatchers.IO) { begin() }
            // After a while out of sight, the old hills say nothing any more. Their last words stay until there are new ones.
            var all = if (now() > past.at + LATE) past.anew() else past
            while (true) {
                delay(1000)
                val free = gpu.at(now())
                all = all.plus(withContext(Dispatchers.IO) { read(free) }, now())
                past = all
            }
        }
    }

    /** The processor's part is counted from here. */
    fun begin() {
        clock = now()
        worked = Process.getElapsedCpuTime()
        if (sent < 0) sent = traffic()
    }

    fun read(free: Float? = null): Usage {
        val time = clock
        val work = worked
        begin()
        return Usage(memory(), share(worked - work, clock - time, Runtime.getRuntime().availableProcessors()), traffic() - sent, free)
    }

    /** Android walks through all of the app's memory for this. Where that takes long, it does so only every second time. */
    private fun memory(): Long {
        if (slow) { slow = false; return memory }
        val start = now()
        memory = Debug.getPss() * 1024
        slow = now() - start > 30
        return memory
    }

    /** Phones that can't count it say -1. */
    private fun traffic() = Process.myUid().let { max(0, TrafficStats.getUidRxBytes(it)) + max(0, TrafficStats.getUidTxBytes(it)) }

    /** Asks Android how much of the GPU is free, as often as it wants to be asked, or never again if this phone can't tell. */
    private suspend fun ask(app: Context) {
        if (Build.VERSION.SDK_INT < 36) return
        val health = app.getSystemService(SystemHealthManager::class.java) ?: return
        while (true) {
            // The answer can take a while, above all the first one, so nothing else waits for it.
            val (free, pause) = withContext(Dispatchers.IO) { runCatching { health.getGpuHeadroom(null) to health.gpuHeadroomMinIntervalMillis }.getOrNull() } ?: return
            gpu.add(free, now())
            delay(max(1000, pause))
        }
    }

    private fun now() = SystemClock.elapsedRealtime()

    companion object { const val LATE = 5000L }
}

/** Keeps the last figure for a while, because now and then Android has none. */
internal class Held {
    private var free: Float? = null
    private var since = 0L

    fun add(free: Float, now: Long) { if (!free.isNaN()) { this.free = free; since = now } }
    fun at(now: Long) = free.takeIf { now - since <= 10_000 }
}

/** How much of what all [cores] could have done in this [time] the [work] was. */
internal fun share(work: Long, time: Long, cores: Int) = if (time <= 0) 0f else (work.toFloat() / time / cores).coerceIn(0f, 1f)

/** What was read in about the last minute: the words, and the hills behind them. */
@Immutable
internal class Past(
    val now: Usage? = null,
    /** When that was read. */
    val at: Long = 0,
    /** How often something was read. */
    val count: Int = 0,
    val memory: List<Float> = emptyList(),
    /** The bytes that the whole height of the memory's hill stands for. */
    val top: Float = 0f,
    val processor: List<Float> = emptyList(),
    val graphics: List<Float> = emptyList(),
) {
    fun plus(new: Usage, at: Long): Past {
        val hill = memory.soft(new.memory.toFloat())
        return Past(new, at, count + 1, hill, scale(top, max(hill.max(), new.memory.toFloat())), processor.soft(new.processor),
            new.free?.let { graphics.soft(1 - it / 100) }.orEmpty())
    }

    fun anew() = Past(count = count)

    companion object {
        /** This many readings are as wide as a tile. */
        const val WIDE = 60

        /** Goes only a part of the way to each new value, so the hill has no spikes, and rises from the ground where it begins. */
        private fun List<Float>.soft(new: Float) = (this + (lastOrNull() ?: 0f).let { it + (new - it) * 0.3f }).takeLast(WIDE + 2)

        /** How high a hill of [most] should have it. It gets more room in good time and loses it late, so this rarely changes. */
        fun scale(now: Float, most: Float) = if (most in now * 0.4f..now * 0.9f) now else most * 1.5f
    }
}

// Showing

/** What the tiles say: what it is, and how much. Whatever has two digits now and then gets room for two, so it doesn't move about. */
private fun Context.words(now: Usage?, graphics: Worker?): List<Pair<String, String>> {
    fun size(bytes: Long) = Formatter.formatShortFileSize(this, bytes)
    fun percent(v: Float) = getString(R.string.percent, v.roundToInt()).let { if (v.roundToInt() < 10) "\u2007$it" else it }
    val gpu = when (graphics) {
        Worker.CHIP -> R.string.usage_gpu_chip
        Worker.PROCESSOR -> R.string.usage_gpu_processor
        Worker.NOBODY -> R.string.usage_gpu_nobody
        null -> R.string.usage_unknown
    }
    val names = listOf(R.string.usage_memory, R.string.usage_processor, if (now?.free == null) R.string.usage_gpu else R.string.usage_gpu_phone, R.string.usage_network)
    val values = if (now == null) List(4) { getString(R.string.usage_unknown) } else listOf(
        size(now.memory),
        percent(now.processor * 100),
        if (now.free == null) getString(gpu) else getString(R.string.usage_gpu_free, percent(now.free)),
        if (now.network > 0) size(now.network) else getString(R.string.usage_network_none),
    )
    return names.map { getString(it) } zip values
}

/** Four tiles that belong together: side by side where their words fit, otherwise two by two, or one below the other. */
@Composable
internal fun Tiles(past: Past, graphics: Worker?, modifier: Modifier = Modifier) = BoxWithConstraints(modifier.fillMaxWidth()) {
    val words = LocalContext.current.words(past.now, graphics)
    // A screen reader that rests on a tile would read out every change. So what it finds there changes only now and then.
    val said = remember(past.count / 10, past.now == null, past.now?.free == null, graphics) { words }
    // How many of the readings have moved into place. The next one follows within a second.
    val gone = remember { Animatable(past.count.toFloat()) }
    LaunchedEffect(past.count) { gone.animateTo(past.count.toFloat(), tween(1000, easing = steps)) }
    val room = room()
    val most = room.max()
    val low = with(LocalDensity.current) { LocalWindowInfo.current.containerSize.height.toDp() } < 480.dp
    // How the tiles of one row share its width, with gaps and some air around the words.
    val shares = when {
        most * 4 + 96.dp <= maxWidth -> List(4) { 1f }
        // There is little height, so a single row is worth tiles of different widths.
        low && room.fold(32.dp, Dp::plus) <= maxWidth -> room.map { it.value + 8 }
        // With the largest letters it gets tight on a small phone, but one below the other they would take twice the height.
        most * 2 + 10.dp <= maxWidth -> List(2) { 1f }
        else -> List(1) { 1f }
    }
    Column(verticalArrangement = Arrangement.spacedBy(GAP)) {
        for (row in words.indices.chunked(shares.size)) Row(horizontalArrangement = Arrangement.spacedBy(GAP)) {
            for (i in row) Tile(i, shares.size, words[i], said[i], Modifier.weight(shares[i % shares.size])) {
                when (i) {
                    0 -> Hill(past.memory, past.top, past.count) { gone.value }
                    1 -> Hill(past.processor, 1f, past.count) { gone.value }
                    2 -> Hill(past.graphics, 1f, past.count) { gone.value }
                }
            }
        }
    }
}

/** How wide the words of each tile can ever get. Going by that, no tile changes its place when a value does. */
@Composable
private fun room(): List<Dp> {
    val context = LocalContext.current
    val density = LocalDensity.current
    val ruler = rememberTextMeasurer()
    val names = MaterialTheme.typography.bodySmall
    val values = MaterialTheme.typography.titleMedium.digits
    return remember(context, density, names, values) {
        fun wide(text: String, style: TextStyle) = with(density) { ruler.measure(text, style).size.width.toDp() }
        val all = Worker.entries.map { context.words(Usage(888_000_000, 1f, 0), it) } + listOf(context.words(Usage(0, 1f, 0, 100f), null))
        List(4) { i -> all.maxOf { maxOf(wide(it[i].first, names), wide(it[i].second, values)) } }
    }
}

@Composable
private fun Tile(i: Int, across: Int, words: Pair<String, String>, said: Pair<String, String>, modifier: Modifier, behind: @Composable BoxScope.() -> Unit) {
    fun corner(outer: Int) = if (i == outer) 18.dp else 6.dp
    val shape = RoundedCornerShape(corner(0), corner(across - 1), corner(3), corner(4 - across))
    val aloud = if (said.second == stringResource(R.string.usage_unknown)) said.first else stringResource(R.string.usage_said, said.first, said.second.trim('\u2007'))
    val colors = MaterialTheme.colorScheme
    Box(modifier.clip(shape).background(colors.surfaceContainerHigh).clearAndSetSemantics { contentDescription = aloud }, Alignment.Center) {
        behind()
        Column(Modifier.padding(vertical = 6.dp), horizontalAlignment = Alignment.CenterHorizontally) {
            Text(words.second, softWrap = false, maxLines = 1, style = MaterialTheme.typography.titleMedium.digits)
            Text(words.first, color = colors.onSurfaceVariant, softWrap = false, maxLines = 1, style = MaterialTheme.typography.bodySmall)
        }
    }
}

/** The last minute of a value, which passes by behind the words. The height of the tile stands for [top]. */
@Composable
private fun BoxScope.Hill(values: List<Float>, top: Float, count: Int, gone: () -> Float) {
    if (values.isEmpty() || top <= 0) return
    val high by animateFloatAsState(top, tween(800), label = "top")
    // Yellow is almost as light as the tile by day, but far lighter at night.
    val strong = if (MaterialTheme.colorScheme.surface.luminance() > 0.5f) 0.5f else 0.22f
    Spacer(Modifier.matchParentSize().graphicsLayer { translationX = (count - gone()) * size.width / Past.WIDE }.drawBehind {
        val step = size.width / Past.WIDE
        fun x(i: Int) = size.width - (values.lastIndex - i) * step
        fun y(value: Float) = size.height * (1 - (value / high).coerceIn(0f, 1f))
        val hill = Path().apply {
            moveTo(x(-1), size.height)
            for (i in 0 until values.lastIndex) quadraticTo(x(i), y(values[i]), x(i) + step / 2, (y(values[i]) + y(values[i + 1])) / 2)
            lineTo(x(values.lastIndex), y(values.last()))
            lineTo(x(values.lastIndex), size.height)
            close()
        }
        drawPath(hill, Brush.verticalGradient(listOf(Tint.yellow.copy(strong), Tint.yellow.copy(strong * 0.3f)), y(values.max()), size.height))
    })
}

/** Who encodes the video. The longest answer has its room from the beginning, so nothing moves when it comes. */
@Composable
internal fun Encoder(video: Worker?, modifier: Modifier = Modifier) = Box(modifier.fillMaxWidth()) {
    val words = mapOf(Worker.CHIP to R.string.usage_video_chip, Worker.PROCESSOR to R.string.usage_video_processor, Worker.NOBODY to R.string.usage_video_nobody)
    val style = MaterialTheme.typography.bodySmall.copy(MaterialTheme.colorScheme.onSurfaceVariant, lineBreak = LineBreak.Heading)
    val line = @Composable { text: Int, m: Modifier -> Text(stringResource(text), m.fillMaxWidth(), style = style, textAlign = TextAlign.Center) }
    for (text in words.values) line(text, Modifier.alpha(0f).clearAndSetSemantics {})
    Crossfade(video, label = "encoder") { if (it != null) line(words.getValue(it), Modifier) }
}

private val GAP = 3.dp

/** A hill takes a minute to pass by. Twenty steps a second look just as smooth as more, and in between nothing has to be drawn. */
private val steps = Easing { floor(it * 20) / 20 }
