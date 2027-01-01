import Foundation
import Network

enum Link { case connecting, connected, unreachable, refused, outdated }

/// Keeps the connection to the PC: video and controls over UDP, messages and clips over TCP. Reconnects until closed.
final class CamClient: @unchecked Sendable {
    /// Called on background queues.
    struct Events {
        var link: @Sendable (Link) -> Void
        /// The PC knows this phone from now on. Keep it: the code works only once.
        var paired: @Sendable (Identity) -> Void
        var frame: @Sendable (VideoFrame) -> Void
        var status: @Sendable (Data) -> Void
        var ping: @Sendable (Int) -> Void
        var clip: @Sendable (Data) -> Void
        var chunk: @Sendable (UInt32, Int64, Data) -> Void
        /// Where the thing is that the PC keeps in the middle, many times a second.
        var track: @Sendable (Box) -> Void
    }
    private enum Failure: Error { case unreachable, badRecord }
    enum Freecam: UInt8 { case leave = 0, enter, check, trust }
    private enum Message {
        static let settings: UInt8 = 1, alive: UInt8 = 2, calibrate: UInt8 = 3, photo: UInt8 = 5
        static let fetch: UInt8 = 6, got: UInt8 = 7, freecam: UInt8 = 8, useTcp: UInt8 = 9, track: UInt8 = 10, device: UInt8 = 11
    }

    private let pairing: Pairing, events: Events
    private let about: Data // what to call this phone in the PC's list: JSON with name and system
    // Only used by the task that keeps the connection.
    private var identity: Identity? // who the PC knows this phone as, or nil if it only has the code
    private var confirmed: Bool
    private let settings: @Sendable () -> Data
    private let control: @Sendable (Double) -> ControlState
    private let queue = DispatchQueue(label: "cam-net", qos: .userInteractive)
    private let controlQueue = DispatchQueue(label: "cam-control", qos: .userInteractive)
    private let lock = NSLock()
    private var running: Task<Void, Never>?
    private var tcp: NWConnection?
    private var sealer: RecordCipher?
    private var receiver: VideoReceiver?

    init(pairing: Pairing, identity: Identity?, about: Data, events: Events, settings: @escaping @Sendable () -> Data, control: @escaping @Sendable (Double) -> ControlState) {
        self.pairing = pairing; self.identity = identity; self.about = about; confirmed = identity != nil; self.events = events; self.settings = settings; self.control = control
    }

    func start() { running = Task.detached(priority: .userInitiated) { await self.run() } }

    func close() {
        running?.cancel()
        let old = lock.withLock { () -> NWConnection? in
            defer { tcp = nil; sealer = nil; receiver = nil }
            return tcp
        }
        old?.cancel()
    }

    func sendSettings() { send(Message.settings, settings()) }
    /// Asks the PC to measure how far this game turns for each step of the mouse.
    func calibrate() { send(Message.calibrate, Data()) }
    func photo(_ look: PhotoLook) { send(Message.photo, Data([look.rawValue])) }
    func freecam(_ how: Freecam) { send(Message.freecam, Data([how.rawValue])) }
    /// Makes the PC look at the game's picture, so that it can start at once when something is picked.
    func trackReady() { send(Message.track, Data([1])) }
    func track(_ box: Box) { send(Message.track, Data([2]) + box.bytes) }
    func trackStop() { send(Message.track, Data([0])) }
    func needKey() { lock.withLock { receiver }?.requestKey() }
    func got(_ id: UInt32) { var d = Data(); d.append(big: id); send(Message.got, d) }
    func fetch(_ id: UInt32, have: Int64) { var d = Data(); d.append(big: id); d.append(big: have); send(Message.fetch, d) }

    private func run() async {
        while !Task.isCancelled {
            events.link(.connecting)
            var end = Link.unreachable
            for host in pairing.hosts where !Task.isCancelled {
                let options = NWProtocolTCP.Options()
                options.noDelay = true
                options.connectionTimeout = 3
                let c = NWConnection(host: .init(host), port: .init(rawValue: pairing.port)!, using: .init(tls: nil, tcp: options))
                defer { c.cancel() }
                do {
                    try await open(c)
                    lock.withLock { tcp = c }
                    end = try await serve(c, host: host)
                    break
                } catch { continue }
            }
            if Task.isCancelled { return }
            events.link(end)
            if end == .refused || end == .outdated { return } // retrying cannot help
            try? await Task.sleep(nanoseconds: 1_000_000_000)
        }
    }

    private func open(_ c: NWConnection) async throws {
        try await withTaskCancellationHandler {
            try await withCheckedThrowingContinuation { (done: CheckedContinuation<Void, Error>) in
                let first = Once(done)
                c.stateUpdateHandler = { state in
                    switch state {
                    case .ready: first.answer(.success(()))
                    case .failed, .cancelled, .waiting: first.answer(.failure(Failure.unreachable))
                    default: break
                    }
                }
                c.start(queue: queue)
            }
        } onCancel: { c.cancel() }
    }

    /// The connection reports its state again and again; only the first answer counts. Only used on the network queue.
    private final class Once: @unchecked Sendable {
        private var waiting: CheckedContinuation<Void, Error>?
        init(_ c: CheckedContinuation<Void, Error>) { waiting = c }
        func answer(_ r: Result<Void, Error>) { waiting?.resume(with: r); waiting = nil }
    }

    private func read(_ c: NWConnection, _ count: Int) async throws -> Data {
        try await withCheckedThrowingContinuation { done in
            c.receive(minimumIncompleteLength: count, maximumLength: count) { data, _, _, error in
                if let data, data.count == count { done.resume(returning: data) }
                else { done.resume(throwing: error ?? Failure.unreachable) }
            }
        }
    }

    private func serve(_ c: NWConnection, host: String) async throws -> Link {
        let hello = Data(try await read(c, 5))
        guard hello == Data("SLOP".utf8) + [4] else { return .outdated }
        let serverNonce = Data(try await read(c, SessionKeys.nonceSize)), serverPublic = Data(try await read(c, SessionKeys.publicKeySize))
        let nonce = Data((0..<SessionKeys.nonceSize).map { _ in UInt8.random(in: .min ... .max) }) // the system's secure generator
        let own = Ephemeral()
        let known = identity, id = known?.id ?? Data(count: Identity.size) // all zero: only the code
        let keys = SessionKeys(id: id, key: known?.key ?? pairing.key, serverNonce: serverNonce, clientNonce: nonce, serverPublic: serverPublic,
                               clientPublic: own.publicKey, shared: try own.agree(serverPublic))
        c.send(content: id + nonce + own.publicKey + keys.clientProof, completion: .idempotent)
        let answer = try await read(c, 33)
        guard answer.first == 1, keys.isServerProof(Data(answer.dropFirst())) else {
            // Paired a moment ago, but the connection broke before the PC could write it down? Then the code still works.
            if known != nil, !confirmed { identity = nil; return .unreachable }
            return .refused
        }
        if known == nil { identity = keys.identity; events.paired(keys.identity) }

        var opener = RecordCipher(key: keys.serverToClient)
        let video = VideoReceiver()
        lock.withLock { sealer = RecordCipher(key: keys.clientToServer); receiver = video }
        events.link(.connected)
        send(Message.device, about)
        sendSettings()
        let controls = startControls(host: host, keys: keys, video: video)
        defer {
            controls.timer.cancel(); controls.udp.cancel()
            lock.withLock { sealer = nil; receiver = nil }
        }
        do {
            while !Task.isCancelled {
                let size = Int(try await read(c, 4).big(UInt32.self, at: 0))
                guard size > RecordCipher.tagSize, size <= RecordCipher.maxRecord else { throw Failure.badRecord }
                handle(try opener.open(try await read(c, size)))
                confirmed = true
            }
        } catch { } // the PC went away; the caller reconnects
        return .unreachable
    }

    private func handle(_ m: Data) {
        switch m.first {
        case 1 where m.count > 14:
            events.frame(VideoFrame(isKey: m.big(UInt8.self, at: 1) == 1, ptsUs: Int64(bitPattern: m.big(UInt64.self, at: 2)),
                                    width: Int(m.big(UInt16.self, at: 10)), height: Int(m.big(UInt16.self, at: 12)), annexB: Data(m.dropFirst(14))))
        case 2: events.status(Data(m.dropFirst()))
        case 4: events.clip(Data(m.dropFirst()))
        case 5 where m.count > 13: events.chunk(m.big(UInt32.self, at: 1), Int64(bitPattern: m.big(UInt64.self, at: 5)), Data(m.dropFirst(13)))
        default: break
        }
    }

    /// What the control timer remembers between packets. Only used on its queue.
    private final class Pace: @unchecked Sendable {
        var cipher: UdpCipher
        let began = DispatchTime.now().uptimeNanoseconds
        var last = DispatchTime.now().uptimeNanoseconds, nextSecond: UInt64 = 0, overTcp = false
        init(_ c: UdpCipher) { cipher = c }
    }

    private func startControls(host: String, keys: SessionKeys, video: VideoReceiver) -> (timer: DispatchSourceTimer, udp: NWConnection) {
        let parameters = NWParameters.udp
        parameters.serviceClass = .interactiveVoice // routers send this ahead of the video
        let udp = NWConnection(host: .init(host), port: .init(rawValue: pairing.port)!, using: parameters)
        udp.start(queue: controlQueue)
        listen(udp, UdpCipher(key: keys.udpDown, session: keys.sessionId), video)
        let timer = DispatchSource.makeTimerSource(flags: .strict, queue: controlQueue)
        let pace = Pace(UdpCipher(key: keys.udpUp, session: keys.sessionId))
        timer.schedule(deadline: .now(), repeating: 1.0 / 120, leeway: .microseconds(500))
        timer.setEventHandler { [weak self] in
            guard let self else { return }
            let now = DispatchTime.now().uptimeNanoseconds
            let state = self.control(Double(now - pace.last) / 1e9)
            pace.last = now
            func out(_ kind: UInt8, _ content: Data) {
                if let packet = try? pace.cipher.seal(kind, content) { udp.send(content: packet, completion: .idempotent) }
            }
            out(UdpCipher.Kind.control, state.bytes)
            if let report = video.report(now: Double(now) / 1e6) { out(UdpCipher.Kind.report, report) }
            if now >= pace.nextSecond {
                pace.nextSecond = now + 1_000_000_000
                self.send(Message.alive, Data())
                let ping = video.ping
                if ping >= 0 { self.events.ping(max(1, Int(ping))) }
                // Some networks swallow UDP. Slower, but it works.
                if !pace.overTcp, !video.reachable, now - pace.began > 2_500_000_000 { pace.overTcp = true; self.send(Message.useTcp, Data()) }
            }
        }
        timer.resume()
        return (timer, udp)
    }

    private func listen(_ udp: NWConnection, _ cipher: UdpCipher, _ video: VideoReceiver) {
        udp.receiveMessage { [weak self] data, _, _, error in
            guard let self else { return }
            if let data, let m = cipher.open(data) {
                if m.kind == UdpCipher.Kind.track, let box = Box(packet: m.content) { self.events.track(box) }
                video.take(kind: m.kind, seq: m.seq, m.content, now: Double(DispatchTime.now().uptimeNanoseconds) / 1e6).forEach(self.events.frame)
            }
            if error == nil { self.listen(udp, cipher, video) }
            else if udp.state == .ready { self.controlQueue.asyncAfter(deadline: .now() + 0.05) { self.listen(udp, cipher, video) } }
        }
    }

    private func send(_ type: UInt8, _ payload: Data) {
        lock.lock(); defer { lock.unlock() } // records must leave in the order they were numbered
        guard let record = try? sealer?.seal(type, payload) else { return }
        tcp?.send(content: record, completion: .idempotent)
    }
}
