package com.rznteam.slopcam

import kotlin.math.PI
import kotlin.math.abs
import kotlin.math.asin
import kotlin.math.atan2
import kotlin.math.cos
import kotlin.math.exp
import kotlin.math.floor
import kotlin.math.hypot
import kotlin.math.ln
import kotlin.math.max
import kotlin.math.min
import kotlin.math.pow
import kotlin.math.sin
import kotlin.math.sqrt

enum class Shake { OFF, HANDHELD, WALK, CAR }

/**
 * Turns sensor readings, finger drags and effects into the camera's running yaw, pitch and zoom.
 * Plain Kotlin without Android types, so all of it runs in unit tests. Thread safe.
 */
class MotionEngine {
    // Tuning, set from the settings sheet.
    @Volatile var gyroGain = 1f
    @Volatile var stabilizer = 0.1f
    @Volatile var shake = Shake.OFF
    @Volatile var shakeAmount = 0.5f
    @Volatile var gyroOn = false
    @Volatile var dolly = false
    @Volatile var followRoll = true
    /** The tilt buttons: 1 clockwise, -1 the other way. They add to the phone's own tilt. */
    @Volatile var rollHeld = 0
    /** The steering control: 1 turns right as fast as it goes, -1 left. */
    @Volatile var steer = 0f
    /** Width by height of the picture as it is shown, and of all that is filmed. */
    @Volatile var shown = 9f / 16
    @Volatile var filmed = 9f / 16

    // Raw targets in degrees: positive yaw looks right, positive pitch looks up. Yaw counts from where the freecam was switched
    // on, pitch from the horizon. Pitch may go past straight up: the phone did, and the camera waits there until it comes back.
    private var yaw = 0.0
    private var pitch = START_PITCH
    private var anchor = 0.0 // what the pitch is when the phone stands exactly upright
    private var anchored = false
    private var landed = false // something was followed just now: do not swing away from it at once
    private val smoothYaw = TwoPole()
    private val smoothPitch = TwoPole().apply { set(START_SEEN) }
    // Pans that play out over time: the return to centre and the calibration turn.
    private var easeYaw = 0.0
    private var easePitch = 0.0
    private var easeTau = QUICK
    private var glideYaw = 0.0
    private var glidePitch = 0.0
    private var dragging = false
    private var quietFor = 10.0

    private var lastGyroNs = 0L
    private val drift = DoubleArray(3)
    private var stillFor = 0.0
    private var turnSpeed = 0.0 // degrees per second, for the stabilizer
    private val held = DoubleArray(3) // "up" in the axes of the phone as it is held, length 1
    private var holdCos = 1.0
    private var holdSin = 0.0
    private var upright = 1.0 // 1 standing or a little leaned back, 0 lying flat
    private var tiltable = 1.0 // 0 only when it lies so flat that nobody can mean a tilt
    private var nodNow = 0.0 // the same by gravity
    private var nodSeen = 0.0 // how far the phone is tipped, in radians, by the gyro
    private var nodKnown = false
    private val up = DoubleArray(3) // turned along by the gyro; see follow()
    private var gravitySinceGyro = 100

    private var leanTarget = 0.0
    private var leanOff = 0.0 // the lean that "level" made to count as none
    private var lean = 0.0
    private var quarter = 0.0 // how the phone is held: 0 upright, 90 on its side
    private var turnedSince = -1.0 // since when it has been held another way
    private var holdKnown = false
    private var rollExtra = 0.0 // what the buttons added
    private var rollSpeed = 0.0
    private var rollEase = 0.0 // what "level" still has to take away
    private var closeness = 1.0

    private var steerGoal = 0.0 // two filters in a row, so that even the start of a bend is round
    private var steerSpeed = 0.0 // degrees per second
    private var following = false
    private var landings = 0

    private var time = 0.0
    private var shakeLevel = 0.0
    private var shakeKind = Shake.HANDHELD
    private var hitAge = 10.0
    private var room = 0.0
    private var oddFor = 0.0
    private var lastYaw = 0.0
    private var lastPitch = 0.0

    // Zoom counts in doublings: 0 is the game's normal view, 1 is twice as close.
    private var zoomTarget = 0.0
    private var zoomNow = 0.0
    private var zoomSpeed = 0.0
    private var zoomShift = 0.0 // what the wheel of the PC's own mouse added
    private var walking = 0.0
    private var stepPhase = 0.0
    private var turning = 0.0 // degrees per second, smoothed: leans the car in a bend
    private var body = 0.0 // how far the car's springs are pushed in, and how fast that changes
    private var bodySpeed = 0.0

    /**
     * [yaw], [pitch] and [zoom] steer the game; [pose] is done to the picture. [landings] goes up whenever yaw and pitch
     * start to count from somewhere else, which must not turn the camera.
     */
    data class Output(val yaw: Float, val pitch: Float, val zoom: Float, val aiming: Boolean, val pose: Pose, val landings: Int = 0)

    /**
     * Angular velocity in rad/s and the direction of "up", both in the phone's own axes.
     * Works the same upright, leaned back and lying flat in the lap, where "which way does the back camera look" has no
     * answer and jumps by half a turn. Turning about the true vertical is always yaw, and never anything else; tipping the
     * phone's top is always pitch. Pitch is absolute, like on a real camera: the same way of holding the phone always
     * looks at the same height, and an upright one looks straight ahead. Rolling it like a steering wheel tilts the camera
     * while the phone stands, and turns the camera when it lies flat, because there it is a turn about the vertical.
     */
    @Synchronized
    fun onGyro(wx: Float, wy: Float, wz: Float, gx: Float, gy: Float, gz: Float, timeNs: Long) {
        val dt = (timeNs - lastGyroNs) / 1e9
        lastGyroNs = timeNs
        gravitySinceGyro = 0
        follow(wx, wy, wz, gx, gy, gz, dt)
        if (!pose(up[0], up[1], up[2])) return
        if (following) { nodKnown = false; return }
        if (!gyroOn) { nodKnown = false; anchored = false; return }
        if (dt <= 0 || dt > 0.1) { nodKnown = false; return }
        // A phone lying still still reports a little turning. Learn it, or the view creeps away.
        val off = sqrt((wx - drift[0]).pow(2) + (wy - drift[1]).pow(2) + (wz - drift[2]).pow(2))
        stillFor = if (off < STILL) stillFor + dt else 0.0
        if (stillFor > 0.6) {
            val k = dt / 1.5
            drift[0] = (drift[0] + (wx - drift[0]) * k).coerceIn(-MAX_DRIFT, MAX_DRIFT)
            drift[1] = (drift[1] + (wy - drift[1]) * k).coerceIn(-MAX_DRIFT, MAX_DRIFT)
            drift[2] = (drift[2] + (wz - drift[2]) * k).coerceIn(-MAX_DRIFT, MAX_DRIFT)
        }
        val px = wx - drift[0]; val py = wy - drift[1]
        val tx = px * holdCos + py * holdSin; val ty = py * holdCos - px * holdSin; val tz = wz - drift[2]
        val (ux, uy, uz) = held

        val vertical = tx * ux + ty * uy + tz * uz
        // Upright, a roll about the line of sight is no turn, although part of it is about the vertical.
        val level = max(hypot(ux, uy), 0.3)
        val rx = uy / level; val ry = -ux / level
        val roll = (tx * -uz * ry + ty * uz * rx + tz * (ux * ry - uy * rx)) / level
        val yawRate = -(vertical + upright * roll * uz + (1 - upright) * (ty - uy * vertical))
        // How far the phone is tipped: upright, the slope of its line of sight; flat, the angle of its long side. And how
        // fast that changes, from the way "up" wanders through the phone's axes while it turns.
        val vx = uy * tz - uz * ty; val vy = uz * tx - ux * tz; val vz = ux * ty - uy * tx
        val along = along(ux, uy)
        val alongRate = if (upright > 0) (uy * vy + upright * ux * vx) / max(along, 1e-3) else vy
        val side = along * along + uz * uz
        val pitchRate = (uz * alongRate - along * vz) / max(side, 0.12)

        // Gravity knows how far the phone is tipped, the gyro only guesses. Correct while it moves, where nobody sees it.
        val byGravity = nodSeen + around(nodNow - nodSeen)
        if (!nodKnown) { nodSeen = byGravity; nodKnown = true; if (anchored && !landed) jumpTo(ideal(), SLOWLY); landed = false }
        if (!anchored) { anchor = pitch - nodSeen * 180 / PI * nodGain; anchored = true }
        nodSeen += pitchRate * dt
        val wrong = around(byGravity - nodSeen)
        val speed = sqrt(tx * tx + ty * ty + tz * tz)
        val fix = if (side > 0.12) wrong * (1 - exp(-dt * speed.coerceAtMost(1.0))) else 0.0
        nodSeen += fix
        if (abs(nodSeen) > PI) { // somebody turned the phone all the way over
            val turn = if (nodSeen > 0) 2 * PI else -2 * PI
            nodSeen -= turn; jumpTo(pitch - turn * 180 / PI * nodGain, SLOWLY)
        }

        turnSpeed += (hypot(yawRate, pitchRate) * 180 / PI - turnSpeed) * (1 - exp(-dt / 0.03))
        // Close up, the same movement of the hand covers far more of the picture.
        val closer = 2.0.pow(zoomNow + zoomShift)
        val scale = 180 / PI / sqrt(max(1.0, closer))
        yaw += yawRate * dt * scale * gyroGain
        pitch += (pitchRate * dt + fix) * scale * nodGain
        // What a zoomed-in stretch, a finger or following something left over goes away again while the phone moves.
        if (closer < 1.2) pitch += (ideal() - pitch) * (1 - exp(-dt * speed.coerceAtMost(1.0)))
    }

    /**
     * From now on an upright phone looks straight ahead, whatever was before; the camera swings there. Whoever holds it another
     * way, in bed perhaps, taps "center".
     */
    @Synchronized
    fun straightAhead() { anchor = 0.0; anchored = true; nodKnown = false; landed = false }

    /**
     * Up and down goes at most this much quicker than the phone, however quick the gyro is set: then the camera looks at the
     * ground when the phone does, and answers all the way there. At 2.5x it had arrived half way, and coming back up did
     * nothing at first. Turning has no such end, so there the whole speed counts.
     */
    private val nodGain get() = min(gyroGain, MOST_NOD).toDouble()
    private fun ideal() = anchor + nodSeen * 180 / PI * nodGain
    private fun around(angle: Double) = (angle + 3 * PI).mod(2 * PI) - PI
    private fun along(ux: Double, uy: Double) = if (upright > 0) sqrt(uy * uy + upright * ux * ux) else uy


    /** The pitch is something else from now on; the camera gets there in one smooth movement. */
    private fun jumpTo(next: Double, tau: Double) {
        val by = seen(next) - seen(pitch)
        smoothPitch.shift(by); easePitch -= by; easeTau = tau
        pitch = next
    }

    /** A finger moves the pitch: straight up and straight down are the end. */
    private fun push(by: Double) { if (by != 0.0) pitch = raw(seen(pitch) + by) }

    /**
     * Many phones report "up" late: 50 ms on one with a MediaTek chip, enough to be 10 degrees off in a quick turn, which
     * then leaks from one axis into the others. The gyro is quick but creeps away, so it leads and the slow sensor corrects.
     */
    private fun follow(wx: Float, wy: Float, wz: Float, gx: Float, gy: Float, gz: Float, dt: Double) {
        if (dt <= 0 || dt > 0.1 || up.all { it == 0.0 }) { up[0] = gx.toDouble(); up[1] = gy.toDouble(); up[2] = gz.toDouble(); return }
        val (x, y, z) = up
        val speed = (wx * wx + wy * wy + wz * wz).toDouble()
        val k = 1 - exp(-dt / (0.5 * (1 + speed))) // what it says during a quick turn is out of date
        up[0] = x + (y * wz - z * wy) * dt; up[1] = y + (z * wx - x * wz) * dt; up[2] = z + (x * wy - y * wx) * dt
        up[0] += (gx - up[0]) * k; up[1] += (gy - up[1]) * k; up[2] += (gz - up[2]) * k
    }

    /**
     * The direction of "up" in the phone's own axes tells how far it leans to one side. Works without a gyro.
     * Measured from the nearest way of holding it, so filming with the phone on its side is not a tilt of 90 degrees.
     */
    @Synchronized
    fun onGravity(gx: Float, gy: Float, gz: Float) {
        if (gravitySinceGyro++ > 20) pose(gx.toDouble(), gy.toDouble(), gz.toDouble()) // otherwise onGyro knows better
    }

    /** How the phone is held, and how far it leans to one side. */
    private fun pose(gx: Double, gy: Double, gz: Double): Boolean {
        val g = sqrt(gx * gx + gy * gy + gz * gz)
        if (g < 1e-3) return false
        val level = hypot(gx, gy) / g
        val angle = atan2(-gx, gy) * 180 / PI
        fun from(base: Double) = (angle - base + 540).mod(360.0) - 180
        // Only a phone that rests on its side is held that way. One on its way there still tilts the camera.
        val near = Math.round(angle / 90) * 90.0
        val turned = level > 0.8 && abs(from(quarter)) > 60 && abs(from(near)) < 25
        if (!turned) turnedSince = -1.0
        else if (!holdKnown || (turnedSince >= 0 && time - turnedSince > TURNED_FOR)) { quarter = near; turnedSince = -1.0; nodKnown = false }
        else if (turnedSince < 0) turnedSince = time
        holdKnown = true
        holdCos = cos(quarter * PI / 180); holdSin = sin(quarter * PI / 180)
        val ux = (gx * holdCos + gy * holdSin) / g; val uy = (gy * holdCos - gx * holdSin) / g; val uz = gz / g
        held[0] = ux; held[1] = uy; held[2] = uz
        val side = hypot(uy, uz)
        fun rise(x: Double) = x.coerceIn(0.0, 1.0).let { it * it * (3 - 2 * it) }
        // Leaning far over looks the same as lying on an edge. What it was before tells them apart.
        if (abs(ux) < 0.45) { upright = rise((uy / side - 0.4) / 0.38); tiltable = rise((uy / side - 0.18) / 0.2) }
        val off = atan2(-ux, sqrt(uy * uy + uz * uz * (1 - upright))) * 180 / PI
        // Nobody holds a phone perfectly level, least of all in the lap; the first few degrees do not count.
        // They fade in instead of being cut off, so that beyond them the camera leans exactly as far as the phone.
        val slack = SLACK + 10 * (1 - upright)
        leanTarget = (off * rise((abs(off) - slack) / (3 * slack))).coerceIn(-MAX_LEAN, MAX_LEAN) * tiltable
        // "Level" holds until the phone itself is level again.
        leanOff = if (leanOff > 0) leanOff.coerceAtMost(max(leanTarget, 0.0)) else leanOff.coerceAtLeast(min(leanTarget, 0.0))
        nodNow = atan2(-uz, along(ux, uy))
        return true
    }

    /** The freecam was just switched on, at its normal view. From where it looks now, the camera swings to where the phone points. */
    @Synchronized
    fun reset() {
        rollExtra = 0.0; rollSpeed = 0.0; rollEase = 0.0; leanOff = 0.0; steerSpeed = 0.0; steerGoal = 0.0
        yaw = 0.0; pitch = START_PITCH; smoothYaw.set(0.0); smoothPitch.set(START_SEEN)
        oddFor = 0.0; following = false; turning = 0.0; closeness = 1.0
        glideYaw = 0.0; glidePitch = 0.0; easeYaw = 0.0; easePitch = 0.0
        zoomTarget = 0.0; zoomNow = 0.0; zoomSpeed = 0.0
        hitAge = 10.0
        straightAhead()
    }

    /** The game was away for a moment with its freecam still on: the camera is where it was, but the phone has moved. */
    @Synchronized
    fun resume(yawThen: Float, pitchThen: Float) {
        yaw = yawThen.toDouble(); smoothYaw.set(yaw); easeYaw = 0.0
        glideYaw = 0.0; glidePitch = 0.0
        smoothPitch.set(seen(pitch))
        easePitch = pitchThen - (seen(pitch) - START_SEEN); easeTau = SLOWLY
    }

    /** The phone is held calmly but points far up or down, perhaps by somebody lying in bed, who needs to know about "center". */
    @Synchronized fun heldOddly() = oddFor > 4

    /** Level, however the phone leans at the moment. Swings there instead of jumping. */
    @Synchronized
    fun level() {
        rollEase += rollExtra + lean
        rollExtra = 0.0; rollSpeed = 0.0; lean = 0.0
        leanOff = if (followRoll) leanTarget else 0.0
    }

    /** The PC keeps something in the middle of the picture. Until it stops, neither phone nor finger turns the camera. */
    @Synchronized
    fun follow() {
        if (following) return
        following = true
        glideYaw = 0.0; glidePitch = 0.0; dragging = false
    }

    val isFollowing get() = synchronized(this) { following }

    /** The PC let go of it. The camera now looks here, counted like [Output]. It goes back to where the phone points while the phone moves. */
    @Synchronized
    fun land(yawNow: Float, pitchNow: Float) {
        if (!following) return
        following = false
        yaw = yawNow.toDouble(); smoothYaw.set(yaw); easeYaw = 0.0
        pitch = raw(pitchNow + START_SEEN); smoothPitch.set(seen(pitch)); easePitch = 0.0
        steerSpeed = 0.0; steerGoal = 0.0; landed = true
        landings++
    }

    /** A finger moved the picture by this many degrees. */
    @Synchronized
    fun drag(yawDegrees: Float, pitchDegrees: Float) {
        if (following) return
        dragging = true
        glideYaw = 0.0; glidePitch = 0.0
        yaw += yawDegrees; push(pitchDegrees.toDouble())
        quietFor = 0.0
    }

    /** The finger let go at this speed (degrees per second); the camera glides to a stop. */
    @Synchronized
    fun release(yawSpeed: Float, pitchSpeed: Float) {
        dragging = false
        if (following) return
        glideYaw = yawSpeed.toDouble().coerceIn(-MAX_GLIDE, MAX_GLIDE)
        glidePitch = pitchSpeed.toDouble().coerceIn(-MAX_GLIDE, MAX_GLIDE)
    }

    /** Looks straight ahead, and the way it did at the start. The way the phone is held now counts as upright. */
    @Synchronized
    fun center() {
        if (following) return
        easeYaw += yaw; smoothYaw.shift(-yaw); yaw = 0.0
        jumpTo(0.0, QUICK); anchored = false
        glideYaw = 0.0; glidePitch = 0.0
    }

    /** Pans by an exact angle, to check that the game turns as far as the phone does. */
    @Synchronized
    fun turnBy(degrees: Double) { yaw += degrees; easeYaw -= degrees }

    @Synchronized fun hit() { hitAge = 0.0 }

    /** 1 is the game's normal view, 2 twice as close, 0.5 twice as wide. */
    @Synchronized fun zoomTo(factor: Float) { zoomTarget = doublings(factor.coerceIn(MIN_ZOOM, MAX_ZOOM)) - zoomShift }

    /** Pinching: closer by this factor than wherever the zoom is heading. */
    @Synchronized fun zoomBy(factor: Float) = zoomTo(2.0.pow(zoomTarget + zoomShift).toFloat() * factor)

    /** The zoom as it is right now, on its way to the target. */
    @Synchronized fun zoomFactor(): Float = 2.0.pow(zoomNow + zoomShift).toFloat()

    /** Somebody turned the wheel of the PC's mouse: the camera is this many doublings closer than the phone asked for. */
    @Synchronized fun zoomedOnPc(doublings: Double) {
        if (doublings == zoomShift) return
        zoomShift = doublings
        zoomTarget = zoomNow; zoomSpeed = 0.0 // the last hand on the zoom wins
    }

    private fun doublings(factor: Float) = ln(factor.toDouble()) / ln(2.0)

    @Synchronized
    fun step(dt: Double, moveForward: Float, moveSide: Float = 0f): Output {
        time += dt
        val glide = exp(-dt / 0.28)
        yaw += glideYaw * dt; push(glidePitch * dt)
        glideYaw *= glide; glidePitch *= glide
        val ease = exp(-dt / easeTau)
        easeYaw *= ease; easePitch *= ease

        // Like a steering wheel: a small push is a gentle curve, and the turn starts and ends softly.
        val push = steer.toDouble().coerceIn(-1.0, 1.0)
        val turn = if (following) 0.0 else push * (0.35 + 0.65 * abs(push)) * STEER_PER_SECOND / sqrt(max(1.0, 2.0.pow(zoomNow + zoomShift)))
        val soft = 1 - exp(-dt / 0.08)
        steerGoal += (turn - steerGoal) * soft
        steerSpeed += (steerGoal - steerSpeed) * soft
        if (turn == 0.0 && abs(steerSpeed) + abs(steerGoal) < 0.05) { steerSpeed = 0.0; steerGoal = 0.0 }
        if (!following) yaw += steerSpeed * dt

        lean += ((if (followRoll) leanTarget - leanOff else 0.0) - lean) * (1 - exp(-dt / 0.05))
        rollSpeed += (rollHeld * ROLL_PER_SECOND - rollSpeed) * (1 - exp(-dt / 0.13))
        rollExtra = (rollExtra + rollSpeed * dt).coerceIn(-180.0, 180.0)
        if (rollHeld == 0 && abs(rollExtra) < 2.5) rollExtra *= exp(-dt / 0.2) // let go nearly level means level
        rollEase *= exp(-dt / 0.16)

        val busy = dragging || steerSpeed != 0.0 || abs(glideYaw) + abs(glidePitch) > 0.5 || abs(easeYaw) + abs(easePitch) > 0.05
        quietFor = if (busy) 0.0 else quietFor + dt

        // Smooth while the hand is nearly still, direct as soon as it really moves.
        turnSpeed *= exp(-dt / 0.25)
        val tau = 0.9 * stabilizer * stabilizer / (1 + turnSpeed / 20)
        val y = smoothYaw.step(yaw, tau, dt) + easeYaw
        val p = smoothPitch.step(seen(pitch), tau, dt) + easePitch - START_SEEN
        oddFor = if (gyroOn && abs(pitch) > 50 && turnSpeed < 15) oddFor + dt else if (turnSpeed > 40) 0.0 else oddFor
        if (dt > 0) turning += (((y - lastYaw) / dt).coerceIn(-200.0, 200.0) - turning) * (1 - exp(-dt / 0.2))
        lastYaw = y; lastPitch = p

        if (shake != Shake.OFF) shakeKind = shake
        shakeLevel += ((if (shake == Shake.OFF) 0.0 else shakeAmount * 2.0) - shakeLevel) * (1 - exp(-dt / 0.25))
        val pace = hypot(moveForward, moveSide).coerceAtMost(1f).toDouble()
        val surge = pace - walking // speeding up or braking
        walking += surge * (1 - exp(-dt / 0.25))
        if (walking > 0.03) stepPhase += dt * (1.15 + 0.8 * walking) // steps per second
        drive(dt, surge)
        val (sx, sy, sr) = shakeAt(time)
        hitAge += dt
        val hit = if (hitAge < 2) exp(-hitAge / 0.28) else 0.0
        val need = SHAKE_ROOM * shakeLevel + HIT * hit
        room += (need - room) * (1 - exp(-dt / if (need > room) 0.02 else 0.3))
        if (room < 0.0002) room = 0.0
        val angle = lean + rollExtra + rollEase + sr * shakeLevel + 4 * hit * sin(hitAge * 39)

        if (dolly) zoomTarget -= moveForward * DOLLY_PER_SECOND * dt
        // The wheel may go further than the phone does; that alone must not pull the zoom back.
        if (dolly) zoomTarget = zoomTarget.coerceIn(min(zoomNow, doublings(MIN_ZOOM) - zoomShift), max(zoomNow, doublings(MAX_ZOOM) - zoomShift))
        // A critically damped spring: starts gently, never overshoots, and can be redirected at any moment.
        val gap = zoomNow - zoomTarget; val spring = ZOOM_SPRING
        val k = zoomSpeed + spring * gap; val decay = exp(-spring * dt)
        zoomNow = zoomTarget + (gap + k * dt) * decay
        zoomSpeed = (zoomSpeed - spring * k * dt) * decay
        if (abs(zoomTarget - zoomNow) < 0.002 && abs(zoomSpeed) < 0.01) { zoomNow = zoomTarget; zoomSpeed = 0.0 }

        return Output(
            yaw = y.toFloat(),
            pitch = p.toFloat(),
            zoom = zoomNow.toFloat(),
            aiming = gyroOn || following || quietFor < 0.3 + 4 * tau,
            pose = Pose(
                angle = angle.toFloat(),
                x = (sx * shakeLevel + HIT * hit * sin(hitAge * 47)).coerceIn(-room, room).toFloat(),
                y = (sy * shakeLevel + HIT * hit * sin(hitAge * 61)).coerceIn(-room, room).toFloat(),
                room = steadyRoom(angle, dt).toFloat(),
            ),
            landings = landings,
        )
    }

    /**
     * A leaned picture has to come closer to fill its corners. If that went back at once, the view would pump in and out with
     * every rocking of the hand; so it comes closer at once and goes back slowly. Told to the PC as room, which does the same.
     */
    private fun steadyRoom(angle: Double, dt: Double): Double {
        val w = shown.toDouble(); val f = filmed.toDouble()
        val allW = if (f > w) f else w; val allH = if (f > w) 1.0 else w / f
        val need = Pose(angle.toFloat(), 0f, 0f, room.toFloat()).enlarge(w, 1.0, allW, allH)
        closeness = if (need > closeness) need else closeness + (need - closeness) * (1 - exp(-dt / 1.8))
        if (closeness - need < 0.002) { closeness = need; return room }
        val a = angle * PI / 180; val c = abs(cos(a)); val n = abs(sin(a))
        return min(allW - (w * c + n) / closeness, allH - (c + w * n) / closeness).div(2).coerceIn(room, max(room, 0.2))
    }

    /** The springs of a car: they answer to the road, dip when it brakes and rise when it speeds up. */
    private fun drive(dt: Double, surge: Double) {
        val road = walking * (0.006 * noise(time * 1.7, 11) + 0.010 * noise(time * 0.9, 12).pow(3) + 0.004 * noise(time * 3.7, 13)) - 0.010 * surge
        var left = dt
        while (left > 0) { // in small steps, or a slow phone would make it swing up
            val h = min(left, 0.01); left -= h
            bodySpeed += ((road - body) * 180 - bodySpeed * 11) * h
            body += bodySpeed * h
        }
    }

    /** Right, down (in heights of the picture) and lean (degrees) at normal strength. Stays within [SHAKE_ROOM]. */
    private fun shakeAt(t: Double): Triple<Double, Double, Double> {
        // Somebody holding a camera: it drifts slowly, and trembles only a little.
        fun hand(k: Double) = Triple(
            k * (0.0092 * noise(t * 0.45, 1) + 0.0044 * noise(t * 1.3, 2) + 0.0008 * noise(t * 5.5, 3)),
            k * (0.0088 * noise(t * 0.40, 4) + 0.0046 * noise(t * 1.2, 5) + 0.0009 * noise(t * 6.1, 6)),
            k * (0.55 * noise(t * 0.35, 7) + 0.25 * noise(t * 1.1, 8)))
        return when (shakeKind) {
            Shake.OFF, Shake.HANDHELD -> hand(1 + 0.35 * walking)
            Shake.WALK -> {
                // The body sinks and rises once with every step and sways from foot to foot. It only does so on the move.
                val (hx, hy, hr) = hand(1 - 0.4 * walking)
                val stride = sqrt(walking) * (1 + 0.2 * noise(stepPhase * 0.5, 9)) // no two steps are the same
                Triple(hx + stride * 0.0075 * sin(PI * stepPhase), hy + stride * (0.0095 * cos(2 * PI * stepPhase) + 0.0022 * cos(4 * PI * stepPhase + 0.6)),
                    hr + stride * 0.55 * sin(PI * stepPhase + 0.5))
            }
            Shake.CAR -> {
                // The engine hums, the road shakes the more the faster it goes, and in a bend the car leans outwards.
                val hum = 0.0004 + 0.0009 * walking
                val bend = (turning / 45).coerceIn(-1.5, 1.5) * (0.35 + 0.65 * walking)
                Triple(0.0025 * walking * noise(t * 0.8, 14) + hum * noise(t * 9.0, 15), body + 0.0012 * noise(t * 0.5, 16) + hum * noise(t * 10.0, 17),
                    -2.2 * bend + walking * 0.45 * noise(t * 1.1, 18))
            }
        }
    }

    /** Wanders between -1 and 1, about once for every step of [at], without ever repeating. Each [track] goes its own way. */
    private fun noise(at: Double, track: Int): Double {
        fun point(i: Int): Double {
            var n = i * 374761393 + track * 668265263
            n = (n xor (n ushr 13)) * 1274126177
            return ((n xor (n ushr 16)) and 0x7fffffff) / 1073741823.5 - 1
        }
        val i = floor(at); val f = at - i
        val a = point(i.toInt()); val b = point(i.toInt() + 1)
        return a + (b - a) * f * f * f * (f * (f * 6 - 15) + 10)
    }

    /** Two low-pass filters in a row: removes tremor and starts and stops softly, like a gimbal. */
    private class TwoPole {
        private var a = 0.0
        private var b = 0.0
        fun set(value: Double) { a = value; b = value }
        fun shift(by: Double) { a += by; b += by }
        fun step(target: Double, tau: Double, dt: Double): Double {
            val k = if (tau < 0.002) 1.0 else 1 - exp(-dt / (tau / 2))
            a += (target - a) * k
            b += (a - b) * k
            return b
        }
    }

    companion object {
        const val MIN_ZOOM = 0.5f
        const val MAX_ZOOM = 5f
        private const val MAX_GLIDE = 220.0
        private const val DOLLY_PER_SECOND = 0.37
        private const val ZOOM_SPRING = 11.0 // half way in 0.15 s, there in half a second
        private const val STILL = 0.012 // rad/s; slower than any pan made on purpose
        private const val MAX_DRIFT = 0.03
        private const val SLACK = 2.0
        private const val MAX_PITCH = 87.0
        private const val MOST_NOD = 1.3f
        /**
         * The camera slows down softly on the way to straight up or down and gets there when the phone does. With a hard end it
         * would stick to the roof while the phone still has a third of its way to go.
         */
        private fun seen(pitch: Double) = MAX_PITCH * sin((pitch / MAX_PITCH).coerceIn(-PI / 2, PI / 2))
        private fun raw(seen: Double) = MAX_PITCH * asin((seen / MAX_PITCH).coerceIn(-1.0, 1.0))
        private val START_SEEN get() = seen(START_PITCH)
        private const val START_PITCH = -10.0 // what the PC takes for 0; it sees to it that the game's camera is there
        private const val QUICK = 0.16
        private const val SLOWLY = 0.35
        private const val HIT = 0.055
        private const val MAX_LEAN = 60.0
        private const val TURNED_FOR = 1.2 // seconds
        private const val ROLL_PER_SECOND = 45.0
        private const val STEER_PER_SECOND = 95.0
        private const val SHAKE_ROOM = 0.024
    }
}
