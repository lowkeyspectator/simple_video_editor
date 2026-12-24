package local.simplevideoeditor

import android.content.Context
import android.media.MediaFormat
import android.net.Uri
import android.os.Handler
import android.os.Looper
import android.os.SystemClock
import android.view.Surface
import android.view.SurfaceView
import androidx.annotation.OptIn
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableDoubleStateOf
import androidx.compose.runtime.mutableFloatStateOf
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue
import androidx.media3.common.AudioAttributes
import androidx.media3.common.C
import androidx.media3.common.Format
import androidx.media3.common.MediaItem
import androidx.media3.common.PlaybackException
import androidx.media3.common.Player
import androidx.media3.common.VideoSize
import androidx.media3.common.util.ExperimentalApi
import androidx.media3.common.util.UnstableApi
import androidx.media3.exoplayer.DefaultLoadControl
import androidx.media3.exoplayer.DefaultRenderersFactory
import androidx.media3.exoplayer.ExoPlayer
import androidx.media3.exoplayer.Renderer
import androidx.media3.exoplayer.SeekParameters
import androidx.media3.exoplayer.audio.AudioRendererEventListener
import androidx.media3.exoplayer.audio.AudioSink
import androidx.media3.exoplayer.audio.DefaultAudioSink
import androidx.media3.exoplayer.audio.MediaCodecAudioRenderer
import androidx.media3.exoplayer.mediacodec.MediaCodecSelector
import androidx.media3.exoplayer.video.VideoFrameMetadataListener
import kotlin.math.floor
import kotlin.math.max

/** Plays one video or the whole reel, and knows exactly which frame is on screen. */
@OptIn(UnstableApi::class, ExperimentalApi::class)
class Deck(context: Context, private val failed: (PlaybackException) -> Unit = {}) {
    /** One clip of the reel. [start] is where it begins in the reel, [fps] how many of its frames play in a second. */
    class Part(val piece: Piece, val start: Double, val pace: Double, val loudness: Double, val fps: Double = 30.0) {
        val length = (piece.end - piece.start) / pace
        val end get() = start + length
    }

    private val player = ExoPlayer.Builder(context, Seamless(context), Clipped(context))
        .setLoadControl(DefaultLoadControl.Builder()
            // Files are on the device, so there is nothing to wait for. Keeping what was just played makes going back quick.
            .setBufferDurationsMs(2_000, 15_000, 100, 100).setBufferDurationsMsForLocalPlayback(1_000, 15_000, 100, 100)
            .setBackBuffer(8_000, true).build())
        .setAudioAttributes(AudioAttributes.Builder().setUsage(C.USAGE_MEDIA).setContentType(C.AUDIO_CONTENT_TYPE_MOVIE).build(), true)
        .setHandleAudioBecomingNoisy(true)
        .setStuckPlayingDetectionTimeoutMs(3_000)
        .setUsePlatformDiagnostics(false)
        .build()

    /** The open video. Nothing while the reel is open. */
    var uri by mutableStateOf<Uri?>(null)
        private set
    /** Changes with every frame, so read it only where it is drawn. */
    var time by mutableDoubleStateOf(0.0)
        private set
    var playing by mutableStateOf(false)
        private set
    var duration by mutableDoubleStateOf(0.0)
        private set
    /** Whether the current video has a picture on screen yet. */
    var visible by mutableStateOf(false)
        private set
    /** The shape of the picture, width over height. */
    var shape by mutableFloatStateOf(16 / 9f)
        private set
    /** Which clip of the reel is on screen. */
    var index by mutableIntStateOf(0)
        private set
    var parts by mutableStateOf(emptyList<Part>())
        private set
    /** How the clips of the reel give way to each other. */
    var seams by mutableStateOf(Seams(Fade.NONE, emptyList()))
        private set
    var fps = 30.0
        private set
    /** Clips that are still seen while the next one comes in. */
    val leaving = Leaving(context)
    /** How dark a fade through black makes the picture at the moment. Changes with every frame, so read it only where it is drawn. */
    val dark get() = if (seams.fade == Fade.BLACK) 1 - seams.level(time).toFloat() else 0f

    private var rate = 1f
    private var pace = 1.0
    private var goal: Double? = null        // where a seek is going, until its frame is on screen
    private var fresh = false               // a frame came since the last seek
    private var stopAt: Double? = null
    private var revived = -10_000L
    private val shown = Shown()
    private val main = Handler(Looper.getMainLooper())
    val empty get() = player.mediaItemCount == 0

    init {
        player.addAnalyticsListener(Stills.Players)
        player.setVideoFrameMetadataListener(shown)
        player.addListener(object : Player.Listener {
            override fun onEvents(p: Player, events: Player.Events) {
                val now = p.playWhenReady && (p.playbackState == Player.STATE_READY || p.playbackState == Player.STATE_BUFFERING)
                if (fresh) arrive()
                if (p.playbackState == Player.STATE_ENDED && p.playWhenReady) p.pause()     // or the next seek would play on
                if (playing != now) { playing = now; if (!now) settle() }
            }
            override fun onRenderedFirstFrame() {
                visible = true
                fresh = true
                if (goal == null) settle() else arrive()
            }
            override fun onVideoSizeChanged(size: VideoSize) {
                if (size.width > 0 && size.height > 0) shape = size.width * size.pixelWidthHeightRatio / size.height
            }
            override fun onMediaItemTransition(item: MediaItem?, reason: Int) { if (parts.isNotEmpty() && item != null) index = player.currentMediaItemIndex }
            override fun onPlayerError(error: PlaybackException) {
                val now = SystemClock.elapsedRealtime()
                leaving.clear()         // it might have been one decoder too many
                // Should the player get stuck or lose its decoder, starting again from the same place usually helps.
                if (now - revived > 10_000) { revived = now; player.prepare() } else failed(error)
            }
        })
    }

    fun show(view: SurfaceView) = player.setVideoSurfaceView(view)
    fun hide(view: SurfaceView) = player.clearVideoSurfaceView(view)
    fun show(surface: Surface?) = player.setVideoSurface(surface)

    // Opening

    fun open(uri: Uri, duration: Double, fps: Double, shape: Float, at: Double = 0.0, play: Boolean = false,
             rate: Float = 1f, pace: Double = 1.0, loudness: Double = 1.0) {
        clear()
        this.uri = uri
        this.rate = rate
        this.duration = duration
        this.fps = fps
        this.shape = shape
        adjust(pace, loudness)
        time = at
        head(at)
        player.setSeekParameters(SeekParameters.EXACT)
        player.setMediaItem(MediaItem.fromUri(uri), ms(at))
        start(play)
    }

    fun open(reel: List<Part>, at: Double = 0.0, play: Boolean = false, fade: Fade = Fade.NONE, song: Song? = null) {
        clear()
        parts = reel
        seams = Seams(fade, reel.map { it.length })
        duration = reel.last().end
        fps = 30.0
        val i = part(at)
        index = i
        rate = 1f
        adjust(1.0, 1.0)
        time = at
        leaving.open(reel, seams)
        head(at)
        player.setSeekParameters(SeekParameters.EXACT)
        val score = if (song == null && seams.joins.isEmpty()) null else Score(reel.map { Voiced(it.piece, it.pace, it.loudness) }, seams, song)
        player.setMediaItems(reel.mapIndexed { n, p ->
            // Where clips cross, one ends here as soon as the next begins.
            val overlap = seams.overlap(n + 1)
            val clip = Render.clipping(if (overlap > 0) p.piece.copy(end = p.piece.end - overlap * p.pace) else p.piece)
            MediaItem.Builder().setUri(p.piece.uri).setClippingConfiguration(clip)
                .setTag(Own(p.pace, p.loudness, score, n, (clip.startPositionUs / p.pace).toLong())).build()
        }, i, ms(at - reel[i].start))
        start(play)
    }

    private fun start(play: Boolean) {
        player.playWhenReady = play
        player.prepare()
    }

    /** Nothing is open afterwards. */
    fun clear() {
        player.stop()
        player.clearMediaItems()
        player.isScrubbingModeEnabled = false
        leaving.clear()
        parts = emptyList()
        seams = Seams(Fade.NONE, emptyList())
        uri = null
        duration = 0.0
        time = 0.0
        index = 0
        goal = null
        stopAt = null
        visible = false
        shown.clear()
    }

    /** Frees the video chip while the app is out of sight or exporting. [wake] carries on from the same frame. */
    fun rest() {
        pause()
        player.stop()
        leaving.rest()
    }

    fun wake() {
        if (!empty && player.playbackState == Player.STATE_IDLE) { seek(time); player.prepare() }
    }

    fun release() { player.release(); leaving.release() }

    // Playing

    fun play() {
        if (empty) return
        if (player.playbackState == Player.STATE_IDLE) player.prepare()
        if (time >= duration - 0.05) seek(0.0)
        playing = true
        player.play()
    }

    fun pause() {
        stopAt = null
        playing = false
        player.pause()
        settle()
    }

    fun toggle() = if (playing) pause() else play()

    /** Plays from [from] and stops exactly at [to]. */
    fun play(from: Double, to: Double) {
        if (empty) return
        seek(from)
        play()
        stopAt = to
    }

    fun go(rate: Float) {
        this.rate = rate
        player.setPlaybackSpeed(rate * pace.toFloat())
    }

    /** The open clip's own speed and volume. */
    fun adjust(pace: Double, loudness: Double) {
        this.pace = pace
        player.volume = loudness.toFloat()
        player.setPlaybackSpeed(rate * pace.toFloat())
    }

    /** Called for every screen refresh while playing. */
    fun tick() {
        if (goal != null || !playing) return
        val now = position()
        if (now != time) time = now
        leaving.follow(now, true, rate)
        stopAt?.let { if (now >= it - 0.5 / fps) { pause(); seek(it - 1 / fps) } }
    }

    private fun position(): Double {
        val t = player.currentPosition / 1000.0
        val i = player.currentMediaItemIndex
        val p = parts.getOrNull(i) ?: return t.coerceIn(0.0, duration)
        return (p.start + t).coerceIn(p.start, parts.getOrNull(i + 1)?.start ?: p.end)
    }

    // Moving

    /** The moment on screen, or the one on its way there. Precise enough to cut on. */
    val moment: Double get() = goal ?: if (parts.isEmpty()) shown.now() ?: time else time

    /** Goes to the first frame at or after [t], or with some [slack] to one near it that is quick to show. */
    fun seek(t: Double, slack: Double = 0.0) = seek(t, t, slack)

    private fun seek(t: Double, aim: Double, slack: Double) {
        if (empty) return
        stopAt = null
        val to = t.coerceIn(0.0, duration)
        time = to
        head(to)
        player.setSeekParameters(if (slack > 0) SeekParameters(slack.micros, slack.micros) else SeekParameters.EXACT)
        val at = aim.coerceIn(0.0, duration)
        if (parts.isEmpty()) return player.seekTo(ms(at))
        val i = part(at)
        index = i
        player.seekTo(i, ms(at - parts[i].start))
        if (player.isScrubbingModeEnabled) leaving.hide() else leaving.follow(to, playing, rate)
    }

    fun skip(seconds: Double) = seek(moment + seconds)

    /** Frames aren't always evenly spaced, so this aims halfway between two of them. */
    fun step(frames: Int) {
        if (frames == 0 || empty) return
        if (playing) pause()
        val from = moment
        val fps = parts.getOrNull(index)?.fps ?: fps
        seek(from + frames / fps, from + (frames - 0.5) / fps, 0.0)
    }

    /** While a finger is moving, only the latest position is worth showing. */
    fun scrub(on: Boolean) {
        if (on == player.isScrubbingModeEnabled || empty) return
        if (on) pause()
        player.isScrubbingModeEnabled = on
    }

    private fun head(to: Double) {
        goal = to
        fresh = false
        // No new frame comes when the right one was on screen already.
        main.removeCallbacks(waited)
        main.postDelayed(waited, 400)
    }

    /** Asks again until the seek is over, because without a picture nothing else would tell. */
    private val waited = object : Runnable {
        override fun run() {
            arrive()
            if (goal != null && player.playbackState != Player.STATE_IDLE) main.postDelayed(this, 100)
        }
    }

    /** A seek has finished: from here on the frame itself says what time it is. */
    private fun arrive() {
        val state = player.playbackState
        if (goal == null || player.isScrubbingModeEnabled || state == Player.STATE_BUFFERING || state == Player.STATE_IDLE) return
        goal = null
        settle()
    }

    private fun settle() {
        if (goal != null || playing || empty) return
        time = if (parts.isEmpty()) (shown.now() ?: position()).coerceIn(0.0, duration) else position()
        leaving.follow(time, false, rate)
        // A frame or two may still be on their way to the screen.
        if (!shown.still()) main.postDelayed(::settle, 40)
    }

    /** Rounded down, so rounding never skips the frame that was meant. */
    private fun ms(t: Double) = floor(max(0.0, t) * 1000 + 1e-6).toLong()

    private fun part(t: Double) = parts.indexOfLast { it.start <= t + 1e-6 }.coerceAtLeast(0)

    /** The next clip's decoder gets going before the clip begins, so the reel runs without a hitch. */
    private class Seamless(context: Context) : DefaultRenderersFactory(context) {
        init {
            setEnableDecoderFallback(true)
            experimentalSetEnableMediaCodecVideoRendererPrewarming(true)
        }
        override fun buildAudioSink(context: Context, enableFloatOutput: Boolean, enableAudioOutputPlaybackParams: Boolean) =
            Voice(Blend(context, around(DefaultAudioSink.Builder(context).setAudioOutputProvider(Prompt(context)).build())))

        override fun buildAudioRenderers(context: Context, mode: Int, selector: MediaCodecSelector, fallback: Boolean, sink: AudioSink,
                                         handler: Handler, listener: AudioRendererEventListener, out: ArrayList<Renderer>) {
            out += object : MediaCodecAudioRenderer(context, codecAdapterFactory, selector, fallback, handler, listener, sink) {
                override fun onPositionReset(position: Long, joining: Boolean, toKeyFrame: Boolean) {
                    super.onPositionReset(position, joining, toKeyFrame)
                    (sink as Voice).begin(position)
                }

                override fun render(position: Long, elapsed: Long) {
                    super.render(position, elapsed)
                    if (hasReadStreamToEnd()) try { (sink as Voice).keep(position) } catch (e: Exception) {
                        throw createRendererException(e, null, PlaybackException.ERROR_CODE_AUDIO_TRACK_WRITE_FAILED)
                    }
                }
            }
        }
    }

    /** Remembers when the last few frames reach the screen, because a player always works a little ahead. */
    private class Shown : VideoFrameMetadataListener {
        private val times = LongArray(16)
        private val moments = LongArray(16)
        private var count = 0

        @Synchronized override fun onVideoFrameAboutToBeRendered(time: Long, release: Long, format: Format, media: MediaFormat?) {
            times[count % 16] = time
            moments[count % 16] = release
            count++
        }

        @Synchronized fun now(): Double? {
            if (count == 0) return null
            val now = System.nanoTime()
            val first = max(0, count - 16)
            for (i in count - 1 downTo first) if (moments[i % 16] <= now) return times[i % 16].seconds
            return times[first % 16].seconds
        }

        /** Whether the newest frame is the one on screen. */
        @Synchronized fun still() = count == 0 || moments[(count - 1) % 16] <= System.nanoTime()

        @Synchronized fun clear() { count = 0 }
    }

    internal companion object {
        /** Lets tests hear what goes to the loudspeaker. */
        var around: (AudioSink) -> AudioSink = { it }
    }
}
