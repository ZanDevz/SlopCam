package com.rznteam.slopcam

import androidx.compose.animation.core.Animatable
import androidx.compose.animation.core.CubicBezierEasing
import androidx.compose.animation.core.LinearEasing
import androidx.compose.animation.core.tween
import androidx.compose.foundation.Canvas
import androidx.compose.foundation.clickable
import androidx.compose.foundation.interaction.MutableInteractionSource
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.padding
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.remember
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.geometry.Size
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.Path
import androidx.compose.ui.graphics.PathFillType
import androidx.compose.ui.graphics.StrokeCap
import androidx.compose.ui.graphics.drawscope.Stroke
import androidx.compose.ui.graphics.graphicsLayer
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.em
import androidx.compose.ui.unit.sp
import androidx.compose.ui.geometry.Rect
import androidx.compose.ui.text.TextStyle
import androidx.compose.foundation.text.BasicText
import kotlin.math.hypot

private val Out = CubicBezierEasing(0.22f, 1f, 0.36f, 1f)
private val InOut = CubicBezierEasing(0.65f, 0f, 0.35f, 1f)
const val INTRO_MILLIS = 2100

/**
 * The logo draws itself, then its ring opens like an iris and the live picture is behind it.
 * A tap skips it. With animations switched off in Android it ends at once.
 */
@Composable
fun Intro(onDone: () -> Unit) {
    val time = remember { Animatable(0f) }
    LaunchedEffect(Unit) { time.animateTo(1f, tween(INTRO_MILLIS, easing = LinearEasing)); onDone() }
    IntroFrame({ time.value }, Modifier.clickable(remember { MutableInteractionSource() }, null, onClick = onDone))
}

/** One moment of the intro, from 0 to 1. */
@Composable
fun IntroFrame(at: () -> Float, modifier: Modifier = Modifier) {
    fun part(from: Float, to: Float) = ((at() - from) / (to - from)).coerceIn(0f, 1f)
    Box(modifier.fillMaxSize(), contentAlignment = Alignment.Center) {
        Canvas(Modifier.fillMaxSize()) {
            val draw = InOut.transform(part(0.04f, 0.42f))
            val lens = Out.transform(part(0.26f, 0.56f))
            val open = InOut.transform(part(0.74f, 1f))
            val ring = 46.dp.toPx()
            val middle = Offset(center.x, center.y - 26.dp.toPx())
            val radius = ring + (hypot(size.width, size.height) * 0.62f - ring) * open
            val line = 9.dp.toPx() * (1 - open * 0.6f)

            // Everything outside the ring is black; inside, the black fades as the iris opens.
            val outside = Path().apply {
                fillType = PathFillType.EvenOdd
                addRect(Rect(Offset.Zero, size))
                addOval(Rect(middle, radius))
            }
            drawPath(outside, Color.Black)
            drawCircle(Color.Black.copy(alpha = 1 - open), radius, middle)
            drawArc(Color.White.copy(alpha = 1 - open), -90f, 360f * draw, false, middle - Offset(radius, radius), Size(radius * 2, radius * 2), style = Stroke(line, cap = StrokeCap.Round))
            if (lens > 0f) drawCircle(Look.Amber.copy(alpha = (lens * (1 - open * 1.6f)).coerceIn(0f, 1f)), 30.dp.toPx() * (0.55f + 0.45f * lens) * (1 + open * 1.4f), middle)
        }
        BasicText(stringResource(R.string.app_name), Modifier.padding(top = 118.dp).graphicsLayer {
            val rise = Out.transform(part(0.38f, 0.66f))
            alpha = rise * (1 - part(0.72f, 0.82f))
            translationY = (1 - rise) * 10.dp.toPx()
        }, TextStyle(Color.White, 26.sp, FontWeight.SemiBold, letterSpacing = (-0.01).em))
    }
}
