package com.rznteam.slopcam

import android.graphics.Bitmap
import androidx.compose.animation.AnimatedVisibility
import androidx.compose.animation.core.animateFloatAsState
import androidx.compose.animation.core.spring
import androidx.compose.animation.fadeIn
import androidx.compose.animation.fadeOut
import androidx.compose.animation.slideInVertically
import androidx.compose.animation.slideOutVertically
import androidx.compose.foundation.Image
import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.gestures.awaitEachGesture
import androidx.compose.foundation.gestures.awaitFirstDown
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.BoxScope
import androidx.compose.foundation.layout.BoxWithConstraints
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.WindowInsets
import androidx.compose.foundation.layout.asPaddingValues
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.offset
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.requiredSize
import androidx.compose.foundation.layout.safeDrawing
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.widthIn
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableLongStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.alpha
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.asImageBitmap
import androidx.compose.ui.graphics.graphicsLayer
import androidx.compose.ui.hapticfeedback.HapticFeedbackType
import androidx.compose.ui.input.pointer.pointerInput
import androidx.compose.ui.layout.ContentScale
import androidx.compose.ui.platform.LocalHapticFeedback
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.selected
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.draw.clipToBounds
import androidx.compose.ui.unit.Dp
import androidx.compose.ui.unit.IntOffset
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.lerp
import androidx.compose.ui.unit.sp
import kotlinx.coroutines.delay
import kotlin.math.PI
import kotlin.math.sin

/** Everything the camera screen shows. */
data class CamUi(
    val link: Link, val pc: PcState, val pcName: String, val fps: Int, val ping: Int, val aspect: Float,
    val device: Device, val gyroOn: Boolean, val shake: Shake, val dolly: Boolean, val zoom: Float,
    val photoMode: Boolean, val recordingSince: Long, val thumbnail: Bitmap?, val note: Note?, val calibrating: Boolean, val transfer: Float?, val settings: Settings,
    /** Width by height of all that was filmed; [aspect] is the part in the middle that shows. */
    val filmed: Float = aspect, val slow: Boolean = false, val tracking: Tracking = Tracking.OFF,
)

/** Everything it can do. */
interface CamActions {
    fun toggleGyro()
    fun center()
    fun setShake(shake: Shake)
    fun hit()
    fun toggleDolly()
    fun toggleFreecam()
    fun trustFreecam()
    fun toggleTilt()
    fun straighten()
    fun nextShape()
    fun toggleGrid()
    fun tilt(direction: Int)
    fun toggleSlow()
    fun steer(x: Float)
    fun toggleTracking()
    fun pick(x: Float, y: Float, w: Float, h: Float)
    fun move(x: Float, y: Float)
    fun lift(z: Float)
    fun look(dx: Float, dy: Float, released: Boolean)
    fun zoomTo(factor: Float)
    fun zoomBy(factor: Float)
    fun setPhotoMode(photo: Boolean)
    fun shutter()
    fun openLastShot()
    fun openSettings()
    fun scanAgain()
}

private val TopBar = 46.dp
private val ControlsHeight = 230.dp

/** Always upright, like filming for a phone screen: the picture on top, the controls under the thumb. */
@Composable
fun CameraScreen(ui: CamUi, act: CamActions, trayOpen: Boolean = false, wheelOpen: Boolean = false, mark: () -> Mark? = { null }, video: @Composable (Modifier) -> Unit) {
    val ready = ui.link == Link.CONNECTED && ui.pc != PcState.WAITING_FOR_GAME // otherwise there is nothing to fly through yet
    val armed = ui.pc == PcState.READY && ui.link == Link.CONNECTED // locked until the freecam is on
    val dim by animateFloatAsState(if (armed) 1f else 0.4f, label = "locked")
    var tray by remember { mutableStateOf(trayOpen) }
    var wheel by remember { mutableStateOf(wheelOpen) }
    BoxWithConstraints(Modifier.fillMaxSize().background(Color.Black)) {
        val height = minOf(maxHeight, maxWidth / ui.aspect)
        val inset = WindowInsets.safeDrawing.asPaddingValues().calculateTopPadding()
        // Below the top bar where the screen is tall enough, otherwise behind it.
        // A wide or square picture floats in the middle of the free space.
        val spare = maxHeight - inset - TopBar - ControlsHeight - height
        val top = if (spare > 0.dp) inset + TopBar + spare / 2 else minOf(maxHeight - height, inset + TopBar).coerceAtLeast(0.dp)
        val picking = ui.tracking == Tracking.PICKING
        Box(Modifier.fillMaxSize().then(if (picking) Modifier else Modifier.lookAndPinch(act::look, act::zoomBy))) {
            Box(Modifier.padding(top = top).fillMaxWidth().height(height), contentAlignment = Alignment.Center) {
                val picture = Modifier.requiredSize(height * ui.aspect, height)
                // More is filmed than shown, so that the corners stay filled when the picture leans.
                Box(picture.clipToBounds(), contentAlignment = Alignment.Center) {
                    video(if (ui.filmed > ui.aspect) Modifier.requiredSize(height * ui.filmed, height) else Modifier.requiredSize(height * ui.aspect, height * ui.aspect / ui.filmed))
                }
                if (ui.settings.grid) Grid(picture)
                if (picking) Picker(stringResource(R.string.track_pick), picture, act::pick) else if (ui.tracking != Tracking.OFF) TrackMark(picture, mark)
            }
        }
        Box(Modifier.safeTop().height(TopBar).fillMaxWidth().padding(horizontal = 12.dp)) {
            LivePill(ui, Modifier.align(Alignment.CenterStart))
            Timer(ui, Modifier.align(Alignment.Center))
            Row(Modifier.align(Alignment.CenterEnd), verticalAlignment = Alignment.CenterVertically) { ShapeButton(ui, act); SettingsButton(act) }
        }
        Message(ui, act)
        Column(Modifier.align(Alignment.BottomCenter).fillMaxWidth()) {
            if (ready) {
                AnimatedVisibility(!tray, enter = fadeIn(), exit = fadeOut()) {
                    Row(Modifier.fillMaxWidth().padding(start = 12.dp, end = 12.dp, bottom = 10.dp), Arrangement.SpaceBetween, Alignment.Bottom) {
                        val free = ui.tracking < Tracking.FOLLOWING // otherwise the PC steers
                        Steer(stringResource(R.string.steer), Modifier.alpha(if (free) dim else 0.4f), onSteer = act::steer)
                        Column(verticalArrangement = Arrangement.spacedBy(10.dp)) {
                            RoundButton(R.drawable.ic_track, stringResource(if (ui.tracking == Tracking.OFF) R.string.track else R.string.track_stop), Modifier.alpha(dim), ui.tracking != Tracking.OFF, act::toggleTracking)
                            Lift(stringResource(R.string.rise), stringResource(R.string.sink), Modifier.alpha(dim), act::lift)
                        }
                    }
                }
                AnimatedVisibility(tray, enter = fadeIn(spring(1f, 700f)) + slideInVertically(spring(1f, 500f)) { it / 4 },
                    exit = fadeOut(spring(1f, 900f)) + slideOutVertically(spring(1f, 700f)) { it / 4 }) { Tray(ui, act) }
                Box(Modifier.fillMaxWidth().padding(bottom = 10.dp), contentAlignment = Alignment.BottomCenter) {
                    if (!wheel) {
                        RoundButton(if (ui.gyroOn) R.drawable.ic_gyro else R.drawable.ic_hand, stringResource(if (ui.gyroOn) R.string.gyro_on else R.string.gyro_off),
                            Modifier.align(Alignment.BottomStart).padding(start = 12.dp).alpha(if (ui.device.gyro) 1f else 0.4f), ui.gyroOn, act::toggleGyro)
                        RoundButton(R.drawable.ic_effects, stringResource(R.string.tools), Modifier.align(Alignment.BottomEnd).padding(end = 12.dp),
                            tray || ui.shake != Shake.OFF || ui.dolly || ui.slow) { tray = !tray }
                    }
                    ZoomControl(ui.zoom, stringResource(R.string.zoom), open = wheelOpen, onOpen = { wheel = it }, onZoom = act::zoomTo)
                }
            }
            Column(Modifier.background(Color.Black.copy(alpha = 0.5f)).fillMaxWidth().safeBottom(), horizontalAlignment = Alignment.CenterHorizontally) {
                Row(Modifier.padding(top = 4.dp)) { Modes(ui, act) }
                Controls(ui, act, dim)
            }
        }
    }
}

/**
 * Video: last shot, joystick, record button. Photo: last shot, shutter in the middle, joystick on the right.
 * Shutter and joystick trade places when the mode changes.
 */
@Composable
private fun Controls(ui: CamUi, act: CamActions, dim: Float) {
    val swap by animateFloatAsState(if (ui.photoMode) 1f else 0f, spring(0.9f, 320f), label = "mode")
    BoxWithConstraints(Modifier.fillMaxWidth().height(124.dp), contentAlignment = Alignment.CenterStart) {
        val middle = maxWidth / 2
        val side = maxWidth - maxOf(maxWidth * 0.155f, 54.dp)
        fun at(x: Dp, half: Dp) = Modifier.offset { IntOffset((x - half).roundToPx(), 0) }
        LastShot(ui, act, at(maxWidth - side, 26.dp))
        Joystick(stringResource(R.string.move), at(lerp(middle, side, swap), 56.dp).graphicsLayer {
            val s = 1 - 0.18f * swap - 0.25f * sin(PI.toFloat() * swap.coerceIn(0f, 1f))
            scaleX = s; scaleY = s; alpha = dim
        }, onMove = act::move)
        Shutter(ui.photoMode, ui.recordingSince != 0L, stringResource(if (ui.photoMode) R.string.take_photo else if (ui.recordingSince != 0L) R.string.stop else R.string.record),
            at(lerp(side, middle, swap), 37.dp).alpha(if (ui.recordingSince != 0L) 1f else dim), act::shutter)
    }
}

@Composable
private fun RoundButton(icon: Int, label: String, modifier: Modifier, on: Boolean, onClick: () -> Unit) {
    val haptics = LocalHapticFeedback.current
    Box(modifier.size(46.dp).clip(CircleShape).background(if (on) Look.Amber else Look.Glass)
        .clickable(role = Role.Button) { haptics.performHapticFeedback(HapticFeedbackType.TextHandleMove); onClick() }
        .semantics { contentDescription = label; selected = on }, contentAlignment = Alignment.Center) {
        Icon(icon, 24.dp, if (on) Color.Black else Color.White)
    }
}

/** Effects and the rarer controls, one tap away so that they do not cover the picture. */
@Composable
private fun Tray(ui: CamUi, act: CamActions) = Column(Modifier.padding(horizontal = 10.dp).padding(bottom = 10.dp).fillMaxWidth()
    .clip(RoundedCornerShape(24.dp)).background(Color(0xCC1C1C1E)).pointerInput(Unit) { awaitEachGesture { awaitFirstDown() } }.padding(8.dp)) {
    Row(Modifier.fillMaxWidth().clip(CircleShape).background(Color.White.copy(alpha = 0.10f)).padding(3.dp)) {
        listOf(Shake.OFF to R.string.shake_off, Shake.HANDHELD to R.string.shake_hand, Shake.WALK to R.string.shake_walk, Shake.CAR to R.string.shake_car).forEach { (kind, name) ->
            val on = ui.shake == kind
            Label(stringResource(name), Modifier.weight(1f).clip(CircleShape).background(if (on) Look.Amber else Color.Transparent)
                .clickable(role = Role.Tab) { act.setShake(kind) }.semantics { selected = on }.padding(vertical = 10.dp),
                if (on) Color.Black else Color.White, 12.sp, FontWeight.SemiBold, TextAlign.Center, 1)
        }
    }
    Row(Modifier.padding(top = 6.dp)) {
        val w = Modifier.weight(1f)
        Tool(R.drawable.ic_center, stringResource(R.string.center), w, onClick = act::center)
        Tool(R.drawable.ic_hit, stringResource(R.string.hit), w, onClick = act::hit)
        Tool(R.drawable.ic_dolly, stringResource(R.string.dolly), w, ui.dolly, act::toggleDolly)
        Tool(R.drawable.ic_grid, stringResource(R.string.grid), w, ui.settings.grid, act::toggleGrid)
        Tool(R.drawable.ic_freecam, stringResource(R.string.freecam), w, ui.pc == PcState.READY, act::toggleFreecam)
    }
    Row {
        val w = Modifier.weight(1f)
        Tool(R.drawable.ic_tilt, stringResource(R.string.follow_tilt), w.alpha(if (ui.device.tilt) 1f else 0.4f), ui.settings.followRoll && ui.device.tilt, act::toggleTilt)
        HoldTool(R.drawable.ic_roll_left, stringResource(R.string.roll_left), w) { act.tilt(if (it) -1 else 0) }
        HoldTool(R.drawable.ic_roll_right, stringResource(R.string.roll_right), w) { act.tilt(if (it) 1 else 0) }
        Tool(R.drawable.ic_level, stringResource(R.string.level), w, onClick = act::straighten)
        Tool(R.drawable.ic_slow, stringResource(R.string.slow), w, ui.slow, act::toggleSlow)
    }
}

/** Says what is missing before the shot can start, and what to do about it. */
@Composable
private fun BoxScope.Message(ui: CamUi, act: CamActions) {
    val connected = ui.link == Link.CONNECTED
    val text = when {
        ui.link == Link.REFUSED -> R.string.msg_refused
        ui.link == Link.OUTDATED -> R.string.msg_outdated
        ui.link == Link.UNREACHABLE -> R.string.msg_unreachable
        !connected -> R.string.msg_connecting
        ui.pc == PcState.WAITING_FOR_GAME -> R.string.msg_no_game
        ui.pc == PcState.STARTING -> R.string.msg_starting
        ui.pc == PcState.FAILED -> R.string.msg_failed
        ui.pc == PcState.NO_FFMPEG -> R.string.msg_no_ffmpeg
        ui.pc == PcState.PC_UNSUPPORTED -> R.string.msg_pc_unsupported
        ui.calibrating -> R.string.msg_calibrating
        ui.pc == PcState.INPUT_OFF -> R.string.msg_input_off
        ui.pc == PcState.NOT_FOCUSED -> R.string.msg_not_focused
        ui.pc == PcState.FREECAM_CHECKING -> R.string.msg_freecam_checking
        ui.pc == PcState.FREECAM_MISSING -> R.string.msg_freecam_missing
        ui.pc == PcState.FREECAM_OFF -> R.string.msg_freecam_off
        ui.tracking == Tracking.PICKING -> R.string.msg_track_pick
        ui.tracking == Tracking.SEARCHING -> R.string.msg_track_searching
        else -> null
    }
    val note = when (ui.note) {
        Note.SAVED -> R.string.note_saved
        Note.SAVE_FAILED -> R.string.note_save_failed
        Note.RECORD_FAILED -> R.string.note_record_failed
        Note.NO_GYRO -> R.string.note_no_gyro
        Note.NO_TILT -> R.string.note_no_tilt
        Note.HELD_ODDLY -> R.string.note_held_oddly
        Note.FREECAM_FIRST -> R.string.note_freecam_first
        Note.CALIBRATED -> R.string.note_calibrated
        Note.CALIBRATION_FAILED -> R.string.note_calibration_failed
        Note.TRACK_LOST -> R.string.note_track_lost
        null -> null
    }
    // "Turn the freecam on first" already stands there, together with the button that does it.
    val offer = connected && (ui.pc == PcState.FREECAM_OFF || ui.pc == PcState.FREECAM_MISSING) && !ui.calibrating
    val hint = note.takeUnless { offer && ui.note == Note.FREECAM_FIRST }
    val shown = hint ?: text ?: return
    Column(Modifier.align(Alignment.TopCenter).safeTop().padding(top = TopBar + 12.dp, start = 24.dp, end = 24.dp).widthIn(max = 340.dp)
        .clip(RoundedCornerShape(18.dp)).background(Color(0xCC1C1C1E)).padding(horizontal = 18.dp, vertical = 12.dp),
        horizontalAlignment = Alignment.CenterHorizontally) {
        Label(stringResource(shown, ui.pcName), size = 14.sp, align = TextAlign.Center)
        if (hint == null && offer) {
            Pill(stringResource(R.string.freecam_enter), act::toggleFreecam)
            if (ui.pc == PcState.FREECAM_MISSING) Label(stringResource(R.string.freecam_trust), Modifier.clip(CircleShape).clickable(role = Role.Button, onClick = act::trustFreecam)
                .padding(horizontal = 14.dp, vertical = 10.dp), Color.White, 14.sp)
        }
        if (hint == null && !connected && ui.link != Link.CONNECTING) {
            Label(stringResource(R.string.scan_again), Modifier.clip(CircleShape).clickable(role = Role.Button, onClick = act::scanAgain)
                .padding(horizontal = 14.dp, vertical = 10.dp), Look.Amber, 14.sp, FontWeight.SemiBold)
        }
    }
}

@Composable
private fun Pill(text: String, onClick: () -> Unit) = Label(text, Modifier.padding(top = 10.dp).clip(CircleShape).background(Look.Amber)
    .clickable(role = Role.Button, onClick = onClick).padding(horizontal = 20.dp, vertical = 11.dp), Color.Black, 15.sp, FontWeight.SemiBold)

/** The outline of the picture; every tap takes the next one. */
@Composable
private fun ShapeButton(ui: CamUi, act: CamActions) {
    val label = stringResource(R.string.set_shape)
    val name = when (ui.settings.shape) { Shape.VERTICAL -> "9:16"; Shape.HORIZONTAL -> "16:9"; Shape.SQUARE -> "1:1"; Shape.AUTO -> "Auto" }
    Label(name, Modifier.clip(CircleShape).clickable(role = Role.Button, onClick = act::nextShape).semantics { contentDescription = label }
        .padding(horizontal = 8.dp, vertical = 14.dp), size = 13.sp, weight = FontWeight.SemiBold, lines = 1)
}

@Composable
private fun LivePill(ui: CamUi, modifier: Modifier) {
    val live = ui.link == Link.CONNECTED && ui.pc !in setOf(PcState.WAITING_FOR_GAME, PcState.STARTING, PcState.FAILED, PcState.NO_FFMPEG, PcState.PC_UNSUPPORTED)
    Row(modifier.clip(CircleShape).background(Look.Glass).padding(horizontal = 11.dp, vertical = 6.dp),
        verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(6.dp)) {
        Box(Modifier.size(7.dp).clip(CircleShape).background(if (live) Look.Green else if (ui.link == Link.REFUSED || ui.link == Link.OUTDATED) Look.Red else Look.Amber))
        Label(if (live) "${ui.fps} fps · ${ui.ping} ms" else stringResource(if (ui.link == Link.CONNECTED) R.string.standby else R.string.offline), size = 12.sp, lines = 1)
    }
}

@Composable
private fun Timer(ui: CamUi, modifier: Modifier) {
    if (ui.photoMode && ui.recordingSince == 0L) return
    var now by remember { mutableLongStateOf(android.os.SystemClock.elapsedRealtime()) }
    LaunchedEffect(ui.recordingSince) { while (ui.recordingSince != 0L) { now = android.os.SystemClock.elapsedRealtime(); delay(200) } }
    val s = if (ui.recordingSince == 0L) 0 else ((now - ui.recordingSince).coerceAtLeast(0) / 1000).toInt()
    Label("%02d:%02d:%02d".format(s / 3600, s / 60 % 60, s % 60),
        modifier.clip(RoundedCornerShape(5.dp)).background(if (ui.recordingSince != 0L) Look.Red else Look.Glass).padding(horizontal = 8.dp, vertical = 4.dp),
        size = 15.sp, lines = 1)
}

@Composable
private fun Modes(ui: CamUi, act: CamActions) = listOf(false to R.string.mode_video, true to R.string.mode_photo).forEach { (photo, name) ->
    val on = ui.photoMode == photo
    Label(stringResource(name), Modifier.clip(CircleShape).clickable(enabled = ui.recordingSince == 0L, role = Role.Tab) { act.setPhotoMode(photo) }
        .padding(horizontal = 10.dp, vertical = 8.dp), if (on) Look.Amber else Color.White, 13.sp, if (on) FontWeight.SemiBold else FontWeight.Medium, lines = 1)
}

@Composable
private fun SettingsButton(act: CamActions, modifier: Modifier = Modifier) {
    val label = stringResource(R.string.settings)
    Box(modifier.size(44.dp).clip(CircleShape).clickable(role = Role.Button, onClick = act::openSettings).semantics { contentDescription = label },
        contentAlignment = Alignment.Center) { Icon(R.drawable.ic_settings) }
}

@Composable
private fun LastShot(ui: CamUi, act: CamActions, modifier: Modifier) {
    val label = stringResource(R.string.last_shot)
    Box(modifier.size(52.dp), contentAlignment = Alignment.Center) {
        Box(Modifier.size(52.dp).clip(RoundedCornerShape(9.dp)).background(Look.Raised)
            .clickable(enabled = ui.thumbnail != null, role = Role.Button, onClick = act::openLastShot).semantics { contentDescription = label }) {
            AnimatedVisibility(ui.thumbnail != null, enter = fadeIn(), exit = fadeOut()) {
                ui.thumbnail?.let { Image(it.asImageBitmap(), null, Modifier.fillMaxSize(), contentScale = ContentScale.Crop) }
            }
        }
        if (ui.transfer != null) Box(Modifier.size(52.dp).clip(RoundedCornerShape(9.dp)).background(Color(0xB3000000)), contentAlignment = Alignment.Center) {
            Label("${(ui.transfer * 100).toInt()}%", size = 13.sp, weight = FontWeight.SemiBold, lines = 1)
        }
    }
}

/** Asks before a link from outside the app connects this phone to a PC. */
@Composable
fun AskToPair(p: Pairing, onYes: () -> Unit, onNo: () -> Unit) = Box(Modifier.fillMaxSize().background(Color(0xCC000000)).pointerInput(Unit) { awaitEachGesture { awaitFirstDown().consume() } },
    contentAlignment = Alignment.Center) {
    Column(Modifier.padding(28.dp).widthIn(max = 340.dp).clip(RoundedCornerShape(22.dp)).background(Look.Raised).padding(22.dp), horizontalAlignment = Alignment.CenterHorizontally) {
        Label(stringResource(R.string.ask_pair, p.name), size = 17.sp, weight = FontWeight.SemiBold, align = TextAlign.Center)
        Label(stringResource(R.string.ask_pair_hint, p.hosts.first()), Modifier.padding(top = 8.dp), Look.Quiet, 14.sp, align = TextAlign.Center)
        Pill(stringResource(R.string.ask_pair_yes), onYes)
        Label(stringResource(R.string.ask_pair_no), Modifier.padding(top = 4.dp).clip(CircleShape).clickable(role = Role.Button, onClick = onNo).padding(horizontal = 18.dp, vertical = 11.dp), size = 15.sp)
    }
}

/** This phone cannot show the picture at all, so nothing else would work either. */
@Composable
fun UnsupportedScreen() = Column(Modifier.fillMaxSize().background(Color.Black).padding(36.dp), Arrangement.Center, Alignment.CenterHorizontally) {
    Label("Device Not Supported", size = 24.sp, weight = FontWeight.SemiBold, align = TextAlign.Center)
    Label(stringResource(R.string.no_decoder), Modifier.padding(top = 10.dp).widthIn(max = 320.dp), Look.Quiet, 15.sp, align = TextAlign.Center)
}
