package local.simplevideoeditor

import android.content.Context
import android.graphics.Bitmap
import android.graphics.SurfaceTexture
import android.media.MediaCodec
import android.media.MediaCodecList
import android.media.MediaFormat
import android.net.Uri
import android.opengl.GLES20
import android.opengl.Matrix
import android.os.Build
import android.util.Log
import android.view.Surface
import androidx.annotation.OptIn
import androidx.media3.common.C
import androidx.media3.common.ColorInfo
import androidx.media3.common.Format
import androidx.media3.common.MimeTypes
import androidx.media3.common.util.GlProgram
import androidx.media3.common.util.GlUtil
import androidx.media3.common.util.MediaFormatUtil
import androidx.media3.common.util.UnstableApi
import androidx.media3.exoplayer.analytics.AnalyticsListener
import androidx.media3.exoplayer.mediacodec.MediaCodecSelector
import androidx.media3.exoplayer.mediacodec.MediaCodecUtil
import androidx.media3.inspector.MediaExtractorCompat
import java.io.Closeable
import java.io.IOException
import java.nio.ByteBuffer
import java.util.TreeMap
import java.util.TreeSet
import java.util.concurrent.ConcurrentHashMap
import java.util.concurrent.Future
import java.util.concurrent.ScheduledThreadPoolExecutor
import java.util.concurrent.TimeUnit
import kotlin.math.abs
import kotlin.math.ceil
import kotlin.math.max
import kotlin.math.min
import kotlin.math.roundToInt
import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.withTimeoutOrNull

/**
 * Still pictures from the phone's video chip, made small by its graphics chip.
 *
 * For every single one, Android starts a new decoder, on most phones without the chip, and decodes everything from the key
 * picture before it. The film strip wants a dozen of the same video at once. So here one decoder takes them in the order of
 * their times, only jumps when there is a key picture on the way, and leaves out what nothing else depends on. It is never in
 * the way: there is none while something plays, and it goes soon after the last still. What doesn't work comes as null, and
 * [Frames] asks Android after all.
 *
 * [android] gets a picture from there, given the video, the seconds, the height, and whether it has to be exact.
 */
@OptIn(UnstableApi::class)
internal class Stills(private val context: Context, private val busy: () -> Boolean, private val android: (Uri, Double, Int, Boolean) -> Bitmap?) {
    private class Wish(val uri: Uri, val time: Long, val height: Int, val exact: Boolean) {
        val picture = CompletableDeferred<Bitmap?>()
        val wanted get() = picture.isActive
    }

    private val waiting = ArrayList<Wish>()
    /** How often each video went wrong. After the second time nobody tries again. */
    private val failed = ConcurrentHashMap<Uri, Int>()
    /** The videos that were given up, because some chips may be no good for this at all. One that stops counts twice. */
    @Volatile private var trouble = 0
    @Volatile private var leave = false
    /** When something happened last. */
    @Volatile private var moved = 0L
    /** Whether the thread is caught in a call that doesn't come back. */
    @Volatile private var caught = false

    // Decoders and OpenGL belong to one thread, and so does everything below.
    private val thread = ScheduledThreadPoolExecutor(1) { Thread(it, "stills") }.apply { setKeepAliveTime(5, TimeUnit.SECONDS); allowCoreThreadTimeOut(true) }
    private var again: Future<*>? = null
    private var film: Film? = null

    /** The frame that is closest to a moment, or without [exact] the closest key picture. Null if it has to come another way. */
    suspend fun at(uri: Uri, seconds: Double, height: Int, exact: Boolean): Bitmap? {
        if (caught || trouble > 3 || (failed[uri] ?: 0) > 1 || busy()) return null
        val wish = Wish(uri, seconds.micros, height, exact)
        val began = System.nanoTime()
        // A key picture is quick to get either way. It doesn't stand in line behind another video, as those for the library would.
        if (!synchronized(waiting) { (exact || waiting.none { it.wanted && it.uri != uri }) && waiting.add(wish) }) return null
        thread.execute(::work)
        try {
            while (withTimeoutOrNull(250) { wish.picture.join() } == null) {
                if (System.nanoTime() - max(began, moved) > 2 * patience) { caught = true; return null }
            }
            return wish.picture.await()
        } finally { wish.picture.complete(null) }
    }

    /** Lets go of the decoder at once. */
    fun rest() { leave = true; thread.execute(::work) }

    /** Makes what is waiting, and looks after the decoder until that is gone. */
    private fun work() {
        while (true) {
            // It has come back after all.
            if (caught) { caught = false; trouble += 2; close() }
            if (leave || busy()) { leave = false; refuse { true }; close(); break }
            val wish = next() ?: break
            step()
            try {
                val f = film
                // Opening takes a moment. After that the rest of the strip is waiting as well, and the first of it comes first.
                if (f?.uri == wish.uri) wish.picture.complete(f.still(wish)) else { close(); film = open(wish.uri) }
            } catch (e: Throwable) {
                val times = failed.merge(wish.uri, if (e is Unfit) 2 else 1, Int::plus)!!
                // A decoder that slipped once gets another try. Waiting for one that stopped, or that isn't to be had, takes too long.
                val slipped = film != null && e !is Silent && times < 2
                if (e is Silent) trouble += 2 else if (film != null && !slipped) trouble++
                close(e)
                if (!slipped) refuse { it.uri == wish.uri }
            }
        }
        again?.cancel(false)
        again = null
        if (film != null) if (System.nanoTime() - moved > LINGER) close() else again = thread.schedule(::work, 40, TimeUnit.MILLISECONDS)
    }

    /** The next one ahead in the open video, or else its first, or else one from another video. */
    private fun next(): Wish? = synchronized(waiting) {
        waiting.removeAll { !it.wanted }
        val f = film
        waiting.filter { it.uri == f?.uri }.minWithOrNull(compareBy({ it.time < f!!.floor }, { it.time })) ?: waiting.firstOrNull()
    }

    private fun refuse(which: (Wish) -> Boolean) = synchronized(waiting) { waiting.filter(which) }.forEach { it.picture.complete(null) }

    private fun open(uri: Uri): Film {
        val end = Cleanup()
        try { return Film(uri, end) } catch (e: Throwable) { end.close(); throw e }
    }

    private fun close(why: Throwable? = null) {
        val f = film
        film = null
        // What went wrong with a file might tell its name.
        val reason = why?.let { if (it is IOException) it.javaClass.simpleName else "$it" }
        if (f != null || why != null) Log.i("Stills", listOfNotNull(f, reason).joinToString(", then "))
        f?.close()
    }

    private fun step() { moved = System.nanoTime() }
    private fun idle() { if (System.nanoTime() - moved > patience) throw Silent() }

    private class Frame(val time: Long, var buffer: Int?)       // without a buffer it is on the texture

    /** An open video with its decoder. */
    private inner class Film(val uri: Uri, private val end: Cleanup) : Closeable by end {
        private val source = end.of(Source(context, uri)) { it.close() }
        private val x = source.extractor
        /** Without how many frames it has in a second, or the chip might set aside more for this than it takes. */
        private val format = source.picture.buildUpon().setFrameRate(Format.NO_VALUE.toFloat()).build()

        init {
            if (ColorInfo.isTransferHdr(format.colorInfo) || format.sampleMimeType == MimeTypes.VIDEO_DOLBY_VISION) throw Unfit("HDR")
            if ("vide" in source.mixed) throw Unfit("parts with different settings")
            if (source.audio >= 0) x.unselectTrack(source.audio)
        }

        private val first = x.sampleTime
        private val decoder = MediaCodecUtil.getDecoderInfosSoftMatch(MediaCodecSelector.DEFAULT, format, false, false)
            .sortedByDescending { it.hardwareAccelerated }.firstOrNull { it.isFormatSupported(context, format) } ?: throw Unfit("no decoder")
        /** Android's own decoders weren't good at jumping at first: a picture got lost now and then, or was another one. A new decoder never does that. */
        private val jumpy = decoder.hardwareAccelerated || Build.VERSION.SDK_INT > 30
        private val room = Darkroom(end)
        private var codec = begin()
        private var seen = false                // something has come out of this decoder
        private val info = MediaCodec.BufferInfo()

        // Going through the video
        /** Key pictures, and up to when there is no later one. */
        private val keys = TreeMap<Long, Long>()
        /** The key picture that decoding began with, and how many packets have gone in since then. */
        private var from = Long.MIN_VALUE
        private var fed = 0
        /** The last key picture among them. */
        private var newest = Long.MIN_VALUE
        private var full = false                // there are no more
        private var over = false                // and nothing more comes out
        private var astray = false              // the extractor isn't where decoding goes on
        /** What is in the decoder. */
        private val inside = TreeSet<Long>()
        /** The moment that it is on the way to, and the last frame that was left out on the way. */
        private var goal = Long.MIN_VALUE
        private var skipped: Long? = null
        private var thorough = format.sampleMimeType != MimeTypes.VIDEO_H264
        /** The last two frames that came out. */
        private var previous: Frame? = null
        private var last: Frame? = null
        /** Whatever is earlier than this needs a jump back. */
        var floor = Long.MAX_VALUE
            private set

        private var stills = 0
        private var frames = 0
        private var jumps = 0
        private var spent = 0L
        override fun toString() = "${named(decoder.name, decoder.hardwareAccelerated)}: $stills stills in ${spent / 1_000_000} ms, " +
            "from $frames frames after $jumps jumps" + if (shade == Shade.RIGHT) "" else ", with the colours put right"

        // Colours
        /** Videos of one kind come out in the same colours. */
        private val kind = format.colorInfo?.colorSpace to (min(format.width, format.height) > 600)
        private var compared = shades.containsKey(kind)
        private val shade get() = shades[kind] ?: Shade.RIGHT

        private fun begin(): MediaCodec {
            val settings = MediaFormatUtil.createMediaFormatFromFormat(format)
            settings.setInteger(MediaFormat.KEY_ROTATION, 0)
            if (Build.VERSION.SDK_INT >= 31) settings.setInteger(MediaFormat.KEY_ALLOW_FRAME_DROP, 0)
            // Everything that plays comes first.
            settings.setInteger(MediaFormat.KEY_PRIORITY, C.MEDIA_CODEC_PRIORITY_NON_REALTIME)
            if (Build.VERSION.SDK_INT >= 35) settings.setInteger(MediaFormat.KEY_IMPORTANCE, -C.PRIORITY_PROCESSING_BACKGROUND)
            room.renew()
            return end.of(make(decoder.name)) { it.release() }.also { it.configure(settings, room.surface, null, 0); it.start() }
        }

        /** Null when nobody wants it any more. */
        fun still(wish: Wish): Bitmap? {
            val began = System.nanoTime()
            try {
                if (!compared) compare(wish.time)
                if (!(if (wish.exact) closest(wish) else sync(wish))) return null
                return print(wish.height, shade).also { stills++ }
            } finally { spent += System.nanoTime() - began }
        }

        /**
         * Some graphics drivers show every video in the reds and greens of old television. One picture of Android's own tells,
         * once for each kind of video. It also tells if they get everything wrong.
         */
        private fun compare(t: Long) {
            compared = true
            val theirs = android(uri, t.seconds, SMALL, false) ?: return
            step()
            if (!sync(Wish(uri, t, SMALL, false))) return
            val off = Shade.entries.associateWith { apart(print(SMALL, it), theirs) ?: return }
            val best = off.minBy { it.value }
            check(best.value < 30) { "a wrong picture" }
            // A grey one says nothing. Then it is up to the next video.
            if (off.values.max() - best.value > 1 && (best.key == Shade.RIGHT || best.value < 0.7 * off[Shade.RIGHT]!!)) shades[kind] = best.key
        }

        /** Puts the frame closest to a moment on the texture. */
        private fun closest(wish: Wish): Boolean {
            val t = wish.time
            goal = t
            val key = key(t)
            if (key > newest || t < floor) jump(key)
            while (last.let { it == null || it.time < t - SLACK }) {
                previous?.let(::drop)
                previous = last
                last = next(wish)
                if (last == null) { last = previous; previous = null; break }
            }
            val a = previous
            val b = last
            floor = b?.time ?: from
            if (!wish.wanted) return false
            checkNotNull(b) { "no picture" }
            val best = if (a != null && t - a.time < b.time - t) a else b
            // With long pauses between the frames, one of those that were left out may be closer still.
            if (skipped.let { it != null && t - it < abs(t - best.time) }) { thorough = true; jump(key); return closest(wish) }
            floor = min(t, best.time)
            if (best === b) { a?.let(::drop); previous = null }
            show(best)
            return true
        }

        /** Puts the closest key picture on the texture. The decoder is told that it is the last, or it might keep it back. */
        private fun sync(wish: Wish): Boolean {
            x.seekTo(wish.time, MediaExtractorCompat.SEEK_TO_CLOSEST_SYNC)
            astray = true
            check(x.sampleTrackIndex >= 0) { "no key picture" }
            val key = x.sampleTime
            if (last?.let { it.time == key && it.buffer == null } == true) return true
            jump(key)
            floor = Long.MAX_VALUE
            last = next(wish, alone = true)
            if (!wish.wanted) return false
            show(checkNotNull(last) { "no picture" })
            return true
        }

        /**
         * The key picture before a moment. Looking for it leads the extractor astray. So it looks for those of everything else
         * that is waiting in one go, and begins with the last, because those before it often have the same.
         */
        private fun key(t: Long): Long {
            if (t < first) return first
            fun known(t: Long) = keys.floorEntry(t + SLACK)?.takeIf { it.value >= t }?.key
            if (known(t) == null) {
                val others = synchronized(waiting) { waiting.filter { it.uri == uri && it.exact && it.wanted && it.time >= first }.map { it.time } }
                for (time in (others + t).sortedDescending()) if (known(time) == null) {
                    x.seekTo(time + SLACK, MediaExtractorCompat.SEEK_TO_PREVIOUS_SYNC)
                    astray = true
                    val key = x.sampleTime
                    check(x.sampleTrackIndex >= 0 && key <= time + SLACK) { "no key picture" }
                    keys.merge(key, time, ::maxOf)
                    step()
                }
            }
            return known(t)!!
        }

        private fun jump(key: Long) {
            // If nothing has come out yet, a flush would also wash away what the decoder has to know about the pictures. And if this
            // key picture is the last one that it had, Android's own takes it for the same once more, and swallows it.
            if (fed > 0) if (jumpy && seen && key != newest) codec.flush() else { codec.release(); codec = begin(); seen = false }
            from = key
            newest = key
            floor = key
            fed = 0
            full = false
            over = false
            astray = true
            inside.clear()
            skipped = null
            previous = null
            last = null
            jumps++
        }

        /** The next frame that comes out. Null at the end of the video, and when nobody waits for it any more. */
        private fun next(wish: Wish, alone: Boolean = false): Frame? {
            while (!over) {
                if (leave || busy()) wish.picture.complete(null)
                if (!wish.wanted) return null
                feed(alone)
                val i = ask(codec, info)
                if (i == MediaCodec.INFO_TRY_AGAIN_LATER) { idle(); continue }
                step()
                seen = true
                if (i < 0) continue
                over = info.flags and MediaCodec.BUFFER_FLAG_END_OF_STREAM != 0
                val time = info.presentationTimeUs + from - AHEAD
                // Some that are stored after a key picture are shown before it, and can't be decoded without what was before.
                if (over && info.size == 0 || time < from - SLACK) { codec.releaseOutputBuffer(i, false); continue }
                frames++
                check(inside.pollFirst()?.let { abs(it - time) < SLACK } == true) { "a picture is missing" }
                // Before the edited beginning of a recording. No player shows that.
                if (time < -SLACK) { codec.releaseOutputBuffer(i, false); continue }
                return Frame(time, i)
            }
            check(inside.isEmpty()) { "the last pictures are missing" }
            return null
        }

        /** Hands over as many packets as the decoder takes, or only one key picture. */
        private fun feed(alone: Boolean) {
            var i = -1
            while (!full) {
                if (i < 0) i = codec.dequeueInputBuffer(0)
                if (i < 0) return
                if (astray) {
                    if (x.sampleTrackIndex < 0 || x.sampleTime != from) x.seekTo(from, MediaExtractorCompat.SEEK_TO_PREVIOUS_SYNC)
                    repeat(fed) { x.advance() }
                    astray = false
                }
                full = x.sampleTrackIndex < 0 || alone && fed > 0
                if (full) codec.queueInputBuffer(i, 0, 0, 0, MediaCodec.BUFFER_FLAG_END_OF_STREAM)
                else {
                    val data = codec.getInputBuffer(i)!!
                    val size = x.readSampleData(data, 0)
                    val time = x.sampleTime
                    if (x.sampleFlags and C.BUFFER_FLAG_KEY_FRAME != 0) newest = time
                    fed++
                    x.advance()
                    if (!thorough && time < goal - NEAR && spare(data, size)) { skipped = max(time, skipped ?: time); continue }
                    if (time >= from - SLACK) inside += time
                    // Some decoders don't expect times below zero.
                    codec.queueInputBuffer(i, 0, size, time - from + AHEAD, 0)
                }
                i = -1
                step()
            }
        }

        /** Whether no other picture of an H.264 video depends on this one. The first byte of its first part tells. */
        private fun spare(data: ByteBuffer, size: Int): Boolean {
            for (i in 0 until size - 3) if (data[i + 2].toInt() == 1 && data[i].toInt() == 0 && data[i + 1].toInt() == 0) {
                val head = data[i + 3].toInt()
                if (head and 31 in 1..5) return head and 0x60 == 0
            }
            return false
        }

        private fun show(f: Frame) { f.buffer?.let { room.take(codec, it) }; f.buffer = null }
        private fun drop(f: Frame) { f.buffer?.let { codec.releaseOutputBuffer(it, false) } }

        /** As large as Android makes it: at most three times as wide as high. */
        private fun print(height: Int, shade: Shade): Bitmap {
            val turned = format.rotationDegrees % 180 != 0
            // Its dots may be wider than high. Android only counts whole ones.
            val stretched = (format.width * format.pixelWidthHeightRatio.let { if (it > 0) it else 1f } + 0.01f).toInt()
            val wide = if (turned) format.height else stretched
            val tall = if (turned) stretched else format.height
            val scale = min(3f * height / wide, height.toFloat() / tall)
            val w = max(1, (wide * scale).roundToInt())
            val h = max(1, (tall * scale).roundToInt())
            val fine = max(format.width.toFloat() / (if (turned) h else w), format.height.toFloat() / (if (turned) w else h))
            // A picture that isn't filled in yet is one flat green. Sometimes that takes another moment, above all on Android 10.
            for (wait in listOf(0L, 5, 20, 60, 150)) {
                if (wait > 0) Thread.sleep(wait)
                val made = room.print(w, h, format.rotationDegrees, fine, shade)
                if (!blank(made) || made.getPixel(0, 0) and 0xff00 == 0) return made
            }
            error("an empty picture")
        }
    }

    private class Unfit(why: String) : Exception(why)
    private class Silent : IllegalStateException("the decoder stopped")

    internal companion object {
        /** Lets tests pretend that there is no decoder to be had, or that it stops. */
        var make: (String) -> MediaCodec = MediaCodec::createByCodecName
        var ask: (MediaCodec, MediaCodec.BufferInfo) -> Int = { codec, info -> codec.dequeueOutputBuffer(info, 2000) }
        /** How long a decoder may do nothing at all, in billionths of a second. */
        var patience = 3_000_000_000

        /** What the graphics driver makes of each kind of video, as far as it is known. */
        val shades = ConcurrentHashMap<Pair<Int?, Boolean>, Shade>()

        /** How long it stays after the last still. */
        private const val LINGER = 1_500_000_000L
        private const val AHEAD = 10 * C.MICROS_PER_SECOND
        /** So close to a moment, every frame counts. */
        private const val NEAR = C.MICROS_PER_SECOND / 5
        /** How high the pictures are that get compared. */
        private const val SMALL = 90

        private fun named(decoder: String, chip: Boolean?) = "$decoder (${if (chip == true) "video chip" else "processor"})"
    }

    /** Says in the log what a video is played with, because only a real phone can show whether that is its chip. */
    object Players : AnalyticsListener {
        override fun onVideoDecoderInitialized(event: AnalyticsListener.EventTime, decoder: String, at: Long, took: Long) {
            val chip = MediaCodecList(MediaCodecList.REGULAR_CODECS).codecInfos.firstOrNull { it.name == decoder }?.isHardwareAccelerated
            Log.i("Play", "${named(decoder, chip)}, ready after $took ms")
        }
    }
}

/** Whether the player needs the phone's decoders for itself: while it plays, and until its first picture is there. */
internal val Deck.busy get() = playing || leaving.awake || !visible && (uri != null || parts.isNotEmpty())

// How much of the light is red, and how much is blue.
private val OLD = floatArrayOf(0.299f, 0.114f)          // BT.601, for old and small videos
private val NEW = floatArrayOf(0.2126f, 0.0722f)        // BT.709, for all others

/** What a graphics driver takes a video for, and what it really is. */
internal enum class Shade(val taken: FloatArray, val meant: FloatArray) { RIGHT(NEW, NEW), TOO_OLD(OLD, NEW), TOO_NEW(NEW, OLD) }

/** How far apart two pictures are on average, from 0 to 255. */
private fun apart(a: Bitmap, b: Bitmap): Double? {
    if (a.width != b.width || a.height != b.height) return null
    fun dots(b: Bitmap) = IntArray(b.width * b.height).also { b.getPixels(it, 0, b.width, 0, 0, b.width, b.height) }
    val theirs = dots(b)
    var sum = 0L
    for ((i, dot) in dots(a).withIndex()) for (part in 0..16 step 8) sum += abs((dot shr part and 0xff) - (theirs[i] shr part and 0xff))
    return sum / 3.0 / theirs.size
}

/** Remembers what was opened, and closes it in the end, the last first. */
private class Cleanup : Closeable {
    private val all = ArrayList<() -> Unit>()
    fun <T> of(thing: T, close: (T) -> Unit): T { all += { close(thing) }; return thing }
    override fun close() { for (one in all.asReversed()) runCatching(one); all.clear() }
}

/** Where the pictures of a decoder go, to come out small and upright. */
@OptIn(UnstableApi::class)
private class Darkroom(end: Cleanup) {
    private val program: GlProgram
    private var picture = 0
    private var texture: SurfaceTexture? = null
    var surface: Surface? = null
        private set

    init {
        val display = end.of(GlUtil.getDefaultEglDisplay(), GlUtil::terminate)
        val context = end.of(GlUtil.createEglContext(display)) { GlUtil.destroyEglContext(display, it) }
        end.of(GlUtil.createFocusedPlaceholderEglSurface(context, display)) { GlUtil.destroyEglSurface(display, it) }
        program = GlProgram(CORNERS, SHRINK)
        program.setBufferAttribute("corner", GlUtil.getNormalizedCoordinateBounds(), GlUtil.HOMOGENEOUS_COORDINATE_VECTOR_SIZE)
        end.of(this) { it.clear() }
    }

    private fun clear() {
        surface?.release()
        texture?.release()
        surface = null
        texture = null
    }

    /** Makes room for the pictures of another decoder. Where two of them had used the same surface, some never arrived on Android 10. */
    fun renew() {
        clear()
        if (picture != 0) GlUtil.deleteTexture(picture)
        picture = GlUtil.createExternalTexture()
        texture = SurfaceTexture(picture).also { surface = Surface(it) }
    }

    /** Waits until a picture is here. It carries a stamp, so an old one is never taken for it. */
    fun take(codec: MediaCodec, buffer: Int) {
        val stamp = System.nanoTime()
        codec.releaseOutputBuffer(buffer, stamp)
        while (true) {
            texture!!.updateTexImage()
            if (texture!!.timestamp == stamp) return
            // It was ready, so it doesn't take long.
            check(System.nanoTime() - stamp < 1_000_000_000) { "a picture got lost" }
            Thread.sleep(1)
        }
    }

    /** The picture that came last. [scale] is how many of its dots go into one, in each direction. */
    fun print(width: Int, height: Int, degrees: Int, scale: Float, shade: Shade): Bitmap {
        val sheet = GlUtil.createTexture(width, height, false)
        val frame = GlUtil.createFboForTexture(sheet)
        try {
            GlUtil.focusFramebufferUsingCurrentContext(frame, width, height)
            val crop = FloatArray(16)
            texture!!.getTransformMatrix(crop)
            val turn = FloatArray(16)
            Matrix.multiplyMM(turn, 0, crop, 0, upright(degrees), 0)
            program.use()
            program.setSamplerTexIdUniform("picture", picture, 0)
            program.setFloatsUniform("turn", turn)
            program.setFloatsUniform("across", floatArrayOf(turn[0] / width, turn[1] / width))
            program.setFloatsUniform("down", floatArrayOf(turn[4] / height, turn[5] / height))
            program.setIntUniform("fine", ceil(scale / 2).toInt().coerceIn(1, 8))
            program.setFloatsUniform("taken", shade.taken)
            program.setFloatsUniform("meant", shade.meant)
            program.bindAttributesAndUniforms()
            GLES20.glDrawArrays(GLES20.GL_TRIANGLE_STRIP, 0, 4)
            val dots = ByteBuffer.allocateDirect(width * height * 4)
            GLES20.glReadPixels(0, 0, width, height, GLES20.GL_RGBA, GLES20.GL_UNSIGNED_BYTE, dots)
            GlUtil.checkGlError()
            return Bitmap.createBitmap(width, height, Bitmap.Config.ARGB_8888).apply { copyPixelsFromBuffer(dots) }
        } finally {
            GlUtil.deleteFbo(frame)
            GlUtil.deleteTexture(sheet)
        }
    }

    private companion object {
        /** From a place in the upright picture, counted from its top left, to one in the texture, counted from its bottom left. */
        fun upright(degrees: Int): FloatArray {
            val (across, down, corner) = when (degrees) {
                90 -> Triple(0f to 1f, 1f to 0f, 0f to 0f)
                180 -> Triple(-1f to 0f, 0f to 1f, 1f to 0f)
                270 -> Triple(0f to -1f, -1f to 0f, 1f to 1f)
                else -> Triple(1f to 0f, 0f to -1f, 0f to 1f)
            }
            return floatArrayOf(across.first, across.second, 0f, 0f, down.first, down.second, 0f, 0f, 0f, 0f, 1f, 0f, corner.first, corner.second, 0f, 1f)
        }

        const val CORNERS = """
            attribute vec4 corner;
            uniform mat4 turn;
            varying vec2 place;
            void main() {
                gl_Position = corner;
                place = (turn * vec4(corner.xy * 0.5 + 0.5, 0.0, 1.0)).xy;
            }"""
        /** Takes the average of all that goes into one dot. If it only took a few, edges would be jagged and thin lines come and go. */
        const val SHRINK = """
            #extension GL_OES_EGL_image_external : require
            precision highp float;
            uniform samplerExternalOES picture;
            uniform vec2 across;
            uniform vec2 down;
            uniform int fine;
            uniform vec2 taken;
            uniform vec2 meant;
            varying vec2 place;
            void main() {
                vec3 sum = vec3(0.0);
                for (int y = 0; y < 8; y++) {
                    if (y >= fine) break;
                    for (int x = 0; x < 8; x++) {
                        if (x >= fine) break;
                        vec2 part = (vec2(float(x), float(y)) + 0.5) / float(fine) - 0.5;
                        sum += texture2D(picture, place + part.x * across + part.y * down).rgb;
                    }
                }
                vec3 mean = sum / float(fine * fine);
                float light = taken.x * mean.r + (1.0 - taken.x - taken.y) * mean.g + taken.y * mean.b;
                float red = light + (mean.r - light) * (1.0 - meant.x) / (1.0 - taken.x);
                float blue = light + (mean.b - light) * (1.0 - meant.y) / (1.0 - taken.y);
                gl_FragColor = vec4(red, (light - meant.x * red - meant.y * blue) / (1.0 - meant.x - meant.y), blue, 1.0);
            }"""
    }
}
