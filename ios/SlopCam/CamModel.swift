import CoreMotion
import SwiftUI

enum VideoShape: String, Codable, CaseIterable { case vertical, horizontal, square, auto }
enum Quality: String, Codable, CaseIterable {
    case auto, saver, balanced, sharp
    /// Every iPhone that runs iOS 16 decodes 1080p at 60 fps; only a hot or saving one is better off with less.
    var stream: (short: Int, fps: Int, mbps: Int) {
        switch self {
        case .saver: (540, 30, 8)
        case .balanced: (720, 60, 16)
        case .sharp: (1080, 60, 30)
        case .auto: ProcessInfo.processInfo.isLowPowerModeEnabled ? Self.saver.stream : ProcessInfo.processInfo.physicalMemory < 3_500_000_000 ? Self.balanced.stream : Self.sharp.stream
        }
    }
}
enum ClipQuality: Int, Codable, CaseIterable { case small, high, best; var short: Int { [720, 1080, 1440][rawValue] } }

/// What the user tuned. Saved between runs.
struct Settings: Codable, Equatable {
    var gyro = 1.3, drag = 1.0, stabilizer = 0.1, shakeAmount = 0.5, speed = 1.0
    var holdRight = true, invertDrag = false, grid = false, followRoll = true
    var shape = VideoShape.vertical, quality = Quality.auto, clip = ClipQuality.high
}

enum PcState { case waitingForGame, starting, failed, noFfmpeg, unsupported, notFocused, inputOff, freecamOff, freecamChecking, freecamMissing, ready }
enum Note { case saved, saveFailed, recordFailed, noGyro, noTilt, freecamFirst, heldOddly, calibrated, calibrationFailed, trackLost }
/// Keeping something in the middle of the picture. Picking waits for the finger, found for the PC.
enum Tracking: Int { case off, picking, found, following, searching }
/// Where something is on the screen: middle and size, counted from the middle of the picture in heights of it.
struct Mark: Equatable { var x: CGFloat, y: CGFloat, w: CGFloat, h: CGFloat, searching = false }

/// The controls as the network thread reads them, 120 times a second.
final class ControlInput: @unchecked Sendable {
    /// Nothing moves the game before its freecam is on.
    var armed: Bool { get { lock.withLock { on } } set { lock.withLock { on = newValue } } }
    private var on = false
    private let lock = NSLock()
    struct Hands { var epoch: UInt8 = 0, holdRight = true, slow = false, moveX: Float = 0, moveY: Float = 0, moveZ: Float = 0 }
    private var state = Hands()
    func update(_ change: (inout Hands) -> Void) { lock.withLock { change(&state) } }
    var now: Hands { lock.withLock { state } }
}

@MainActor
final class CamModel: ObservableObject {
    @Published private(set) var pairing: Pairing?
    @Published private(set) var link = Link.connecting
    @Published private(set) var pc = PcState.starting
    @Published private(set) var ping = 0
    @Published private(set) var fps = 0
    /// Width by height of the picture as it should be seen, and of all that arrives. The rest fills the corners when it leans.
    @Published private(set) var aspect: CGFloat = 9.0 / 16
    @Published private(set) var filmed: CGFloat = 9.0 / 16
    /// Walks slowly, for calm shots. Turning is as quick as ever.
    @Published var slow = false { didSet { let on = slow; input.update { $0.slow = on } } }
    @Published private(set) var tracking = Tracking.off
    @Published private(set) var mark: Mark?
    @Published private(set) var gyroOn = false
    @Published private(set) var zoom: Float = 1
    @Published private(set) var recordingSince: Date?
    @Published private(set) var thumbnail: UIImage?
    @Published private(set) var note: Note?
    @Published private(set) var calibrating = false
    @Published private(set) var calibrated = false
    /// How much of a finished recording has arrived from the PC.
    @Published private(set) var transfer: Double?
    /// A code that came from outside the app. Nothing happens until the user agrees.
    @Published var offered: Pairing?
    @Published var photoMode = false
    /// True right after a code was scanned or the app was opened: the logo plays before the camera appears.
    @Published var intro: Bool
    @Published var shake = Shake.off { didSet { motion.set(shake: shake) } }
    @Published var dolly = false { didSet { motion.set(dolly: dolly) } }
    @Published var settings: Settings { didSet { settingsChanged(from: oldValue) } }

    let motion = MotionEngine()
    private(set) lazy var player = VideoPlayer { [weak self] in Task { @MainActor in self?.client?.needKey() } }
    let input = ControlInput(), pose = PoseBox()
    private var freshFreecam = true // it was off, so it starts anew
    private var oddTold = false
    private var pickedAt = Date.distantPast
    private let sensors = CMMotionManager()
    private let sensorQueue = OperationQueue()
    private var client: CamClient?
    private var streamSettings = Data()
    private var clock: Timer?
    private var ticks = 0
    private var newLink = false
    private lazy var clips = ClipCollector(events: .init(
        fetch: { [weak self] id, have in Task { @MainActor in self?.client?.fetch(id, have: have) } },
        got: { [weak self] id in Task { @MainActor in self?.client?.got(id) } },
        progress: { [weak self] part in Task { @MainActor in self?.transfer = part } },
        saved: { [weak self] ok, small in Task { @MainActor in self?.saved(ok, small) } }))

    var hasTilt: Bool { sensors.isDeviceMotionAvailable }
    var armed: Bool { link == .connected && pc == .ready }
    var hasGyro: Bool { sensors.isDeviceMotionAvailable && sensors.isGyroAvailable }

    init() {
        let store = UserDefaults.standard
        let known = store.string(forKey: "pairing").flatMap(Pairing.init(link:))
        settings = store.data(forKey: "settings").flatMap { try? JSONDecoder().decode(Settings.self, from: $0) } ?? Settings()
        pairing = known
        intro = known != nil
        sensorQueue.maxConcurrentOperationCount = 1
        applySettings()
        if hasGyro { setGyro(true) }
    }

    // MARK: Pairing and connection

    func pair(_ p: Pairing) {
        if client != nil, p == pairing { return } // the scanner reports the same code many times
        UserDefaults.standard.set(p.link, forKey: "pairing")
        disconnect()
        pairing = p
        intro = true
        connect()
    }

    /// Another app opened a pairing link, perhaps a web page. Ask first.
    func offer(_ p: Pairing) { if p != pairing { offered = p } }

    func forget() {
        UserDefaults.standard.removeObject(forKey: "pairing")
        disconnect()
        pairing = nil
    }

    /// Called when the app comes to the front.
    func connect() {
        guard let pairing, client == nil else { return }
        link = .connecting
        input.update { $0.epoch &+= 1 }
        listenToMotion()
        player.reset()
        let motion = self.motion, input = self.input, player = self.player, clips = self.clips, pose = self.pose, shape = ShapeWatch()
        let events = CamClient.Events(
            link: { [weak self] l in Task { @MainActor in self?.linked(l) } },
            frame: { [weak self] f in
                player.play(f)
                if let a = shape.changed(f) { motion.set(filmed: a); Task { @MainActor in self?.filmed = a } }
            },
            status: { [weak self] d in Task { @MainActor in self?.status(d) } },
            ping: { [weak self] ms in Task { @MainActor in self?.ping = ms } },
            clip: { [weak self] d in
                guard let n = try? JSONDecoder().decode(ClipNews.self, from: d) else { return }
                if n.stage == "ready" { clips.offered(n) }
                Task { @MainActor in self?.heard(n) }
            },
            chunk: { id, offset, data in clips.chunk(id: id, offset: offset, data) },
            track: { [weak self] box in Task { @MainActor in self?.saw(box) } })
        let box = SettingsBox(streamSettings)
        settingsBox = box
        client = CamClient(pairing: pairing, events: events, settings: { box.value }, control: { dt in
            let hands = input.now
            let pace: Float = hands.slow ? 0.35 : 1
            let o = motion.step(min(dt, 0.1), forward: hands.moveY * pace, side: hands.moveX * pace)
            guard input.armed else { pose.level(); return ControlState(epoch: hands.epoch) }
            pose.set(o)
            var flags: ControlFlags = hands.holdRight ? [.holdRight] : []
            if o.aiming { flags.insert(.aim) }
            return ControlState(epoch: hands.epoch &+ o.landings, flags: flags, yaw: o.yaw, pitch: o.pitch, moveX: hands.moveX * pace, moveY: hands.moveY * pace,
                                moveZ: hands.moveZ * pace, zoom: o.zoom, pose: o.pose)
        })
        client?.start()
        clock = Timer.scheduledTimer(withTimeInterval: 1.0 / 60, repeats: true) { [weak self] _ in MainActor.assumeIsolated { self?.tick() } }
    }

    /// Called when the app leaves the front, so it never controls the PC or uses the battery unseen.
    func disconnect() {
        client?.close()
        client = nil
        clock?.invalidate()
        recordingSince = nil // the PC keeps recording for a while, in case the user comes right back
        input.armed = false
        motion.hold(roll: 0); motion.set(steer: 0)
        tracking = .off; mark = nil
        player.reset()
        sensors.stopDeviceMotionUpdates()
        input.update { $0.moveX = 0; $0.moveY = 0; $0.moveZ = 0 }
    }

    /// Notices when the picture gets another shape. Only used on the network queue.
    private final class ShapeWatch: @unchecked Sendable {
        private var last: CGFloat = 0
        func changed(_ f: VideoFrame) -> CGFloat? {
            let a = CGFloat(f.width) / CGFloat(max(f.height, 1))
            guard a > 0, abs(a - last) > 0.01 else { return nil }
            last = a
            return a
        }
    }

    private func tick() {
        let z = motion.zoomFactor
        if z != zoom { zoom = z }
        if armed, !oddTold, motion.heldOddly { oddTold = true; show(.heldOddly, seconds: 6) }
        ticks += 1
        if ticks % 60 == 0 { fps = player.takeShownCount() }
    }

    private func linked(_ l: Link) {
        guard client != nil else { return }
        link = l
        newLink = l == .connected
        if l != .connected { calibrating = false; input.armed = false } else if !hasGyro { show(.noGyro, seconds: 5) }
    }

    private struct Status: Decodable { var video: String, gameFound: Bool, focused: Bool, inputEnabled: Bool, calibration: String, calibrated: Bool, freecam: String, recording: String, zoomShift: Double?, shown: Double?, track: String?, trackYaw: Double?, trackPitch: Double? }

    private func status(_ json: Data) {
        guard let s = try? JSONDecoder().decode(Status.self, from: json) else { return }
        pc = if s.video == "waiting" || !s.gameFound { .waitingForGame }
            else if s.video == "failed" { .failed }
            else if s.video == "noffmpeg" { .noFfmpeg }
            else if s.video == "unsupported" { .unsupported }
            else if s.video == "starting" { .starting }
            else if !s.inputEnabled { .inputOff }
            else if !s.focused { .notFocused }
            else if s.freecam == "checking" { .freecamChecking }
            else if s.freecam == "missing" { .freecamMissing }
            else if s.freecam != "on" { .freecamOff }
            else { .ready }
        if newLink { newLink = false; if s.recording == "off" { recordingSince = nil } }
        let on = pc == .ready
        let follows = s.track == "following" || s.track == "searching"
        if follows { motion.follow() } else if motion.isFollowing {
            let yaw = Float(s.trackYaw ?? 0), pitch = Float(s.trackPitch ?? 0)
            motion.land(yaw: yaw, pitch: pitch)
            pose.landed(yaw: yaw, pitch: pitch)
            if s.track == "lost" { show(.trackLost, seconds: 4) }
            tracking = .off
        } else if tracking == .found, Date().timeIntervalSince(pickedAt) > 2.5 { tracking = .off; show(.trackLost, seconds: 4) } // the PC could not
        if follows { tracking = s.track == "searching" ? .searching : .following }
        if !on, !follows { tracking = .off }
        if tracking.rawValue < Tracking.found.rawValue { mark = nil }
        if s.freecam != "on" { freshFreecam = true }
        if on, !input.armed {
            if freshFreecam { motion.reset(); oddTold = false } else { motion.resume(yaw: pose.last.yaw, pitch: pose.last.pitch) }
            freshFreecam = false
            input.update { $0.epoch &+= 1 }
        }
        if let shown = s.shown, (0.2...5).contains(shown), abs(CGFloat(shown) - aspect) > 0.002 { aspect = CGFloat(shown); motion.set(shown: aspect) }
        motion.zoomedOnPc(s.zoomShift ?? 0)
        input.armed = on
        if !on { motion.hold(roll: 0); motion.set(steer: 0); input.update { $0.moveX = 0; $0.moveY = 0; $0.moveZ = 0 } }
        calibrated = s.calibrated
        let running = s.calibration == "running"
        if calibrating, !running { show(s.calibration == "done" ? .calibrated : .calibrationFailed, seconds: 4) }
        calibrating = running
    }

    private func heard(_ n: ClipNews) {
        if n.photo { if n.stage == "failed" { show(.saveFailed) }; return }
        switch n.stage {
        case "recording": recordingSince = Date(timeIntervalSinceNow: -n.seconds)
        case "saving", "ready": recordingSince = nil
        case "failed": recordingSince = nil; show(.recordFailed, seconds: 5)
        default: break
        }
    }

    // MARK: Camera

    private func blocked() -> Bool {
        if !armed { show(.freecamFirst) }
        return !armed
    }

    func toggleGyro() { if hasGyro { setGyro(!gyroOn) } else { show(.noGyro, seconds: 4) } }
    private func setGyro(_ on: Bool) { gyroOn = on; motion.set(gyroOn: on); if on { motion.straightAhead() } }
    func toggleTilt() { if hasTilt { settings.followRoll.toggle() } else { show(.noTilt, seconds: 4) } }
    func straighten() { if !blocked() { motion.level() } }
    func enterFreecam() { client?.freecam(.enter) }
    func trustFreecam() { client?.freecam(.trust) }
    func toggleFreecam() { client?.freecam(armed ? .leave : .enter) }
    func center() { if !blocked() { motion.center() } }
    func hit() { if !blocked() { motion.hit() } }
    func setZoom(to factor: Float) { if !blocked() { motion.zoom(to: factor) } }
    func pinch(by factor: Float) { if !blocked() { motion.zoom(by: factor) } }
    func nextShape() { let all = VideoShape.allCases; settings.shape = all[(all.firstIndex(of: settings.shape)! + 1) % all.count] }
    func calibrate() { client?.calibrate() }
    func move(_ x: Float, _ y: Float) {
        if x != 0 || y != 0, blocked() { return }
        let speed = Float(settings.speed)
        input.update { $0.moveX = x * speed; $0.moveY = y * speed }
    }
    func lift(_ z: Float) {
        if z != 0, blocked() { return }
        let speed = Float(settings.speed)
        input.update { $0.moveZ = z * speed }
    }
    /// The steering control, from -1 (left) to 1 (right).
    func steer(_ x: Float) { motion.set(steer: x == 0 || blocked() ? 0 : x) }

    func toggleTracking() {
        if tracking != .off { // the PC says when it has let go
            client?.trackStop()
            if tracking.rawValue < Tracking.following.rawValue { tracking = .off }
            return
        }
        if blocked() { return }
        tracking = .picking
        client?.trackReady()
    }

    /// The finger tapped something, or drew a box around it. Counted like the mark.
    func pick(_ at: CGPoint, _ size: CGSize) {
        guard tracking == .picking, !blocked() else { return }
        let p = pose.now.inPicture(at, shown: aspect, filmed: filmed), all = Pose.all(shown: aspect, filmed: filmed)
        tracking = .found; pickedAt = Date()
        func part(_ v: CGFloat) -> Float { Float(min(max(v, 0), 1)) }
        client?.track(Box(x: part(p.x), y: part(p.y), w: part(size.width / all.width), h: part(size.height / all.height)))
    }

    private func saw(_ b: Box) {
        guard tracking.rawValue >= Tracking.found.rawValue else { return }
        let p = pose.now.onScreen(CGPoint(x: CGFloat(b.x), y: CGFloat(b.y)), shown: aspect, filmed: filmed), all = Pose.all(shown: aspect, filmed: filmed)
        mark = Mark(x: p.x, y: p.y, w: CGFloat(b.w) * all.width, h: CGFloat(b.h) * all.height, searching: b.searching)
    }

    /// A tilt button: 1 clockwise, -1 the other way, 0 let go.
    func tilt(_ direction: Double) { motion.hold(roll: direction == 0 || blocked() ? 0 : direction) }

    /// Finger movement in fractions of the screen's height, or its speed per second once released.
    func look(_ d: CGSize, released: Bool) {
        guard armed else { if !released { _ = blocked() }; return }
        // Like pushing the picture around: it follows the finger, so the camera turns the other way.
        let degrees = 62 * settings.drag / Double(max(zoom, 1)) * (settings.invertDrag ? 1 : -1)
        if released { motion.release(yawSpeed: d.width * degrees, pitchSpeed: -d.height * degrees) }
        else { motion.drag(yaw: d.width * degrees, pitch: -d.height * degrees) }
    }

    func shutter() {
        if recordingSince != nil { client?.record(false); recordingSince = nil; return }
        if blocked() { return }
        if photoMode { client?.photo() } else { recordingSince = Date(); client?.record(true) } // the PC corrects the time once it runs
    }

    private func saved(_ ok: Bool, _ small: UIImage?) {
        if ok, let small { thumbnail = small }
        show(ok ? .saved : .saveFailed, seconds: ok ? 2.2 : 5)
    }

    private func show(_ n: Note, seconds: Double = 2.2) {
        note = n
        Task {
            try? await Task.sleep(nanoseconds: UInt64(seconds * 1e9))
            if note == n { note = nil }
        }
    }

    // MARK: Settings and sensors

    /// Hands the newest settings to the network thread.
    private final class SettingsBox: @unchecked Sendable {
        private let lock = NSLock()
        private var data: Data
        init(_ d: Data) { data = d }
        var value: Data { get { lock.withLock { data } } set { lock.withLock { data = newValue } } }
    }
    private var settingsBox: SettingsBox?

    private func applySettings() {
        motion.set(.init(gyroGain: settings.gyro, stabilizer: settings.stabilizer, shakeAmount: settings.shakeAmount, followRoll: settings.followRoll && hasTilt))
        let right = settings.holdRight
        input.update { $0.holdRight = right }
        let live = settings.quality.stream
        streamSettings = Data(#"{"shape":"\#(settings.shape.rawValue)","short":\#(live.short),"fps":\#(live.fps),"mbps":\#(live.mbps),"clipShort":\#(settings.clip.short),"clipFps":60,"clipQuality":\#(settings.clip.rawValue)}"#.utf8)
        settingsBox?.value = streamSettings
    }

    private func settingsChanged(from old: Settings) {
        guard old != settings else { return }
        applySettings()
        if let d = try? JSONEncoder().encode(settings) { UserDefaults.standard.set(d, forKey: "settings") }
        if old.shape != settings.shape || old.quality != settings.quality || old.clip != settings.clip { client?.sendSettings() }
    }

    private func listenToMotion() {
        guard hasTilt else { return }
        sensors.deviceMotionUpdateInterval = 1.0 / 100
        let motion = self.motion
        sensors.startDeviceMotionUpdates(to: sensorQueue) { m, _ in
            guard let m else { return }
            // Core Motion already removed the gyro's drift. Its gravity points down.
            motion.onGravity((-m.gravity.x, -m.gravity.y, -m.gravity.z))
            motion.onGyro((m.rotationRate.x, m.rotationRate.y, m.rotationRate.z), up: (-m.gravity.x, -m.gravity.y, -m.gravity.z), at: m.timestamp)
        }
    }
}
