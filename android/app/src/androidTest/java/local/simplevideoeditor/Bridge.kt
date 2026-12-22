package local.simplevideoeditor

import android.graphics.PixelFormat
import android.graphics.SurfaceTexture
import android.hardware.HardwareBuffer
import android.media.ImageReader
import android.media.ImageWriter
import android.media.metrics.LogSessionId
import android.opengl.EGL14
import android.opengl.EGLContext
import android.opengl.EGLDisplay
import android.opengl.EGLExt
import android.opengl.EGLSurface
import android.opengl.GLES20
import android.os.Build
import android.os.Handler
import android.os.HandlerThread
import android.view.Surface
import androidx.annotation.OptIn
import androidx.media3.common.C
import androidx.media3.common.Format
import androidx.media3.common.util.ExperimentalApi
import androidx.media3.common.util.GlProgram
import androidx.media3.common.util.GlUtil
import androidx.media3.common.util.UnstableApi
import androidx.media3.transformer.Codec
import java.util.concurrent.ExecutionException
import java.util.concurrent.FutureTask

/**
 * Android 10's own video encoder says that its pictures are 0 by 0, so it is handed pictures of 1 by 1 and gives up.
 * An emulator has no other. This hands it pictures of the right size, so that exports can be tested there too.
 */
@OptIn(UnstableApi::class, ExperimentalApi::class)
class Bridge(private val usual: Codec.EncoderFactory) : Codec.EncoderFactory {
    override fun createForAudioEncoding(format: Format, session: LogSessionId?): Codec = usual.createForAudioEncoding(format, session)
    override fun createForVideoEncoding(format: Format, session: LogSessionId?): Codec =
        usual.createForVideoEncoding(format, session).let { if (it.name.startsWith("c2.android.")) Passing(it) else it }
    override fun isVideoFormatSupported(format: Format) = usual.isVideoFormatSupported(format)
    override fun audioNeedsEncoding() = usual.audioNeedsEncoding()
    override fun videoNeedsEncoding() = usual.videoNeedsEncoding()

    /**
     * The library draws into a texture that holds one picture, and has to wait until that has been passed on. If it drew
     * straight into the image reader, a picture would be lost whenever the next one came before the first was taken.
     */
    private class Passing(private val codec: Codec) : Codec by codec {
        private val thread = HandlerThread("bridge").apply { start() }
        private val handler = Handler(thread.looper)
        private val width = codec.configurationFormat.width
        private val height = codec.configurationFormat.height
        private val reader = ImageReader.newInstance(width, height, PixelFormat.RGBA_8888, 3, HardwareBuffer.USAGE_CPU_READ_OFTEN or HardwareBuffer.USAGE_VIDEO_ENCODE)
        private val writer = ImageWriter.newInstance(codec.inputSurface, 3, PixelFormat.RGBA_8888)
        private val turn = FloatArray(16)
        private lateinit var display: EGLDisplay
        private lateinit var context: EGLContext
        private lateinit var target: EGLSurface
        private lateinit var program: GlProgram
        private lateinit var texture: SurfaceTexture
        private lateinit var surface: Surface
        @Volatile private var over = false

        init {
            onThread {
                display = GlUtil.getDefaultEglDisplay()
                context = GlUtil.createEglContext(display)
                target = GlUtil.createEglSurface(display, reader.surface, C.COLOR_TRANSFER_SDR, true)
                GlUtil.focusEglSurface(display, context, target, width, height)
                val id = GlUtil.createExternalTexture()
                program = GlProgram(PLACE, COPY)
                program.setBufferAttribute("place", GlUtil.getNormalizedCoordinateBounds(), GlUtil.HOMOGENEOUS_COORDINATE_VECTOR_SIZE)
                program.setSamplerTexIdUniform("picture", id, 0)
                texture = SurfaceTexture(id, true)
                texture.setDefaultBufferSize(width, height)
                texture.setOnFrameAvailableListener({ try { pass() } catch (e: RuntimeException) { if (!over) throw e } }, handler)
                surface = Surface(texture)
            }
        }

        private fun pass() {
            texture.updateTexImage()
            texture.getTransformMatrix(turn)
            program.use()
            program.setFloatsUniform("turn", turn)
            program.bindAttributesAndUniforms()
            GLES20.glDrawArrays(GLES20.GL_TRIANGLE_STRIP, 0, 4)
            EGLExt.eglPresentationTimeANDROID(display, target, texture.timestamp)
            check(EGL14.eglSwapBuffers(display, target))
            GLES20.glFinish()
            writer.queueInputImage(reader.acquireNextImage()!!)
            texture.releaseTexImage()
        }

        private fun onThread(work: () -> Unit) {
            val task = FutureTask(work, Unit)
            handler.post(task)
            try { task.get() } catch (e: ExecutionException) { throw e.cause!! }
        }

        override fun getInputSurface() = surface
        override fun getMaxPendingFrameCount() = codec.maxPendingFrameCount

        // The last picture is still on its way when the library says that it was the last.
        override fun signalEndOfInputStream() = onThread { codec.signalEndOfInputStream() }

        override fun release() {
            over = true
            codec.release()
            onThread {
                texture.release()
                surface.release()
                writer.close()
                reader.close()
                GlUtil.destroyEglSurface(display, target)
                GlUtil.destroyEglContext(display, context)
                GlUtil.terminate(display)
            }
            thread.quit()
        }
    }

    companion object {
        private const val PLACE = """
            attribute vec4 place;
            uniform mat4 turn;
            varying vec2 at;
            void main() { gl_Position = place; at = (turn * vec4(place.xy * 0.5 + 0.5, 0.0, 1.0)).xy; }"""
        private const val COPY = """
            #extension GL_OES_EGL_image_external : require
            precision highp float;
            uniform samplerExternalOES picture;
            varying vec2 at;
            void main() { gl_FragColor = texture2D(picture, at); }"""

        /** Where it is needed. */
        fun build() { if (Build.VERSION.SDK_INT == 29) Render.around = ::Bridge }
    }
}
