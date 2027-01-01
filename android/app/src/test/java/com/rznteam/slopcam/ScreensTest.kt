package com.rznteam.slopcam

import android.graphics.Bitmap
import android.graphics.BitmapFactory
import androidx.compose.foundation.Image
import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.setValue
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.asImageBitmap
import androidx.compose.ui.layout.ContentScale
import androidx.activity.ComponentActivity
import androidx.compose.ui.test.junit4.createAndroidComposeRule
import androidx.compose.ui.test.onRoot
import androidx.compose.ui.test.onNodeWithContentDescription
import androidx.compose.ui.test.onNodeWithText
import androidx.compose.ui.test.performClick
import androidx.compose.ui.test.performTouchInput
import androidx.compose.ui.geometry.Offset
import org.junit.Assert.assertEquals
import org.junit.Assert.assertTrue
import org.junit.Rule
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.annotation.Config
import org.robolectric.annotation.GraphicsMode
import java.io.File

/** Renders the real screens on the PC and touches them. Pictures land in app/build/screens. */
@RunWith(RobolectricTestRunner::class)
@GraphicsMode(GraphicsMode.Mode.NATIVE)
@Config(sdk = [35], qualifiers = "in-w392dp-h852dp-420dpi")
class ScreensTest {
    @get:Rule val compose = createAndroidComposeRule<ComponentActivity>()

    private val sample: Bitmap? = System.getProperty("slopcam.picture")?.let(::File)?.takeIf { it.exists() }?.let { BitmapFactory.decodeFile(it.path) }
    private val phone = Device(gyro = true, tilt = true, decoder = true, tier = Tier.HIGH, best = Quality.SHARP)
    private val ui = CamUi(Link.CONNECTED, PcState.READY, "PC-STUDIO", 60, 4, 9f / 16, phone, true, Shake.OFF, false, 1f, false, sample, null, false, null, Settings())

    private class Recorded : CamActions {
        val calls = mutableListOf<String>()
        val moves = mutableListOf<Pair<Float, Float>>()
        val looks = mutableListOf<Triple<Float, Float, Boolean>>()
        val zooms = mutableListOf<Float>()
        val pinches = mutableListOf<Float>()
        override fun toggleGyro() { calls += "gyro" }
        override fun center() { calls += "center" }
        override fun toggleWalk() { calls += "walk" }
        override fun nextWalkScale() { calls += "steps" }
        override fun setShake(shake: Shake) { calls += "shake $shake" }
        override fun toggleDolly() { calls += "dolly" }
        override fun toggleFreecam() { calls += "freecam" }
        override fun toggleGrid() { calls += "grid" }
        override fun trustFreecam() { calls += "trust" }
        override fun checkFreecam() { calls += "check" }
        override fun cancelScan() { calls += "cancel" }
        override fun toggleStabilizer() { calls += "stabilizer" }
        override fun choose(look: PhotoLook) { calls += "look $look" }
        override fun nextShape() { calls += "shape" }
        override fun toggleSlow() { calls += "slow" }
        val turns = mutableListOf<Pair<Float, Float>>()
        val picks = mutableListOf<List<Float>>()
        override fun turn(x: Float, y: Float) { turns += x to y }
        override fun toggleTracking() { calls += "track" }
        override fun pick(x: Float, y: Float, w: Float, h: Float) { picks += listOf(x, y, w, h) }
        override fun move(x: Float, y: Float) { moves += x to y }
        override fun lift(z: Float) { calls += "lift $z" }
        override fun look(dx: Float, dy: Float, released: Boolean) { looks += Triple(dx, dy, released) }
        override fun zoomTo(factor: Float) { zooms += factor }
        override fun zoomBy(factor: Float) { pinches += factor }
        override fun setPhotoMode(photo: Boolean) { calls += "photo $photo" }
        override fun shutter() { calls += "shutter" }
        override fun openLastShot() { calls += "last" }
        override fun openSettings() { calls += "settings" }
        override fun scanAgain() { calls += "scan" }
    }
    private val act = Recorded()

    @Composable private fun Picture(m: Modifier) =
        if (sample != null) Image(sample.asImageBitmap(), null, m, contentScale = ContentScale.Crop) else Box(m.background(Color(0xFF35506B)))

    private fun shoot(name: String, content: @Composable () -> Unit) {
        compose.setContent(content)
        compose.waitForIdle()
        val out = File("build/screens").apply { mkdirs() }
        File(out, "$name.png").outputStream().use { file ->
            val view = compose.activity.window.decorView
            val picture = Bitmap.createBitmap(view.width, view.height, Bitmap.Config.ARGB_8888)
            compose.runOnUiThread { view.draw(android.graphics.Canvas(picture)) }
            picture.compress(Bitmap.CompressFormat.PNG, 100, file)
        }
    }

    @Test fun live() = shoot("live") { CameraScreen(ui.copy(settings = Settings(grid = true)), act) { Picture(it) } }

    @Test fun zooming() = shoot("live_zoom") {
        CameraScreen(ui.copy(zoom = 1.7f, settings = Settings(grid = true)), act, wheelOpen = true) { Picture(it) }
    }

    @Test fun horizontal() = shoot("horizontal") { CameraScreen(ui.copy(aspect = 16f / 9, settings = Settings(shape = Shape.HORIZONTAL), transfer = 0.42f), act) { Picture(it) } }
    @Test fun square() = shoot("square") { CameraScreen(ui.copy(aspect = 1f, settings = Settings(shape = Shape.SQUARE)), act) { Picture(it) } }
    @Test fun lockedUntilFreecam() = shoot("freecam_off") { CameraScreen(ui.copy(pc = PcState.FREECAM_OFF), act) { Picture(it) } }
    @Test fun gameWithoutFreecam() = shoot("freecam_missing") { CameraScreen(ui.copy(pc = PcState.FREECAM_MISSING), act) { Picture(it) } }
    @Test fun scanning() = shoot("freecam_scan") { CameraScreen(ui.copy(pc = PcState.FREECAM_CHECKING, scan = Scan("keys", "Shift+Z", 0.4f)), act) { Picture(it) } }
    @Test fun whatTheGameCanDo() = shoot("freecam_on") { CameraScreen(ui.copy(note = Note.FREECAM_ON, traits = Traits("Shift+P", tilts = true, slows = true)), act) { Picture(it) } }
    @Test fun filters() = shoot("photo_filters") { CameraScreen(ui.copy(photoMode = true, look = PhotoLook.DRAMATIC), act, looksOpen = true) { Picture(it) } }
    @Test fun lockedWalk() = shoot("walk_locked") { CameraScreen(ui.copy(walk = Walk.UNSUPPORTED, note = Note.NO_WALK), act) { Picture(it) } }
    @Test fun deviceScan() = shoot("device_scan") { DeviceScan(phone, Walk.OFF, true) {} }
    @Test fun deviceScanWithout() = shoot("device_scan_locked") { DeviceScan(phone.copy(gyro = false), Walk.UNSUPPORTED, true) {} }

    @Test fun theDeviceScanWaitsUntilItKnows() {
        var walk by androidx.compose.runtime.mutableStateOf(Walk.CHECKING); var done = 0
        compose.setContent { DeviceScan(phone, walk, true) { done++ } }
        compose.onNodeWithText("Lanjut").performClick()
        assertEquals(0, done)
        walk = Walk.UNSUPPORTED; compose.waitForIdle()
        if (CamViewModel.WALKING) compose.onNodeWithText("Device Not Supported", substring = true).assertExists()
        compose.onNodeWithText("Lanjut").performClick()
        assertEquals(1, done)
    }

    @Test fun unsupportedPhone() = shoot("unsupported") { UnsupportedScreen() }
    @Test fun askBeforeALinkPairs() = shoot("ask_pair") { Box { CameraScreen(ui, act) { Picture(it) }; AskToPair(Pairing(listOf("192.168.1.7"), 1, ByteArray(16), "PC-STUDIO", ""), {}, {}) } }
    @Test @Config(qualifiers = "in-w392dp-h852dp-420dpi")
    fun settingsBottom() = shoot("settings_video") { Box(Modifier.fillMaxSize().background(Look.Raised)) { SettingsContent(Settings(), phone.copy(best = Quality.BALANCED), Traits(faster = true), true, {}, {}, {}, {}) }
        androidx.compose.runtime.LaunchedEffect(Unit) { } }

    @Test fun theFreecamButtonIsRightThere() {
        compose.setContent { CameraScreen(ui.copy(pc = PcState.FREECAM_MISSING), act) { Box(it) } }
        compose.onNodeWithText("Scan lagi").performClick()
        compose.onNodeWithText("Sudah menyala").performClick()
        compose.onNodeWithText("Tetap pakai").performClick()
        compose.onNodeWithContentDescription("Picture Shape").performClick()
        assertEquals(listOf("freecam", "check", "trust", "shape"), act.calls)
    }

    @Test fun photo() = shoot("photo") { CameraScreen(ui.copy(photoMode = true, zoom = 0.5f), act) { Picture(it) } }

    @Test fun effects() = shoot("effects") { CameraScreen(ui.copy(shake = Shake.CAR, zoom = 2f), act, trayOpen = true) { Picture(it) } }

    @Test fun withoutGyro() = shoot("without_gyro") { CameraScreen(ui.copy(device = phone.copy(gyro = false), gyroOn = false, note = Note.NO_GYRO), act) { Picture(it) } }

    @Test @Config(qualifiers = "in-w320dp-h568dp-320dpi")
    fun smallPhone() = shoot("small_phone") { CameraScreen(ui.copy(shake = Shake.WALK), act) { Picture(it) } }

    @Test @Config(qualifiers = "in-w320dp-h568dp-320dpi")
    fun smallPhoneOffline() = shoot("small_phone_offline") { CameraScreen(ui.copy(link = Link.UNREACHABLE), act) { Box(it) } }

    @Test fun introStart() = shoot("intro_1") { Box { Picture(Modifier.fillMaxSize()); IntroFrame({ 0.3f }) } }
    @Test fun introLogo() = shoot("intro_2") { Box { Picture(Modifier.fillMaxSize()); IntroFrame({ 0.7f }) } }
    @Test fun introOpens() = shoot("intro_3") { Box { Picture(Modifier.fillMaxSize()); IntroFrame({ 0.86f }) } }

    @Test fun introEndsByItselfOrWithATap() {
        var done = 0
        compose.mainClock.autoAdvance = false
        compose.setContent { Intro { done++ } }
        compose.mainClock.advanceTimeBy(INTRO_MILLIS - 200L)
        assertEquals(0, done)
        compose.onRoot().performClick()
        compose.mainClock.advanceTimeBy(100)
        assertEquals("a tap skips it", 1, done)
        compose.mainClock.advanceTimeBy(300)
        assertEquals(2, done)
    }

    @Test fun settingsList() = shoot("settings") { Box(Modifier.fillMaxSize().background(Look.Raised)) { SettingsContent(Settings(), phone, Traits(), false, {}, {}, {}, {}) } }

    @Test fun pairing() = shoot("pairing") { PairingLayout(true, false, {}) { Box(Modifier.fillMaxSize().background(Color(0xFF3A3F47))) } }

    @Test fun controlsDoWhatTheySay() {
        compose.setContent { CameraScreen(ui, act) { Box(it) } }
        compose.onNodeWithText("Center").performClick()
        compose.onNodeWithText("Gyro On").performClick()
        compose.onNodeWithText("AR Walk").run { if (CamViewModel.WALKING) performClick() else assertDoesNotExist() }
        compose.onNodeWithContentDescription("Height Scale").assertDoesNotExist()
        compose.onNodeWithContentDescription("Look").assertDoesNotExist()
        compose.onNodeWithContentDescription("Slow").performClick()
        compose.onNodeWithContentDescription("Effects").performClick()
        compose.onNodeWithText("Stabilizer").performClick()
        compose.onNodeWithText("Car").performClick()
        compose.onNodeWithContentDescription("Effects").performClick()
        compose.onNodeWithText("PHOTO").performClick()
        compose.onNodeWithContentDescription("Zoom 2×").performClick()
        assertEquals(listOfNotNull("center", "gyro", "walk".takeIf { CamViewModel.WALKING }, "slow", "stabilizer", "shake CAR", "photo true"), act.calls)
        assertEquals(listOf(2f), act.zooms)

        compose.onNodeWithContentDescription("Move").performTouchInput { down(center); moveBy(Offset(0f, -400f)); up() }
        compose.waitForIdle()
        assertEquals("pushed up means full speed forward", 1f, act.moves.maxOf { it.second }, 0.001f)
        assertEquals("letting go stops", 0f to 0f, act.moves.last())
        assertTrue("the joystick must not turn the camera", act.looks.isEmpty())

        act.calls.clear()
        compose.onNodeWithContentDescription("Up").performTouchInput { down(center); advanceEventTime(200); up() }
        assertEquals(listOf("lift 1.0", "lift 0.0"), act.calls)

        compose.onRoot().performTouchInput { down(Offset(300f, 500f)); repeat(10) { moveBy(Offset(30f, 0f)) }; up() }
        assertTrue(act.looks.any { !it.third && it.first > 0 })
        assertTrue("release hands over its speed", act.looks.last().third)

        compose.onRoot().performTouchInput {
            down(0, Offset(400f, 500f)); down(1, Offset(600f, 500f))
            repeat(5) { updatePointerBy(0, Offset(-20f, 0f)); updatePointerBy(1, Offset(20f, 0f)); move() }
            up(0); up(1)
        }
        assertTrue("spreading two fingers zooms in", act.pinches.isNotEmpty() && act.pinches.all { it > 1f })
    }

    @Test fun tracking() = shoot("tracking") { CameraScreen(ui.copy(tracking = Tracking.FOLLOWING), act, mark = { Mark(0.02f, 0.05f, 0.2f, 0.14f) }) { Picture(it) } }
    @Test fun trackingPick() = shoot("tracking_pick") { CameraScreen(ui.copy(tracking = Tracking.PICKING), act) { Picture(it) } }

    @Test fun steeringAndPicking() {
        var ui by androidx.compose.runtime.mutableStateOf(ui)
        ui = ui.copy(gyroOn = false)
        compose.setContent { CameraScreen(ui, act) { Box(it) } }
        compose.onNodeWithContentDescription("Look").performTouchInput { down(center); moveBy(Offset(400f, 0f)); moveBy(Offset(-400f, -400f)); up() }
        assertEquals("right is positive", 1f, act.turns.maxOf { it.first }, 0.001f); assertEquals("and so is up", 1f, act.turns.maxOf { it.second }, 0.001f); assertEquals("letting go stops", 0f to 0f, act.turns.last())
        assertTrue("it does not fly", act.moves.isEmpty())
        assertTrue("the picture stays", act.looks.isEmpty())
        if (!CamViewModel.TRACKING) return
        compose.onNodeWithContentDescription("Track").performClick()
        assertEquals(listOf("track"), act.calls)
        ui = ui.copy(tracking = Tracking.PICKING); compose.waitForIdle()
        val field = compose.onNodeWithContentDescription("Gambar: ketuk benda untuk dilacak")
        field.performTouchInput { down(Offset(centerX, centerY - height / 4f)); up() }
        field.performTouchInput { down(Offset(centerX, centerY)); repeat(10) { moveBy(Offset(10f, 20f)) }; up() }
        val (tap, box) = act.picks
        assertEquals(listOf(0f, -0.25f, 0f, 0f), tap.map { Math.round(it * 100) / 100f })
        assertTrue("$box", box[2] > 0.03f && box[3] > box[2] * 1.9f && box[1] > 0.03f)
        assertTrue(act.looks.isEmpty())
    }

    @Test fun slidingOverTheLensesTurnsTheZoomWheel() {
        compose.setContent { CameraScreen(ui, act) { Box(it) } }
        compose.onNodeWithContentDescription("Zoom 2×").performTouchInput { down(center); repeat(20) { moveBy(Offset(-12f, 0f)) }; up() }
        val steps = act.zooms.zipWithNext { a, b -> b / a }
        assertTrue("sliding left zooms in: ${act.zooms}", act.zooms.last() > 1.3f && steps.all { it > 1f })
        assertTrue("without jumps: ${steps.max()}", steps.max() < 1.08f)
        assertTrue("and leaves the view alone", act.looks.isEmpty())
    }

    @Test fun oneJoystickIsEnoughWithTheGyro() {
        if (!CamViewModel.WALKING) return
        var photo by androidx.compose.runtime.mutableStateOf(false)
        compose.setContent { CameraScreen(ui.copy(photoMode = photo, walk = Walk.ON, walkMode = true), act) { Box(it) } }
        fun x(name: String) = compose.onNodeWithContentDescription(name).fetchSemanticsNode().boundsInRoot.center.x
        val middle = compose.onRoot().fetchSemanticsNode().boundsInRoot.center.x
        assertEquals(middle, x("Move"), 2f)
        listOf("Up", "Down", "Look").forEach { compose.onNodeWithContentDescription(it).assertDoesNotExist() } // the phone does that
        compose.onNodeWithText("Gyro On").assertDoesNotExist()
        photo = true; compose.waitForIdle()
        assertEquals(middle, x("Take Photo"), 2f)
        assertTrue(x("Move") < middle * 0.5f)
        compose.onNodeWithText("Center").performClick()
        compose.onNodeWithContentDescription("Height Scale").performClick()
        compose.onNodeWithText("AR Walk").performClick() // it is on already
        compose.onNodeWithText("Joystick").performClick()
        assertEquals(listOf("center", "steps", "walk"), act.calls)
    }

    @Test fun thePhotoButtonSitsBetweenTheJoysticks() {
        var photo by androidx.compose.runtime.mutableStateOf(false)
        compose.setContent { CameraScreen(ui.copy(photoMode = photo, gyroOn = false), act) { Box(it) } }
        fun x(name: String) = compose.onNodeWithContentDescription(name).fetchSemanticsNode().boundsInRoot.center.x
        val middle = compose.onRoot().fetchSemanticsNode().boundsInRoot.center.x
        assertTrue(x("Move") < middle * 0.5f && x("Look") > middle * 1.5f)
        compose.onNodeWithContentDescription("Take Photo").assertDoesNotExist()
        compose.onNodeWithContentDescription("Filters").assertDoesNotExist()
        photo = true; compose.waitForIdle()
        assertEquals(middle, x("Take Photo"), 2f)
        assertTrue(x("Move") < middle * 0.5f && x("Look") > middle * 1.5f)
        compose.onNodeWithContentDescription("Take Photo").performClick()
        compose.onNodeWithContentDescription("Filters").performClick()
        compose.onNodeWithText("Vivid").performClick()
        compose.onNodeWithContentDescription("Filters").performClick()
        compose.onNodeWithContentDescription("Filters").assertExists()
        assertEquals(listOf("shutter", "look VIVID"), act.calls)
    }

    @Test fun theScanCanBeStopped() {
        compose.setContent { CameraScreen(ui.copy(pc = PcState.FREECAM_CHECKING, scan = Scan("keys", "Shift+X", 0.5f)), act) { Box(it) } }
        compose.onNodeWithText("Processing").assertExists(); compose.onNodeWithText("Shift+X").assertExists()
        compose.onNodeWithText("Batal").performClick()
        assertEquals(listOf("cancel"), act.calls)
    }
}
