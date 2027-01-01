package com.rznteam.slopcam

import android.app.Application
import android.Manifest
import android.content.Context
import android.content.pm.PackageManager
import android.hardware.Sensor
import android.hardware.SensorEvent
import android.hardware.SensorEventListener
import android.hardware.SensorManager
import android.net.Uri
import android.net.wifi.WifiManager
import android.os.Handler
import android.os.HandlerThread
import android.os.Looper
import android.os.SystemClock
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue
import androidx.lifecycle.AndroidViewModel
import androidx.lifecycle.viewModelScope
import com.google.ar.core.ArCoreApk
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch
import org.json.JSONException
import org.json.JSONObject
import java.nio.ByteBuffer
import kotlin.math.abs
import kotlin.math.exp
import kotlin.math.sqrt

enum class Shape { VERTICAL, HORIZONTAL, SQUARE, AUTO }
enum class ClipQuality(val short: Int) { SMALL(720), HIGH(1080), BEST(1440), ULTRA(2160) }

/** What the user tuned. Saved between runs. */
data class Settings(
    val gyro: Float = 1.3f,
    val drag: Float = 1f,
    val steady: Boolean = true,
    val stabilizer: Float = 0.6f,
    val shakeAmount: Float = 0.5f,
    /** How fast it flies, as shares of the game's own speed: usually, and with Slow on. */
    val speed: Float = 1f,
    val slowSpeed: Float = 0.25f,
    val holdRight: Boolean = true,
    val invertDrag: Boolean = false,
    val grid: Boolean = false,
    val tilt: Boolean = true,
    /** The camera goes where the phone goes in the room, and how far for each metre. */
    val walk: Boolean = true,
    val walkScale: Float = 1f,
    val shape: Shape = Shape.VERTICAL,
    /** Null: whatever suits this phone. */
    val quality: Quality? = null,
    val clip: ClipQuality = ClipQuality.HIGH,
)

enum class PcState { WAITING_FOR_GAME, STARTING, FAILED, NO_FFMPEG, PC_UNSUPPORTED, NOT_FOCUSED, INPUT_OFF, FREECAM_OFF, FREECAM_CHECKING, FREECAM_MISSING, READY }
/** What the PC is doing to find the freecam: how far it got, from 0 to 1, and the keys it tries at the moment. */
data class Scan(val step: String = "", val keys: String = "", val part: Float = 0f)
/** What this game's freecam can do. [keys] switch it on. */
data class Traits(val keys: String = "", val tilts: Boolean = false, val slows: Boolean = false, val faster: Boolean = false)
enum class Note { SAVED, SAVE_FAILED, FREECAM_ON, NO_GYRO, NO_TILT, FREECAM_FIRST, HELD_ODDLY, CALIBRATED, CALIBRATION_FAILED, TRACK_LOST, WALK_ON, WALK_LOST, WALK_FAILED, NO_WALK }
/** Whether the phone knows where it is in the room. INSTALL: it could, with Google's ARCore installed or brought up to date. */
enum class Walk { CHECKING, UNSUPPORTED, INSTALL, OFF, STARTING, ON, LOST }
/** Keeping something in the middle of the picture. PICKING waits for the finger, FOUND for the PC. */
enum class Tracking { OFF, PICKING, FOUND, FOLLOWING, SEARCHING }
/** Where something is on the screen: middle and size, counted from the middle of the picture in heights of it. */
data class Mark(val x: Float, val y: Float, val w: Float, val h: Float, val searching: Boolean = false)

class CamViewModel(app: Application) : AndroidViewModel(app), CamClient.Listener {
    private val prefs = app.getSharedPreferences("slopcam", Context.MODE_PRIVATE)
    private val sensors = app.getSystemService(SensorManager::class.java)
    private val main = Handler(Looper.getMainLooper())
    private val sensorThread = HandlerThread("cam-sensors").apply { start() }
    private val wifiLocks = app.getSystemService(WifiManager::class.java)
        .let { wifi ->
            // Without these Android lets the Wi-Fi nap between packets. Which of the two works depends on the phone.
            @Suppress("DEPRECATION") listOf(WifiManager.WIFI_MODE_FULL_LOW_LATENCY, WifiManager.WIFI_MODE_FULL_HIGH_PERF)
                .map { wifi.createWifiLock(it, "SlopCam").apply { setReferenceCounted(false) } }
        }

    val device = Device.inspect(app)
    val motion = MotionEngine()
    val player = VideoPlayer { client?.needKey() }
    private val clips = ClipCollector(Gallery(app.contentResolver), { id, have -> client?.fetch(id, have) }, { client?.got(it) },
        { part -> main.post { transfer = part } }, { uri, _ -> onSaved(uri) })
    @Volatile private var client: CamClient? = null

    val hasGyro = device.gyro
    var pairing by mutableStateOf(prefs.getString("pairing", null)?.let(Pairing::parse)); private set
    var link by mutableStateOf(Link.CONNECTING); private set
    var pc by mutableStateOf(PcState.STARTING); private set
    var ping by mutableIntStateOf(0); private set
    var shownFps by mutableIntStateOf(0); private set
    /** Width by height of the picture as it should be seen, and of all that arrives. The rest fills the corners when it leans. */
    var aspect by mutableStateOf(9f / 16f); private set
    var filmed by mutableStateOf(9f / 16f); private set
    var slow by mutableStateOf(false); private set
    var scan by mutableStateOf(Scan()); private set
    var traits by mutableStateOf(Traits()); private set
    /** The colours of the next photo. */
    var look by mutableStateOf(PhotoLook.entries.find { it.name == prefs.getString("look", null) } ?: PhotoLook.ORIGINAL); private set
    var tracking by mutableStateOf(Tracking.OFF); private set
    /** What the camera follows, or null. Changes with every picture, so read it where it is drawn. */
    var mark by mutableStateOf<Mark?>(null); private set
    /** How the camera is held right now; read for every picture. */
    @Volatile var pose = Pose(); private set
    var settings by mutableStateOf(load()); private set
    var photoMode by mutableStateOf(false)
    var gyroOn by mutableStateOf(false); private set
    var shake by mutableStateOf(Shake.OFF); private set
    var dolly by mutableStateOf(false); private set
    var zoom by mutableStateOf(1f); private set
    var lastSaved by mutableStateOf<Uri?>(null); private set
    /** How much of a photo has arrived from the PC, or null. */
    var transfer by mutableStateOf<Float?>(null); private set
    /** A code that came from outside the app. Nothing happens until the user agrees. */
    var offered by mutableStateOf<Pairing?>(null)
    var calibrating by mutableStateOf(false); private set
    var calibrated by mutableStateOf(false); private set
    /** True right after a code was scanned or the app was opened: the logo plays before the camera appears. */
    var intro by mutableStateOf(pairing != null)
    var note by mutableStateOf<Note?>(null); private set
    var walk by mutableStateOf(if (WALKING && device.gyro) Walk.CHECKING else Walk.UNSUPPORTED); private set
    /** The app works in one of two ways: the phone walks through the game, or the joysticks fly. */
    var walkMode by mutableStateOf(false); private set
    /** True when the app was just opened: it first shows what this phone can do. */
    var checking by mutableStateOf(true)
    /** Whether that was ever read; later on it goes away by itself. */
    val checkedBefore = prefs.getBoolean("checked", false)
    fun checked() { checking = false; prefs.edit().putBoolean("checked", true).apply() }

    // Read by the control thread 120 times a second.
    @Volatile var moveX = 0f
    @Volatile var moveY = 0f
    @Volatile var moveZ = 0f
    @Volatile private var holdRight = true
    @Volatile private var armed = false // the freecam is on, so the phone may steer
    @Volatile private var walker: WalkTracker? = null
    private var walkFailed = false // do not try again and again
    private var walkTold = false
    private var newLink = false
    private var pickedAt = 0L
    private var oddTold = false
    private var freshFreecam = true // it was off, so it starts anew
    @Volatile private var yawThen = 0f // where the camera was when the phone last steered
    @Volatile private var pitchThen = 0f
    @Volatile private var epoch = 0

    init {
        apply(settings)
        if (hasGyro && prefs.getBoolean("gyro-on", true)) setGyro(true)
        lookForArCore()
        viewModelScope.launch { while (true) { delay(1000); shownFps = player.takeShownCount() } }
        viewModelScope.launch { while (true) { delay(16); zoom = motion.zoomFactor()
            if (armed && !oddTold && motion.heldOddly()) { oddTold = true; show(Note.HELD_ODDLY, 6000) } } }
    }

    // Pairing and connection

    fun pair(p: Pairing) {
        if (client != null && p.link == pairing?.link) return // the scanner can report the same code twice
        prefs.edit().putString("pairing", p.link).remove("identity").apply()
        disconnect()
        pairing = p
        intro = true
        connect()
    }

    /** Another app opened a pairing link, perhaps a web page. Ask first. */
    fun offer(p: Pairing) { if (p.link != pairing?.link) offered = p }

    fun forget() {
        prefs.edit().remove("pairing").remove("identity").apply()
        disconnect()
        pairing = null
    }

    /** Called when the app comes to the front. */
    fun connect() {
        val p = pairing ?: return
        if (client != null) return
        epoch++
        link = Link.CONNECTING
        wifiLocks.forEach { it.acquire() }
        listenToSensors(true)
        player.reset()
        walkFailed = false; lookForArCore()
        client = CamClient(p, Identity.parse(prefs.getString("identity", null)), ::about, this, ::streamSettings, ::control).also { it.start() }
    }

    /** Called when the app leaves the front, so it never controls the PC or uses the battery unseen. */
    fun disconnect() {
        client?.close()
        client = null
        armed = false
        stopWalking()
        motion.stickX = 0f; motion.stickY = 0f; moveX = 0f; moveY = 0f; moveZ = 0f
        tracking = Tracking.OFF; mark = null
        wifiLocks.forEach { it.release() }
        listenToSensors(false)
    }

    override fun onPaired(identity: Identity) { prefs.edit().putString("identity", identity.toString()).commit() } // the code is used up now, so this must not get lost

    /** Shown in the PC's list of phones, so that its owner knows which one is which. */
    private fun about(): ByteArray {
        val app = getApplication<Application>()
        val name = android.provider.Settings.Global.getString(app.contentResolver, android.provider.Settings.Global.DEVICE_NAME)?.ifBlank { null } ?: android.os.Build.MODEL
        return JSONObject().put("name", name.take(40)).put("system", "Android ${android.os.Build.VERSION.RELEASE}").toString().toByteArray()
    }

    private fun streamSettings(): ByteArray {
        val live = (settings.quality ?: device.fitting).coerceAtMost(device.best)
        player.sharpest = live.short
        return JSONObject()
            .put("shape", settings.shape.name.lowercase()).put("short", live.short).put("fps", live.fps).put("mbps", live.mbps)
            .put("clipShort", settings.clip.short).put("clipFps", if (device.tier == Tier.LOW) 30 else 60).put("clipQuality", settings.clip.ordinal)
            .put("large", live == Quality.ULTRA || settings.clip == ClipQuality.ULTRA) // the PC makes the game's window as large as it can
            .toString().toByteArray()
    }

    private fun control(dt: Double): ControlState {
        val pace = if (slow) settings.slowSpeed else settings.speed.coerceAtMost(if (traits.faster) FASTEST else 1f)
        val o = motion.step(dt.coerceAtMost(0.1), moveY * pace, moveX * pace)
        if (Trace.on) Trace.motion(o.yaw, o.pitch, o.roll, spin[0], spin[1], spin[2], up[0], up[1], up[2], if (armed) 1f else 0f, if (o.aiming) 1f else 0f, o.zoom, motion.stabilizer, settings.gyro, o.pose.x * 100, o.pose.y * 100, o.pose.room * 100, shake.ordinal.toFloat(), pace, motion.stickX, motion.stickY, if (gyroOn) 1f else 0f, if (motion.isFollowing) 1f else 0f)
        if (!armed) { pose = Pose(); return ControlState(epoch) }
        pose = o.pose; yawThen = o.yaw; pitchThen = o.pitch
        var flags = 0
        val w = walker
        if (w?.sees == true) flags = flags or ControlState.WALK
        if (o.aiming) flags = flags or ControlState.AIM
        if (holdRight) flags = flags or ControlState.HOLD_RIGHT
        val height = w?.height(dt, if (slow) settings.slowSpeed.toDouble() else null) ?: 0f
        return ControlState(epoch + o.landings, flags, o.yaw, o.pitch, moveX, moveY, moveZ, o.zoom, o.pose.copy(angle = o.roll), pace, 0f, height, 0f)
    }

    override fun onLink(link: Link) {
        main.post {
            if (client == null) return@post
            this.link = link
            newLink = link == Link.CONNECTED
            if (!newLink) { calibrating = false; armed = false } else if (!hasGyro) show(Note.NO_GYRO, 5000)
        }
    }
    override fun onVideoFrame(frame: VideoFrame) {
        player.play(frame)
        val shape = frame.width.toFloat() / frame.height
        if (abs(shape - lastShape) > 0.01f) { lastShape = shape; motion.filmed = shape; main.post { filmed = shape } }
    }
    private var lastShape = 0f
    override fun onPing(millis: Int) { main.post { ping = millis } }
    override fun onClip(json: String) {
        val news = ClipNews.parse(json) ?: return
        if (news.stage == "ready") clips.offered(news)
        main.post {
            if (news.photo && news.stage == "failed") show(Note.SAVE_FAILED)
        }
    }
    override fun onTrack(box: Box) {
        val p = pose; val (x, y) = p.onScreen(box.x, box.y, aspect, filmed); val (allW, allH) = Pose.all(aspect, filmed)
        val m = Mark(x, y, box.w * allW.toFloat(), box.h * allH.toFloat(), box.searching)
        main.post { if (tracking >= Tracking.FOUND) mark = m }
    }
    override fun onChunk(id: Long, offset: Long, data: ByteBuffer) = clips.chunk(id, offset, data)
    override fun onStatus(json: String) {
        val s = try { JSONObject(json) } catch (_: JSONException) { return }
        val state =
            when {
                s.optString("video") == "waiting" || !s.optBoolean("gameFound") -> PcState.WAITING_FOR_GAME
                s.optString("video") == "failed" -> PcState.FAILED
                s.optString("video") == "noffmpeg" -> PcState.NO_FFMPEG
                s.optString("video") == "unsupported" -> PcState.PC_UNSUPPORTED
                s.optString("video") == "starting" -> PcState.STARTING
                !s.optBoolean("inputEnabled") -> PcState.INPUT_OFF
                !s.optBoolean("focused") -> PcState.NOT_FOCUSED
                s.optString("freecam") == "checking" -> PcState.FREECAM_CHECKING
                s.optString("freecam") == "missing" -> PcState.FREECAM_MISSING
                s.optString("freecam") != "on" -> PcState.FREECAM_OFF
                else -> PcState.READY
            }
        main.post {
            pc = state
            newLink = false
            scan = Scan(s.optString("scanStep"), s.optString("scanKey"), s.optDouble("scanPart", 0.0).toFloat().coerceIn(0f, 1f))
            traits = Traits(s.optString("toggle"), s.optBoolean("tilts"), s.optBoolean("slows"), s.optBoolean("faster"))
            motion.leansItself = traits.tilts
            val on = state == PcState.READY
            if (s.optString("freecam") != "on") freshFreecam = true
            val track = s.optString("track")
            val follows = track == "following" || track == "searching"
            if (follows) motion.follow()
            else if (motion.isFollowing) {
                yawThen = s.optDouble("trackYaw", 0.0).toFloat(); pitchThen = s.optDouble("trackPitch", 0.0).toFloat()
                motion.land(yawThen, pitchThen)
                if (track == "lost") show(Note.TRACK_LOST, 4000)
                tracking = Tracking.OFF
            } else if (tracking == Tracking.FOUND && SystemClock.elapsedRealtime() - pickedAt > 2500) { tracking = Tracking.OFF; show(Note.TRACK_LOST, 4000) } // the PC could not
            if (follows) tracking = if (track == "searching") Tracking.SEARCHING else Tracking.FOLLOWING
            if (!on && !follows) tracking = Tracking.OFF
            if (tracking < Tracking.FOUND) mark = null
            if (on && !armed) {
                if (freshFreecam) { motion.reset(); oddTold = false; show(Note.FREECAM_ON, 4500) } else motion.resume(yawThen, pitchThen)
                freshFreecam = false
                epoch++
            }
            s.optDouble("shown", 0.0).toFloat().let { if (it in 0.2f..5f && abs(it - aspect) > 0.002f) { aspect = it; motion.shown = it } }
            motion.zoomedOnPc(s.optDouble("zoomShift", 0.0))
            armed = on
            if (!on) { motion.stickX = 0f; motion.stickY = 0f; moveX = 0f; moveY = 0f; moveZ = 0f }
            tendWalk()
            calibrated = s.optBoolean("calibrated")
            val running = s.optString("calibration") == "running"
            if (calibrating && !running) show(if (s.optString("calibration") == "done") Note.CALIBRATED else Note.CALIBRATION_FAILED, 4000)
            calibrating = running
        }
    }

    // Camera

    /** Nothing moves the game before its freecam is on. */
    private fun blocked(): Boolean {
        if (!armed) show(Note.FREECAM_FIRST)
        return !armed
    }

    fun toggleGyro() { if (!hasGyro) show(Note.NO_GYRO, 4000) else setGyro(!gyroOn) }
    private fun setGyro(on: Boolean) { prefs.edit().putBoolean("gyro-on", on).apply(); turnWithPhone(on) }
    private fun turnWithPhone(on: Boolean) {
        if (gyroOn == on) return
        gyroOn = on; motion.gyroOn = on
        if (on) motion.straightAhead()
        apply(settings)
    }

    // Walking

    /** Answers at once on most phones; for one it does not know, ARCore asks Google first. */
    private fun lookForArCore() {
        if (!WALKING) return tendWalk()
        if (!hasGyro) return
        val found = try { ArCoreApk.getInstance().checkAvailability(getApplication()) } catch (_: RuntimeException) { ArCoreApk.Availability.UNKNOWN_ERROR }
        if (found.isTransient) { main.postDelayed(::lookForArCore, 300); return }
        if (walker == null) walk = when (found) {
            ArCoreApk.Availability.SUPPORTED_INSTALLED -> Walk.OFF
            ArCoreApk.Availability.SUPPORTED_NOT_INSTALLED, ArCoreApk.Availability.SUPPORTED_APK_TOO_OLD -> Walk.INSTALL
            else -> Walk.UNSUPPORTED
        }
        tendWalk()
    }

    private fun mayUseCamera() = getApplication<Application>().checkSelfPermission(Manifest.permission.CAMERA) == PackageManager.PERMISSION_GRANTED

    /** Starts and stops following the phone through the room, whatever just changed. Only on the main thread. */
    private fun tendWalk() {
        walkMode = WALKING && settings.walk && !walkFailed && walk >= Walk.OFF && mayUseCamera()
        turnWithPhone(hasGyro && (walkMode || prefs.getBoolean("gyro-on", true))) // who walks with the phone turns with it, too
        val wanted = walkMode && client != null
        val gone = pc == PcState.WAITING_FOR_GAME || pc == PcState.FREECAM_OFF || pc == PcState.FREECAM_MISSING // otherwise it is back in a moment
        if (!wanted || gone) stopWalking()
        else if (walker == null && pc == PcState.READY && mayUseCamera()) {
            walk = Walk.STARTING
            lateinit var mine: WalkTracker
            mine = WalkTracker(getApplication()) { state -> main.post { if (walker === mine) walked(state) } }
            mine.scale = settings.walkScale.toDouble()
            walker = mine
            mine.start()
            apply(settings)
        }
    }

    private fun walked(state: WalkTracker.State) {
        when (state) {
            WalkTracker.State.STARTING -> walk = Walk.STARTING
            WalkTracker.State.WALKING -> { walk = Walk.ON; if (!walkTold) { walkTold = true; show(Note.WALK_ON, 5000) } else if (note == Note.WALK_LOST) note = null }
            WalkTracker.State.LOST -> { walk = Walk.LOST; show(Note.WALK_LOST, 5000) }
            WalkTracker.State.FAILED -> { walkFailed = true; tendWalk(); show(Note.WALK_FAILED, 5000) }
        }
    }

    private fun stopWalking() {
        val w = walker ?: return
        walker = null
        w.stop()
        walk = Walk.OFF
        apply(settings)
    }

    /** What still has to happen on the screen before it can walk: null if nothing. */
    fun walkNeeds() = if (walkMode) null else if (walk == Walk.INSTALL) Walk.INSTALL else if (walk >= Walk.OFF && !mayUseCamera()) Walk.OFF else null

    fun toggleWalk() {
        if (walk < Walk.OFF) { show(Note.NO_WALK, 4500); return }
        val on = !walkMode
        walkFailed = false; walkTold = false
        change(settings.copy(walk = on))
    }
    fun walkRefused() = show(Note.WALK_FAILED, 5000)

    fun chooseShake(kind: Shake) { shake = kind; motion.shake = kind }
    fun toggleDolly() { dolly = !dolly; motion.dolly = dolly }
    fun toggleStabilizer() = change(settings.copy(steady = !settings.steady))
    fun choose(next: PhotoLook) { look = next; prefs.edit().putString("look", next.name).apply() }
    fun enterFreecam() { client?.freecam(CamClient.FREECAM_ENTER) }
    /** The user switched it on by hand: the PC nudges the camera a little to see whether that is so. */
    fun checkFreecam() { client?.freecam(CamClient.FREECAM_CHECK) }
    fun cancelScan() { client?.freecam(CamClient.FREECAM_LEAVE) }
    fun trustFreecam() { client?.freecam(CamClient.FREECAM_TRUST) }
    fun toggleFreecam() { if (armed) client?.freecam(CamClient.FREECAM_LEAVE) else enterFreecam() }
    fun center() { if (!blocked()) motion.center() }
    fun move(x: Float, y: Float) { if (x == 0f && y == 0f) { moveX = 0f; moveY = 0f } else if (!blocked()) { moveX = x; moveY = y } }
    fun lift(z: Float) { if (z == 0f) moveZ = 0f else if (!blocked()) moveZ = z }
    fun zoomTo(factor: Float) { if (!blocked()) motion.zoomTo(factor) }
    fun zoomBy(factor: Float) { if (!blocked()) motion.zoomBy(factor) }
    fun calibrate() { client?.calibrate() }
    /** Flies slowly, like Shift in the freecam, and the joystick turns more slowly, too. Both are back at once. */
    fun toggleSlow() { slow = !slow; apply(settings) }
    /** The joystick that turns the camera: 1 is right and up. */
    fun turn(x: Float, y: Float) { val free = (x != 0f || y != 0f) && !blocked(); motion.stickX = if (free) x else 0f; motion.stickY = if (free) y else 0f }

    fun toggleTracking() {
        if (tracking != Tracking.OFF) { client?.trackStop(); if (tracking < Tracking.FOLLOWING) tracking = Tracking.OFF; return } // the PC says when it has let go
        if (blocked()) return
        tracking = Tracking.PICKING
        client?.trackReady()
    }

    /** The finger tapped something, or drew a box around it. Counted like [Mark]. */
    fun pick(x: Float, y: Float, w: Float, h: Float) {
        if (tracking != Tracking.PICKING || blocked()) return
        val (fx, fy) = pose.inPicture(x, y, aspect, filmed); val (allW, allH) = Pose.all(aspect, filmed)
        tracking = Tracking.FOUND; pickedAt = SystemClock.elapsedRealtime()
        client?.track(Box(fx, fy, w / allW.toFloat(), h / allH.toFloat()))
    }

    /** Finger movement in fractions of the picture's height, or its speed per second once [released]. */
    fun drag(dx: Float, dy: Float, released: Boolean) {
        if (!armed) { if (!released) blocked(); return }
        // Like pushing the picture around: it follows the finger, so the camera turns the other way.
        val degrees = 62f * settings.drag / zoom.coerceAtLeast(1f) * if (settings.invertDrag) 1 else -1
        if (released) motion.release(dx * degrees, -dy * degrees) else motion.drag(dx * degrees, -dy * degrees)
    }

    fun shutter() { if (photoMode && !blocked()) client?.photo(look) }

    /** The last shot is no longer there, for example because it was deleted in the gallery. */
    fun forgetShot() { lastSaved = null }

    private fun onSaved(uri: Uri?) { main.post { if (uri != null) lastSaved = uri; show(if (uri != null) Note.SAVED else Note.SAVE_FAILED, if (uri != null) 2200 else 5000) } }

    private fun show(n: Note, millis: Long = 2200) {
        note = n
        viewModelScope.launch { delay(millis); if (note == n) note = null }
    }

    // Settings

    fun change(next: Settings) {
        val stream = next.shape != settings.shape || next.quality != settings.quality || next.clip != settings.clip
        settings = next
        apply(next)
        save(next)
        if (stream) client?.sendSettings()
        tendWalk()
    }

    private fun apply(s: Settings) {
        val w = walker
        w?.scale = s.walkScale.toDouble()
        motion.exact = w != null
        motion.gyroGain = if (w != null) 1f else s.gyro
        motion.stabilizer = if (s.steady) s.stabilizer else 0f
        motion.shakeAmount = s.shakeAmount
        motion.stickGain = s.drag * if (slow) sqrt(s.slowSpeed) else 1f
        holdRight = s.holdRight
        motion.followRoll = s.tilt && device.tilt && (gyroOn || !hasGyro) // without a gyro, gravity alone is enough for this
    }

    private inline fun <reified T : Enum<T>> saved(name: String, otherwise: T) = prefs.getString(name, null)?.let { n -> enumValues<T>().find { it.name == n } } ?: otherwise

    private fun load() = Settings().let { d ->
        Settings(
            prefs.getFloat("gyro", d.gyro), prefs.getFloat("drag", d.drag), prefs.getBoolean("steady", d.steady), prefs.getFloat("steadiness", d.stabilizer), // "stabilizer" was far too weak until 2.1
            prefs.getFloat("shake", d.shakeAmount).coerceAtMost(1f), prefs.getFloat("speed", d.speed), prefs.getFloat("slow", d.slowSpeed), prefs.getBoolean("right", d.holdRight),
            prefs.getBoolean("invert", d.invertDrag), prefs.getBoolean("grid", d.grid), prefs.getBoolean("lean", d.tilt),
            prefs.getBoolean("walk", d.walk), prefs.getFloat("height-size", d.walkScale),
            saved("shape", d.shape), Quality.entries.find { it.name == prefs.getString("quality", null) }, saved("clip", d.clip),
        )
    }

    private fun save(s: Settings) = prefs.edit()
        .putFloat("gyro", s.gyro).putFloat("drag", s.drag).putBoolean("steady", s.steady).putFloat("steadiness", s.stabilizer)
        .putFloat("shake", s.shakeAmount).putFloat("speed", s.speed).putFloat("slow", s.slowSpeed).putBoolean("right", s.holdRight)
        .putBoolean("invert", s.invertDrag).putBoolean("grid", s.grid).putBoolean("lean", s.tilt) // "tilt" was switched off by accident in 2.0
        .putBoolean("walk", s.walk).putFloat("height-size", s.walkScale) // "walk-size" was for steps, and often much too much for this
        .putString("shape", s.shape.name).putString("quality", s.quality?.name).putString("clip", s.clip.name).apply()

    // Sensors

    private val up = FloatArray(3)
    private val spin = FloatArray(3) // only for Trace
    private var lastAcceleration = 0L
    private val sensorListener = object : SensorEventListener {
        override fun onAccuracyChanged(sensor: Sensor?, accuracy: Int) = Unit
        override fun onSensorChanged(e: SensorEvent) {
            val v = e.values
            when (e.sensor.type) {
                Sensor.TYPE_GYROSCOPE -> {
                    if (Trace.on) { v.copyInto(spin, 0, 0, 3); Trace.add("gyro late by", (SystemClock.elapsedRealtimeNanos() - e.timestamp) / 1e6) }
                    motion.onGyro(v[0], v[1], v[2], up[0], up[1], up[2], e.timestamp)
                }
                Sensor.TYPE_GRAVITY -> { v.copyInto(up, 0, 0, 3); motion.onGravity(up[0], up[1], up[2]) }
                Sensor.TYPE_ACCELEROMETER -> { // phones without a gravity sensor
                    val dt = ((e.timestamp - lastAcceleration) / 1e9).coerceIn(0.0, 0.1)
                    lastAcceleration = e.timestamp
                    val k = (1 - exp(-dt / 0.12)).toFloat()
                    for (i in 0..2) up[i] += (v[i] - up[i]) * k
                    motion.onGravity(up[0], up[1], up[2])
                }
            }
        }
    }

    private fun listenToSensors(on: Boolean) {
        sensors.unregisterListener(sensorListener)
        if (!on) return
        val handler = Handler(sensorThread.looper)
        val gravity = sensors.getDefaultSensor(Sensor.TYPE_GRAVITY) ?: sensors.getDefaultSensor(Sensor.TYPE_ACCELEROMETER)
        listOfNotNull(sensors.getDefaultSensor(Sensor.TYPE_GYROSCOPE), gravity)
            .forEach { sensors.registerListener(sensorListener, it, SensorManager.SENSOR_DELAY_FASTEST, handler) }
    }

    companion object {
        const val FASTEST = 4f
        /** Following an object is put away until it holds on to it in every game; see docs/ARSIP-TRACK.md. */
        const val TRACKING = false
        /** AR Walk is put away, too; see docs/ARSIP-AR-WALK.md. */
        const val WALKING = false
    }

    override fun onCleared() {
        disconnect()
        clips.close()
        player.release()
        sensorThread.quitSafely()
    }
}
