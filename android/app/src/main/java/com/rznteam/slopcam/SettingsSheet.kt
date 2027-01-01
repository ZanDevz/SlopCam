package com.rznteam.slopcam

import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxHeight
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.ModalBottomSheet
import androidx.compose.material3.Slider
import androidx.compose.material3.Switch
import androidx.compose.material3.SwitchDefaults
import androidx.compose.material3.rememberModalBottomSheetState
import androidx.compose.runtime.Composable
import androidx.compose.ui.semantics.selected
import androidx.compose.runtime.setValue
import androidx.compose.runtime.remember
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.getValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.draw.shadow
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import java.util.Locale

@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun SettingsSheet(s: Settings, device: Device, traits: Traits, calibrated: Boolean, onChange: (Settings) -> Unit, onCalibrate: () -> Unit, onTurn: () -> Unit, onForget: () -> Unit, onClose: () -> Unit) {
    ModalBottomSheet(onClose, sheetState = rememberModalBottomSheetState(skipPartiallyExpanded = false),
        containerColor = Look.Raised, scrimColor = Color.Black.copy(alpha = 0.3f)) {
        SettingsContent(s, device, traits, calibrated, onChange, onCalibrate, onTurn, onForget)
    }
}

@Composable
fun SettingsContent(s: Settings, device: Device, traits: Traits, calibrated: Boolean, onChange: (Settings) -> Unit, onCalibrate: () -> Unit, onTurn: () -> Unit, onForget: () -> Unit) {
    Column(Modifier.verticalScroll(rememberScrollState()).padding(horizontal = 22.dp).padding(bottom = 28.dp), verticalArrangement = Arrangement.spacedBy(6.dp)) {
        Heading(stringResource(R.string.set_motion))
        if (CamViewModel.WALKING && device.gyro) Amount(stringResource(R.string.set_walk), s.walkScale, 0.5f..3f, times(s.walkScale)) { onChange(s.copy(walkScale = it)) }
        if (CamViewModel.WALKING && device.gyro) Label(stringResource(R.string.walk_hint), color = Look.Quiet, size = 13.sp)
        if (device.gyro) Amount(stringResource(R.string.set_gyro), s.gyro, 0.2f..4f, times(s.gyro)) { onChange(s.copy(gyro = it)) }
        else Label(stringResource(R.string.note_no_gyro), color = Look.Red, size = 13.sp)
        Amount(stringResource(R.string.set_drag), s.drag, 0.2f..4f, times(s.drag)) { onChange(s.copy(drag = it)) }
        val fastest = if (traits.faster) CamViewModel.FASTEST else 1f
        Amount(stringResource(R.string.set_speed), s.speed.coerceAtMost(fastest), 0.25f..fastest, percent(s.speed.coerceAtMost(fastest))) { onChange(s.copy(speed = it)) }
        if (!traits.faster) Label(stringResource(R.string.set_speed_hint), color = Look.Quiet, size = 13.sp)
        Amount(stringResource(R.string.set_slow), s.slowSpeed, 0.05f..0.8f, percent(s.slowSpeed)) { onChange(s.copy(slowSpeed = it)) }
        Toggle(stringResource(R.string.stabilizer), stringResource(R.string.stabilizer_hint), s.steady) { onChange(s.copy(steady = it)) }
        if (s.steady) Amount(stringResource(R.string.set_stabilizer), s.stabilizer, 0.2f..1f, percent(s.stabilizer)) { onChange(s.copy(stabilizer = it)) }
        Amount(stringResource(R.string.set_shake), s.shakeAmount, 0.1f..1f, percent(s.shakeAmount)) { onChange(s.copy(shakeAmount = it)) }
        if (device.tilt) Toggle(stringResource(R.string.tilt), stringResource(R.string.tilt_hint), s.tilt) { onChange(s.copy(tilt = it)) }
        Toggle(stringResource(R.string.set_right), stringResource(R.string.set_right_hint), s.holdRight) { onChange(s.copy(holdRight = it)) }
        Toggle(stringResource(R.string.set_invert), null, s.invertDrag) { onChange(s.copy(invertDrag = it)) }

        Heading(stringResource(R.string.set_match))
        Label(stringResource(if (calibrated) R.string.set_match_done else R.string.set_match_hint), color = if (calibrated) Look.Green else Look.Quiet, size = 13.sp)
        Action(stringResource(R.string.set_calibrate), Look.Amber, onCalibrate)
        Action(stringResource(R.string.set_turn), Color.White, onTurn)

        Heading(stringResource(R.string.set_video))
        Choice(stringResource(R.string.set_shape), Shape.entries, s.shape, { stringResource(SHAPES[it.ordinal]) }) { onChange(s.copy(shape = it)) }
        Label(stringResource(R.string.set_shape_hint), color = Look.Quiet, size = 13.sp)
        var refused by remember { mutableStateOf(false) }
        Choice(stringResource(R.string.set_quality), listOf(null) + Quality.entries, s.quality, { stringResource(if (it == null) R.string.quality_auto else QUALITIES[it.ordinal]) }) {
            refused = it != null && it > device.best
            if (!refused) onChange(s.copy(quality = it))
        }
        Label(stringResource(if (refused) R.string.quality_refused else R.string.set_video_hint), color = if (refused) Look.Red else Look.Quiet, size = 13.sp)
        Choice(stringResource(R.string.set_clip), ClipQuality.entries, s.clip, { stringResource(CLIPS[it.ordinal]) }) { onChange(s.copy(clip = it)) }
        Label(stringResource(R.string.ultra_hint), color = Look.Quiet, size = 13.sp)

        Heading("PC")
        Action(stringResource(R.string.set_forget), Look.Red, onForget)
    }
}

private val SHAPES = listOf(R.string.shape_vertical, R.string.shape_horizontal, R.string.shape_square, R.string.shape_auto)
private val QUALITIES = listOf(R.string.quality_saver, R.string.quality_balanced, R.string.quality_sharp, R.string.ultra)
private val CLIPS = listOf(R.string.clip_small, R.string.clip_high, R.string.clip_best, R.string.ultra)

private fun times(v: Float) = String.format(Locale.US, "%.1f×", v)
private fun percent(v: Float) = "${(v * 100).toInt()}%"

@Composable
private fun Heading(text: String) = Label(text, Modifier.padding(top = 16.dp, bottom = 2.dp), size = 20.sp, weight = FontWeight.SemiBold)

@OptIn(ExperimentalMaterial3Api::class)
@Composable
private fun Amount(name: String, value: Float, range: ClosedFloatingPointRange<Float>, shown: String, onChange: (Float) -> Unit) = Column {
    Row(Modifier.fillMaxWidth(), Arrangement.SpaceBetween) { Label(name, size = 15.sp); Label(shown, color = Look.Quiet, size = 15.sp) }
    Slider(value, onChange, Modifier.semantics { contentDescription = name }, valueRange = range,
        thumb = { Box(Modifier.size(26.dp).shadow(3.dp, CircleShape).background(Color.White, CircleShape)) },
        track = {
            val part = (value - range.start) / (range.endInclusive - range.start)
            Box(Modifier.fillMaxWidth().height(4.dp).clip(CircleShape).background(Color(0xFF48484A))) {
                Box(Modifier.fillMaxWidth(part.coerceIn(0f, 1f)).fillMaxHeight().background(Look.Amber))
            }
        })
}

@Composable
private fun Toggle(name: String, hint: String?, on: Boolean, onChange: (Boolean) -> Unit) =
    Row(Modifier.fillMaxWidth().heightIn(min = 52.dp), Arrangement.SpaceBetween, Alignment.CenterVertically) {
        Column(Modifier.weight(1f).padding(end = 16.dp)) { Label(name, size = 15.sp); if (hint != null) Label(hint, color = Look.Quiet, size = 13.sp) }
        Switch(on, onChange, Modifier.semantics { contentDescription = name }, colors = SwitchDefaults.colors(
            checkedThumbColor = Color.White, checkedTrackColor = Look.Green, uncheckedThumbColor = Color.White,
            uncheckedTrackColor = Color(0xFF48484A), uncheckedBorderColor = Color.Transparent))
    }

@Composable
private fun <T> Choice(name: String, options: List<T>, value: T, text: @Composable (T) -> String, onChange: (T) -> Unit) =
    Column(Modifier.fillMaxWidth().padding(vertical = 4.dp)) {
        Label(name, Modifier.padding(bottom = 6.dp), size = 15.sp)
        Row(Modifier.fillMaxWidth().clip(RoundedCornerShape(10.dp)).background(Color(0xFF2C2C2E)).padding(2.dp)) {
            options.forEach { o ->
                Label(text(o), Modifier.weight(1f).clip(RoundedCornerShape(8.dp)).background(if (o == value) Color(0xFF636366) else Color.Transparent)
                    .clickable(role = Role.RadioButton) { onChange(o) }.semantics { selected = o == value }.padding(horizontal = 4.dp, vertical = 10.dp), size = 13.sp, align = TextAlign.Center, lines = 1)
            }
        }
    }

@Composable
private fun Action(name: String, colour: Color, onClick: () -> Unit) =
    Label(name, Modifier.fillMaxWidth().padding(top = 4.dp).clip(RoundedCornerShape(12.dp)).background(Color(0xFF2C2C2E))
        .clickable(role = Role.Button, onClick = onClick).padding(14.dp), colour, 15.sp, FontWeight.SemiBold, TextAlign.Center)
