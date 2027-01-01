import Foundation

enum Shake: Int, CaseIterable { case off, handheld, walk, car }

/// Turns sensor readings, finger drags and effects into the camera's running yaw, pitch and zoom.
/// The same maths as MotionEngine.kt on Android. A lock guards everything: sensors, touches and the network each have a thread.
final class MotionEngine: @unchecked Sendable {
    static let minZoom: Float = 0.5, maxZoom: Float = 5
    /// Yaw, pitch and zoom steer the game; the pose is done to the picture. The landings go up whenever yaw and pitch start to
    /// count from somewhere else, which must not turn the camera.
    struct Output { var yaw: Float, pitch: Float, zoom: Float, aiming: Bool, pose: Pose, landings: UInt8 = 0 }
    struct Tuning { var gyroGain = 1.3, stabilizer = 0.1, shakeAmount = 0.5, followRoll = true }

    private let lock = NSLock()
    private var tuning = Tuning()
    private var shake = Shake.off, gyroOn = false, dolly = false

    // Degrees: positive yaw looks right, positive pitch looks up. Yaw counts from where the freecam was switched on, pitch from
    // the horizon. Pitch may go past straight up: the phone did, and the camera waits there until it comes back.
    private var yaw = 0.0, pitch = MotionEngine.startPitch
    private var anchor: Double? // what the pitch is when the phone stands exactly upright
    private var landed = false // something was followed just now: do not swing away from it at once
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
    /// Up and down goes at most this much quicker than the phone, however quick the gyro is set: then the camera looks at the
    /// ground when the phone does, and answers all the way there. At 2.5x it had arrived half way, and coming back up did
    /// nothing at first. Turning has no such end, so there the whole speed counts.
    private static let mostNod = 1.3
    private static let startPitch = -10.0 // what the PC takes for 0; it sees to it that the game's camera is there
    private static let quick = 0.16, slowly = 0.35, hitSize = 0.055
    private static let startSeen = seen(startPitch)
    // The tilt buttons: they add to the phone's own tilt.
    private var rollHeld = 0.0, rollExtra = 0.0, rollSpeed = 0.0
    private var rollEase = 0.0 // what "level" still has to take away
    private var closeness = 1.0
    private var shown = 9.0 / 16, filmed = 9.0 / 16 // width by height of the picture as it is shown, and of all that is filmed
    // The steering control. Two filters in a row, so that even the start of a bend is round.
    private var steer = 0.0, steerGoal = 0.0, steerSpeed = 0.0
    private var following = false, landings: UInt8 = 0
    private var lastYaw = 0.0
    private var turning = 0.0 // degrees per second, smoothed: leans the car in a bend
    private var body = 0.0, bodySpeed = 0.0 // how far the car's springs are pushed in, and how fast that changes
    private static let shakeRoom = 0.024, steerPerSecond = 95.0

    private func locked<T>(_ work: () -> T) -> T { lock.lock(); defer { lock.unlock() }; return work() }

    func set(_ t: Tuning) { locked { tuning = t } }
    func set(shake s: Shake) { locked { shake = s } }
    func set(gyroOn on: Bool) { locked { gyroOn = on } }
    func set(dolly on: Bool) { locked { dolly = on } }
    /// 1 turns right as fast as it goes, -1 left.
    func set(steer x: Float) { locked { steer = Double(min(max(x, -1), 1)) } }
    func set(shown s: CGFloat) { locked { shown = Double(s) } }
    func set(filmed f: CGFloat) { locked { filmed = Double(f) } }

    /// Angular velocity in rad/s and the direction of "up", both in the phone's own axes.
    /// Works the same upright, leaned back and lying flat in the lap, where "which way does the back camera look" has no answer
    /// and jumps by half a turn. Turning about the true vertical is always yaw, tipping the phone's top is always pitch.
    /// Pitch is absolute, like on a real camera: the same way of holding the phone always looks at the same height,
    /// and an upright one looks straight ahead.
    /// Rolling it like a steering wheel tilts the camera while the phone stands, and turns the camera when it lies flat.
    func onGyro(_ w: (x: Double, y: Double, z: Double), up g: (x: Double, y: Double, z: Double), at seconds: Double) {
        locked {
            let dt = seconds - lastGyro
            lastGyro = seconds
            guard pose(g) else { return }
            if following { nodSeen = nil; return }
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
            let nodGain = min(tuning.gyroGain, Self.mostNod)
            if known == nil {
                if let anchor, !landed { jump(to: anchor + nod * 180 / .pi * nodGain, Self.slowly) }
                landed = false
            }
            let zero = anchor ?? pitch - nod * 180 / .pi * nodGain
            nod += pitchRate * dt
            let wrong = (nodNow - nod).remainder(dividingBy: 2 * .pi)
            let speed = (tx * tx + ty * ty + tz * tz).squareRoot()
            let fix = side > 0.12 ? wrong * (1 - exp(-dt * min(speed, 1))) : 0
            nod += fix
            if abs(nod) > .pi { // somebody turned the phone all the way over
                let turn = nod > 0 ? 2 * Double.pi : -2 * Double.pi
                nod -= turn
                jump(to: pitch - turn * 180 / .pi * nodGain, Self.slowly)
            }
            nodSeen = nod
            turnSpeed += (hypot(yawRate, pitchRate) * 180 / .pi - turnSpeed) * (1 - exp(-dt / 0.03))
            // Close up, the same movement of the hand covers far more of the picture.
            let closer = pow(2, zoomNow + zoomShift), scale = 180 / .pi / max(1, closer).squareRoot()
            yaw += yawRate * dt * scale * tuning.gyroGain
            pitch += (pitchRate * dt + fix) * scale * nodGain
            // What a zoomed-in stretch, a finger or following something left over goes away again while the phone moves.
            if closer < 1.2 { pitch += (zero + nod * 180 / .pi * nodGain - pitch) * (1 - exp(-dt * min(speed, 1))) }
            anchor = zero
        }
    }

    private func along(_ ux: Double, _ uy: Double) -> Double { upright > 0 ? (uy * uy + upright * ux * ux).squareRoot() : uy }

    /// From now on an upright phone looks straight ahead, whatever was before; the camera swings there. Whoever holds it another
    /// way, in bed perhaps, taps "center".
    func straightAhead() { locked { lookStraight() } }
    private func lookStraight() { anchor = 0; nodSeen = nil; landed = false }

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
        if by != 0 { pitch = Self.raw(Self.seen(pitch) + by) }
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
        // They fade in instead of being cut off, so that beyond them the camera leans exactly as far as the phone.
        let slack = 2 + 10 * (1 - upright)
        leanTarget = min(max(off * rise((abs(off) - slack) / (3 * slack)), -60), 60) * tiltable
        // "Level" holds until the phone itself is level again.
        leanOff = leanOff > 0 ? min(leanOff, max(leanTarget, 0)) : max(leanOff, min(leanTarget, 0))
        nodNow = atan2(-held.z, along(held.x, held.y))
        return true
    }

    /// The freecam was just switched on, at its normal view. From where it looks now, the camera swings to where the phone points.
    func reset() {
        locked {
            rollExtra = 0; rollSpeed = 0; rollEase = 0; leanOff = 0; oddFor = 0; hitAge = 10
            steerSpeed = 0; steerGoal = 0; following = false; turning = 0; closeness = 1
            yaw = 0; pitch = Self.startPitch
            smoothYaw = TwoPole(); smoothPitch = TwoPole(a: Self.startSeen, b: Self.startSeen)
            glideYaw = 0; glidePitch = 0; easeYaw = 0; easePitch = 0
            zoomTarget = 0; zoomNow = 0; zoomSpeed = 0
            lookStraight()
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
    /// Level, however the phone leans at the moment. Swings there instead of jumping.
    func level() {
        locked {
            rollEase += rollExtra + lean
            rollExtra = 0; rollSpeed = 0; lean = 0
            leanOff = tuning.followRoll ? leanTarget : 0
        }
    }

    /// The PC keeps something in the middle of the picture. Until it stops, neither phone nor finger turns the camera.
    func follow() {
        locked {
            if following { return }
            following = true
            glideYaw = 0; glidePitch = 0; dragging = false
        }
    }

    var isFollowing: Bool { locked { following } }

    /// The PC let go of it. The camera now looks here, counted like the output. It goes back to where the phone points while
    /// the phone moves.
    func land(yaw then: Float, pitch pitchThen: Float) {
        locked {
            guard following else { return }
            following = false
            yaw = Double(then); smoothYaw = TwoPole(a: yaw, b: yaw); easeYaw = 0
            pitch = Self.raw(Double(pitchThen) + Self.startSeen)
            let now = Self.seen(pitch)
            smoothPitch = TwoPole(a: now, b: now); easePitch = 0
            steerSpeed = 0; steerGoal = 0; landed = true
            landings &+= 1
        }
    }

    /// A finger moved the picture by this many degrees.
    func drag(yaw y: Double, pitch p: Double) {
        locked { if following { return }; dragging = true; glideYaw = 0; glidePitch = 0; yaw += y; push(pitch: p); quietFor = 0 }
    }

    /// The finger let go at this speed (degrees per second); the camera glides to a stop.
    func release(yawSpeed: Double, pitchSpeed: Double) {
        locked { dragging = false; if following { return }; glideYaw = min(max(yawSpeed, -220), 220); glidePitch = min(max(pitchSpeed, -220), 220) }
    }

    /// Looks straight ahead, and the way it did at the start. The way the phone is held now counts as upright.
    func center() {
        locked {
            if following { return }
            easeYaw += yaw; smoothYaw.shift(-yaw); yaw = 0
            jump(to: 0, Self.quick); anchor = nil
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

            // Like a steering wheel: a small push is a gentle curve, and the turn starts and ends softly.
            let turn = following ? 0 : steer * (0.35 + 0.65 * abs(steer)) * Self.steerPerSecond / max(1, pow(2, zoomNow + zoomShift)).squareRoot()
            let soft = 1 - exp(-dt / 0.08)
            steerGoal += (turn - steerGoal) * soft
            steerSpeed += (steerGoal - steerSpeed) * soft
            if turn == 0, abs(steerSpeed) + abs(steerGoal) < 0.05 { steerSpeed = 0; steerGoal = 0 }
            if !following { yaw += steerSpeed * dt }

            lean += ((tuning.followRoll ? leanTarget - leanOff : 0) - lean) * (1 - exp(-dt / 0.05))
            rollSpeed += (rollHeld * 45 - rollSpeed) * (1 - exp(-dt / 0.13))
            rollExtra = min(max(rollExtra + rollSpeed * dt, -180), 180)
            if rollHeld == 0, abs(rollExtra) < 2.5 { rollExtra *= exp(-dt / 0.2) } // let go nearly level means level
            rollEase *= exp(-dt / 0.16)
            let busy = dragging || steerSpeed != 0 || abs(glideYaw) + abs(glidePitch) > 0.5 || abs(easeYaw) + abs(easePitch) > 0.05
            quietFor = busy ? 0 : quietFor + dt

            // Smooth while the hand is nearly still, direct as soon as it really moves.
            turnSpeed *= exp(-dt / 0.25)
            let tau = 0.9 * tuning.stabilizer * tuning.stabilizer / (1 + turnSpeed / 20)
            let y = smoothYaw.step(yaw, tau, dt) + easeYaw
            let p = smoothPitch.step(Self.seen(pitch), tau, dt) + easePitch - Self.startSeen
            if gyroOn, abs(pitch) > 50, turnSpeed < 15 { oddFor += dt } else if turnSpeed > 40 { oddFor = 0 }
            if dt > 0 { turning += (min(max((y - lastYaw) / dt, -200), 200) - turning) * (1 - exp(-dt / 0.2)) }
            lastYaw = y

            if shake != .off { shakeKind = shake }
            shakeLevel += ((shake == .off ? 0 : tuning.shakeAmount * 2) - shakeLevel) * (1 - exp(-dt / 0.25))
            let surge = Double(min(hypot(forward, side), 1)) - walking // speeding up or braking
            walking += surge * (1 - exp(-dt / 0.25))
            if walking > 0.03 { stepPhase += dt * (1.15 + 0.8 * walking) } // steps per second
            drive(dt, surge)
            let s = shakeNow()
            hitAge += dt
            let hit = hitAge < 2 ? exp(-hitAge / 0.28) : 0
            let need = Self.shakeRoom * shakeLevel + Self.hitSize * hit
            room += (need - room) * (1 - exp(-dt / (need > room ? 0.02 : 0.3)))
            if room < 0.0002 { room = 0 }

            if dolly { zoomTarget -= Double(forward) * 0.37 * dt }
            // The wheel may go further than the phone does; that alone must not pull the zoom back.
            if dolly { zoomTarget = min(max(zoomTarget, min(zoomNow, Self.doublings(Self.minZoom) - zoomShift)), max(zoomNow, Self.doublings(Self.maxZoom) - zoomShift)) }
            // A critically damped spring: starts gently, never overshoots, and can be redirected at any moment.
            let spring = 11.0, gap = zoomNow - zoomTarget, k = zoomSpeed + spring * gap, decay = exp(-spring * dt)
            zoomNow = zoomTarget + (gap + k * dt) * decay
            zoomSpeed = (zoomSpeed - spring * k * dt) * decay
            if abs(zoomTarget - zoomNow) < 0.002, abs(zoomSpeed) < 0.01 { zoomNow = zoomTarget; zoomSpeed = 0 }

            let x = s.x * shakeLevel + Self.hitSize * hit * sin(hitAge * 47), down = s.y * shakeLevel + Self.hitSize * hit * sin(hitAge * 61)
            let angle = lean + rollExtra + rollEase + s.angle * shakeLevel + 4 * hit * sin(hitAge * 39)
            return Output(yaw: Float(y), pitch: Float(p), zoom: Float(zoomNow), aiming: gyroOn || following || quietFor < 0.3 + 4 * tau,
                          pose: Pose(angle: Float(angle), x: Float(min(max(x, -room), room)), y: Float(min(max(down, -room), room)), room: Float(steadyRoom(angle, dt))), landings: landings)
        }
    }

    /// A leaned picture has to come closer to fill its corners. If that went back at once, the view would pump in and out with
    /// every rocking of the hand; so it comes closer at once and goes back slowly. Told to the PC as room, which does the same.
    private func steadyRoom(_ angle: Double, _ dt: Double) -> Double {
        let all = Pose.all(shown: CGFloat(shown), filmed: CGFloat(filmed)), allW = Double(all.width), allH = Double(all.height)
        let need = Double(Pose(angle: Float(angle), x: 0, y: 0, room: Float(room)).enlarge(shown: CGSize(width: shown, height: 1), all: all))
        closeness = need > closeness ? need : closeness + (need - closeness) * (1 - exp(-dt / 1.8))
        if closeness - need < 0.002 { closeness = need; return room }
        let a = angle * .pi / 180, c = abs(cos(a)), n = abs(sin(a))
        let left = min(allW - (shown * c + n) / closeness, allH - (c + shown * n) / closeness) / 2
        return min(max(left, room), max(room, 0.2))
    }

    /// The springs of a car: they answer to the road, dip when it brakes and rise when it speeds up.
    private func drive(_ dt: Double, _ surge: Double) {
        let bumps = 0.006 * noise(time * 1.7, 11) + 0.010 * pow(noise(time * 0.9, 12), 3) + 0.004 * noise(time * 3.7, 13)
        let road = walking * bumps - 0.010 * surge
        var left = dt
        while left > 0 { // in small steps, or a slow phone would make it swing up
            let h = min(left, 0.01)
            left -= h
            bodySpeed += ((road - body) * 180 - bodySpeed * 11) * h
            body += bodySpeed * h
        }
    }

    /// Right, down (in heights of the picture) and lean (degrees) at normal strength.
    private func shakeNow() -> (x: Double, y: Double, angle: Double) {
        let t = time
        // Somebody holding a camera: it drifts slowly, and trembles only a little.
        func hand(_ k: Double) -> (x: Double, y: Double, angle: Double) {
            let x = 0.0092 * noise(t * 0.45, 1) + 0.0044 * noise(t * 1.3, 2) + 0.0008 * noise(t * 5.5, 3)
            let y = 0.0088 * noise(t * 0.40, 4) + 0.0046 * noise(t * 1.2, 5) + 0.0009 * noise(t * 6.1, 6)
            return (k * x, k * y, k * (0.55 * noise(t * 0.35, 7) + 0.25 * noise(t * 1.1, 8)))
        }
        switch shakeKind {
        case .off, .handheld: return hand(1 + 0.35 * walking)
        case .walk:
            // The body sinks and rises once with every step and sways from foot to foot. It only does so on the move.
            let h = hand(1 - 0.4 * walking)
            let stride = walking.squareRoot() * (1 + 0.2 * noise(stepPhase * 0.5, 9)) // no two steps are the same
            let x = h.x + stride * 0.0075 * sin(.pi * stepPhase)
            let y = h.y + stride * (0.0095 * cos(2 * .pi * stepPhase) + 0.0022 * cos(4 * .pi * stepPhase + 0.6))
            return (x, y, h.angle + stride * 0.55 * sin(.pi * stepPhase + 0.5))
        case .car:
            // The engine hums, the road shakes the more the faster it goes, and in a bend the car leans outwards.
            let hum = 0.0004 + 0.0009 * walking
            let bend = min(max(turning / 45, -1.5), 1.5) * (0.35 + 0.65 * walking)
            let x = 0.0025 * walking * noise(t * 0.8, 14) + hum * noise(t * 9.0, 15)
            let y = body + 0.0012 * noise(t * 0.5, 16) + hum * noise(t * 10.0, 17)
            return (x, y, -2.2 * bend + walking * 0.45 * noise(t * 1.1, 18))
        }
    }

    /// Wanders between -1 and 1, about once for every step, without ever repeating. Each track goes its own way.
    private func noise(_ at: Double, _ track: Int32) -> Double {
        func point(_ i: Int32) -> Double {
            var n = i &* 374_761_393 &+ track &* 668_265_263
            n = (n ^ Int32(bitPattern: UInt32(bitPattern: n) >> 13)) &* 1_274_126_177
            return Double((n ^ Int32(bitPattern: UInt32(bitPattern: n) >> 16)) & 0x7fffffff) / 1_073_741_823.5 - 1
        }
        let i = floor(at), f = at - i, a = point(Int32(i)), b = point(Int32(i) &+ 1)
        return a + (b - a) * f * f * f * (f * (f * 6 - 15) + 10)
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
