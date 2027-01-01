package com.rznteam.slopcam

import androidx.annotation.DrawableRes
import androidx.compose.animation.animateColorAsState
import androidx.compose.animation.core.Animatable
import androidx.compose.animation.core.animateDpAsState
import androidx.compose.animation.core.animateFloatAsState
import androidx.compose.animation.core.VectorConverter
import androidx.compose.animation.core.spring
import androidx.compose.foundation.Canvas
import androidx.compose.foundation.Image
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.gestures.awaitEachGesture
import androidx.compose.foundation.gestures.awaitFirstDown
import androidx.compose.foundation.gestures.calculateCentroid
import androidx.compose.foundation.gestures.calculatePan
import androidx.compose.foundation.gestures.calculateZoom
import androidx.compose.foundation.interaction.MutableInteractionSource
import androidx.compose.foundation.interaction.collectIsPressedAsState
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.offset
import androidx.compose.foundation.layout.padding
import androidx.compose.ui.geometry.CornerRadius
import androidx.compose.foundation.lazy.rememberLazyListState
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.lazy.LazyRow
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.text.BasicText
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.rememberUpdatedState
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.draw.clipToBounds
import androidx.compose.ui.draw.scale
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.geometry.Size
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.ColorFilter
import androidx.compose.ui.graphics.ColorMatrix
import androidx.compose.ui.graphics.StrokeCap
import androidx.compose.ui.graphics.drawscope.Stroke
import androidx.compose.ui.hapticfeedback.HapticFeedbackType
import androidx.compose.ui.input.pointer.pointerInput
import androidx.compose.ui.input.pointer.positionChanged
import androidx.compose.ui.input.pointer.util.VelocityTracker
import androidx.compose.ui.platform.LocalHapticFeedback
import androidx.compose.ui.res.painterResource
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.onClick
import androidx.compose.ui.semantics.role
import androidx.compose.ui.semantics.selected
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.TextStyle
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.Dp
import androidx.compose.ui.unit.IntOffset
import androidx.compose.ui.unit.TextUnit
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import kotlinx.coroutines.launch
import kotlin.math.abs
import kotlin.math.hypot
import kotlin.math.roundToInt

object Look {
    val Amber = Color(0xFFFFD60A)
    val Red = Color(0xFFFF3B30)
    val Green = Color(0xFF30D158)
    val Glass = Color(0x73000000)
    val Raised = Color(0xFF1C1C1E)
    val Quiet = Color(0xFFAEAEB2)
}

@Composable
fun Label(
    text: String, modifier: Modifier = Modifier, color: Color = Color.White, size: TextUnit = 13.sp,
    weight: FontWeight = FontWeight.Medium, align: TextAlign = TextAlign.Start, lines: Int = Int.MAX_VALUE,
) = BasicText(text, modifier, TextStyle(color = color, fontSize = size, fontWeight = weight, textAlign = align, fontFeatureSettings = "tnum"),
    maxLines = lines, overflow = TextOverflow.Ellipsis)

@Composable
fun Icon(@DrawableRes id: Int, size: Dp = 24.dp, tint: Color = Color.White) =
    Image(painterResource(id), null, Modifier.size(size), colorFilter = ColorFilter.tint(tint))

/** A round tool with its name underneath. */
@Composable
fun Tool(@DrawableRes icon: Int, label: String, modifier: Modifier = Modifier, on: Boolean = false, onClick: () -> Unit) {
    val touch = remember { MutableInteractionSource() }
    val pressed by touch.collectIsPressedAsState()
    val haptics = LocalHapticFeedback.current
    ToolFace(icon, label, on, pressed, modifier.clickable(touch, null, role = Role.Button) {
        haptics.performHapticFeedback(HapticFeedbackType.TextHandleMove)
        onClick()
    }.semantics { selected = on })
}

@Composable
private fun ToolFace(icon: Int, label: String, on: Boolean, pressed: Boolean, modifier: Modifier) {
    val fill by animateColorAsState(if (on) Look.Amber else Color.White.copy(alpha = 0.14f), label = "fill")
    val scale by animateFloatAsState(if (pressed) 0.92f else 1f, spring(1f, 1200f), label = "press")
    Column(modifier.padding(vertical = 4.dp), horizontalAlignment = Alignment.CenterHorizontally) {
        Box(Modifier.scale(scale).size(46.dp).clip(CircleShape).background(fill), contentAlignment = Alignment.Center) {
            Icon(icon, 24.dp, if (on) Color.Black else Color.White)
        }
        Label(label, Modifier.padding(top = 5.dp), if (on) Look.Amber else Color.White.copy(alpha = 0.85f), 11.sp, align = TextAlign.Center, lines = 1)
    }
}

fun Modifier.holdable(label: String, onHold: (Boolean) -> Unit): Modifier = this
    .semantics { role = Role.Button; contentDescription = label; onClick { onHold(true); onHold(false); true } }
    .pointerInput(label) {
        awaitEachGesture {
            awaitFirstDown().consume()
            onHold(true)
            try { do { val e = awaitPointerEvent(); e.changes.forEach { it.consume() } } while (e.changes.any { it.pressed }) }
            finally { onHold(false) }
        }
    }

/** Moves or turns the camera. The knob stays under the finger and springs back on release. Up is positive. */
@Composable
fun Joystick(label: String, modifier: Modifier = Modifier, size: Dp = 112.dp, onMove: (x: Float, y: Float) -> Unit) {
    val knob = remember { Animatable(Offset.Zero, Offset.VectorConverter) }
    val scope = rememberCoroutineScope()
    val move by rememberUpdatedState(onMove)
    Box(modifier.size(size).semantics { contentDescription = label }.pointerInput(Unit) {
        val reach = this.size.width * 0.32f
        awaitEachGesture {
            val down = awaitFirstDown()
            val start = down.position
            down.consume()
            try {
                while (true) {
                    val change = awaitPointerEvent().changes.firstOrNull { it.id == down.id } ?: break
                    change.consume()
                    if (!change.pressed) break
                    val d = change.position - start
                    val k = (reach / hypot(d.x, d.y).coerceAtLeast(1e-3f)).coerceAtMost(1f)
                    scope.launch { knob.snapTo(d * k) }
                    move(d.x * k / reach, -d.y * k / reach)
                }
            } finally {
                move(0f, 0f)
                scope.launch { knob.animateTo(Offset.Zero, spring(0.8f, 700f)) }
            }
        }
    }.clip(CircleShape).background(Look.Glass).background(Color.White.copy(alpha = 0.10f)).border(1.dp, Color.White.copy(alpha = 0.22f), CircleShape), contentAlignment = Alignment.Center) {
        Box(Modifier.offset { IntOffset(knob.value.x.roundToInt(), knob.value.y.roundToInt()) }
            .size(size * 0.4f).clip(CircleShape).background(Color.White.copy(alpha = 0.92f)))
    }
}

/** Waits for a tap on something, or for a box drawn around it. Answers from the middle, in heights of the picture. */
@Composable
fun Picker(label: String, modifier: Modifier, onPick: (x: Float, y: Float, w: Float, h: Float) -> Unit) {
    var drawn by remember { mutableStateOf<Pair<Offset, Offset>?>(null) }
    val pick by rememberUpdatedState(onPick)
    val haptics = LocalHapticFeedback.current
    Canvas(modifier.semantics { contentDescription = label }.pointerInput(Unit) {
        awaitEachGesture {
            val down = awaitFirstDown().also { it.consume() }
            var end = down.position; var done = false
            while (true) {
                val change = awaitPointerEvent().changes.firstOrNull { it.id == down.id } ?: break
                change.consume(); end = change.position
                if ((end - down.position).getDistance() > viewConfiguration.touchSlop) drawn = down.position to end
                if (!change.pressed) { done = true; break }
            }
            val box = drawn; drawn = null
            if (!done) return@awaitEachGesture
            val h = size.height.toFloat(); val middle = if (box == null) down.position else (box.first + box.second) / 2f
            haptics.performHapticFeedback(HapticFeedbackType.LongPress)
            pick((middle.x - size.width / 2f) / h, (middle.y - h / 2) / h, if (box == null) 0f else abs(end.x - down.position.x) / h, if (box == null) 0f else abs(end.y - down.position.y) / h)
        }
    }) {
        drawRect(Color.Black.copy(alpha = 0.25f))
        val (a, b) = drawn ?: return@Canvas
        drawRect(Look.Amber, Offset(minOf(a.x, b.x), minOf(a.y, b.y)), Size(abs(b.x - a.x), abs(b.y - a.y)), style = Stroke(2.dp.toPx()))
    }
}

/** Four corners around what the camera follows, like the focus frame of a camera. White while it is out of sight. */
@Composable
fun TrackMark(modifier: Modifier, mark: () -> Mark?) = Canvas(modifier.clipToBounds()) {
    val m = mark() ?: return@Canvas
    val c = Offset(size.width / 2 + m.x * size.height, size.height / 2 + m.y * size.height)
    val half = Offset((m.w * size.height / 2).coerceAtLeast(16.dp.toPx()), (m.h * size.height / 2).coerceAtLeast(16.dp.toPx()))
    val arm = minOf(half.x, half.y, 18.dp.toPx())
    val colour = if (m.searching) Color.White.copy(alpha = 0.6f) else Look.Amber
    for (sx in listOf(-1f, 1f)) for (sy in listOf(-1f, 1f)) {
        val corner = c + Offset(half.x * sx, half.y * sy)
        drawLine(colour, corner, corner - Offset(arm * sx, 0f), 2.5.dp.toPx(), StrokeCap.Round)
        drawLine(colour, corner, corner - Offset(0f, arm * sy), 2.5.dp.toPx(), StrokeCap.Round)
    }
}

/** Raises and lowers the camera while held. */
@Composable
fun Lift(upLabel: String, downLabel: String, modifier: Modifier = Modifier, onLift: (Float) -> Unit) {
    @Composable fun Half(icon: Int, label: String, value: Float) {
        var pressed by remember { mutableStateOf(false) }
        Box(Modifier.size(46.dp, 52.dp).background(if (pressed) Color.White.copy(alpha = 0.28f) else Color.Transparent)
            .holdable(label) { pressed = it; onLift(if (it) value else 0f) }, contentAlignment = Alignment.Center) { Icon(icon, 24.dp) }
    }
    Column(modifier.clip(RoundedCornerShape(23.dp)).background(Look.Glass).border(1.dp, Color.White.copy(alpha = 0.22f), RoundedCornerShape(23.dp))) {
        Half(R.drawable.ic_up, upLabel, 1f)
        Half(R.drawable.ic_down, downLabel, -1f)
    }
}

/** The button that takes a photo. */
@Composable
fun Shutter(label: String, modifier: Modifier = Modifier, onClick: () -> Unit) {
    val touch = remember { MutableInteractionSource() }
    val pressed by touch.collectIsPressedAsState()
    val haptics = LocalHapticFeedback.current
    val scale by animateFloatAsState(if (pressed) 0.9f else 1f, spring(1f, 1400f), label = "press")
    Box(modifier.size(74.dp).border(4.dp, Color.White, CircleShape).clickable(touch, null, role = Role.Button) {
        haptics.performHapticFeedback(HapticFeedbackType.LongPress)
        onClick()
    }.semantics { contentDescription = label }, contentAlignment = Alignment.Center) {
        Box(Modifier.scale(scale).size(60.dp).clip(CircleShape).background(Color.White))
    }
}

/** A row of little pictures, each in the colours that the photo would get. */
@Composable
fun Looks(chosen: PhotoLook, modifier: Modifier = Modifier, onChoose: (PhotoLook) -> Unit) {
    val haptics = LocalHapticFeedback.current
    val row = rememberLazyListState(maxOf(0, chosen.ordinal - 2))
    LazyRow(modifier, row, contentPadding = PaddingValues(horizontal = 12.dp), horizontalArrangement = Arrangement.spacedBy(8.dp)) {
        items(PhotoLook.entries) { look ->
            val on = look == chosen
            Column(Modifier.width(62.dp).clickable(remember { MutableInteractionSource() }, null, role = Role.RadioButton) { haptics.performHapticFeedback(HapticFeedbackType.TextHandleMove); onChoose(look) }
                .semantics { selected = on }, horizontalAlignment = Alignment.CenterHorizontally) {
                val paint = remember(look) { ColorFilter.colorMatrix(ColorMatrix(look.forAndroid())) }
                Canvas(Modifier.size(54.dp).clip(RoundedCornerShape(12.dp)).border(if (on) 2.5.dp else 1.dp, if (on) Look.Amber else Color.White.copy(alpha = 0.3f), RoundedCornerShape(12.dp))) {
                    val w = size.width; val h = size.height // an evening on the road
                    drawRect(Color(0xFF6FA8D6), colorFilter = paint)
                    drawCircle(Color(0xFFF2B45C), w * 0.16f, Offset(w * 0.72f, h * 0.3f), colorFilter = paint)
                    drawOval(Color(0xFF4F7F43), Offset(-w * 0.3f, h * 0.45f), Size(w * 1.1f, h * 0.6f), colorFilter = paint)
                    drawRect(Color(0xFF5B5B62), Offset(0f, h * 0.74f), Size(w, h * 0.26f), colorFilter = paint)
                    drawRoundRect(Color(0xFFC8402F), Offset(w * 0.22f, h * 0.58f), Size(w * 0.52f, h * 0.2f), CornerRadius(w * 0.07f), colorFilter = paint)
                    for (x in listOf(0.35f, 0.62f)) drawCircle(Color(0xFF1E1E22), w * 0.07f, Offset(w * x, h * 0.79f), colorFilter = paint)
                }
                Label(look.title, Modifier.padding(top = 5.dp), if (on) Look.Amber else Color.White.copy(alpha = 0.85f), 10.sp, align = TextAlign.Center, lines = 2)
            }
        }
    }
}

/** One finger looks around, two fingers pinch to zoom. */
fun Modifier.lookAndPinch(onLook: (dx: Float, dy: Float, released: Boolean) -> Unit, onPinch: (Float) -> Unit) = pointerInput(Unit) {
    awaitEachGesture {
        val first = awaitFirstDown()
        val speed = VelocityTracker()
        val height = size.height.toFloat()
        var moving = false
        var pinched = false
        var travelled = Offset.Zero
        while (true) {
            val e = awaitPointerEvent()
            val fingers = e.changes.count { it.pressed }
            if (fingers == 0) break
            if (fingers >= 2) {
                pinched = true
                val z = e.calculateZoom()
                if (z != 1f && e.calculateCentroid() != Offset.Unspecified) onPinch(z)
            } else if (!pinched) {
                val c = e.changes.first { it.pressed }
                if (c.id == first.id) speed.addPosition(c.uptimeMillis, c.position)
                val pan = e.calculatePan()
                travelled += pan
                if (!moving && travelled.getDistance() > viewConfiguration.touchSlop) moving = true
                else if (moving && pan != Offset.Zero) onLook(pan.x / height, pan.y / height, false)
            }
            e.changes.forEach { if (it.positionChanged()) it.consume() }
        }
        if (moving) {
            val v = if (pinched) null else speed.calculateVelocity()
            onLook((v?.x ?: 0f) / height, (v?.y ?: 0f) / height, true)
        }
    }
}

@Composable
fun Grid(modifier: Modifier) = Canvas(modifier) {
    val line = Color.White.copy(alpha = 0.35f)
    for (i in 1..2) {
        drawLine(line, Offset(size.width * i / 3, 0f), Offset(size.width * i / 3, size.height), 1.dp.toPx() / 2)
        drawLine(line, Offset(0f, size.height * i / 3), Offset(size.width, size.height * i / 3), 1.dp.toPx() / 2)
    }
}
