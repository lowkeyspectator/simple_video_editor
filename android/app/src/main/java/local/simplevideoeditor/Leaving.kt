package local.simplevideoeditor

import android.content.Context
import android.media.MediaFormat
import android.os.Handler
import android.view.Surface
import android.view.TextureView
import androidx.annotation.OptIn
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableFloatStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue
import androidx.media3.common.C
import androidx.media3.common.Format
import androidx.media3.common.MediaItem
import androidx.media3.common.PlaybackException
import androidx.media3.common.Player
import androidx.media3.common.VideoSize
import androidx.media3.common.util.UnstableApi
import androidx.media3.exoplayer.DefaultRenderersFactory
import androidx.media3.exoplayer.ExoPlayer
import androidx.media3.exoplayer.Renderer
import androidx.media3.exoplayer.SeekParameters
import androidx.media3.exoplayer.audio.AudioRendererEventListener
import androidx.media3.exoplayer.audio.AudioSink
import androidx.media3.exoplayer.mediacodec.MediaCodecSelector
import kotlin.math.abs
import kotlin.math.max
import kotlin.math.min

/**
 * The last moment of a clip, on top of the next one while that comes in.
 *
 * [Deck] goes on with the next clip as soon as it begins. So a second player shows the rest of the clip before, and
 * gets ready while nothing of it can be seen. The reel never waits for it: when it isn't there in time, the picture
 * changes without a crossfade. The sound of that moment comes from [Mix].
 */
@OptIn(UnstableApi::class)
class Leaving(private val context: Context) {
    /** What is left of a clip when the next one begins at [start], and a little more. All of it in the time of the reel. */
    private class Tail(val from: Double, val start: Double, val end: Double, val times: LongRange)

    private var player: ExoPlayer? = null
    private var output: (ExoPlayer) -> Unit = {}
    private var tails by mutableStateOf(emptyList<Tail>())
    private var current = -1            // the one that is there or on its way
    private var ready = false           // the screen has a picture of it
    private var taken = false           // it can be seen
    private var missed = false          // it wasn't there in time
    private var now = 0.0
    private var going = false
    private var speed = 1f
    @Volatile private var latest = C.TIME_UNSET

    /** Whether the reel has any crossfades. */
    val needed get() = tails.isNotEmpty()
    /** How much of it covers the next clip. Changes with every frame, so read it only where it is drawn. */
    var opacity by mutableFloatStateOf(0f)
        private set
    /** Whether it is running. Its pictures have to be drawn then, even if nothing can be seen of them, or they pile up. */
    var awake by mutableStateOf(false)
        private set
    var shape by mutableFloatStateOf(16 / 9f)
        private set

    fun show(view: TextureView) { output = { it.setVideoTextureView(view) }; player?.let(output) }
    fun hide(view: TextureView) { output = {}; player?.clearVideoTextureView(view) }
    fun show(surface: Surface?) { output = { it.setVideoSurface(surface) }; player?.let(output) }

    fun open(reel: List<Deck.Part>, seams: Seams) {
        clear()
        if (seams.fade != Fade.CROSS || seams.joins.isEmpty()) return
        val player = player ?: make().also { player = it; output(it) }
        val found = ArrayList<Tail>()
        player.setMediaItems(seams.joins.mapIndexed { i, join ->
            val part = reel[i]
            val start = seams.starts[i + 1]
            val from = max(start - LEAD, part.start + seams.overlap(i))
            val clip = Render.clipping(part.piece.copy(start = part.piece.end - (start + join - from) * part.pace))
            found += Tail(from, start, start + join, ((clip.startPositionUs - 1) / part.pace).toLong()..(clip.endPositionUs / part.pace).toLong())
            MediaItem.Builder().setUri(part.piece.uri).setClippingConfiguration(clip).setTag(Own(part.pace, part.loudness)).build()
        })
        tails = found
    }

    private fun make() = ExoPlayer.Builder(context, Mute(context), Clipped(context)).setPauseAtEndOfMediaItems(true).setUsePlatformDiagnostics(false).build().also { p ->
        // It is the first to go when the phone runs out of decoders.
        p.setPriority(C.PRIORITY_PLAYBACK_PRELOAD)
        p.setSeekParameters(SeekParameters.EXACT)
        p.addAnalyticsListener(Stills.Players)
        p.setVideoFrameMetadataListener { time: Long, _: Long, _: Format, _: MediaFormat? -> latest = time }
        p.addListener(object : Player.Listener {
            override fun onRenderedFirstFrame() {
                // It may still be one from where it was sent before.
                if (tails.getOrNull(current)?.let { latest in it.times } != true) return
                ready = true
                follow(now, going, speed)
            }
            override fun onVideoSizeChanged(size: VideoSize) {
                if (size.width > 0 && size.height > 0) shape = size.width * size.pixelWidthHeightRatio / size.height
            }
            override fun onPlayerError(error: PlaybackException) = clear()
        })
    }

    /** The reel is at [t], where it plays on with [rate] or stands still. */
    fun follow(t: Double, playing: Boolean, rate: Float) {
        now = t
        going = playing
        speed = rate
        val p = player ?: return
        val i = tails.indexOfFirst { t < it.end }
        val tail = tails.getOrNull(i)
        if (tail == null || t < tail.from - SOON) return rest()

        val inside = t >= tail.start - EARLY
        if (!inside || i != current) taken = false
        if (!inside || !playing) missed = false
        val there = max(t, tail.from)
        val at = tail.from + p.currentPosition / 1000.0
        if (i != current || abs(there - at) > if (inside && !playing) 0.02 else 0.25) {
            // There is no catching up with a reel that is already in the middle of it.
            if (inside && playing) { missed = true; taken = false } else aim(i, if (playing && t > tail.from) min(t + 0.1, tail.start) else there)
        } else if (playing && t >= tail.from) keepUp(p, there - at) else p.playWhenReady = false

        if (inside && !missed && !taken) if (ready && (!playing || abs(there - at) < 0.05)) taken = true else if (playing) missed = true
        opacity = if (!taken || !ready) 0f else 1 - ((t - tail.start) / (tail.end - tail.start)).toFloat().coerceIn(0f, 1f)
    }

    private fun aim(i: Int, at: Double) {
        val p = player!!
        if (i != current) ready = false
        current = i
        awake = true
        p.playWhenReady = false
        p.setPlaybackSpeed(speed)
        p.seekTo(i, ((at - tails[i].from) * 1000).toLong())
        if (p.playbackState == Player.STATE_IDLE) p.prepare()
    }

    /** Stays in step with a reel that is [ahead] by this much. */
    private fun keepUp(p: ExoPlayer, ahead: Double) {
        val pace = if (abs(ahead) < 0.012) speed else speed * (1 + 4 * ahead.toFloat()).coerceIn(0.5f, 2f)
        if (abs(p.playbackParameters.speed - pace) > 0.04f * speed) p.setPlaybackSpeed(pace)
        p.playWhenReady = ahead > -0.05
    }

    /** Nothing of it is needed for a while, and other apps may want the video chip. */
    fun rest() {
        opacity = 0f
        taken = false
        missed = false
        if (current < 0) return
        current = -1
        ready = false
        awake = false
        player?.stop()
    }

    /** Out of the way while a finger looks for a place in the reel. */
    fun hide() { opacity = 0f; taken = false; player?.playWhenReady = false }

    fun clear() {
        rest()
        tails = emptyList()
        player?.clearMediaItems()
    }

    fun release() {
        player?.release()
        player = null
    }

    /** Only the picture. */
    private class Mute(context: Context) : DefaultRenderersFactory(context) {
        init { setEnableDecoderFallback(true) }
        override fun buildAudioRenderers(context: Context, mode: Int, selector: MediaCodecSelector, fallback: Boolean, sink: AudioSink,
                                         handler: Handler, listener: AudioRendererEventListener, out: ArrayList<Renderer>) {}
    }

    private companion object {
        const val SOON = 2.5
        /** How long it runs along before the next clip begins. */
        const val LEAD = 0.25
        /** How long before that it covers the picture, which is still the same. The screen shows both a little late. */
        const val EARLY = 0.05
    }
}
