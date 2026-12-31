import Foundation

enum Shake: Int, CaseIterable { case off, handheld, walk, car }

/// Turns sensor readings, finger drags and effects into the camera's running yaw, pitch and zoom.
/// The same maths as MotionEngine.kt on Android. A lock guards everything: sensors, touches and the network each have a thread.
final class MotionEngine: @unchecked Sendable {
    static let minZoom: Float = 0.5, maxZoom: Float = 5
    /// Yaw, pitch and zoom steer the game; the pose is done to the picture.
    struct Output { var yaw: Float, pitch: Float, zoom: Float, aiming: Bool, pose: Pose }
    struct Tuning { var gyroGain = 1.3, stabilizer = 0.1, shakeAmount = 0.5, followRoll = true }

    private let lock = NSLock()
    private var tuning = Tuning()
    private var shake = Shake.off, gyroOn = false, dolly = false, slow = false

    // Degrees: positive yaw looks right, positive pitch looks up. Yaw counts from where the freecam was switched on, pitch from
    // the horizon. Pitch may go past straight up: the phone did, and the camera waits there until it comes back.
    private var yaw = 0.0, pitch = MotionEngine.startPitch
    private var anchor: Double? // what the pitch is when the phone stands exactly upright
    private var smoothYaw = TwoPole(), smoothPitch = TwoPole(a: MotionEngine.startSeen, b: MotionEngine.startSeen)
    private var easeTau = MotionEngine.quick
    // Pans that play out over time: the return to centre and the test turn.
    private var easeYaw = 0.0, easePitch = 0.0, glideYaw = 0.0, glidePitch = 0.0
    private var dragging = false, quietFor = 10.0
    private var lastGyro = 0.0, turnSpeed = 0.0
    private var time = 0.0, shakeLevel = 0.0, shakeKind = Shake.handheld, hitAge = 10.0, room = 0.0, oddFor = 0.0, walking = 0.0, stepPhase = 0.0
    // Zoom counts in doublings: 0 is the game's normal view, 1 is twice as close.
    private var zoomTarget = 0.0, zoomNow = 0.0, zoomSpeed = 0.0, zoomShift = 0.0 // the shift is what the PC's own mouse wheel added
    // How far the phone leans; "quarter" is how it is held: 0 upright, 90 on its side.
    private var leanOff = 0.0 // the lean that "level" made to count as none
    private var leanTarget = 0.0, lean = 0.0, quarter = 0.0
    private var turnedSince: Double?, holdKnown = false, holdCos = 1.0, holdSin = 0.0
    private var held = (x: 0.0, y: 1.0, z: 0.0) // "up" in the axes of the phone as it is held, length 1
    private var tiltable = 1.0 // 0 only when it lies so flat that nobody can mean a tilt
    private var upright = 1.0 // 1 standing or a little leaned back, 0 lying flat
    private var nodSeen: Double? // how far the phone is tipped, in radians, by the gyro
    private var nodNow = 0.0 // the same by gravity
    private static let maxPitch = 87.0
    private static let startPitch = -10.0 // the game does not say how the camera looks at first; this is usual
    private static let neutral = 30.0
    private static let quick = 0.16, slowly = 0.35, hitSize = 0.055
    private static let startSeen = seen(startPitch)
    // The tilt buttons: they add to the phone's own tilt.
    private var rollHeld = 0.0, rollExtra = 0.0

    private func locked<T>(_ work: () -> T) -> T { lock.lock(); defer { lock.unlock() }; return work() }

    func set(_ t: Tuning) { locked { tuning = t } }
    func set(shake s: Shake) { locked { shake = s } }
    func set(gyroOn on: Bool) { locked { gyroOn = on } }
    func set(dolly on: Bool) { locked { dolly = on } }
    /// Everything glides: for calm shots.
    func set(slow on: Bool) { locked { slow = on } }

    /// Angular velocity in rad/s and the direction of "up", both in the phone's own axes.
    /// Works the same upright, leaned back and lying flat in the lap, where "which way does the back camera look" has no answer
    /// and jumps by half a turn. Turning about the true vertical is always yaw, tipping the phone's top is always pitch.
    /// Pitch is absolute, like on a real camera: the same way of holding the phone always looks at the same height.
    /// Rolling it like a steering wheel tilts the camera while the phone stands, and turns the camera when it lies flat.
    func onGyro(_ w: (x: Double, y: Double, z: Double), up g: (x: Double, y: Double, z: Double), at seconds: Double) {
        locked {
            let dt = seconds - lastGyro
            lastGyro = seconds
            guard pose(g) else { return }
            guard gyroOn else { nodSeen = nil; anchor = nil; return }
            guard dt > 0, dt <= 0.1 else { nodSeen = nil; return }
            let tx = w.x * holdCos + w.y * holdSin, ty = w.y * holdCos - w.x * holdSin, tz = w.z
            let ux = held.x, uy = held.y, uz = held.z
            let vertical = tx * ux + ty * uy + tz * uz
            // Upright, a roll about the line of sight is no turn, although part of it is about the vertical.
            let level = max(hypot(ux, uy), 0.3), rx = uy / level, ry = -ux / level
            let roll = (tx * -uz * ry + ty * uz * rx + tz * (ux * ry - uy * rx)) / level
            let yawRate = -(vertical + upright * roll * uz + (1 - upright) * (ty - uy * vertical))
            // How far the phone is tipped: upright, the slope of its line of sight; flat, the angle of its long side. And how
            // fast that changes, from the way "up" wanders through the phone's axes while it turns.
            let vx = uy * tz - uz * ty, vy = uz * tx - ux * tz, vz = ux * ty - uy * tx
            let along = self.along(ux, uy)
            let alongRate = upright > 0 ? (uy * vy + upright * ux * vx) / max(along, 1e-3) : vy
            let side = along * along + uz * uz
            let pitchRate = (uz * alongRate - along * vz) / max(side, 0.12)
            // Gravity knows how far the phone is tipped, the gyro only guesses. Correct while it moves, where nobody sees it.
            let known = nodSeen
            var nod = known ?? nodNow
            if known == nil, let anchor { jump(to: anchor + nod * 180 / .pi * tuning.gyroGain, Self.slowly) }
            let zero = anchor ?? pitch - nod * 180 / .pi * tuning.gyroGain
            nod += pitchRate * dt
            let wrong = (nodNow - nod).remainder(dividingBy: 2 * .pi)
            let speed = (tx * tx + ty * ty + tz * tz).squareRoot()
            let fix = side > 0.12 ? wrong * (1 - exp(-dt * min(speed, 1))) : 0
            nod += fix
            if abs(nod) > .pi { // somebody turned the phone all the way over
                let turn = nod > 0 ? 2 * Double.pi : -2 * Double.pi
                nod -= turn
                jump(to: pitch - turn * 180 / .pi * tuning.gyroGain, Self.slowly)
            }
            nodSeen = nod
            turnSpeed += (hypot(yawRate, pitchRate) * 180 / .pi - turnSpeed) * (1 - exp(-dt / 0.03))
            // Close up, the same movement of the hand covers far more of the picture.
            let closer = pow(2, zoomNow + zoomShift), scale = 180 / .pi * tuning.gyroGain / max(1, closer).squareRoot()
            yaw += yawRate * dt * scale
            pitch += (pitchRate * dt + fix) * scale
            // What a zoomed-in stretch left over goes away again while the phone moves.
            if closer < 1.2 { pitch += (zero + nod * 180 / .pi * tuning.gyroGain - pitch) * (1 - exp(-dt * min(speed, 1))) }
            anchor = zero
        }
    }

    private func along(_ ux: Double, _ uy: Double) -> Double { upright > 0 ? (uy * uy + upright * ux * ux).squareRoot() : uy }

    /// How far leaned back counts as looking straight ahead: the way the phone is held when the freecam starts. A phone that
    /// lies on the table then will be picked up, so for that one it is how most people hold it.
    private func straight(_ back: Double) -> Double { back <= Self.neutral + 10 ? back : max(Self.neutral, 2 * Self.neutral + 20 - back) }

    /// The camera slows down softly on the way to straight up or down and gets there when the phone does. With a hard end it
    /// would stick to the roof while the phone still has a third of its way to go.
    private static func seen(_ pitch: Double) -> Double { maxPitch * sin(min(max(pitch / maxPitch, -.pi / 2), .pi / 2)) }
    private static func raw(_ seen: Double) -> Double { maxPitch * asin(min(max(seen / maxPitch, -1), 1)) }

    /// The pitch is something else from now on; the camera gets there in one smooth movement.
    private func jump(to next: Double, _ tau: Double) {
        let by = Self.seen(next) - Self.seen(pitch)
        smoothPitch.shift(by); easePitch -= by; easeTau = tau
        pitch = next
    }

    /// A finger moves the pitch: straight up and straight down are the end.
    private func push(pitch by: Double) {
        if by != 0 { pitch = Self.raw(Self.seen(pitch) + by); anchor = nil }
    }

    /// The direction of "up" tells how far the phone leans to one side. Works without a gyro.
    func onGravity(_ g: (x: Double, y: Double, z: Double)) { locked { _ = pose(g) } }

    /// How the phone is held, and how far it leans to one side. Measured from the nearest way of holding it, so filming with
    /// the phone on its side is not a tilt of 90 degrees.
    private func pose(_ g: (x: Double, y: Double, z: Double)) -> Bool {
        let length = (g.x * g.x + g.y * g.y + g.z * g.z).squareRoot()
        guard length > 1e-3 else { return false }
        let level = hypot(g.x, g.y) / length
        let angle = atan2(-g.x, g.y) * 180 / .pi
        func from(_ base: Double) -> Double { (angle - base).remainder(dividingBy: 360) }
        // Only a phone that rests on its side is held that way. One on its way there still tilts the camera.
        let near = (angle / 90).rounded() * 90
        if level > 0.8, abs(from(quarter)) > 60, abs(from(near)) < 25 {
            if !holdKnown || (turnedSince.map { time - $0 > 1.2 } ?? false) { quarter = near; turnedSince = nil; nodSeen = nil }
            else if turnedSince == nil { turnedSince = time }
        } else { turnedSince = nil }
        holdKnown = true
        holdCos = cos(quarter * .pi / 180); holdSin = sin(quarter * .pi / 180)
        held = ((g.x * holdCos + g.y * holdSin) / length, (g.y * holdCos - g.x * holdSin) / length, g.z / length)
        let side = hypot(held.y, held.z)
        func rise(_ value: Double) -> Double { let x = min(max(value, 0), 1); return x * x * (3 - 2 * x) }
        // Leaning far over looks the same as lying on an edge. What it was before tells them apart.
        if abs(held.x) < 0.45 { upright = rise((held.y / side - 0.4) / 0.38); tiltable = rise((held.y / side - 0.18) / 0.2) }
        let off = atan2(-held.x, (held.y * held.y + held.z * held.z * (1 - upright)).squareRoot()) * 180 / .pi
        // Nobody holds a phone perfectly level, least of all in the lap; the first few degrees do not count.
        let slack = 2 + 14 * (1 - upright)
        leanTarget = min(max(off - min(max(off, -slack), slack), -60), 60) * tiltable
        // "Level" holds until the phone itself is level again.
        leanOff = leanOff > 0 ? min(leanOff, max(leanTarget, 0)) : max(leanOff, min(leanTarget, 0))
        nodNow = atan2(-held.z, along(held.x, held.y))
        return true
    }

    /// The freecam was just switched on, at its normal view. From where it looks now, the camera swings to where the phone points.
    func reset() {
        locked {
            rollExtra = 0; leanOff = 0; oddFor = 0; hitAge = 10
            yaw = 0; pitch = Self.startPitch
            smoothYaw = TwoPole(); smoothPitch = TwoPole(a: Self.startSeen, b: Self.startSeen)
            glideYaw = 0; glidePitch = 0; easeYaw = 0; easePitch = 0
            zoomTarget = 0; zoomNow = 0; zoomSpeed = 0
            guard gyroOn, holdKnown else { anchor = nil; return }
            let zero = straight(-nodNow * 180 / .pi) * tuning.gyroGain
            anchor = zero; nodSeen = nodNow
            jump(to: zero + nodNow * 180 / .pi * tuning.gyroGain, Self.slowly)
        }
    }

    /// The game was away for a moment with its freecam still on: the camera is where it was, but the phone has moved.
    func resume(yaw then: Float, pitch pitchThen: Float) {
        locked {
            yaw = Double(then); smoothYaw = TwoPole(a: yaw, b: yaw); easeYaw = 0
            glideYaw = 0; glidePitch = 0
            let now = Self.seen(pitch)
            smoothPitch = TwoPole(a: now, b: now)
            easePitch = Double(pitchThen) - (now - Self.startSeen); easeTau = Self.slowly
        }
    }

    /// The phone is held calmly but points far up or down, perhaps by somebody lying in bed, who needs to know about "center".
    var heldOddly: Bool { locked { oddFor > 4 } }

    /// 1 while the button for tilting clockwise is down, -1 for the other one.
    func hold(roll: Double) { locked { rollHeld = roll } }
    /// Level, however the phone leans at the moment.
    func level() { locked { rollExtra = 0; leanOff = leanTarget } }

    /// A finger moved the picture by this many degrees.
    func drag(yaw y: Double, pitch p: Double) {
        locked { dragging = true; glideYaw = 0; glidePitch = 0; yaw += y; push(pitch: p); quietFor = 0 }
    }

    /// The finger let go at this speed (degrees per second); the camera glides to a stop.
    func release(yawSpeed: Double, pitchSpeed: Double) {
        locked { dragging = false; glideYaw = min(max(yawSpeed, -220), 220); glidePitch = min(max(pitchSpeed, -220), 220) }
    }

    /// Pans back to where the camera looked at the start. The way the phone is held now counts as looking there.
    func center() {
        locked {
            easeYaw += yaw; smoothYaw.shift(-yaw); yaw = 0
            jump(to: Self.startPitch, Self.quick); anchor = nil
            glideYaw = 0; glidePitch = 0
        }
    }

    /// Pans by an exact angle, to check that the game turns as far as the phone does.
    func turn(by degrees: Double) { locked { yaw += degrees; easeYaw -= degrees } }
    func hit() { locked { hitAge = 0 } }

    /// 1 is the game's normal view, 2 twice as close, 0.5 twice as wide.
    func zoom(to factor: Float) { locked { zoomTarget = Self.doublings(factor) - zoomShift } }
    /// Pinching: closer by this factor than wherever the zoom is heading.
    func zoom(by factor: Float) { locked { zoomTarget = Self.doublings(Float(pow(2, zoomTarget + zoomShift)) * factor) - zoomShift } }
    /// Somebody turned the wheel of the PC's mouse: the camera is this many doublings closer than the phone asked for.
    func zoomedOnPc(_ doublings: Double) {
        locked { if doublings != zoomShift { zoomShift = doublings; zoomTarget = zoomNow; zoomSpeed = 0 } } // the last hand wins
    }
    /// The zoom as it is right now, on its way to the target.
    var zoomFactor: Float { locked { Float(pow(2, zoomNow + zoomShift)) } }

    private static func doublings(_ factor: Float) -> Double { log2(Double(min(max(factor, minZoom), maxZoom))) }

    func step(_ dt: Double, forward: Float, side: Float = 0) -> Output {
        locked {
            time += dt
            yaw += glideYaw * dt; push(pitch: glidePitch * dt)
            glideYaw *= exp(-dt / 0.28); glidePitch *= exp(-dt / 0.28)
            easeYaw *= exp(-dt / easeTau); easePitch *= exp(-dt / easeTau)
            lean += ((tuning.followRoll ? leanTarget - leanOff : 0) - lean) * (1 - exp(-dt / (slow ? 0.3 : 0.04)))
            rollExtra = min(max(rollExtra + rollHeld * 45 * (slow ? 0.4 : 1) * dt, -180), 180)
            let busy = dragging || abs(glideYaw) + abs(glidePitch) > 0.5 || abs(easeYaw) + abs(easePitch) > 0.05
            quietFor = busy ? 0 : quietFor + dt

            // Smooth while the hand is nearly still, direct as soon as it really moves.
            turnSpeed *= exp(-dt / 0.25)
            let calm = slow ? max(tuning.stabilizer, 0.6) : tuning.stabilizer
            let tau = 0.9 * calm * calm / (1 + turnSpeed / (slow ? 90 : 20))
            let y = smoothYaw.step(yaw, tau, dt) + easeYaw
            let p = smoothPitch.step(Self.seen(pitch), tau, dt) + easePitch - Self.startSeen
            if gyroOn, abs(pitch) > 50, turnSpeed < 15 { oddFor += dt } else if turnSpeed > 40 { oddFor = 0 }

            if shake != .off { shakeKind = shake }
            shakeLevel += ((shake == .off ? 0 : tuning.shakeAmount * 2) - shakeLevel) * (1 - exp(-dt / 0.25))
            walking += (Double(min(hypot(forward, side), 1)) - walking) * (1 - exp(-dt / 0.2))
            stepPhase += dt * (1.5 + 0.45 * walking) // steps per second
            let s = shakeNow()
            hitAge += dt
            let hit = hitAge < 2 ? exp(-hitAge / 0.28) : 0
            let need = 0.021 * shakeLevel + Self.hitSize * hit
            room += (need - room) * (1 - exp(-dt / (need > room ? 0.02 : 0.3)))
            if room < 0.0002 { room = 0 }

            if dolly { zoomTarget -= Double(forward) * 0.37 * dt }
            // The wheel may go further than the phone does; that alone must not pull the zoom back.
            if dolly { zoomTarget = min(max(zoomTarget, min(zoomNow, Self.doublings(Self.minZoom) - zoomShift)), max(zoomNow, Self.doublings(Self.maxZoom) - zoomShift)) }
            // A critically damped spring: starts gently, never overshoots, and can be redirected at any moment.
            let spring = slow ? 11.0 / 3 : 11.0, gap = zoomNow - zoomTarget, k = zoomSpeed + spring * gap, decay = exp(-spring * dt)
            zoomNow = zoomTarget + (gap + k * dt) * decay
            zoomSpeed = (zoomSpeed - spring * k * dt) * decay
            if abs(zoomTarget - zoomNow) < 0.002, abs(zoomSpeed) < 0.01 { zoomNow = zoomTarget; zoomSpeed = 0 }

            let x = s.x * shakeLevel + Self.hitSize * hit * sin(hitAge * 47), down = s.y * shakeLevel + Self.hitSize * hit * sin(hitAge * 61)
            let angle = lean + rollExtra + s.angle * shakeLevel + 4 * hit * sin(hitAge * 39)
            return Output(yaw: Float(y), pitch: Float(p), zoom: Float(zoomNow), aiming: gyroOn || quietFor < 0.3 + 4 * tau,
                          pose: Pose(angle: Float(angle), x: Float(min(max(x, -room), room)), y: Float(min(max(down, -room), room)), room: Float(room)))
        }
    }

    /// Layered sines whose periods never line up, so the movement does not visibly repeat. Right, down (in heights of the
    /// picture) and lean (degrees) at normal strength.
    private func shakeNow() -> (x: Double, y: Double, angle: Double) {
        func wave(_ hz: Double, _ phase: Double) -> Double { sin(2 * .pi * hz * time + phase) }
        switch shakeKind {
        case .off, .handheld:
            let x = 0.010 * wave(0.31, 0) + 0.005 * wave(0.83, 1.7) + 0.0016 * wave(2.17, 4.1)
            let y = 0.009 * wave(0.27, 2.3) + 0.005 * wave(0.71, 0.4) + 0.0018 * wave(2.53, 3.0)
            return (x, y, 0.6 * wave(0.23, 0.9) + 0.25 * wave(0.94, 2.2))
        case .walk:
            // The body rises and falls with every step and sways once every two. Standing still it steps on the spot.
            let part = stepPhase - floor(stepPhase)
            let rise = sin(.pi * part) - 2 / .pi
            let landing = -0.45 * exp(-part * 9) * sin(part * 38)
            let gait = 0.55 + 0.45 * walking
            let x = gait * 0.012 * sin(.pi * stepPhase) + 0.002 * wave(0.37, 1.1)
            let y = -gait * 0.021 * (rise + landing) + 0.002 * wave(0.29, 2.0)
            return (x, y, gait * 0.7 * sin(.pi * stepPhase + 0.6))
        case .car:
            // Mostly up and down: the engine and tyres never stop, and now and then the road has a bump.
            let road = 0.6 + 0.4 * wave(0.17, 0) * wave(0.29, 1.0)
            let bump = pow(wave(0.41, 0.7), 8) * wave(3.1, 0)
            let rumble = 0.0040 * wave(7.9, 0.5) + 0.0028 * wave(11.3, 3.3) + 0.0022 * wave(4.7, 2.1)
            let x = 0.0016 * wave(0.53, 0) + road * 0.0010 * wave(6.3, 1.0)
            return (x, 0.0020 * wave(0.79, 1.3) + road * rumble + 0.010 * bump, 0.25 * wave(0.61, 0) + road * 0.12 * wave(5.3, 1.9))
        }
    }

    /// Two low-pass filters in a row: removes tremor and starts and stops softly, like a gimbal.
    private struct TwoPole {
        var a = 0.0, b = 0.0
        mutating func shift(_ by: Double) { a += by; b += by }
        mutating func step(_ target: Double, _ tau: Double, _ dt: Double) -> Double {
            let k = tau < 0.002 ? 1 : 1 - exp(-dt / (tau / 2))
            a += (target - a) * k
            b += (a - b) * k
            return b
        }
    }
}
