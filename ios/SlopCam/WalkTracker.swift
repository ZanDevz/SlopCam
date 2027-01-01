import ARKit

/// Adds up how far somebody walked with the phone, in metres: to its right, up, and ahead along the ground, each as the phone
/// was held at that moment. So it does not matter which way the room and the game's world lie to each other. Running totals,
/// so that a lost packet costs nothing. The same as Steps in WalkTracker.kt.
struct Steps {
    /// How far the camera goes for a metre of the phone.
    var scale = 1.0
    private(set) var side = 0.0, up = 0.0, ahead = 0.0
    private var last: SIMD3<Double>?
    private var lastTime = 0.0

    /// Where the phone was is not known any more; what happens until the next ``at`` does not count.
    mutating func lost() { last = nil }

    /// - Parameters:
    ///   - p: where the phone is, in metres, y pointing up
    ///   - view: the way its back camera looks
    ///   - top: the way the upper edge of the upright screen points; both of length 1
    mutating func at(_ p: SIMD3<Double>, view: SIMD3<Double>, top: SIMD3<Double>, time: Double) {
        let before = last, dt = time - lastTime
        last = p; lastTime = time
        guard let before, dt > 0 else { return }
        let d = p - before
        // Nobody moves like that: the tracker recognised the room and corrected itself.
        guard (d * d).sum().squareRoot() <= max(0.2, 5 * min(dt, 0.3)) else { return }
        // Looking straight down, ahead is where the top edge points; in between both agree.
        var hx = view.x - view.y * top.x, hz = view.z - view.y * top.z
        let n = hypot(hx, hz)
        guard n > 1e-3 else { return }
        hx /= n; hz /= n
        side += (-hz * d.x + hx * d.z) * scale; ahead += (hx * d.x + hz * d.z) * scale; up += d.y * scale
    }
}

/// Finds out where the phone is in the room, with Apple's ARKit: the back camera looks at the room, the motion sensors do the
/// rest, and a phone with LiDAR measures the distances as well, which also works on plain walls and in poor light. The
/// camera's pictures stay inside ARKit; they are neither shown nor stored nor sent.
final class WalkTracker: NSObject, ARSessionDelegate, @unchecked Sendable {
    enum State { case starting, walking, lost, failed }
    struct Now { var side: Float = 0, up: Float = 0, ahead: Float = 0, sees = false }

    static var isSupported: Bool { ARWorldTrackingConfiguration.isSupported }
    /// Only phones with LiDAR measure the room themselves.
    static var hasLidar: Bool { ARWorldTrackingConfiguration.supportsSceneReconstruction(.mesh) }
    static var hasLidar: Bool { ARWorldTrackingConfiguration.supportsSceneReconstruction(.mesh) }

    private let session = ARSession(), queue = DispatchQueue(label: "cam-walk", qos: .userInteractive)
    private let lock = NSLock()
    private var steps = Steps(), current = Now() // behind the lock
    private var told = State.starting, seenAt = 0.0 // only on the queue
    private let onState: @Sendable (State) -> Void

    init(scale: Double, onState: @escaping @Sendable (State) -> Void) {
        self.onState = onState
        super.init()
        steps.scale = scale
        session.delegate = self
        session.delegateQueue = queue
    }

    var now: Now { lock.withLock { current } }
    func set(scale: Double) { lock.withLock { steps.scale = scale } }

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
        lock.withLock { current.sees = false }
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
            lock.withLock { steps.lost(); current.sees = false }
            // It takes a moment at first, and loses its way for a blink now and then. Only say so when it lasts.
            if told != .lost, frame.timestamp - seenAt > (told == .starting ? 9 : 1.2) { told = .lost; onState(.lost) }
            return
        }
        seenAt = frame.timestamp
        let pose = frame.camera.viewMatrix(for: .portrait).inverse // as the upright screen is held, whatever the sensor's own way up
        func axis(_ c: SIMD4<Float>) -> SIMD3<Double> { SIMD3(Double(c.x), Double(c.y), Double(c.z)) }
        lock.withLock {
            steps.at(axis(pose.columns.3), view: -axis(pose.columns.2), top: axis(pose.columns.1), time: frame.timestamp)
            current = Now(side: Float(steps.side), up: Float(steps.up), ahead: Float(steps.ahead), sees: true)
        }
        if told != .walking { told = .walking; onState(.walking) }
    }

    func session(_ session: ARSession, didFailWithError error: Error) {
        lock.withLock { steps.lost(); current.sees = false }
        onState(.failed)
    }

    func sessionWasInterrupted(_ session: ARSession) { lock.withLock { steps.lost(); current.sees = false } }
}
