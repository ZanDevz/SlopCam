package com.rznteam.slopcam

import android.graphics.Bitmap
import android.os.Build
import androidx.activity.compose.BackHandler
import androidx.compose.animation.AnimatedVisibility
import androidx.compose.animation.animateColorAsState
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
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxHeight
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.requiredSize
import androidx.compose.foundation.layout.safeDrawing
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.widthIn
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.layout.safeDrawingPadding
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import kotlinx.coroutines.delay
import java.util.Locale
import androidx.compose.runtime.getValue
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
import androidx.compose.ui.semantics.clearAndSetSemantics
import androidx.compose.ui.semantics.onClick
import androidx.compose.ui.semantics.role
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.draw.clipToBounds
import androidx.compose.ui.unit.Dp
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp

/** Everything the camera screen shows. */
data class CamUi(
    val link: Link, val pc: PcState, val pcName: String, val fps: Int, val ping: Int, val aspect: Float,
    val device: Device, val gyroOn: Boolean, val shake: Shake, val dolly: Boolean, val zoom: Float,
    val photoMode: Boolean, val thumbnail: Bitmap?, val note: Note?, val calibrating: Boolean, val transfer: Float?, val settings: Settings,
    /** Width by height of all that was filmed; [aspect] is the part in the middle that shows. */
    val filmed: Float = aspect, val slow: Boolean = false, val tracking: Tracking = Tracking.OFF,
    val scan: Scan = Scan(), val traits: Traits = Traits(), val look: PhotoLook = PhotoLook.ORIGINAL,
    val walk: Walk = Walk.OFF,
    /** The phone walks through the game instead of the joysticks flying. */
    val walkMode: Boolean = false,
)

/** How far the camera goes up and down for each metre of the phone, one tap after the other. */
val WalkScales = listOf(0.5f, 1f, 1.5f, 2f, 3f)

/** Everything it can do. */
interface CamActions {
    fun toggleGyro()
    fun center()
    fun toggleWalk()
    fun nextWalkScale()
    fun setShake(shake: Shake)
    fun toggleDolly()
    fun toggleFreecam()
    fun trustFreecam()
    fun checkFreecam()
    fun cancelScan()
    fun toggleStabilizer()
    fun choose(look: PhotoLook)
    fun nextShape()
    fun toggleGrid()
    fun toggleSlow()
    fun turn(x: Float, y: Float)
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
fun CameraScreen(ui: CamUi, act: CamActions, trayOpen: Boolean = false, wheelOpen: Boolean = false, looksOpen: Boolean = false, mark: () -> Mark? = { null }, video: @Composable (Modifier) -> Unit) {
    val ready = ui.link == Link.CONNECTED && ui.pc != PcState.WAITING_FOR_GAME // otherwise there is nothing to fly through yet
    val armed = ui.pc == PcState.READY && ui.link == Link.CONNECTED // locked until the freecam is on
    val dim by animateFloatAsState(if (armed) 1f else 0.4f, label = "locked")
    var tray by remember { mutableStateOf(trayOpen) }
    var wheel by remember { mutableStateOf(wheelOpen) }
    var looks by remember { mutableStateOf(looksOpen) }
    val choosing = looks && ui.photoMode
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
        Row(Modifier.safeTop().height(TopBar).fillMaxWidth().padding(horizontal = 12.dp), Arrangement.SpaceBetween, Alignment.CenterVertically) {
            LivePill(ui, Modifier)
            if (ui.walkMode) WalkPill(ui) else GyroSwitch(ui, Modifier, act::toggleGyro)
            Row(verticalAlignment = Alignment.CenterVertically) { ShapeButton(ui, act); SettingsButton(act) }
        }
        if (CamViewModel.WALKING) ControlModes(ui, Modifier.align(Alignment.TopCenter).safeTop().padding(top = TopBar), act::toggleWalk)
        Message(ui, act)
        Column(Modifier.align(Alignment.BottomCenter).fillMaxWidth()) {
            if (ready) {
                AnimatedVisibility(!tray && !choosing, enter = fadeIn(), exit = fadeOut()) {
                    Row(Modifier.fillMaxWidth().padding(start = 12.dp, end = 12.dp, bottom = 10.dp), Arrangement.SpaceBetween, Alignment.Bottom) {
                        if (ui.photoMode) Column(verticalArrangement = Arrangement.spacedBy(10.dp)) {
                            LastShot(ui, act, Modifier)
                            RoundButton(R.drawable.ic_filters, stringResource(R.string.filters), Modifier.padding(start = 1.dp), ui.look != PhotoLook.ORIGINAL) { looks = true }
                        } else Spacer(Modifier)
                        Column(verticalArrangement = Arrangement.spacedBy(10.dp), horizontalAlignment = Alignment.CenterHorizontally) {
                            if (CamViewModel.TRACKING) RoundButton(R.drawable.ic_track, stringResource(R.string.track), Modifier.alpha(dim), ui.tracking != Tracking.OFF, act::toggleTracking)
                            // Crouching and standing on tiptoe does the same with the phone.
                            if (ui.walkMode) WalkScale(ui.settings.walkScale, act::nextWalkScale)
                            else Lift(stringResource(R.string.rise), stringResource(R.string.sink), Modifier.alpha(dim), act::lift)
                        }
                    }
                }
                AnimatedVisibility(tray, enter = fadeIn(spring(1f, 700f)) + slideInVertically(spring(1f, 500f)) { it / 4 },
                    exit = fadeOut(spring(1f, 900f)) + slideOutVertically(spring(1f, 700f)) { it / 4 }) { Tray(ui, act) }
                AnimatedVisibility(choosing && !tray, enter = fadeIn(spring(1f, 700f)) + slideInVertically(spring(1f, 500f)) { it / 4 },
                    exit = fadeOut(spring(1f, 900f)) + slideOutVertically(spring(1f, 700f)) { it / 4 }) { Looks(ui.look, Modifier.fillMaxWidth().padding(bottom = 10.dp).background(Color(0x8C000000)).padding(vertical = 8.dp), act::choose) }
                Box(Modifier.fillMaxWidth().padding(bottom = 10.dp), contentAlignment = Alignment.BottomCenter) {
                    if (!wheel) {
                        if (choosing) RoundButton(R.drawable.ic_filters, stringResource(R.string.filters), Modifier.align(Alignment.BottomStart).padding(start = 12.dp), true) { looks = false }
                        else RoundButton(R.drawable.ic_slow, stringResource(R.string.slow), Modifier.align(Alignment.BottomStart).padding(start = 12.dp), ui.slow, act::toggleSlow)
                        RoundButton(R.drawable.ic_effects, stringResource(R.string.tools), Modifier.align(Alignment.BottomEnd).padding(end = 12.dp),
                            tray || ui.shake != Shake.OFF || ui.dolly) { tray = !tray; looks = false }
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
 * The phone itself turns the camera, so one joystick is enough: it flies. Without the gyro a second one turns the camera.
 * In the middle is what the mode is about: flying, or the shutter.
 */
@Composable
private fun Controls(ui: CamUi, act: CamActions, dim: Float) {
    BoxWithConstraints(Modifier.fillMaxWidth().height(126.dp)) {
        val size = minOf(104.dp, (maxWidth - 74.dp - 40.dp) / 2)
        val turning = if (ui.tracking < Tracking.FOLLOWING) dim else 0.4f // otherwise the PC turns it
        if (ui.gyroOn) {
            Stick(stringResource(R.string.move), if (ui.photoMode) size else 108.dp, Modifier.align(if (ui.photoMode) Alignment.CenterStart else Alignment.Center).padding(start = if (ui.photoMode) 14.dp else 0.dp).alpha(dim), act::move)
            if (ui.photoMode) Shutter(stringResource(R.string.take_photo), Modifier.align(Alignment.Center).alpha(dim), act::shutter)
            Tool(R.drawable.ic_center, stringResource(R.string.center), Modifier.align(Alignment.CenterEnd).padding(end = 12.dp).width(74.dp).alpha(turning), onClick = act::center)
            return@BoxWithConstraints
        }
        Stick(stringResource(R.string.move), size, Modifier.align(Alignment.CenterStart).padding(start = 14.dp).alpha(dim), act::move)
        Stick(stringResource(R.string.look), size, Modifier.align(Alignment.CenterEnd).padding(end = 14.dp).alpha(turning), act::turn)
        if (ui.photoMode) Shutter(stringResource(R.string.take_photo), Modifier.align(Alignment.Center).alpha(dim), act::shutter)
        else Tool(R.drawable.ic_center, stringResource(R.string.center), Modifier.align(Alignment.Center).width(74.dp).alpha(turning), onClick = act::center)
    }
}

@Composable
private fun Stick(name: String, size: Dp, modifier: Modifier, onMove: (Float, Float) -> Unit) = Column(modifier, horizontalAlignment = Alignment.CenterHorizontally) {
    Joystick(name, size = size, onMove = onMove)
    Label(name, Modifier.padding(top = 3.dp), Color.White.copy(alpha = 0.7f), 11.sp, lines = 1)
}

/** The two ways to use the app. Where the phone cannot tell where it is in the room, the second one is locked. */
@Composable
private fun ControlModes(ui: CamUi, modifier: Modifier, onToggle: () -> Unit) {
    val haptics = LocalHapticFeedback.current
    Row(modifier.clip(CircleShape).background(Look.Glass).padding(3.dp)) {
        listOf(false to R.string.mode_joystick, true to R.string.walk).forEach { (walking, name) ->
            val on = ui.walkMode == walking; val locked = walking && ui.walk <= Walk.UNSUPPORTED
            val fill by animateColorAsState(if (on) Color.White else Color.Transparent, label = "mode")
            Row(Modifier.clip(CircleShape).background(fill).clickable(role = Role.Tab) { if (!on) { haptics.performHapticFeedback(HapticFeedbackType.TextHandleMove); onToggle() } }
                .semantics { selected = on }.alpha(if (locked) 0.5f else 1f).width(112.dp).padding(vertical = 8.dp), Arrangement.spacedBy(5.dp, Alignment.CenterHorizontally), Alignment.CenterVertically) {
                val ink = if (on) Color.Black else Color.White
                Icon(if (locked) R.drawable.ic_lock else if (walking) R.drawable.ic_walk else R.drawable.ic_joystick, 17.dp, ink)
                Label(stringResource(name), color = ink, size = 13.sp, weight = FontWeight.SemiBold, lines = 1)
            }
        }
    }
}

/** Whether the phone knows where it is at this moment. */
@Composable
private fun WalkPill(ui: CamUi) = Row(Modifier.clip(CircleShape).background(Look.Glass).padding(horizontal = 11.dp, vertical = 6.dp), Arrangement.spacedBy(6.dp), Alignment.CenterVertically) {
    Box(Modifier.size(7.dp).clip(CircleShape).background(when (ui.walk) { Walk.ON -> Look.Green; Walk.LOST -> Look.Red; else -> Look.Amber }))
    Label(stringResource(when (ui.walk) { Walk.ON -> R.string.walk_tracking; Walk.LOST -> R.string.walk_lost; Walk.STARTING -> R.string.walk_starting; else -> R.string.standby }), size = 12.sp, lines = 1)
}

/** How large the steps are; every tap takes the next size. */
@Composable
private fun WalkScale(scale: Float, onClick: () -> Unit) {
    val label = stringResource(R.string.set_walk)
    Column(Modifier.size(50.dp).clip(CircleShape).background(Look.Glass).clickable(role = Role.Button, onClick = onClick).semantics { contentDescription = label }, Arrangement.Center, Alignment.CenterHorizontally) {
        Label(if (scale % 1f < 0.05f) "${scale.toInt()}×" else String.format(Locale.US, "%.1f×", scale), size = 15.sp, weight = FontWeight.SemiBold, lines = 1)
        Label(stringResource(R.string.walk_steps), size = 9.5.sp, lines = 1)
    }
}

/** Whether moving the phone turns and tilts the camera. */
@Composable
private fun GyroSwitch(ui: CamUi, modifier: Modifier, onClick: () -> Unit) {
    val haptics = LocalHapticFeedback.current
    val fill by animateColorAsState(if (ui.gyroOn) Look.Amber else Look.Glass, label = "gyro")
    val ink = if (ui.gyroOn) Color.Black else Color.White
    Box(modifier.height(44.dp).clip(CircleShape).clickable(role = Role.Switch) { haptics.performHapticFeedback(HapticFeedbackType.TextHandleMove); onClick() }.semantics { selected = ui.gyroOn }
        .alpha(if (ui.device.gyro) 1f else 0.4f), contentAlignment = Alignment.Center) {
        Row(Modifier.clip(CircleShape).background(fill).padding(start = 8.dp, end = 11.dp, top = 5.dp, bottom = 5.dp), Arrangement.spacedBy(4.dp), Alignment.CenterVertically) {
            Icon(R.drawable.ic_gyro, 18.dp, ink)
            Label(stringResource(if (ui.gyroOn) R.string.gyro_on else R.string.gyro_off), color = ink, size = 12.sp, weight = FontWeight.SemiBold, lines = 1)
        }
    }
}

@Composable
private fun RoundButton(icon: Int, label: String, modifier: Modifier, on: Boolean, onClick: () -> Unit) {
    val haptics = LocalHapticFeedback.current
    Box(modifier.size(50.dp).clip(CircleShape).background(if (on) Look.Amber else Look.Glass)
        .clickable(role = Role.Button) { haptics.performHapticFeedback(HapticFeedbackType.TextHandleMove); onClick() }
        .clearAndSetSemantics { contentDescription = label; role = Role.Button; selected = on; onClick { onClick(); true } }, contentAlignment = Alignment.Center) {
        val ink = if (on) Color.Black else Color.White
        Column(horizontalAlignment = Alignment.CenterHorizontally) { Icon(icon, 21.dp, ink); Label(label, color = ink, size = 9.5.sp, lines = 1) }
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
        if (ui.photoMode && !ui.gyroOn) Tool(R.drawable.ic_center, stringResource(R.string.center), w, onClick = act::center)
        Tool(R.drawable.ic_dolly, stringResource(R.string.dolly), w, ui.dolly, act::toggleDolly)
        Tool(R.drawable.ic_stabilizer, stringResource(R.string.stabilizer), w, ui.settings.steady, act::toggleStabilizer)
        Tool(R.drawable.ic_grid, stringResource(R.string.grid), w, ui.settings.grid, act::toggleGrid)
        Tool(R.drawable.ic_freecam, stringResource(R.string.freecam), w, ui.pc == PcState.READY, act::toggleFreecam)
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
        ui.pc == PcState.FREECAM_CHECKING -> if (ui.scan.step == "keys") R.string.msg_scan_keys else if (ui.scan.step == "features") R.string.msg_scan_features else R.string.msg_scan_look
        ui.pc == PcState.FREECAM_MISSING -> R.string.msg_freecam_missing
        ui.pc == PcState.FREECAM_OFF -> R.string.msg_freecam_off
        ui.tracking == Tracking.PICKING -> R.string.msg_track_pick
        ui.tracking == Tracking.SEARCHING -> R.string.msg_track_searching
        else -> null
    }
    val note = when (ui.note) {
        Note.SAVED -> R.string.note_saved
        Note.SAVE_FAILED -> R.string.note_save_failed
        Note.FREECAM_ON -> if (ui.traits.tilts) R.string.note_freecam_on else R.string.note_freecam_on_picture
        Note.NO_GYRO -> R.string.note_no_gyro
        Note.NO_TILT -> R.string.note_no_tilt
        Note.HELD_ODDLY -> R.string.note_held_oddly
        Note.FREECAM_FIRST -> R.string.note_freecam_first
        Note.CALIBRATED -> R.string.note_calibrated
        Note.CALIBRATION_FAILED -> R.string.note_calibration_failed
        Note.TRACK_LOST -> R.string.note_track_lost
        Note.WALK_ON -> R.string.note_walk_on
        Note.WALK_LOST -> R.string.note_walk_lost
        Note.WALK_FAILED -> R.string.note_walk_failed
        Note.NO_WALK -> R.string.note_no_walk
        null -> null
    }
    // "Turn the freecam on first" already stands there, together with the button that does it.
    val offer = connected && (ui.pc == PcState.FREECAM_OFF || ui.pc == PcState.FREECAM_MISSING) && !ui.calibrating
    val hint = note.takeUnless { offer && ui.note == Note.FREECAM_FIRST }
    val shown = hint ?: text ?: return
    Column(Modifier.align(Alignment.TopCenter).safeTop().padding(top = TopBar + if (CamViewModel.WALKING) 54.dp else 10.dp, start = 24.dp, end = 24.dp).widthIn(max = 340.dp)
        .clip(RoundedCornerShape(18.dp)).background(Color(0xCC1C1C1E)).padding(horizontal = 18.dp, vertical = 12.dp),
        horizontalAlignment = Alignment.CenterHorizontally) {
        if (hint == null && connected && ui.pc == PcState.FREECAM_CHECKING) Label(stringResource(R.string.processing), Modifier.padding(bottom = 4.dp), Look.Amber, 15.sp, FontWeight.SemiBold)
        if (ui.note == Note.FREECAM_ON) Features(ui.traits)
        Label(stringResource(shown, ui.pcName), size = 14.sp, align = TextAlign.Center)
        if (hint == null && connected && ui.pc == PcState.FREECAM_CHECKING) {
            val part by animateFloatAsState(ui.scan.part, spring(1f, 60f), label = "scan")
            Box(Modifier.padding(top = 12.dp).width(220.dp).height(5.dp).clip(CircleShape).background(Color.White.copy(alpha = 0.18f))) {
                Box(Modifier.fillMaxWidth(part.coerceIn(0.03f, 1f)).fillMaxHeight().clip(CircleShape).background(Look.Amber))
            }
            if (ui.scan.keys.isNotEmpty()) Label(ui.scan.keys, Modifier.padding(top = 8.dp), size = 17.sp, weight = FontWeight.SemiBold, lines = 1)
            Quiet(stringResource(R.string.scan_cancel), act::cancelScan)
        }
        if (hint == null && offer) {
            Pill(stringResource(if (ui.pc == PcState.FREECAM_MISSING) R.string.freecam_again else R.string.freecam_enter), act::toggleFreecam)
            Quiet(stringResource(R.string.freecam_check), act::checkFreecam)
            if (ui.pc == PcState.FREECAM_MISSING) Quiet(stringResource(R.string.freecam_trust), act::trustFreecam)
        }
        if (hint == null && !connected && ui.link != Link.CONNECTING) {
            Label(stringResource(R.string.scan_again), Modifier.clip(CircleShape).clickable(role = Role.Button, onClick = act::scanAgain)
                .padding(horizontal = 14.dp, vertical = 10.dp), Look.Amber, 14.sp, FontWeight.SemiBold)
        }
    }
}

/** What this game's freecam can do, as the scan found out. */
@Composable
private fun Features(traits: Traits) {
    Label(if (traits.keys.isEmpty()) "Freecam On" else "Freecam On · ${traits.keys}", size = 15.sp, weight = FontWeight.SemiBold, lines = 1)
    Row(Modifier.padding(vertical = 8.dp), Arrangement.spacedBy(6.dp)) {
        listOf(R.string.tilt to traits.tilts, R.string.slow to true, R.string.fast to traits.faster).forEach { (name, has) ->
            Label((if (has) "✓ " else "✕ ") + stringResource(name), Modifier.clip(CircleShape).background(if (has) Look.Green.copy(alpha = 0.25f) else Color.White.copy(alpha = 0.12f))
                .padding(horizontal = 10.dp, vertical = 5.dp), if (has) Color.White else Look.Quiet, 13.sp, lines = 1)
        }
    }
}

/** A second choice: only words. */
@Composable
private fun Quiet(text: String, onClick: () -> Unit) = Label(text, Modifier.padding(top = 2.dp).clip(CircleShape).clickable(role = Role.Button, onClick = onClick)
    .padding(horizontal = 14.dp, vertical = 11.dp), Color.White, 14.sp, align = TextAlign.Center)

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
private fun Modes(ui: CamUi, act: CamActions) = listOf(false to R.string.mode_live, true to R.string.mode_photo).forEach { (photo, name) ->
    val on = ui.photoMode == photo
    Label(stringResource(name), Modifier.clip(CircleShape).clickable(role = Role.Tab) { act.setPhotoMode(photo) }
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

/** The last photo, large. A tap anywhere goes back to the camera, which goes on all the while. */
@Composable
fun ShotView(photo: Bitmap?, onGallery: () -> Unit, onClose: () -> Unit) {
    BackHandler(onBack = onClose)
    Box(Modifier.fillMaxSize().background(Color(0xF2000000)).clickable(onClick = onClose), contentAlignment = Alignment.Center) {
        if (photo != null) Image(photo.asImageBitmap(), stringResource(R.string.last_shot), Modifier.fillMaxSize().padding(16.dp), contentScale = ContentScale.Fit)
        Label(stringResource(R.string.open_gallery), Modifier.align(Alignment.BottomCenter).safeBottom().padding(bottom = 18.dp).clip(CircleShape).background(Look.Raised)
            .clickable(role = Role.Button, onClick = onGallery).padding(horizontal = 18.dp, vertical = 11.dp), size = 14.sp, weight = FontWeight.SemiBold)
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

/**
 * What this phone can do, before anything else. The first time it waits to be read, afterwards it only flashes by.
 * Whatever is missing is locked from then on, and it says what works instead.
 */
@Composable
fun DeviceScan(device: Device, walk: Walk, wait: Boolean, onDone: () -> Unit) {
    val known = walk != Walk.CHECKING
    LaunchedEffect(known) { if (known && !wait) { delay(1300); onDone() } }
    Column(Modifier.fillMaxSize().background(Color.Black).then(if (known && !wait) Modifier.clickable(onClick = onDone) else Modifier).safeDrawingPadding().verticalScroll(rememberScrollState()).padding(28.dp),
        Arrangement.Center, Alignment.CenterHorizontally) {
        Label(if (known) "Device Scan" else stringResource(R.string.processing), size = 26.sp, weight = FontWeight.SemiBold)
        Label(if (Build.MODEL.startsWith(Build.MANUFACTURER, true)) Build.MODEL else "${Build.MANUFACTURER.replaceFirstChar { it.uppercase() }} ${Build.MODEL}", Modifier.padding(top = 4.dp, bottom = 20.dp), Look.Quiet, 14.sp, align = TextAlign.Center)
        Column(Modifier.widthIn(max = 360.dp).fillMaxWidth().clip(RoundedCornerShape(20.dp)).background(Look.Raised).padding(vertical = 6.dp)) {
            Found("Gyro", stringResource(if (device.gyro) R.string.scan_gyro else R.string.scan_no_gyro), device.gyro)
            Found("Tilt Sensor", stringResource(if (device.tilt) R.string.scan_tilt else R.string.scan_no_tilt), device.tilt)
            if (CamViewModel.WALKING) Found("ARCore", stringResource(when (walk) { Walk.CHECKING -> R.string.scan_asking; Walk.UNSUPPORTED -> R.string.scan_no_arcore; Walk.INSTALL -> R.string.scan_arcore_install; else -> R.string.scan_arcore }), if (known) walk > Walk.UNSUPPORTED else null)
            if (CamViewModel.WALKING) Found("Depth Camera (ToF)", stringResource(if (device.depth) R.string.scan_depth else R.string.scan_no_depth), if (device.depth) true else null)
        }
        Column(Modifier.padding(top = 14.dp).widthIn(max = 360.dp).fillMaxWidth().clip(RoundedCornerShape(20.dp)).background(Look.Raised).padding(vertical = 6.dp)) {
            Found("Joystick", stringResource(R.string.scan_joystick), true)
            if (CamViewModel.WALKING) Found("AR Walk", stringResource(when (walk) { Walk.CHECKING -> R.string.scan_asking; Walk.UNSUPPORTED -> R.string.scan_walk_locked; Walk.INSTALL -> R.string.scan_walk_install; else -> R.string.scan_walk }), if (known) walk > Walk.UNSUPPORTED else null)
        }
        if (wait) Box(Modifier.padding(top = 14.dp).alpha(if (known) 1f else 0.35f)) { Pill(stringResource(R.string.scan_continue)) { if (known) onDone() } }
    }
}

/** One line of it. Null: neither good nor bad. */
@Composable
private fun Found(name: String, says: String, good: Boolean?) = Row(Modifier.fillMaxWidth().padding(horizontal = 16.dp, vertical = 9.dp), Arrangement.spacedBy(12.dp), Alignment.CenterVertically) {
    Label(when (good) { true -> "✓"; false -> "✕"; null -> "–" }, Modifier.width(18.dp), when (good) { true -> Look.Green; false -> Look.Red; null -> Look.Quiet }, 17.sp, FontWeight.SemiBold, TextAlign.Center, 1)
    Column { Label(name, size = 15.sp, weight = FontWeight.SemiBold); Label(says, color = Look.Quiet, size = 13.sp) }
}

/** This phone cannot show the picture at all, so nothing else would work either. */
@Composable
fun UnsupportedScreen() = Column(Modifier.fillMaxSize().background(Color.Black).padding(36.dp), Arrangement.Center, Alignment.CenterHorizontally) {
    Label("Device Not Supported", size = 24.sp, weight = FontWeight.SemiBold, align = TextAlign.Center)
    Label(stringResource(R.string.no_decoder), Modifier.padding(top = 10.dp).widthIn(max = 320.dp), Look.Quiet, 15.sp, align = TextAlign.Center)
}
