package com.rznteam.slopcam

import androidx.compose.animation.core.animateDpAsState
import androidx.compose.animation.core.animateFloatAsState
import androidx.compose.animation.core.spring
import androidx.compose.foundation.Canvas
import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.gestures.awaitEachGesture
import androidx.compose.foundation.gestures.awaitFirstDown
import androidx.compose.foundation.interaction.MutableInteractionSource
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberUpdatedState
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.draw.clipToBounds
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.Path
import androidx.compose.ui.graphics.StrokeCap
import androidx.compose.ui.graphics.graphicsLayer
import androidx.compose.ui.hapticfeedback.HapticFeedbackType
import androidx.compose.ui.input.pointer.pointerInput
import androidx.compose.ui.input.pointer.positionChange
import androidx.compose.ui.platform.LocalHapticFeedback
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.selected
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.TextStyle
import androidx.compose.ui.text.drawText
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.rememberTextMeasurer
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import kotlinx.coroutines.delay
import java.util.Locale
import kotlin.math.PI
import kotlin.math.abs
import kotlin.math.cos
import kotlin.math.log2
import kotlin.math.pow
import kotlin.math.roundToInt
import kotlin.math.sin

private val LENSES = listOf(0.5f, 1f, 2f, 3f)
private val MARKS = LENSES + 5f
/** Every line on the wheel: tenths up to 2, then coarser, so the lines keep a similar distance. */
private val TICKS = (5..20).map { it / 10f } + (9..20).map { it / 4f }
private const val DEGREES_PER_DOUBLING = 17f

fun zoomText(zoom: Float): String {
    val tenths = (zoom * 10).roundToInt()
    return if (tenths < 10) ".$tenths" else String.format(Locale.US, "%.1f", tenths / 10f).removeSuffix(".0")
}

/** Tap a lens to glide to it. Slide sideways and a wheel opens that zooms continuously under the finger. */
@Composable
fun ZoomControl(zoom: Float, label: String, modifier: Modifier = Modifier, open: Boolean = false, onOpen: (Boolean) -> Unit = {}, onZoom: (Float) -> Unit) {
    val now by rememberUpdatedState(zoom)
    val set by rememberUpdatedState(onZoom)
    val haptics = LocalHapticFeedback.current
    var turning by remember { mutableStateOf(open) }
    var touches by remember { mutableIntStateOf(0) }
    var touching by remember { mutableStateOf(open) }
    LaunchedEffect(touching, touches) { if (!touching && turning) { delay(1100); turning = false } }
    LaunchedEffect(turning) { onOpen(turning) }
    val shown by animateFloatAsState(if (turning) 1f else 0f, spring(1f, 500f), label = "wheel")

    Box((if (turning) modifier.fillMaxWidth().height(116.dp) else modifier).pointerInput(Unit) {
        // The wheel's rim passes under the finger, so the zoom changes by the angle it was turned.
        val perPixel = 1 / (WHEEL_RADIUS.dp.toPx() * DEGREES_PER_DOUBLING * PI.toFloat() / 180)
        awaitEachGesture {
            val down = awaitFirstDown(requireUnconsumed = false)
            touches++
            touching = true
            var target = log2(now)
            var travelled = 0f
            var sliding = turning
            try {
                while (true) {
                    val c = awaitPointerEvent().changes.firstOrNull { it.id == down.id && it.pressed } ?: break
                    val dx = c.positionChange().x
                    travelled += dx
                    if (!sliding && abs(travelled) > viewConfiguration.touchSlop) { sliding = true; turning = true }
                    else if (sliding) {
                        c.consume()
                        val before = 2f.pow(target)
                        target = (target - dx * perPixel).coerceIn(log2(MotionEngine.MIN_ZOOM), log2(MotionEngine.MAX_ZOOM))
                        val after = 2f.pow(target)
                        if (MARKS.any { (it > before) != (it > after) }) haptics.performHapticFeedback(HapticFeedbackType.TextHandleMove)
                        set(after)
                    }
                }
            } finally { touching = false }
        }
    }, contentAlignment = Alignment.BottomCenter) {
        if (shown > 0.01f) Wheel(zoom, Modifier.fillMaxWidth().height(116.dp).graphicsLayer { alpha = shown; translationY = (1 - shown) * 28.dp.toPx() })
        if (!turning) Lenses(zoom, label, Modifier.graphicsLayer { alpha = 1 - shown }) { haptics.performHapticFeedback(HapticFeedbackType.TextHandleMove); set(it) }
    }
}

@Composable
private fun Lenses(zoom: Float, label: String, modifier: Modifier, onZoom: (Float) -> Unit) {
    // Like on a phone, a lens stays selected until the zoom reaches the next one.
    val current = LENSES.lastOrNull { zoom >= it - 0.04f } ?: LENSES.first()
    Row(modifier.clip(CircleShape).background(Look.Glass).padding(3.dp), Arrangement.spacedBy(2.dp)) {
        LENSES.forEach { lens ->
            val on = lens == current
            val size by animateDpAsState(if (on) 38.dp else 28.dp, spring(0.9f, 700f), label = "lens")
            Box(Modifier.size(40.dp).clickable(remember { MutableInteractionSource() }, null, role = Role.Button) { onZoom(lens) }
                .semantics { contentDescription = "$label ${zoomText(lens)}×"; selected = on }, contentAlignment = Alignment.Center) {
                Box(Modifier.size(size).clip(CircleShape).background(Color.Black.copy(alpha = 0.5f)), contentAlignment = Alignment.Center) {
                    Label(if (on) zoomText(zoom) + "×" else zoomText(lens), color = if (on) Look.Amber else Color.White,
                        size = if (on) 13.sp else 11.sp, weight = FontWeight.SemiBold, lines = 1)
                }
            }
        }
    }
}

private const val WHEEL_RADIUS = 330

@Composable
private fun Wheel(zoom: Float, modifier: Modifier) {
    val measure = rememberTextMeasurer()
    Box(modifier.clipToBounds()) {
        Canvas(Modifier.fillMaxSize()) {
            val r = WHEEL_RADIUS.dp.toPx()
            val c = Offset(size.width / 2, 34.dp.toPx() + r)
            drawCircle(Color.Black.copy(alpha = 0.55f), r, c)
            fun rim(value: Float, inset: Float): Offset {
                val a = (log2(value) - log2(zoom)) * DEGREES_PER_DOUBLING * PI.toFloat() / 180
                return Offset(c.x + sin(a) * (r - inset), c.y - cos(a) * (r - inset))
            }
            for (t in TICKS) {
                val mark = t in MARKS
                val from = rim(t, 9.dp.toPx())
                if (from.x < -20 || from.x > size.width + 20) continue
                drawLine(Color.White.copy(alpha = if (mark) 1f else 0.45f), from, rim(t, (if (mark) 21 else 17).dp.toPx()), (if (mark) 2 else 1).dp.toPx(), StrokeCap.Round)
                if (mark) {
                    val text = measure.measure(zoomText(t), TextStyle(Color.White, 12.sp, FontWeight.SemiBold))
                    drawText(text, topLeft = rim(t, 34.dp.toPx()) - Offset(text.size.width / 2f, text.size.height / 2f))
                }
            }
            val tip = 34.dp.toPx() + 6.dp.toPx()
            drawPath(Path().apply { moveTo(c.x - 5.dp.toPx(), 34.dp.toPx() - 2.dp.toPx()); lineTo(c.x + 5.dp.toPx(), 34.dp.toPx() - 2.dp.toPx()); lineTo(c.x, tip); close() }, Look.Amber)
        }
        Label(zoomText(zoom) + "×", Modifier.align(Alignment.TopCenter).clip(CircleShape).background(Look.Glass).padding(horizontal = 10.dp, vertical = 4.dp),
            Look.Amber, 15.sp, FontWeight.SemiBold, lines = 1)
    }
}
