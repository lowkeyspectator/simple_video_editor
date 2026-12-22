package local.simplevideoeditor

import androidx.compose.foundation.isSystemInDarkTheme
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.LocalContentColor
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.MotionScheme
import androidx.compose.material3.Shapes
import androidx.compose.material3.Typography
import androidx.compose.material3.darkColorScheme
import androidx.compose.material3.lightColorScheme
import androidx.compose.runtime.Composable
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.text.TextStyle
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp

/** Colours that mean the same everywhere, in light and dark. */
object Tint {
    /** The main thing to do next, and whatever is being chosen. */
    val yellow = Color(0xFFFFD130)
    val ink = Color(0xFF1C1600)
    /** What is already in the highlights. */
    val clip = Color(0xFF34D665)
}

private val light = lightColorScheme(
    primary = Color(0xFF715A00), onPrimary = Color.White,
    primaryContainer = Color(0xFFFFE283), onPrimaryContainer = Tint.ink, inversePrimary = Tint.yellow,
    secondary = Color(0xFF675E45), onSecondary = Color.White,
    secondaryContainer = Color(0xFFECE5D3), onSecondaryContainer = Color(0xFF211B08),
    tertiary = Color(0xFF006E2C), onTertiary = Color.White,
    tertiaryContainer = Color(0xFFB6F2C0), onTertiaryContainer = Color(0xFF00210A),
    background = Color(0xFFFCFAF5), onBackground = Color(0xFF1D1B16),
    surface = Color(0xFFFCFAF5), onSurface = Color(0xFF1D1B16),
    surfaceVariant = Color(0xFFE9E3D3), onSurfaceVariant = Color(0xFF5C574B),
    surfaceBright = Color(0xFFFCFAF5), surfaceDim = Color(0xFFDDD9D0),
    surfaceContainerLowest = Color.White, surfaceContainerLow = Color(0xFFF6F3EC), surfaceContainer = Color(0xFFF1EDE4),
    surfaceContainerHigh = Color(0xFFEBE7DE), surfaceContainerHighest = Color(0xFFE5E1D8),
    outline = Color(0xFF7F786A), outlineVariant = Color(0xFFD2CBBB),
    inverseSurface = Color(0xFF32302A), inverseOnSurface = Color(0xFFF5F0E7),
)

private val dark = darkColorScheme(
    primary = Tint.yellow, onPrimary = Tint.ink,
    primaryContainer = Color(0xFF564400), onPrimaryContainer = Color(0xFFFFE283), inversePrimary = Color(0xFF715A00),
    secondary = Color(0xFFD3C6A5), onSecondary = Color(0xFF38301A),
    secondaryContainer = Color(0xFF38352D), onSecondaryContainer = Color(0xFFF0E9DA),
    tertiary = Tint.clip, onTertiary = Color(0xFF003913),
    tertiaryContainer = Color(0xFF0B5226), onTertiaryContainer = Color(0xFFB6F2C0),
    background = Color(0xFF12110F), onBackground = Color(0xFFEAE6DD),
    surface = Color(0xFF12110F), onSurface = Color(0xFFEAE6DD),
    surfaceVariant = Color(0xFF4A463B), onSurfaceVariant = Color(0xFFC8C2B4),
    surfaceBright = Color(0xFF393732), surfaceDim = Color(0xFF12110F),
    surfaceContainerLowest = Color(0xFF0C0B0A), surfaceContainerLow = Color(0xFF1A1917), surfaceContainer = Color(0xFF1F1D1A),
    surfaceContainerHigh = Color(0xFF2A2824), surfaceContainerHighest = Color(0xFF35332E),
    outline = Color(0xFF989180), outlineVariant = Color(0xFF4A463B),
    inverseSurface = Color(0xFFEAE6DD), inverseOnSurface = Color(0xFF32302A),
)

/** Around a video, nothing competes with the picture. */
private val cinema = dark.copy(background = Color.Black, surface = Color.Black, surfaceDim = Color.Black, surfaceContainerLow = Color(0xFF161513))

private val shapes = Shapes(
    small = RoundedCornerShape(10.dp), medium = RoundedCornerShape(16.dp), large = RoundedCornerShape(22.dp), extraLarge = RoundedCornerShape(32.dp),
)

private val type = Typography().run {
    copy(
        displaySmall = displaySmall.copy(fontWeight = FontWeight.Bold, letterSpacing = (-0.6).sp),
        headlineMedium = headlineMedium.copy(fontWeight = FontWeight.Bold, letterSpacing = (-0.3).sp),
        headlineSmall = headlineSmall.copy(fontWeight = FontWeight.Bold, letterSpacing = (-0.2).sp),
        titleLarge = titleLarge.copy(fontWeight = FontWeight.SemiBold),
        titleMedium = titleMedium.copy(fontWeight = FontWeight.SemiBold),
        titleSmall = titleSmall.copy(fontWeight = FontWeight.SemiBold),
        labelLarge = labelLarge.copy(fontWeight = FontWeight.SemiBold),
    )
}

/** Digits of one width, so running times don't wobble. */
val TextStyle.digits get() = copy(fontFeatureSettings = "tnum")

@Composable
fun HighlightsTheme(dark: Boolean = isSystemInDarkTheme(), content: @Composable () -> Unit) = MaterialTheme(
    colorScheme = if (dark) local.simplevideoeditor.dark else light,
    motionScheme = MotionScheme.expressive(), shapes = shapes, typography = type,
) { Readable(content) }

@Composable
fun CinemaTheme(content: @Composable () -> Unit) = MaterialTheme(colorScheme = cinema) { Readable(content) }

/** Words and icons are black unless something says otherwise, also in the dark. */
@Composable
private fun Readable(content: @Composable () -> Unit) = CompositionLocalProvider(LocalContentColor provides MaterialTheme.colorScheme.onSurface, content)
