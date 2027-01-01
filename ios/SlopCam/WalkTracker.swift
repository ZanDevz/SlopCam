import ARKit

/// Adds up how far the phone went up and down, in metres, so that the camera crouches and stands on tiptoe with whoever holds
/// it. Steps to the side and ahead do not count: for those there is the joystick. A running total, so that a lost packet costs
/// nothing. The same as Rise in WalkTracker.kt.
struct Rise {
    /// How far the camera goes for a metre of the phone.
    var scale = 1.0
    /// Where the phone is, and where the camera is told to be: the same, unless it is to go slowly.
    private(set) var up = 0.0, told = 0.0
    private var behind = false
    private var last: SIMD3<Double>?
    private var lastTime = 0.0

    /// Where the phone was is not known any more; what happens until the next ``at`` does not count.
    mutating func lost() { last = nil }

    /// - Parameter p: where the phone is, in metres, y pointing up
    mutating func at(_ p: SIMD3<Double>, time: Double) {
        let before = last, dt = time - lastTime
        last = p; lastTime = time
        guard let before, dt > 0 else { return }
        let d = p - before
        // Nobody moves like that: the tracker recognised the room and corrected itself.
        guard (d * d).sum().squareRoot() <= max(0.2, 5 * min(dt, 0.3)) else { return }
        up += d.y * scale
    }

    /// Time passes. With `slow`, a share of the usual speed, the camera glides to the phone's height gently and gets just as
    /// far, only later. Without, it is where the phone is.
    mutating func step(_ dt: Double, slow: Double?) -> Double {
        let gap = up - told
        if let slow {
            let most = slow * scale * dt // somebody crouches at a metre a second
            told += min(max(gap * (1 - exp(-dt / 0.3)), -most), most); behind = true
        } else if behind, abs(gap) > 0.01 { told += gap * (1 - exp(-dt / 0.15)) } // Slow went off half way: no jump
        else { told = up; behind = false }
        return told
    }
}

/// Finds out where the phone is in the room, with Apple's ARKit: the back camera looks at the room, the motion sensors do the
/// rest, and a phone with LiDAR measures the distances as well, which also works on plain walls and in poor light. The
/// camera's pictures stay inside ARKit; they are neither shown nor stored nor sent.
final class WalkTracker: NSObject, ARSessionDelegate, @unchecked Sendable {
    enum State { case starting, walking, lost, failed }

    static var isSupported: Bool { ARWorldTrackingConfiguration.isSupported }
    /// Only phones with LiDAR measure the room themselves.
    static var hasLidar: Bool { ARWorldTrackingConfiguration.supportsSceneReconstruction(.mesh) }

    private let session = ARSession(), queue = DispatchQueue(label: "cam-walk", qos: .userInteractive)
    private let lock = NSLock()
    private var rise = Rise(), seeing = false // behind the lock
    private var told = State.starting, seenAt = 0.0 // only on the queue
    private let onState: @Sendable (State) -> Void

    init(scale: Double, onState: @escaping @Sendable (State) -> Void) {
        self.onState = onState
        super.init()
        rise.scale = scale
        session.delegate = self
        session.delegateQueue = queue
    }

    /// Whether it knows where the phone is at this moment.
    var sees: Bool { lock.withLock { seeing } }
    /// See ``Rise/step(_:slow:)``.
    func height(_ dt: Double, slow: Double?) -> Float { lock.withLock { Float(rise.step(dt, slow: slow)) } }
    func set(scale: Double) { lock.withLock { rise.scale = scale } }

    func start() {
        let how = ARWorldTrackingConfiguration()
        how.worldAlignment = .gravity
        how.isAutoFocusEnabled = true // close to a wheel or a wall it would otherwise only see a blur
        how.environmentTexturing = .none
        if Self.hasLidar { how.sceneReconstruction = .mesh }
        session.run(how, options: [.resetTracking, .removeExistingAnchors])
    }

    /// The camera is free again a moment later.
    func stop() {
        session.delegate = nil
        session.pause()
        lock.withLock { seeing = false }
    }

    func session(_ session: ARSession, didUpdate frame: ARFrame) {
        if seenAt == 0 { seenAt = frame.timestamp }
        // Moved too quickly it still knows roughly where it is; in the dark or before it got its bearings it does not.
        let sees = switch frame.camera.trackingState {
        case .normal: true
        case .limited(.excessiveMotion): true
        default: false
        }
        guard sees else {
            lock.withLock { rise.lost(); seeing = false }
            // It takes a moment at first, and loses its way for a blink now and then. Only say so when it lasts.
            if told != .lost, frame.timestamp - seenAt > (told == .starting ? 9 : 1.2) { told = .lost; onState(.lost) }
            return
        }
        seenAt = frame.timestamp
        let place = frame.camera.transform.columns.3
        lock.withLock { rise.at([Double(place.x), Double(place.y), Double(place.z)], time: frame.timestamp); seeing = true }
        if told != .walking { told = .walking; onState(.walking) }
    }

    func session(_ session: ARSession, didFailWithError error: Error) {
        lock.withLock { rise.lost(); seeing = false }
        onState(.failed)
    }

    func sessionWasInterrupted(_ session: ARSession) { lock.withLock { rise.lost(); seeing = false } }
}
