package local.simplevideoeditor

import android.content.Context
import android.opengl.GLES20
import androidx.annotation.OptIn
import androidx.media3.common.OverlaySettings
import androidx.media3.common.VideoCompositorSettings
import androidx.media3.common.util.ExperimentalApi
import androidx.media3.common.util.GlProgram
import androidx.media3.common.util.GlUtil
import androidx.media3.common.util.Size
import androidx.media3.common.util.UnstableApi
import androidx.media3.effect.BaseGlShaderProgram
import androidx.media3.effect.GlEffect
import androidx.media3.effect.StaticOverlaySettings

/** Lets each clip come in on top of the last moment of the one before it. */
@OptIn(UnstableApi::class, ExperimentalApi::class)
class Crossing(private val seams: Seams) : VideoCompositorSettings {
    override fun getOutputSize(sizes: List<Size>) = sizes[0]
    override fun getOverlaySettings(input: Int, time: Long): OverlaySettings =
        StaticOverlaySettings.Builder().setAlphaScale(if (input == 0) seams.level(time.seconds).toFloat() else 1f).build()

    /** The bars beside a picture are part of it, so they have to be black rather than nothing, or what lies below would show. */
    object Opaque : GlEffect {
        override fun toGlShaderProgram(context: Context, hdr: Boolean) = object : BaseGlShaderProgram(hdr, 1) {
            private val program = GlProgram(CORNERS, COLOURS).apply {
                setBufferAttribute("corner", GlUtil.getNormalizedCoordinateBounds(), GlUtil.HOMOGENEOUS_COORDINATE_VECTOR_SIZE)
            }

            override fun configure(width: Int, height: Int) = Size(width, height)

            override fun drawFrame(picture: Int, time: Long) {
                program.use()
                program.setSamplerTexIdUniform("picture", picture, 0)
                program.bindAttributesAndUniforms()
                GLES20.glDrawArrays(GLES20.GL_TRIANGLE_STRIP, 0, 4)
                GlUtil.checkGlError()
            }

            override fun release() {
                super.release()
                program.delete()
            }
        }

        private const val CORNERS = """
            attribute vec4 corner;
            varying vec2 place;
            void main() {
                gl_Position = corner;
                place = corner.xy * 0.5 + 0.5;
            }"""
        private const val COLOURS = """
            precision mediump float;
            uniform sampler2D picture;
            varying vec2 place;
            void main() { gl_FragColor = vec4(texture2D(picture, place).rgb, 1.0); }"""
    }
}
