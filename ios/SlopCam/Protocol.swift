import CryptoKit
import Foundation

// See docs/PROTOCOL.md. All numbers are big-endian.

extension Data {
    mutating func append<T: FixedWidthInteger>(big value: T) {
        Swift.withUnsafeBytes(of: value.bigEndian) { append(contentsOf: $0) }
    }
    mutating func append(big value: Float) { append(big: value.bitPattern) }

    /// Reads a number at an offset counted from the start of this data.
    func big<T: FixedWidthInteger>(_ type: T.Type, at offset: Int) -> T {
        var value: T = 0
        for i in 0..<MemoryLayout<T>.size { value = (value << 8) | T(self[startIndex + offset + i]) }
        return value
    }
}

/// A key pair that lives for one session. Whoever learns the QR code later still cannot read what was recorded before.
struct Ephemeral {
    private let own = P256.KeyAgreement.PrivateKey()
    var publicKey: Data { own.publicKey.x963Representation }

    /// Throws for anything that is not a point on the curve.
    func agree(_ theirs: Data) throws -> Data {
        try own.sharedSecretFromKeyAgreement(with: .init(x963Representation: theirs)).withUnsafeBytes { Data($0) }
    }
}

/// How the PC knows this phone again: made by both sides when they were paired. The PC can forget it, and then only a new code helps.
struct Identity: Equatable, Sendable {
    static let size = 16
    let id: Data, key: Data
    var text: String { (id + key).map { String(format: "%02x", $0) }.joined() }

    init(id: Data, key: Data) { self.id = id; self.key = key }

    init?(text: String) {
        let digits = text.compactMap(\.hexDigitValue)
        guard digits.count == 4 * Self.size, text.count == digits.count else { return nil }
        let bytes = Data(stride(from: 0, to: digits.count, by: 2).map { UInt8(digits[$0] * 16 + digits[$0 + 1]) })
        self.init(id: Data(bytes.prefix(Self.size)), key: Data(bytes.suffix(Self.size)))
    }
}

/// Key schedule and mutual proof for a session. The secret from the QR code proves who is talking the first time, and the
/// phone's own key after that.
struct SessionKeys {
    static let nonceSize = 16, publicKeySize = 65
    let clientProof: Data, serverProof: Data
    let serverToClient: SymmetricKey, clientToServer: SymmetricKey, udpUp: SymmetricKey, udpDown: SymmetricKey
    let sessionId: UInt32
    /// Who this phone is from now on, if it was paired just now.
    let identity: Identity

    init(id: Data, key secret: Data, serverNonce: Data, clientNonce: Data, serverPublic: Data, clientPublic: Data, shared: Data) {
        func mac(_ key: Data, _ label: String, _ parts: [Data] = []) -> Data {
            var h = HMAC<SHA256>(key: SymmetricKey(data: key))
            h.update(data: Data(label.utf8))
            parts.forEach { h.update(data: $0) }
            return Data(h.finalize())
        }
        let all = [id, serverNonce, clientNonce, serverPublic, clientPublic, shared]
        clientProof = mac(secret, "client", all)
        serverProof = mac(secret, "server", all)
        let session = mac(secret, "session", all)
        func key(_ label: String) -> SymmetricKey { SymmetricKey(data: mac(session, label).prefix(16)) }
        serverToClient = key("s2c"); clientToServer = key("c2s"); udpUp = key("udp-up"); udpDown = key("udp-down")
        sessionId = mac(session, "id").big(UInt32.self, at: 0)
        identity = Identity(id: Data(mac(session, "device-id").prefix(16)), key: Data(mac(session, "device").prefix(16)))
    }

    /// Takes the same time however many bytes are right.
    func isServerProof(_ proof: Data) -> Bool {
        proof.count == serverProof.count && zip(proof, serverProof).reduce(UInt8(0)) { $0 | ($1.0 ^ $1.1) } == 0
    }
}

/// One direction of the TCP channel: AES-GCM records with an implicit counter nonce.
struct RecordCipher {
    static let tagSize = 16, maxRecord = 8 * 1024 * 1024
    private let key: SymmetricKey
    private var counter: UInt64 = 0

    init(key: SymmetricKey) { self.key = key }

    mutating func seal(_ type: UInt8, _ payload: Data) throws -> Data {
        let box = try AES.GCM.seal(Data([type]) + payload, using: key, nonce: nextNonce())
        var out = Data()
        out.append(big: UInt32(box.ciphertext.count + box.tag.count))
        return out + box.ciphertext + box.tag
    }

    mutating func open(_ body: Data) throws -> Data {
        try AES.GCM.open(.init(nonce: nextNonce(), ciphertext: body.dropLast(Self.tagSize), tag: body.suffix(Self.tagSize)), using: key)
    }

    private mutating func nextNonce() throws -> AES.GCM.Nonce {
        var n = Data(count: 4)
        n.append(big: counter)
        counter += 1
        return try AES.GCM.Nonce(data: n)
    }
}

struct ControlFlags: OptionSet {
    let rawValue: UInt16
    static let aim = Self(rawValue: 1), walk = Self(rawValue: 2), holdRight = Self(rawValue: 16)
}

/// Everything the controls say right now. Angles and zoom are running totals, so lost packets cost nothing.
struct ControlState {
    var epoch: UInt8 = 0
    var flags: ControlFlags = []
    var yaw: Float = 0, pitch: Float = 0
    var moveX: Float = 0, moveY: Float = 0, moveZ: Float = 0
    var zoom: Float = 0
    var pose = Pose() // its angle leans the game's camera where that works; the rest is done to the picture
    var speed: Float = 1 // how fast to fly, as a share of the game's own speed
    var walkRight: Float = 0, walkUp: Float = 0, walkAhead: Float = 0 // metres walked with the phone, in all; nobody does at the moment

    var bytes: Data {
        var d = Data([epoch])
        d.append(big: flags.rawValue)
        for f in [yaw, pitch, pose.angle, moveX, moveY, moveZ, zoom, pose.x, pose.y, pose.room, speed, walkRight, walkUp, walkAhead] { d.append(big: f) }
        return d
    }
}

/// Something in the filmed picture: its middle and size, from 0 to 1. A size of 0 lets the PC find out how large it is.
struct Box: Equatable {
    var x: Float, y: Float, w: Float = 0, h: Float = 0, searching = false

    var bytes: Data {
        var d = Data()
        for f in [x, y, w, h] { d.append(big: f) }
        return d
    }

    init(x: Float, y: Float, w: Float = 0, h: Float = 0, searching: Bool = false) {
        self.x = x; self.y = y; self.w = w; self.h = h; self.searching = searching
    }

    /// From a packet of the PC. Nil for nonsense.
    init?(packet c: Data) {
        guard c.count == 17, let state = c.first, state == 1 || state == 2 else { return nil }
        let v = (0..<4).map { Float(bitPattern: c.big(UInt32.self, at: 1 + 4 * $0)) }
        guard v.allSatisfy({ $0.isFinite && abs($0) <= 4 }) else { return nil }
        self.init(x: v[0], y: v[1], w: v[2], h: v[3], searching: state == 2)
    }
}

/// One direction of the UDP channel. The sequence number doubles as the nonce, so it never repeats within a session.
struct UdpCipher {
    enum Kind { static let control: UInt8 = 1, report: UInt8 = 2, video: UInt8 = 3, echo: UInt8 = 4, track: UInt8 = 5 }
    static let header = 11
    let key: SymmetricKey, session: UInt32
    private var next: UInt32 = 0

    init(key: SymmetricKey, session: UInt32) { self.key = key; self.session = session }

    mutating func seal(_ kind: UInt8, _ content: Data) throws -> Data {
        var head = Data("SC".utf8)
        head.append(kind)
        head.append(big: session)
        head.append(big: next)
        let box = try AES.GCM.seal(content, using: key, nonce: Self.nonce(next), authenticating: head)
        next += 1
        return head + box.ciphertext + box.tag
    }

    /// Nil for anything the PC did not send in this session.
    func open(_ packet: Data) -> (kind: UInt8, seq: UInt32, content: Data)? {
        guard packet.count >= Self.header + 16, packet.prefix(2) == Data("SC".utf8), packet.big(UInt32.self, at: 3) == session else { return nil }
        let seq = packet.big(UInt32.self, at: 7)
        let body = packet.dropFirst(Self.header)
        guard let box = try? AES.GCM.SealedBox(nonce: Self.nonce(seq), ciphertext: body.dropLast(16), tag: body.suffix(16)),
              let content = try? AES.GCM.open(box, using: key, authenticating: packet.prefix(Self.header)) else { return nil }
        return (packet.big(UInt8.self, at: 2), seq, content)
    }

    private static func nonce(_ seq: UInt32) throws -> AES.GCM.Nonce {
        var n = Data()
        n.append(big: UInt32(1))
        n.append(big: UInt64(seq))
        return try AES.GCM.Nonce(data: n)
    }
}

/// What the QR code says: where the PC is and the secret shared with it.
struct Pairing: Equatable {
    let hosts: [String], port: UInt16, key: Data, name: String, link: String

    init?(link: String) {
        guard link.hasPrefix("slopcam://pair?"), link.count <= 500, let items = URLComponents(string: link)?.queryItems else { return nil }
        func value(_ name: String) -> String { items.first { $0.name == name }?.value ?? "" }
        let hosts = value("h").split(separator: ",").map(String.init).filter {
            let parts = $0.split(separator: ".", omittingEmptySubsequences: false)
            let b = parts.compactMap { UInt8($0) }
            guard parts.count == 4, b.count == 4 else { return false }
            // Only addresses of a home network: a code can never send this phone to a server on the internet.
            return b[0] == 10 || b[0] == 127 || (b[0] == 172 && (16...31).contains(b[1])) || (b[0] == 192 && b[1] == 168)
                || (b[0] == 169 && b[1] == 254) || (b[0] == 100 && (64...127).contains(b[1]))
        }
        var base64 = value("k").replacingOccurrences(of: "-", with: "+").replacingOccurrences(of: "_", with: "/")
        base64 += String(repeating: "=", count: (4 - base64.count % 4) % 4)
        guard value("v") == "1", let port = UInt16(value("p")), port > 0, let key = Data(base64Encoded: base64), key.count == 16, !hosts.isEmpty else { return nil }
        let name = value("n").trimmingCharacters(in: .whitespaces)
        self.hosts = Array(hosts.prefix(6)); self.port = port; self.key = key; self.link = link
        self.name = name.isEmpty ? "PC" : String(name.prefix(40))
    }
}

struct VideoFrame {
    let isKey: Bool
    let ptsUs: Int64
    let width: Int, height: Int
    let annexB: Data
}

enum H264 {
    /// The parts between 00 00 00 01 start codes. The codes themselves cannot occur inside a part.
    static func split(_ data: Data) -> [Data] {
        var starts: [Int] = []
        data.withUnsafeBytes { (b: UnsafeRawBufferPointer) in
            var i = 0
            while i + 4 < b.count {
                if b[i + 2] > 1 { i += 3; continue }
                if b[i] == 0, b[i + 1] == 0, b[i + 2] == 0, b[i + 3] == 1 { starts.append(i + 4); i += 4 } else { i += 1 }
            }
        }
        return starts.enumerated().map { n, from in
            let to = n + 1 < starts.count ? starts[n + 1] - 4 : data.count
            return data.subdata(in: data.startIndex + from ..< data.startIndex + to)
        }
    }

    static func type(_ part: Data) -> UInt8 { (part.first ?? 0) & 0x1F }
}
