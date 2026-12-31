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
    private val ui = CamUi(Link.CONNECTED, PcState.READY, "PC-STUDIO", 60, 4, 9f / 16, phone, true, Shake.OFF, false, 1f, false, 0L, sample, null, false, null, Settings())

    private class Recorded : CamActions {
        val calls = mutableListOf<String>()
        val moves = mutableListOf<Pair<Float, Float>>()
        val looks = mutableListOf<Triple<Float, Float, Boolean>>()
        val zooms = mutableListOf<Float>()
        val pinches = mutableListOf<Float>()
        override fun toggleGyro() { calls += "gyro" }
        override fun center() { calls += "center" }
        override fun setShake(shake: Shake) { calls += "shake $shake" }
        override fun hit() { calls += "hit" }
        override fun toggleDolly() { calls += "dolly" }
        override fun toggleFreecam() { calls += "freecam" }
        override fun toggleGrid() { calls += "grid" }
        override fun trustFreecam() { calls += "trust" }
        override fun toggleTilt() { calls += "tilt" }
        override fun straighten() { calls += "level" }
        override fun nextShape() { calls += "shape" }
        override fun tilt(direction: Int) { calls += "tilt $direction" }
        override fun toggleSlow() { calls += "slow" }
        val turns = mutableListOf<Float>()
        val picks = mutableListOf<List<Float>>()
        override fun steer(x: Float) { turns += x }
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

    @Test fun video() = shoot("video") { CameraScreen(ui, act) { Picture(it) } }

    @Test fun recordingAndZooming() = shoot("video_recording_zoom") {
        CameraScreen(ui.copy(recordingSince = 1, zoom = 1.7f, settings = Settings(grid = true)), act, wheelOpen = true) { Picture(it) }
    }

    @Test fun horizontal() = shoot("horizontal") { CameraScreen(ui.copy(aspect = 16f / 9, settings = Settings(shape = Shape.HORIZONTAL), transfer = 0.42f), act) { Picture(it) } }
    @Test fun square() = shoot("square") { CameraScreen(ui.copy(aspect = 1f, settings = Settings(shape = Shape.SQUARE)), act) { Picture(it) } }
    @Test fun lockedUntilFreecam() = shoot("freecam_off") { CameraScreen(ui.copy(pc = PcState.FREECAM_OFF), act) { Picture(it) } }
    @Test fun gameWithoutFreecam() = shoot("freecam_missing") { CameraScreen(ui.copy(pc = PcState.FREECAM_MISSING), act) { Picture(it) } }
    @Test fun unsupportedPhone() = shoot("unsupported") { UnsupportedScreen() }
    @Test fun askBeforeALinkPairs() = shoot("ask_pair") { Box { CameraScreen(ui, act) { Picture(it) }; AskToPair(Pairing(listOf("192.168.1.7"), 1, ByteArray(16), "PC-STUDIO", ""), {}, {}) } }
    @Test @Config(qualifiers = "in-w392dp-h852dp-420dpi")
    fun settingsBottom() = shoot("settings_video") { Box(Modifier.fillMaxSize().background(Look.Raised)) { SettingsContent(Settings(), phone.copy(best = Quality.BALANCED), true, {}, {}, {}, {}) }
        androidx.compose.runtime.LaunchedEffect(Unit) { } }

    @Test fun theFreecamButtonIsRightThere() {
        compose.setContent { CameraScreen(ui.copy(pc = PcState.FREECAM_MISSING), act) { Box(it) } }
        compose.onNodeWithText("Nyalakan freecam").performClick()
        compose.onNodeWithText("Freecam-ku sudah menyala").performClick()
        compose.onNodeWithContentDescription("Bentuk video").performClick()
        assertEquals(listOf("freecam", "trust", "shape"), act.calls)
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

    @Test fun settingsList() = shoot("settings") { Box(Modifier.fillMaxSize().background(Look.Raised)) { SettingsContent(Settings(), phone, false, {}, {}, {}, {}) } }

    @Test fun pairing() = shoot("pairing") { PairingLayout(true, false, {}) { Box(Modifier.fillMaxSize().background(Color(0xFF3A3F47))) } }

    @Test fun controlsDoWhatTheySay() {
        compose.setContent { CameraScreen(ui, act) { Box(it) } }
        compose.onNodeWithContentDescription("Rekam").performClick()
        compose.onNodeWithContentDescription("Efek dan alat").performClick()
        compose.onNodeWithText("Tengah").performClick()
        compose.onNodeWithText("Mobil").performClick()
        compose.onNodeWithContentDescription("Efek dan alat").performClick()
        compose.onNodeWithText("FOTO").performClick()
        compose.onNodeWithContentDescription("Zoom 2×").performClick()
        assertEquals(listOf("shutter", "center", "shake CAR", "photo true"), act.calls)
        assertEquals(listOf(2f), act.zooms)

        compose.onNodeWithContentDescription("Gerakkan kamera").performTouchInput { down(center); moveBy(Offset(0f, -400f)); up() }
        compose.waitForIdle()
        assertEquals("pushed up means full speed forward", 1f, act.moves.maxOf { it.second }, 0.001f)
        assertEquals("letting go stops", 0f to 0f, act.moves.last())
        assertTrue("the joystick must not turn the camera", act.looks.isEmpty())

        act.calls.clear()
        compose.onNodeWithContentDescription("Naik").performTouchInput { down(center); advanceEventTime(200); up() }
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
        compose.setContent { CameraScreen(ui, act) { Box(it) } }
        compose.onNodeWithContentDescription("Belokkan kamera ke kiri atau kanan").performTouchInput { down(center); moveBy(Offset(400f, 0f)); up() }
        assertEquals("right is positive", 1f, act.turns.max(), 0.001f); assertEquals("letting go goes straight on", 0f, act.turns.last(), 0f)
        assertTrue("the picture stays", act.looks.isEmpty())
        compose.onNodeWithContentDescription("Lacak benda").performClick()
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

    @Test fun shutterAndJoystickTradePlaces() {
        var photo by androidx.compose.runtime.mutableStateOf(false)
        compose.setContent { CameraScreen(ui.copy(photoMode = photo), act) { Box(it) } }
        fun x(name: String) = compose.onNodeWithContentDescription(name).fetchSemanticsNode().boundsInRoot.center.x
        val middle = compose.onRoot().fetchSemanticsNode().boundsInRoot.center.x
        assertEquals(middle, x("Gerakkan kamera"), 2f)
        assertTrue(x("Rekam") > middle * 1.5f && x("Buka hasil terakhir") < middle / 2)
        photo = true
        compose.waitForIdle()
        assertEquals("the photo button sits in the middle", middle, x("Ambil foto"), 2f)
        assertTrue(x("Gerakkan kamera") > middle * 1.5f)
    }
}
