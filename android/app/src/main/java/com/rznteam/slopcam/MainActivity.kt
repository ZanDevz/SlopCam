package com.rznteam.slopcam

import android.Manifest
import android.content.ActivityNotFoundException
import android.content.Intent
import android.graphics.Bitmap
import android.graphics.ColorMatrixColorFilter
import android.graphics.Paint
import android.graphics.SurfaceTexture
import android.net.Uri
import android.os.Bundle
import android.util.Size
import android.view.KeyEvent
import android.view.Surface
import android.view.TextureView
import android.view.WindowManager
import androidx.activity.ComponentActivity
import androidx.activity.compose.setContent
import androidx.activity.enableEdgeToEdge
import androidx.activity.result.contract.ActivityResultContracts
import androidx.activity.viewModels
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.produceState
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.viewinterop.AndroidView
import androidx.core.view.WindowCompat
import androidx.core.view.WindowInsetsCompat
import androidx.core.view.WindowInsetsControllerCompat
import androidx.lifecycle.lifecycleScope
import com.google.ar.core.ArCoreApk
import com.google.ar.core.exceptions.UnavailableException
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import java.io.IOException

class MainActivity : ComponentActivity() {
    private val vm: CamViewModel by viewModels()
    private val askForCamera = registerForActivityResult(ActivityResultContracts.RequestPermission()) { if (it) vm.toggleWalk() else vm.walkRefused() }

    private fun toggleWalk() {
        when (vm.walkNeeds()) {
            null -> vm.toggleWalk()
            Walk.INSTALL -> try { ArCoreApk.getInstance().requestInstall(this, true) } // Google's own screen asks and installs; afterwards the app looks again
                catch (_: UnavailableException) { vm.toggleWalk() } catch (_: RuntimeException) { vm.toggleWalk() } // tells that it cannot
            else -> askForCamera.launch(Manifest.permission.CAMERA)
        }
    }

    override fun onCreate(saved: Bundle?) {
        super.onCreate(saved)
        enableEdgeToEdge()
        window.addFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON)
        WindowCompat.getInsetsController(window, window.decorView).apply {
            systemBarsBehavior = WindowInsetsControllerCompat.BEHAVIOR_SHOW_TRANSIENT_BARS_BY_SWIPE
            hide(WindowInsetsCompat.Type.systemBars())
        }
        if (saved == null) open(intent)
        setContent {
            if (!vm.device.decoder) UnsupportedScreen()
            else {
                if (vm.checking) DeviceScan(vm.device, vm.walk, !vm.checkedBefore, vm::checked)
                else if (vm.pairing == null) PairingScreen(vm::pair) else Camera()
                vm.offered?.let { p -> AskToPair(p, { vm.offered = null; vm.pair(p) }, { vm.offered = null }) }
            }
        }
    }

    override fun onNewIntent(intent: Intent) { super.onNewIntent(intent); open(intent) }
    override fun onStart() { super.onStart(); vm.connect() }
    override fun onStop() { vm.disconnect(); super.onStop() }

    /** The phone's own camera app can also read the code and open it here. */
    private fun open(intent: Intent?) { intent?.dataString?.let(Pairing::parse)?.let(vm::offer) }

    /** The volume keys work as a shutter for photos, like on other cameras. */
    override fun onKeyDown(code: Int, event: KeyEvent): Boolean {
        if (vm.pairing == null || !vm.photoMode || (code != KeyEvent.KEYCODE_VOLUME_UP && code != KeyEvent.KEYCODE_VOLUME_DOWN)) return super.onKeyDown(code, event)
        if (event.repeatCount == 0) vm.shutter()
        return true
    }

    @Composable
    private fun Camera() {
        var settingsOpen by remember { mutableStateOf(false) }
        var shot by remember { mutableStateOf<Uri?>(null) }
        val thumbnail by thumbnailOf(vm.lastSaved, 200)
        val ui = CamUi(vm.link, vm.pc, vm.pairing?.name ?: "PC", vm.shownFps, vm.ping, vm.aspect, vm.device, vm.gyroOn, vm.shake, vm.dolly,
            vm.zoom, vm.photoMode, thumbnail, vm.note, vm.calibrating, vm.transfer, vm.settings, vm.filmed, vm.slow, vm.tracking, vm.scan, vm.traits, vm.look, vm.walk, vm.walkMode)
        val actions = remember {
            object : CamActions {
                override fun toggleGyro() = vm.toggleGyro()
                override fun center() = vm.center()
                override fun toggleWalk() = this@MainActivity.toggleWalk()
                override fun nextWalkScale() = vm.change(vm.settings.copy(walkScale = WalkScales.firstOrNull { it > vm.settings.walkScale + 0.01f } ?: WalkScales.first()))
                override fun setShake(shake: Shake) = vm.chooseShake(shake)
                override fun toggleDolly() = vm.toggleDolly()
                override fun toggleFreecam() = vm.toggleFreecam()
                override fun trustFreecam() = vm.trustFreecam()
                override fun checkFreecam() = vm.checkFreecam()
                override fun cancelScan() = vm.cancelScan()
                override fun toggleStabilizer() = vm.toggleStabilizer()
                override fun choose(look: PhotoLook) = vm.choose(look)
                override fun nextShape() = vm.change(vm.settings.copy(shape = Shape.entries[(vm.settings.shape.ordinal + 1) % Shape.entries.size]))
                override fun toggleGrid() = vm.change(vm.settings.copy(grid = !vm.settings.grid))
                override fun toggleSlow() = vm.toggleSlow()
                override fun turn(x: Float, y: Float) = vm.turn(x, y)
                override fun toggleTracking() = vm.toggleTracking()
                override fun pick(x: Float, y: Float, w: Float, h: Float) = vm.pick(x, y, w, h)
                override fun move(x: Float, y: Float) = vm.move(x, y)
                override fun lift(z: Float) = vm.lift(z)
                override fun look(dx: Float, dy: Float, released: Boolean) = vm.drag(dx, dy, released)
                override fun zoomTo(factor: Float) = vm.zoomTo(factor)
                override fun zoomBy(factor: Float) = vm.zoomBy(factor)
                override fun setPhotoMode(photo: Boolean) { vm.photoMode = photo }
                override fun shutter() = vm.shutter()
                override fun openLastShot() {
                    val uri = vm.lastSaved ?: return
                    lifecycleScope.launch { if (isThere(uri)) shot = uri else if (vm.lastSaved == uri) vm.forgetShot() }
                }
                override fun openSettings() { settingsOpen = true }
                override fun scanAgain() = vm.forget()
            }
        }
        val colours = if (vm.photoMode && vm.look != PhotoLook.ORIGINAL) vm.look else null
        val paint = remember(colours) { colours?.let { look -> Paint().apply { colorFilter = ColorMatrixColorFilter(look.forAndroid()) } } }
        CameraScreen(ui, actions, mark = { vm.mark }) { modifier ->
            AndroidView({ context ->
                // Unlike a SurfaceView, this one can lean.
                TextureView(context).also { v ->
                    v.surfaceTextureListener = object : TextureView.SurfaceTextureListener {
                        private var surface: Surface? = null
                        override fun onSurfaceTextureAvailable(t: SurfaceTexture, w: Int, h: Int) { surface = Surface(t).also(vm.player::setSurface) }
                        override fun onSurfaceTextureSizeChanged(t: SurfaceTexture, w: Int, h: Int) = Unit
                        override fun onSurfaceTextureDestroyed(t: SurfaceTexture): Boolean { vm.player.setSurface(null); surface?.release(); surface = null; return true }
                        override fun onSurfaceTextureUpdated(t: SurfaceTexture) = vm.pose.applyTo(v, vm.aspect)
                    }
                }
            }, modifier, update = { it.setLayerPaint(paint) })
        }
        // Shown here and not in the gallery: leaving the app cuts the camera off, and some phones then end it altogether.
        shot?.let { uri -> ShotView(thumbnailOf(uri, 1600).value, { shot = null; view(uri) }) { shot = null } }
        if (vm.intro) Intro { vm.intro = false }
        if (settingsOpen) SettingsSheet(vm.settings, vm.device, if (vm.pc == PcState.READY) vm.traits else Traits(faster = true), vm.calibrated, vm::change, { settingsOpen = false; vm.calibrate() }, { vm.motion.turnBy(90.0) },
            { settingsOpen = false; vm.forget() }, { settingsOpen = false })
    }

    private fun view(uri: Uri) {
        try { startActivity(Intent(Intent.ACTION_VIEW, uri).addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION)) }
        catch (_: ActivityNotFoundException) { }
        catch (_: SecurityException) { vm.forgetShot() } // deleted meanwhile: Android then refuses to pass it on
    }

    /** Somebody may have deleted the shot in the gallery. */
    private suspend fun isThere(uri: Uri) = withContext(Dispatchers.IO) {
        try { contentResolver.openFileDescriptor(uri, "r")?.use { true } == true } catch (_: IOException) { false } catch (_: RuntimeException) { false }
    }
}

@Composable
private fun thumbnailOf(uri: Uri?, size: Int) = LocalContext.current.contentResolver.let { resolver ->
    produceState<Bitmap?>(null, uri) {
        value = if (uri == null) null else withContext(Dispatchers.IO) { try { resolver.loadThumbnail(uri, Size(size, size), null) }
            catch (_: IOException) { null } catch (_: RuntimeException) { null } catch (_: OutOfMemoryError) { null } } // deleted meanwhile, or the phone is full }
    }
}
