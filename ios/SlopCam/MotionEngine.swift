import Foundation

enum Shake: Int, CaseIterable { case off, handheld, walk, car }

/// Turns sensor readings, finger drags and effects into the camera's running yaw, pitch and zoom.
/// The same maths as MotionEngine.kt on Android. A lock guards everything: sensors, touches and the network each have a thread.
final class MotionEngine: @unchecked Sendable {
    static let minZoom: Float = 0.5, maxZoom: Float = 5
    /// Yaw, pitch and zoom steer the game; the pose is done to the picture. Roll is how far the camera should lean, in the game
    /// or in the picture. The landings go up whenever yaw and pitch start to count from somewhere else, which must not turn the camera.
    struct Output { var yaw: Float, pitch: Float, zoom: Float, aiming: Bool, pose: Pose, landings: UInt8 = 0, roll: Float = 0 }
    /// A stabilizer of 0 is the bare hand, 1 a heavy tripod. The stick is the joystick that turns the camera.
    struct Tuning { var gyroGain = 1.3, stabilizer = 0.6, shakeAmount = 0.5, stickGain = 1.0, followRoll = true
        /// The camera also goes where the phone goes, so it must look exactly where the phone looks: no zoom slows it, and hardly anything holds it back.
        var exact = false
    }

    private let lock = NSLock()
    private var tuning = Tuning()
    private var shake = Shake.off, gyroOn = false, dolly = false
    private var leansItself = false // the game's own camera leans, so the picture must not

    // Degrees: positive yaw looks right, positive pitch looks up. Yaw counts from where the freecam was switched on, pitch from
    // the horizon. Pitch may go past straight up: the phone did, and the camera waits there until it comes back.
    private var yaw = 0.0, pitch = MotionEngine.startPitch
    private var anchor: Double? // what the pitch is when the phone stands exactly upright
    private var landed = false // something was followed just now: do not swing away from it at once
    private var smoothYaw = TwoPole(), smoothPitch = TwoPole(a: MotionEngine.startSeen, b: MotionEngine.startSeen)
    private var easeTau = MotionEngine.quick
    // Pans that play out over time: the return to centre and the test turn.
    private var easeYaw = 0.0, easePitch = 0.0, easeLean = 0.0, glideYaw = 0.0, glidePitch = 0.0
    private var dragging = false, quietFor = 10.0
    private var lastGyro = 0.0
    // How fast the camera is meant to turn, in degrees per second: a pan adds up, a trembling hand does not.
    private var panYaw = 0.0, panPitch = 0.0, panLean = 0.0, yawBefore = 0.0, pitchBefore = MotionEngine.startPitch
    private var time = 0.0, shakeLevel = 0.0, shakeKind = Shake.handheld, hitAge = 10.0, room = 0.0, oddFor = 0.0, walking = 0.0, stepPhase = 0.0
    // Zoom counts in doublings: 0 is the game's normal view, 1 is twice as close.
    private var zoomTarget = 0.0, zoomNow = 0.0, zoomSpeed = 0.0, zoomShift = 0.0 // the shift is what the PC's own mouse wheel added
    private var zoomGoal: Double? // what somebody asked for and has not got yet, together with that
    // Which way the phone's top points: along its long side usually, but it goes along when the phone is rolled over. Lying
    // flat there is no telling, so there it stays as it was.
    private var hold = 0.0, holdCos = 1.0, holdSin = 0.0
    private var held = (x: 0.0, y: 1.0, z: 0.0) // "up" in the axes of the phone as it is held, length 1
    private var tiltable = 1.0 // 0 only when it lies so flat that nobody can mean a tilt
    private var upright = 1.0 // 1 standing or a little leaned back, 0 lying flat
    private var nodSeen: Double? // how far the phone is tipped, in radians, by the gyro
    private var nodNow = 0.0 // the same by gravity
    private var leanTarget = 0.0
    private var leanOff = 0.0 // the lean that "center" made to count as none
    private var lean = 0.0 // goes on past a half turn, so that it never spins back
    private var smoothLean = TwoPole()
    private var least = Double(Pose.steady)
    private static let maxPitch = 87.0
    /// Up and down goes at most this much quicker than the phone, however quick the gyro is set: then the camera looks at the
    /// ground when the phone does, and answers all the way there. At 2.5x it had arrived half way, and coming back up did
    /// nothing at first. Turning has no such end, so there the whole speed counts.
    private static let mostNod = 1.3
    private static let startPitch = -10.0 // what the PC takes for 0; it sees to it that the game's camera is there
    private static let quick = 0.09, slowly = 0.35, hitSize = 0.055
    private static let startSeen = seen(startPitch)
    private var closeness = 1.0
    private var shown = 9.0 / 16, filmed = 9.0 / 16 // width by height of the picture as it is shown, and of all that is filmed
    // The joystick that turns the camera. Two filters in a row, so that even the start of a bend is round.
    private var stickX = 0.0, stickY = 0.0
    private var turnBySide = Push(), turnByHeight = Push()
    private var following = false, landings: UInt8 = 0
    private var lastYaw = 0.0
    private var turning = 0.0 // degrees per second, smoothed: leans the car in a bend
    private var body = 0.0, bodySpeed = 0.0 // how far the car's springs are pushed in, and how fast that changes
    private static let shakeRoom = 0.05, turnPerSecond = 110.0, risePerSecond = 70.0

    private func locked<T>(_ work: () -> T) -> T { lock.lock(); defer { lock.unlock() }; return work() }

    func set(_ t: Tuning) { locked { tuning = t } }
    func set(shake s: Shake) { locked { shake = s } }
    func set(gyroOn on: Bool) { locked { gyroOn = on } }
    func set(dolly on: Bool) { locked { dolly = on } }
    func set(leansItself on: Bool) { locked { leansItself = on } }
    /// The joystick: 1 is right or up as fast as it goes.
    func turn(x: Float, y: Float) { locked { stickX = Double(x); stickY = Double(y) } }
    func set(shown s: CGFloat) { locked { shown = Double(s) } }
    func set(filmed f: CGFloat) { locked { filmed = Double(f) } }

    /// Angular velocity in rad/s and the direction of "up", both in the phone's own axes.
    /// Works the same upright, leaned back and lying flat in the lap, where "which way does the back camera look" has no answer
    /// and jumps by half a turn. Turning about the true vertical is always yaw, tipping the phone's top is always pitch.
    /// Pitch is absolute, like on a real camera: the same way of holding the phone always looks at the same height,
    /// and an upright one looks straight ahead.
    /// Rolling it like a steering wheel tilts the camera while the phone stands, all the way round if need be, and turns the
    /// camera when it lies flat.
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
            // Close up, the same movement of the hand covers far more of the picture.
            let closer = pow(2, zoomNow + zoomShift), scale = 180 / .pi / (tuning.exact ? 1 : max(1, closer).squareRoot())
            yaw += yawRate * dt * scale * tuning.gyroGain
            pitch += (pitchRate * dt + fix) * scale * nodGain
            // What a zoomed-in stretch, a finger or following something left over goes away again while the phone moves.
            if tuning.exact || closer < 1.2, !turnByHeight.moves { pitch += (zero + nod * 180 / .pi * nodGain - pitch) * (1 - exp(-dt * min(speed, 1))) }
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
        pitch = next; pitchBefore = next
    }

    /// A finger moves the pitch: straight up and straight down are the end.
    private func push(pitch by: Double) {
        if by != 0 { pitch = Self.raw(Self.seen(pitch) + by) }
    }

    /// The direction of "up" tells how far the phone leans to one side. Works without a gyro.
    func onGravity(_ g: (x: Double, y: Double, z: Double)) { locked { _ = pose(g) } }

    /// How the phone is held, and how far it leans to one side.
    private func pose(_ g: (x: Double, y: Double, z: Double)) -> Bool {
        let length = (g.x * g.x + g.y * g.y + g.z * g.z).squareRoot()
        guard length > 1e-3 else { return false }
        func rise(_ value: Double) -> Double { let x = min(max(value, 0), 1); return x * x * (3 - 2 * x) }
        func turn(_ to: Double) { hold = Self.half(to); holdCos = cos(hold * .pi / 180); holdSin = sin(hold * .pi / 180) }
        func across() -> Double { (g.x * holdCos + g.y * holdSin) / length }
        func lengthwise() -> Double { (g.y * holdCos - g.x * holdSin) / length }
        let uz = g.z / length, standing = hypot(g.x, g.y) / length
        // Leaned over while it stands or tipped over while it lies: what it was before tells them apart.
        let stands = lengthwise() / max(hypot(lengthwise(), uz), 1e-6)
        let side = rise((abs(across()) - 0.82) / 0.12) // stood up on another edge
        upright = max(rise((stands - 0.4) / 0.38), side); tiltable = max(rise((stands - 0.18) / 0.2), side)
        let rolled = atan2(-g.x, g.y) * 180 / .pi
        turn(hold + Self.half(rolled - hold) * upright * rise((standing - 0.35) / 0.25))
        if standing < 0.3 { turn(hold * 0.998) } // after a while on the table its own top is the top again
        let ux = across(), uy = lengthwise()
        held = (ux, uy, uz)
        let long = uy + (uy * uy + uz * uz * (1 - upright)).squareRoot() - abs(uy) // so that it leans less the flatter it lies
        let off = Self.half(hold + atan2(-ux, long) * 180 / .pi)
        // Nobody holds a phone perfectly level, least of all in the lap; the first few degrees do not count.
        // They fade in instead of being cut off, so that beyond them the camera leans exactly as far as the phone.
        let slack = 2 + 10 * (1 - upright)
        leanTarget = off * rise((abs(off) - slack) / (3 * slack)) * tiltable
        // "Center" holds until the phone itself is level again.
        leanOff = leanOff > 0 ? min(leanOff, max(leanTarget, 0)) : max(leanOff, min(leanTarget, 0))
        nodNow = atan2(-uz, along(ux, uy))
        return true
    }

    /// The same angle, by the short way.
    private static func half(_ degrees: Double) -> Double { degrees - 360 * ((degrees + 180) / 360).rounded(.down) }

    /// The freecam was just switched on, at its normal view. From where it looks now, the camera swings to where the phone points.
    func reset() {
        locked {
            lean = 0; smoothLean = TwoPole(); leanOff = 0; easeLean = 0; least = 1; oddFor = 0; hitAge = 10
            turnBySide = Push(); turnByHeight = Push(); following = false; turning = 0; closeness = 1
            yaw = 0; pitch = Self.startPitch; yawBefore = yaw; pitchBefore = pitch
            smoothYaw = TwoPole(); smoothPitch = TwoPole(a: Self.startSeen, b: Self.startSeen)
            glideYaw = 0; glidePitch = 0; easeYaw = 0; easePitch = 0
            zoomTarget = 0; zoomNow = 0; zoomSpeed = 0; zoomShift = 0; zoomGoal = nil
            lookStraight()
        }
    }

    /// The game was away for a moment with its freecam still on: the camera is where it was, but the phone has moved.
    func resume(yaw then: Float, pitch pitchThen: Float) {
        locked {
            yaw = Double(then); smoothYaw = TwoPole(a: yaw, b: yaw); easeYaw = 0; yawBefore = yaw
            glideYaw = 0; glidePitch = 0
            let now = Self.seen(pitch)
            smoothPitch = TwoPole(a: now, b: now)
            easePitch = Double(pitchThen) - (now - Self.startSeen); easeTau = Self.slowly
        }
    }

    /// The phone is held calmly but points far up or down, perhaps by somebody lying in bed, who needs to know about "center".
    var heldOddly: Bool { locked { oddFor > 4 } }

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
            yaw = Double(then); smoothYaw = TwoPole(a: yaw, b: yaw); easeYaw = 0; yawBefore = yaw
            pitch = Self.raw(Double(pitchThen) + Self.startSeen)
            let now = Self.seen(pitch)
            smoothPitch = TwoPole(a: now, b: now); easePitch = 0
            pitchBefore = pitch; turnBySide = Push(); turnByHeight = Push(); landed = true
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

    /// Straight ahead, level, and the way it looked at the start, at once. The way the phone is held now counts as upright. To
    /// the PC it counts as a new start, so that it finds the horizon anew, whatever went wrong since.
    func center() {
        locked {
            if following { return }
            pan((yaw / 360).rounded() * 360 - yaw) // the short way, however often it went round
            jump(to: 0, Self.quick); anchor = nil
            glideYaw = 0; glidePitch = 0
            leanOff = leanTarget; landings += 1
            let by = Self.half(-lean)
            lean += by; smoothLean.shift(by); easeLean -= by
        }
    }

    /// The camera turns by this much in one smooth movement.
    private func pan(_ by: Double) { yaw += by; yawBefore += by; smoothYaw.shift(by); easeYaw -= by; easeTau = Self.quick }
    /// Pans by an exact angle, to check that the game turns as far as the phone does.
    func turn(by degrees: Double) { locked { pan(degrees) } }
    func hit() { locked { hitAge = 0 } }

    /// 1 is the game's normal view, 2 twice as close, 0.5 twice as wide.
    func zoom(to factor: Float) { locked { aim(at: factor) } }
    /// Pinching: closer by this factor than wherever the zoom is heading.
    func zoom(by factor: Float) { locked { aim(at: Float(pow(2, zoomTarget + zoomShift)) * factor) } }
    private func aim(at factor: Float) { let goal = Self.doublings(factor); zoomGoal = goal; zoomTarget = goal - zoomShift }
    /// Somebody turned the wheel of the PC's mouse: the camera is this many doublings closer than the phone asked for.
    func zoomedOnPc(_ doublings: Double) {
        locked {
            if doublings == zoomShift { return }
            zoomShift = doublings
            // Somebody tapped a lens on the phone: that is where it goes, even if the PC only now says what its wheel did before.
            if let zoomGoal { zoomTarget = zoomGoal - doublings } else { zoomTarget = zoomNow; zoomSpeed = 0 } // the last hand wins
        }
    }
    /// The zoom as it is right now, on its way to the target.
    var zoomFactor: Float { locked { Float(pow(2, zoomNow + zoomShift)) } }

    private static func doublings(_ factor: Float) -> Double { log2(Double(min(max(factor, minZoom), maxZoom))) }

    func step(_ dt: Double, forward: Float, side: Float = 0) -> Output {
        locked {
            time += dt
            yaw += glideYaw * dt; push(pitch: glidePitch * dt)
            glideYaw *= exp(-dt / 0.28); glidePitch *= exp(-dt / 0.28)
            let ease = exp(-dt / easeTau)
            easeYaw *= ease; easePitch *= ease; easeLean *= ease

            // The further the joystick is pushed, the quicker it turns; a small push is a gentle curve.
            let closer = max(0, zoomNow + zoomShift), force = following ? 0 : min(hypot(stickX, stickY), 1)
            let pace = force > 0 ? (0.35 + 0.65 * force) / pow(2, closer).squareRoot() * tuning.stickGain : 0
            // Nobody pushes a stick exactly sideways. A little up or down is not meant.
            let rise = abs(stickY) < 0.3 * abs(stickX) ? 0 : stickY
            // A joystick does not tremble, so it goes past the stabilizer: that would hold it back at first and then let it run.
            let side = turnBySide.step(stickX * pace * Self.turnPerSecond, dt) * dt
            yaw += side; yawBefore += side; smoothYaw.shift(side)
            let height = Self.seen(pitch)
            push(pitch: turnByHeight.step(rise * pace * Self.risePerSecond, dt) * dt)
            smoothPitch.shift(Self.seen(pitch) - height)
            if turnByHeight.moves { pitchBefore = pitch }

            // Smooth while the hand is nearly still, direct as soon as it really moves. Trembling is quick too, but leads
            // nowhere, so it does not count as moving. Close up it shows more.
            if dt > 0 {
                let k = 1 - exp(-dt / 0.1)
                panYaw += ((yaw - yawBefore) / dt - panYaw) * k
                panPitch += ((pitch - pitchBefore) / dt - panPitch) * k
            }
            yawBefore = yaw; pitchBefore = pitch
            let calm = (tuning.exact ? 0.2 : 0.55) * tuning.stabilizer * tuning.stabilizer * (1 + 0.35 * closer)
            func lag(_ speed: Double) -> Double { calm / (1 + speed / 10) }
            let panSpeed = hypot(panYaw, panPitch), tau = lag(panSpeed)

            let leaning = Self.half((tuning.followRoll ? leanTarget - leanOff : 0) - lean)
            if dt > 0 { panLean += (leaning / dt - panLean) * (1 - exp(-dt / 0.1)) }
            lean += leaning
            if abs(lean) >= 540 { let by: Double = lean > 0 ? -360 : 360; lean += by; smoothLean.shift(by) }
            let level = smoothLean.step(lean, 0.06 + lag(abs(panLean)), dt) + easeLean

            let busy = dragging || turnBySide.moves || turnByHeight.moves || abs(glideYaw) + abs(glidePitch) > 0.5 || abs(easeYaw) + abs(easePitch) > 0.05
            quietFor = busy ? 0 : quietFor + dt

            let y = smoothYaw.step(yaw, tau, dt) + easeYaw
            let p = smoothPitch.step(Self.seen(pitch), tau, dt) + easePitch - Self.startSeen
            if gyroOn, abs(pitch) > 50, panSpeed < 15 { oddFor += dt } else if panSpeed > 40 { oddFor = 0 }
            if dt > 0 { turning += (min(max((y - lastYaw) / dt, -200), 200) - turning) * (1 - exp(-dt / 0.2)) }
            lastYaw = y

            if shake != .off { shakeKind = shake }
            shakeLevel += ((shake == .off ? 0 : tuning.shakeAmount * 2) - shakeLevel) * (1 - exp(-dt / 0.25))
            let surge = min(hypot(Double(forward), Double(side)), 1) - walking // speeding up or braking
            walking += surge * (1 - exp(-dt / 0.25))
            if walking > 0.03 { stepPhase += dt * (1.15 + 0.8 * walking) } // steps per second
            drive(dt, surge)
            let s = shakeNow()
            hitAge += dt
            let hit = hitAge < 2 ? exp(-hitAge / 0.28) : 0
            let need = Self.shakeRoom * shakeLevel + Self.hitSize * hit
            room += (need - room) * (1 - exp(-dt / (need > room ? 0.02 : 0.3)))
            if room < 0.0002 { room = 0 }

            if dolly, forward != 0 { zoomTarget -= Double(forward) * 0.37 * dt; zoomGoal = nil }
            // The wheel may go further than the phone does; that alone must not pull the zoom back.
            if dolly { zoomTarget = min(max(zoomTarget, min(zoomNow, Self.doublings(Self.minZoom) - zoomShift)), max(zoomNow, Self.doublings(Self.maxZoom) - zoomShift)) }
            // A critically damped spring: starts gently, never overshoots, and can be redirected at any moment.
            let spring = 11.0, gap = zoomNow - zoomTarget, k = zoomSpeed + spring * gap, decay = exp(-spring * dt)
            zoomNow = zoomTarget + (gap + k * dt) * decay
            zoomSpeed = (zoomSpeed - spring * k * dt) * decay
            if abs(zoomTarget - zoomNow) < 0.002, abs(zoomSpeed) < 0.01 { zoomNow = zoomTarget; zoomSpeed = 0; zoomGoal = nil }

            let x = s.x * shakeLevel + Self.hitSize * hit * sin(hitAge * 47), down = s.y * shakeLevel + Self.hitSize * hit * sin(hitAge * 61)
            let rock = s.angle * shakeLevel + 4 * hit * sin(hitAge * 39), angle = leansItself ? rock : level + rock
            least += ((leansItself ? 1 : Double(Pose.steady)) - least) * (1 - exp(-dt / 0.15))
            let pose = Pose(angle: Float(angle), x: Float(min(max(x, -room), room)), y: Float(min(max(down, -room), room)),
                            room: Float(steadyRoom(angle, dt)), least: Float(least))
            return Output(yaw: Float(y), pitch: Float(p), zoom: Float(zoomNow), aiming: gyroOn || following || quietFor < 0.3 + 4 * tau,
                          pose: pose, landings: landings, roll: Float(leansItself ? level : angle))
        }
    }

    /// A leaned picture has to come closer to fill its corners. If that went back at once, the view would pump in and out with
    /// every rocking of the hand; so it comes closer at once and goes back slowly. Told to the PC as room, which does the same.
    private func steadyRoom(_ angle: Double, _ dt: Double) -> Double {
        let all = Pose.all(shown: CGFloat(shown), filmed: CGFloat(filmed)), allW = Double(all.width), allH = Double(all.height)
        let need = Double(Pose(angle: Float(angle), x: 0, y: 0, room: Float(room), least: Float(least)).enlarge(shown: CGSize(width: shown, height: 1), all: all))
        closeness = need > closeness ? need : closeness + (need - closeness) * (1 - exp(-dt / 1.8))
        if closeness - need < 0.002 { closeness = need; return room }
        let a = angle * .pi / 180, c = abs(cos(a)), n = abs(sin(a))
        let left = min(allW - (shown * c + n) / closeness, allH - (c + shown * n) / closeness) / 2
        return min(max(left, room), max(room, 0.2))
    }

    /// The springs of a car: they answer to the road and its holes, dip when it brakes and rise when it speeds up.
    private func drive(_ dt: Double, _ surge: Double) {
        let hole = pow(max(0, noise(time * 1.15, 12)), 4) // now and then
        let bumps = 0.014 * noise(time * 1.9, 11) + 0.030 * (hole - 0.07) + 0.010 * noise(time * 4.3, 13)
        let road = walking * bumps - 0.030 * surge
        var left = dt
        while left > 0 { // in small steps, or a slow phone would make it swing up
            let h = min(left, 0.01)
            left -= h
            bodySpeed += ((road - body) * 90 - bodySpeed * 5.5) * h // 1.5 times a second, and it swings on a little
            body += bodySpeed * h
        }
    }

    /// Right, down (in heights of the picture) and lean (degrees) at normal strength. Stays within the room for shakes.
    private func shakeNow() -> (x: Double, y: Double, angle: Double) {
        let t = time
        // Somebody holding a camera: it wanders, the arms correct it, and the muscles tremble.
        func hand(_ k: Double) -> (x: Double, y: Double, angle: Double) {
            let x = 0.0150 * noise(t * 0.55, 1) + 0.0085 * noise(t * 1.7, 2) + 0.0016 * noise(t * 15, 3)
            let y = 0.0140 * noise(t * 0.50, 4) + 0.0090 * noise(t * 1.6, 5) + 0.0018 * noise(t * 16, 6)
            return (k * x, k * y, k * (0.95 * noise(t * 0.45, 7) + 0.50 * noise(t * 1.5, 8)))
        }
        switch shakeKind {
        case .off, .handheld: return hand(1 + 0.3 * walking)
        case .walk:
            // The body sinks and rises once with every step, and every foot that lands jolts it. It sways from foot to foot,
            // so that takes twice as long. It only does so on the move.
            let h = hand(0.75 - 0.25 * walking)
            let stride = walking.squareRoot() * (1 + 0.22 * noise(stepPhase * 0.5, 9)) // no two steps are the same
            let since = stepPhase - stepPhase.rounded(.down), jolt = exp(-since * 7) * sin(2 * .pi * 2.5 * since)
            let bob = 0.0190 * cos(2 * .pi * stepPhase) + 0.0040 * cos(4 * .pi * stepPhase + 0.6) + 0.0085 * jolt
            let sway = 1.35 * sin(.pi * stepPhase + 0.5) + 0.35 * jolt
            return (h.x + stride * 0.0135 * sin(.pi * stepPhase), h.y + stride * bob, h.angle + stride * sway)
        case .car:
            // The engine hums, the road shakes the more the faster it goes, and in a bend the car leans outwards.
            let hum = 0.0007 + 0.0019 * walking
            let bend = min(max(turning / 45, -1.5), 1.5) * (0.35 + 0.65 * walking)
            let x = 0.0075 * walking * noise(t * 1.2, 14) + hum * noise(t * 19, 15) - 0.006 * bend
            let y = body + 0.0012 * noise(t * 0.5, 16) + hum * noise(t * 22, 17)
            let rough = walking * (1.1 * noise(t * 1.5, 18) + 0.35 * noise(t * 3.4, 19))
            return (x, y, -3.2 * bend + rough + 12 * hum * noise(t * 17, 20))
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

    /// How fast a joystick turns the camera: starts and ends softly.
    private struct Push {
        private var goal = 0.0, speed = 0.0
        var moves: Bool { speed != 0 || goal != 0 }
        mutating func step(_ wanted: Double, _ dt: Double) -> Double {
            let k = 1 - exp(-dt / 0.055)
            goal += (wanted - goal) * k
            speed += (goal - speed) * k
            if wanted == 0, abs(speed) + abs(goal) < 0.05 { goal = 0; speed = 0 }
            return speed
        }
    }
}
