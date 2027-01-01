import CoreMotion
import SwiftUI

enum VideoShape: String, Codable, CaseIterable { case vertical, horizontal, square, auto }
enum Quality: String, Codable, CaseIterable {
    case auto, saver, balanced, sharp, ultra
    /// Every iPhone that runs iOS 16 decodes 1080p at 60 fps; only a hot or saving one is better off with less.
    var stream: (short: Int, fps: Int, mbps: Int) {
        switch self {
        case .saver: (540, 30, 8)
        case .balanced: (720, 60, 16)
        case .sharp: (1080, 60, 30)
        case .ultra: (1440, 60, 50) // as sharp as the PC draws it; never chosen by itself
        case .auto: ProcessInfo.processInfo.isLowPowerModeEnabled ? Self.saver.stream : ProcessInfo.processInfo.physicalMemory < 3_500_000_000 ? Self.balanced.stream : Self.sharp.stream
        }
    }
}
enum ClipQuality: Int, Codable, CaseIterable { case small, high, best, ultra; var short: Int { [720, 1080, 1440, 2160][rawValue] } }

/// What the user tuned. Saved between runs.
struct Settings: Codable, Equatable {
    var gyro = 1.3, drag = 1.0, steady = true, stabilizer = 0.6, shakeAmount = 0.5
    /// How fast it flies, as shares of the game's own speed: usually, and with Slow on.
    var speed = 1.0, slowSpeed = 0.25
    var holdRight = true, invertDrag = false, grid = false, tilt = true
    /// The camera goes where the phone goes in the room, and how far for each metre.
    var walk = true, walkScale = 1.0
    var shape = VideoShape.vertical, quality = Quality.auto, clip = ClipQuality.high
}

enum PcState { case waitingForGame, starting, failed, noFfmpeg, unsupported, notFocused, inputOff, freecamOff, freecamChecking, freecamMissing, ready }
/// What the PC is doing to find the freecam: how far it got, from 0 to 1, and the keys it tries at the moment.
struct Scan: Equatable { var step = "", keys = "", part = 0.0 }
/// What this game's freecam can do. The keys switch it on.
struct Traits: Equatable { var keys = "", tilts = false, slows = false, faster = false }
enum Note { case saved, saveFailed, freecamOn, noGyro, noTilt, freecamFirst, heldOddly, calibrated, calibrationFailed, trackLost, walkOn, walkLost, walkFailed, noWalk }
/// Whether the phone knows where it is in the room.
enum Walk: Int { case unsupported, off, starting, on, lost }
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
    struct Hands { var epoch: UInt8 = 0, holdRight = true, slow = false, pace: Float = 1, moveX: Float = 0, moveY: Float = 0, moveZ: Float = 0 }
    private var state = Hands()
    func update(_ change: (inout Hands) -> Void) { lock.withLock { change(&state) } }
    var now: Hands { lock.withLock { state } }
    var walker: WalkTracker? { get { lock.withLock { tracker } } set { lock.withLock { tracker = newValue } } }
    private var tracker: WalkTracker?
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
    /// Flies slowly, like Shift in the freecam. Turning is as quick as ever.
    @Published var slow = false { didSet { applySettings() } }
    @Published private(set) var scan = Scan()
    @Published private(set) var traits = Traits() { didSet { if traits != oldValue { motion.set(leansItself: traits.tilts); setPace() } } }
    /// The colours of the next photo.
    @Published var look: PhotoLook { didSet { UserDefaults.standard.set(Int(look.rawValue), forKey: "look"); showLook() } }
    @Published private(set) var tracking = Tracking.off
    @Published private(set) var mark: Mark?
    @Published private(set) var gyroOn = false
    @Published private(set) var walk = CamModel.walkOffered && WalkTracker.isSupported ? Walk.off : .unsupported
    /// The app works in one of two ways: the phone walks through the game, or the joysticks fly.
    @Published private(set) var walkMode = false
    /// True when the app was just opened: it first shows what this phone can do. Later on that goes away by itself.
    @Published private(set) var checking = true
    let checkedBefore = UserDefaults.standard.bool(forKey: "checked")
    func checked() { checking = false; UserDefaults.standard.set(true, forKey: "checked") }
    private var walkFailed = false, walkTold = false // do not try again and again; say what it does once
    @Published private(set) var zoom: Float = 1
    @Published private(set) var thumbnail: UIImage?
    @Published private(set) var note: Note?
    @Published private(set) var calibrating = false
    @Published private(set) var calibrated = false
    /// How much of a photo has arrived from the PC.
    @Published private(set) var transfer: Double?
    /// A code that came from outside the app. Nothing happens until the user agrees.
    @Published var offered: Pairing?
    @Published var photoMode = false { didSet { showLook() } }
    /// True right after a code was scanned or the app was opened: the logo plays before the camera appears.
    @Published var intro: Bool
    @Published var shake = Shake.off { didSet { motion.set(shake: shake) } }
    @Published var dolly = false { didSet { motion.set(dolly: dolly) } }
    @Published var settings: Settings { didSet { settingsChanged(from: oldValue) } }

    static let fastest = 4.0
    /// Following an object is put away until it holds on to it in every game; see docs/ARSIP-TRACK.md.
    static let trackingOffered = false
    /// AR Walk is put away, too; see docs/ARSIP-AR-WALK.md.
    static let walkOffered = false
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
        look = PhotoLook(rawValue: UInt8(clamping: store.integer(forKey: "look"))) ?? .original
        pairing = known
        intro = known != nil
        sensorQueue.maxConcurrentOperationCount = 1
        applySettings()
        if hasGyro, store.object(forKey: "gyro-on") as? Bool ?? true { setGyro(true) }
    }

    // MARK: Pairing and connection

    func pair(_ p: Pairing) {
        if client != nil, p == pairing { return } // the scanner reports the same code many times
        UserDefaults.standard.set(p.link, forKey: "pairing")
        UserDefaults.standard.removeObject(forKey: "identity")
        disconnect()
        pairing = p
        intro = true
        connect()
    }

    /// Another app opened a pairing link, perhaps a web page. Ask first.
    func offer(_ p: Pairing) { if p != pairing { offered = p } }

    func forget() {
        UserDefaults.standard.removeObject(forKey: "pairing")
        UserDefaults.standard.removeObject(forKey: "identity")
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
        walkFailed = false
        let motion = self.motion, input = self.input, player = self.player, clips = self.clips, pose = self.pose, shape = ShapeWatch()
        let events = CamClient.Events(
            link: { [weak self] l in Task { @MainActor in self?.linked(l) } },
            paired: { UserDefaults.standard.set($0.text, forKey: "identity") }, // the code is used up now, so this must not get lost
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
        let known = UserDefaults.standard.string(forKey: "identity").flatMap(Identity.init(text:))
        client = CamClient(pairing: pairing, identity: known, about: about(), events: events, settings: { box.value }, control: { dt in
            let hands = input.now
            let o = motion.step(min(dt, 0.1), forward: hands.moveY * hands.pace, side: hands.moveX * hands.pace)
            guard input.armed else { pose.level(); return ControlState(epoch: hands.epoch) }
            pose.set(o)
            var flags: ControlFlags = hands.holdRight ? [.holdRight] : []
            if o.aiming { flags.insert(.aim) }
            let walker = input.walker
            if walker?.sees == true { flags.insert(.walk) }
            let height = walker?.height(dt, slow: hands.slow ? Double(hands.pace) : nil) ?? 0
            var held = o.pose
            held.angle = o.roll
            return ControlState(epoch: hands.epoch &+ o.landings, flags: flags, yaw: o.yaw, pitch: o.pitch, moveX: hands.moveX, moveY: hands.moveY,
                                moveZ: hands.moveZ, zoom: o.zoom, pose: held, speed: hands.pace,
                                walkRight: 0, walkUp: height, walkAhead: 0)
        })
        client?.start()
        clock = Timer.scheduledTimer(withTimeInterval: 1.0 / 60, repeats: true) { [weak self] _ in MainActor.assumeIsolated { self?.tick() } }
    }

    /// Called when the app leaves the front, so it never controls the PC or uses the battery unseen.
    func disconnect() {
        client?.close()
        client = nil
        clock?.invalidate()
        input.armed = false
        stopWalking()
        motion.turn(x: 0, y: 0)
        tracking = .off; mark = nil
        player.reset()
        sensors.stopDeviceMotionUpdates()
        input.update { $0.moveX = 0; $0.moveY = 0; $0.moveZ = 0 }
    }

    /// Shown in the PC's list of phones, so that its owner knows which one is which.
    private func about() -> Data {
        (try? JSONEncoder().encode(["name": String(UIDevice.current.name.prefix(40)), "system": "iOS \(UIDevice.current.systemVersion)"])) ?? Data()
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
        if l != .connected { calibrating = false; input.armed = false } else if !hasGyro { show(.noGyro, seconds: 5) }
    }

    private struct Status: Decodable { var video: String, gameFound: Bool, focused: Bool, inputEnabled: Bool, calibration: String, calibrated: Bool, freecam: String, zoomShift: Double?, shown: Double?, track: String?, trackYaw: Double?, trackPitch: Double?
        var scanStep: String?, scanKey: String?, scanPart: Double?, toggle: String?, tilts: Bool?, slows: Bool?, faster: Bool? }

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
        scan = Scan(step: s.scanStep ?? "", keys: s.scanKey ?? "", part: min(max(s.scanPart ?? 0, 0), 1))
        traits = Traits(keys: s.toggle ?? "", tilts: s.tilts ?? false, slows: s.slows ?? false, faster: s.faster ?? false)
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
            if freshFreecam { motion.reset(); oddTold = false; show(.freecamOn, seconds: 4.5) } else { motion.resume(yaw: pose.last.yaw, pitch: pose.last.pitch) }
            freshFreecam = false
            input.update { $0.epoch &+= 1 }
        }
        if let shown = s.shown, (0.2...5).contains(shown), abs(CGFloat(shown) - aspect) > 0.002 { aspect = CGFloat(shown); motion.set(shown: aspect) }
        motion.zoomedOnPc(s.zoomShift ?? 0)
        input.armed = on
        if !on { motion.turn(x: 0, y: 0); input.update { $0.moveX = 0; $0.moveY = 0; $0.moveZ = 0 } }
        tendWalk()
        calibrated = s.calibrated
        let running = s.calibration == "running"
        if calibrating, !running { show(s.calibration == "done" ? .calibrated : .calibrationFailed, seconds: 4) }
        calibrating = running
    }

    private func heard(_ n: ClipNews) {
        if n.photo, n.stage == "failed" { show(.saveFailed) }
    }

    // MARK: Camera

    private func blocked() -> Bool {
        if !armed { show(.freecamFirst) }
        return !armed
    }

    func toggleGyro() { if hasGyro { setGyro(!gyroOn) } else { show(.noGyro, seconds: 4) } }
    private func setGyro(_ on: Bool) { UserDefaults.standard.set(on, forKey: "gyro-on"); turnWithPhone(on) }
    private func turnWithPhone(_ on: Bool) {
        guard gyroOn != on else { return }
        gyroOn = on; motion.set(gyroOn: on)
        if on { motion.straightAhead() }
        applySettings()
    }

    // MARK: Walking

    /// Starts and stops following the phone through the room, whatever just changed.
    private func tendWalk() {
        walkMode = settings.walk && hasGyro && !walkFailed && walk != .unsupported
        let gyro = UserDefaults.standard.object(forKey: "gyro-on") as? Bool ?? true
        turnWithPhone(hasGyro && (walkMode || gyro)) // who walks with the phone turns with it, too
        let wanted = walkMode && client != nil
        let gone = pc == .waitingForGame || pc == .freecamOff || pc == .freecamMissing // otherwise it is back in a moment
        guard wanted, !gone else { return stopWalking() }
        guard input.walker == nil, pc == .ready else { return }
        walk = .starting
        // ARKit asks for the camera by itself if that was never answered.
        let id = UUID()
        walkId = id
        let mine = WalkTracker(scale: settings.walkScale) { [weak self] s in Task { @MainActor in if self?.walkId == id { self?.walked(s) } } }
        input.walker = mine
        mine.start()
        applySettings()
    }
    private var walkId: UUID?

    private func walked(_ state: WalkTracker.State) {
        switch state {
        case .starting: walk = .starting
        case .walking:
            walk = .on
            if !walkTold { walkTold = true; show(.walkOn, seconds: 5) } else if note == .walkLost { note = nil }
        case .lost: walk = .lost; show(.walkLost, seconds: 5)
        case .failed: walkFailed = true; tendWalk(); show(.walkFailed, seconds: 5)
        }
    }

    private func stopWalking() {
        guard let w = input.walker else { return }
        input.walker = nil; walkId = nil
        w.stop()
        walk = .off
        applySettings()
    }

    func toggleWalk() {
        guard walk != .unsupported else { return show(.noWalk, seconds: 4.5) }
        let on = !walkMode
        walkFailed = false; walkTold = false
        settings.walk = on
        tendWalk()
    }

    func enterFreecam() { client?.freecam(.enter) }
    /// The user switched it on by hand: the PC nudges the camera a little to see whether that is so.
    func checkFreecam() { client?.freecam(.check) }
    func cancelScan() { client?.freecam(.leave) }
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
        input.update { $0.moveX = x; $0.moveY = y }
    }
    func lift(_ z: Float) {
        if z != 0, blocked() { return }
        input.update { $0.moveZ = z }
    }
    /// The joystick that turns the camera: 1 is right and up.
    func turn(_ x: Float, _ y: Float) {
        let free = (x != 0 || y != 0) && !blocked()
        motion.turn(x: free ? x : 0, y: free ? y : 0)
    }
    private func setPace() {
        let pace = Float(slow ? settings.slowSpeed : min(settings.speed, traits.faster ? Self.fastest : 1))
        let slow = slow
        input.update { $0.pace = pace; $0.slow = slow }
    }
    private func showLook() { player.set(look: photoMode ? look : .original) }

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

    /// Finger movement in fractions of the screen's height, or its speed per second once released.
    func drag(_ d: CGSize, released: Bool) {
        guard armed else { if !released { _ = blocked() }; return }
        // Like pushing the picture around: it follows the finger, so the camera turns the other way.
        let degrees = 62 * settings.drag / Double(max(zoom, 1)) * (settings.invertDrag ? 1 : -1)
        if released { motion.release(yawSpeed: d.width * degrees, pitchSpeed: -d.height * degrees) }
        else { motion.drag(yaw: d.width * degrees, pitch: -d.height * degrees) }
    }

    func shutter() { if photoMode, !blocked() { client?.photo(look) } }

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
        // Without a gyro, gravity alone is enough for tilting.
        let walker = input.walker
        walker?.set(scale: settings.walkScale)
        motion.set(.init(gyroGain: walker != nil ? 1 : settings.gyro, stabilizer: settings.steady ? settings.stabilizer : 0, shakeAmount: settings.shakeAmount,
                         stickGain: settings.drag * (slow ? settings.slowSpeed.squareRoot() : 1), followRoll: settings.tilt && hasTilt && (gyroOn || !hasGyro), exact: walker != nil))
        setPace()
        let right = settings.holdRight
        input.update { $0.holdRight = right }
        let live = settings.quality.stream
        streamSettings = Data(#"{"shape":"\#(settings.shape.rawValue)","short":\#(live.short),"fps":\#(live.fps),"mbps":\#(live.mbps),"clipShort":\#(settings.clip.short),"clipFps":60,"clipQuality":\#(settings.clip.rawValue),"large":\#(settings.quality == .ultra || settings.clip == .ultra)}"#.utf8)
        settingsBox?.value = streamSettings
    }

    private func settingsChanged(from old: Settings) {
        guard old != settings else { return }
        applySettings()
        if let d = try? JSONEncoder().encode(settings) { UserDefaults.standard.set(d, forKey: "settings") }
        if old.walk != settings.walk { tendWalk() }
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
