package com.rznteam.slopcam

import android.app.Application
import android.content.Context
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
import androidx.compose.runtime.mutableLongStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue
import androidx.lifecycle.AndroidViewModel
import androidx.lifecycle.viewModelScope
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch
import org.json.JSONException
import org.json.JSONObject
import java.nio.ByteBuffer
import kotlin.math.abs
import kotlin.math.exp

enum class Shape { VERTICAL, HORIZONTAL, SQUARE, AUTO }
enum class ClipQuality(val short: Int) { SMALL(720), HIGH(1080), BEST(1440) }

/** What the user tuned. Saved between runs. */
data class Settings(
    val gyro: Float = 1.3f,
    val drag: Float = 1f,
    val stabilizer: Float = 0.1f,
    val shakeAmount: Float = 0.5f,
    val speed: Float = 1f,
    val holdRight: Boolean = true,
    val invertDrag: Boolean = false,
    val grid: Boolean = false,
    val followRoll: Boolean = true,
    val shape: Shape = Shape.VERTICAL,
    /** Null: whatever suits this phone. */
    val quality: Quality? = null,
    val clip: ClipQuality = ClipQuality.HIGH,
)

enum class PcState { WAITING_FOR_GAME, STARTING, FAILED, NO_FFMPEG, PC_UNSUPPORTED, NOT_FOCUSED, INPUT_OFF, FREECAM_OFF, FREECAM_CHECKING, FREECAM_MISSING, READY }
enum class Note { SAVED, SAVE_FAILED, RECORD_FAILED, NO_GYRO, NO_TILT, FREECAM_FIRST, HELD_ODDLY, CALIBRATED, CALIBRATION_FAILED, TRACK_LOST }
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
    var recordingSince by mutableLongStateOf(0L); private set
    var lastSaved by mutableStateOf<Uri?>(null); private set
    /** How much of a finished recording has arrived from the PC, or null. */
    var transfer by mutableStateOf<Float?>(null); private set
    /** A code that came from outside the app. Nothing happens until the user agrees. */
    var offered by mutableStateOf<Pairing?>(null)
    var calibrating by mutableStateOf(false); private set
    var calibrated by mutableStateOf(false); private set
    /** True right after a code was scanned or the app was opened: the logo plays before the camera appears. */
    var intro by mutableStateOf(pairing != null)
    var note by mutableStateOf<Note?>(null); private set

    // Read by the control thread 120 times a second.
    @Volatile var moveX = 0f
    @Volatile var moveY = 0f
    @Volatile var moveZ = 0f
    @Volatile private var holdRight = true
    @Volatile private var armed = false // the freecam is on, so the phone may steer
    private var newLink = false
    private var pickedAt = 0L
    private var oddTold = false
    private var freshFreecam = true // it was off, so it starts anew
    @Volatile private var yawThen = 0f // where the camera was when the phone last steered
    @Volatile private var pitchThen = 0f
    @Volatile private var epoch = 0

    init {
        apply(settings)
        if (hasGyro) setGyro(true)
        viewModelScope.launch { while (true) { delay(1000); shownFps = player.takeShownCount() } }
        viewModelScope.launch { while (true) { delay(16); zoom = motion.zoomFactor()
            if (armed && !oddTold && motion.heldOddly()) { oddTold = true; show(Note.HELD_ODDLY, 6000) } } }
    }

    // Pairing and connection

    fun pair(p: Pairing) {
        if (client != null && p.link == pairing?.link) return // the scanner can report the same code twice
        prefs.edit().putString("pairing", p.link).apply()
        disconnect()
        pairing = p
        intro = true
        connect()
    }

    /** Another app opened a pairing link, perhaps a web page. Ask first. */
    fun offer(p: Pairing) { if (p.link != pairing?.link) offered = p }

    fun forget() {
        prefs.edit().remove("pairing").apply()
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
        client = CamClient(p, this, ::streamSettings, ::control).also { it.start() }
    }

    /** Called when the app leaves the front, so it never controls the PC or uses the battery unseen. */
    fun disconnect() {
        client?.close()
        client = null
        recordingSince = 0 // the PC keeps recording for a while, in case the user comes right back
        armed = false
        motion.rollHeld = 0; motion.steer = 0f; moveX = 0f; moveY = 0f; moveZ = 0f
        tracking = Tracking.OFF; mark = null
        wifiLocks.forEach { it.release() }
        listenToSensors(false)
    }

    private fun streamSettings(): ByteArray {
        val live = (settings.quality ?: device.fitting).coerceAtMost(device.best)
        player.sharpest = live.short
        return JSONObject()
            .put("shape", settings.shape.name.lowercase()).put("short", live.short).put("fps", live.fps).put("mbps", live.mbps)
            .put("clipShort", settings.clip.short).put("clipFps", if (device.tier == Tier.LOW) 30 else 60).put("clipQuality", settings.clip.ordinal)
            .toString().toByteArray()
    }

    private fun control(dt: Double): ControlState {
        val pace = if (slow) SLOW_WALK else 1f
        val o = motion.step(dt.coerceAtMost(0.1), moveY * pace, moveX * pace)
        if (Trace.on) Trace.motion(o.yaw, o.pitch, o.pose.angle, spin[0], spin[1], spin[2], up[0], up[1], up[2], if (armed) 1f else 0f, if (o.aiming) 1f else 0f, o.zoom, settings.stabilizer, settings.gyro, o.pose.x * 100, o.pose.y * 100, o.pose.room * 100, shake.ordinal.toFloat(), if (slow) 1f else 0f, if (settings.followRoll) 1f else 0f, motion.steer, if (motion.isFollowing) 1f else 0f)
        if (!armed) { pose = Pose(); return ControlState(epoch) }
        pose = o.pose; yawThen = o.yaw; pitchThen = o.pitch
        var flags = 0
        if (o.aiming) flags = flags or ControlState.AIM
        if (holdRight) flags = flags or ControlState.HOLD_RIGHT
        return ControlState(epoch + o.landings, flags, o.yaw, o.pitch, moveX * pace, moveY * pace, moveZ * pace, o.zoom, o.pose)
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
            if (news.photo) { if (news.stage == "failed") show(Note.SAVE_FAILED); return@post }
            when (news.stage) {
                "recording" -> recordingSince = SystemClock.elapsedRealtime() - (news.seconds * 1000).toLong()
                "saving", "ready" -> recordingSince = 0
                "failed" -> { recordingSince = 0; show(Note.RECORD_FAILED, 5000) }
            }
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
            if (newLink) { newLink = false; if (s.optString("recording") == "off") recordingSince = 0 }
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
                if (freshFreecam) { motion.reset(); oddTold = false } else motion.resume(yawThen, pitchThen)
                freshFreecam = false
                epoch++
            }
            s.optDouble("shown", 0.0).toFloat().let { if (it in 0.2f..5f && abs(it - aspect) > 0.002f) { aspect = it; motion.shown = it } }
            motion.zoomedOnPc(s.optDouble("zoomShift", 0.0))
            armed = on
            if (!on) { motion.rollHeld = 0; motion.steer = 0f; moveX = 0f; moveY = 0f; moveZ = 0f }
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
    private fun setGyro(on: Boolean) { gyroOn = on; motion.gyroOn = on; if (on) motion.straightAhead() }
    fun chooseShake(kind: Shake) { shake = kind; motion.shake = kind }
    fun toggleDolly() { dolly = !dolly; motion.dolly = dolly }
    fun toggleTilt() { if (!device.tilt) show(Note.NO_TILT, 4000) else change(settings.copy(followRoll = !settings.followRoll)) }
    fun straighten() { if (!blocked()) { motion.level() } }
    fun enterFreecam() { client?.freecam(CamClient.FREECAM_ENTER) }
    fun trustFreecam() { client?.freecam(CamClient.FREECAM_TRUST) }
    fun toggleFreecam() { if (armed) client?.freecam(CamClient.FREECAM_LEAVE) else enterFreecam() }
    fun hit() { if (!blocked()) motion.hit() }
    fun center() { if (!blocked()) motion.center() }
    fun move(x: Float, y: Float) { if (x == 0f && y == 0f) { moveX = 0f; moveY = 0f } else if (!blocked()) { moveX = x * settings.speed; moveY = y * settings.speed } }
    fun lift(z: Float) { if (z == 0f) moveZ = 0f else if (!blocked()) moveZ = z * settings.speed }
    fun zoomTo(factor: Float) { if (!blocked()) motion.zoomTo(factor) }
    fun zoomBy(factor: Float) { if (!blocked()) motion.zoomBy(factor) }
    fun calibrate() { client?.calibrate() }
    /** A tilt button: 1 clockwise, -1 the other way, 0 let go. */
    fun tilt(direction: Int) { motion.rollHeld = if (direction == 0 || blocked()) 0 else direction }
    /** Walks slowly, for calm shots. Turning is as quick as ever. */
    fun toggleSlow() { slow = !slow }
    /** The steering control, from -1 (left) to 1 (right). */
    fun steer(x: Float) { motion.steer = if (x == 0f || blocked()) 0f else x }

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
    fun look(dx: Float, dy: Float, released: Boolean) {
        if (!armed) { if (!released) blocked(); return }
        // Like pushing the picture around: it follows the finger, so the camera turns the other way.
        val degrees = 62f * settings.drag / zoom.coerceAtLeast(1f) * if (settings.invertDrag) 1 else -1
        if (released) motion.release(dx * degrees, -dy * degrees) else motion.drag(dx * degrees, -dy * degrees)
    }

    fun shutter() {
        if (recordingSince != 0L) { client?.record(false); recordingSince = 0; return }
        if (blocked()) return
        if (photoMode) client?.photo()
        else { recordingSince = SystemClock.elapsedRealtime(); client?.record(true) } // the PC corrects the time once it runs
    }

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
    }

    private fun apply(s: Settings) {
        motion.gyroGain = s.gyro
        motion.stabilizer = s.stabilizer
        motion.shakeAmount = s.shakeAmount
        holdRight = s.holdRight
        motion.followRoll = s.followRoll && device.tilt
    }

    private inline fun <reified T : Enum<T>> saved(name: String, otherwise: T) = prefs.getString(name, null)?.let { n -> enumValues<T>().find { it.name == n } } ?: otherwise

    private fun load() = Settings().let { d ->
        Settings(
            prefs.getFloat("gyro", d.gyro), prefs.getFloat("drag", d.drag), prefs.getFloat("stabilizer", d.stabilizer),
            prefs.getFloat("shake", d.shakeAmount), prefs.getFloat("speed", d.speed), prefs.getBoolean("right", d.holdRight),
            prefs.getBoolean("invert", d.invertDrag), prefs.getBoolean("grid", d.grid), prefs.getBoolean("lean", d.followRoll),
            saved("shape", d.shape), Quality.entries.find { it.name == prefs.getString("quality", null) }, saved("clip", d.clip),
        )
    }

    private fun save(s: Settings) = prefs.edit()
        .putFloat("gyro", s.gyro).putFloat("drag", s.drag).putFloat("stabilizer", s.stabilizer)
        .putFloat("shake", s.shakeAmount).putFloat("speed", s.speed).putBoolean("right", s.holdRight)
        .putBoolean("invert", s.invertDrag).putBoolean("grid", s.grid).putBoolean("lean", s.followRoll) // "tilt" was switched off by accident in 2.0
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

    private companion object { const val SLOW_WALK = 0.35f }

    override fun onCleared() {
        disconnect()
        clips.close()
        player.release()
        sensorThread.quitSafely()
    }
}
