import Foundation

/// Puts the small UDP packets back together into pictures, asks for the ones that got lost, and measures how well the
/// Wi-Fi copes. The same rules as VideoReceiver.kt on Android.
final class VideoReceiver: @unchecked Sendable {
    static let header = 25
    private static let mostAsked = 64, patience = 700.0 // a fresh start costs the PC most of a second

    private struct Lost { let since: Double; var asked = 0.0, times = 0 }
    private struct Picture { let key: Bool, pts: Int64, width: Int, height: Int; var parts: [Data?], left: Int }

    private let lock = NSLock()
    private var lost: [Int64: Lost] = [:], arriving: [Int64: Picture] = [:], whole: [Int64: Picture] = [:]
    private var highest: Int64 = -1, nextFrame: Int64 = 0
    private var needKey = true, sawVideo = false, blockedSince = -1.0
    private var received = 0, missed = 0, fastest = Double.greatestFiniteMagnitude
    private var clockBase: Int32?, queue = 0.0, reported = 0.0
    private var trip = -1.0, heard = false

    /// Milliseconds to the PC and back, or below zero while unknown.
    var ping: Double { lock.withLock { trip } }
    /// Anything at all came in over UDP.
    var reachable: Bool { lock.withLock { heard } }
    /// The decoder lost its place, for example because the app was in the background.
    func requestKey() { lock.withLock { needKey = true } }

    private static func stamp(_ now: Double) -> Int32 { Int32(truncatingIfNeeded: Int64(now)) }

    /// Returns the pictures that are complete now, in order.
    func take(kind: UInt8, seq: UInt32, _ c: Data, now: Double) -> [VideoFrame] {
        lock.lock(); defer { lock.unlock() }
        heard = true
        received += 1
        let seq = Int64(seq)
        let repaired = lost.removeValue(forKey: seq) != nil
        if seq > highest {
            if highest >= 0, seq - highest < 2000 { for i in highest + 1 ..< seq { lost[i] = Lost(since: now) } }
            highest = seq
        }
        if kind == UdpCipher.Kind.echo, c.count == 4 {
            let t = Double(Self.stamp(now) &- c.big(Int32.self, at: 0))
            if (0...5000).contains(t) { trip = trip < 0 ? t : trip + (t - trip) * 0.15 }
            return []
        }
        guard kind == UdpCipher.Kind.video, c.count > Self.header else { return [] }
        sawVideo = true
        let id = Int64(c.big(UInt32.self, at: 0)), index = Int(c.big(UInt16.self, at: 4)), count = Int(c.big(UInt16.self, at: 6))
        let width = Int(c.big(UInt16.self, at: 21)), height = Int(c.big(UInt16.self, at: 23))
        guard index < count, width > 0, height > 0 else { return [] }
        if !repaired { // how much later than the luckiest packet this one is: the length of the queue on the way
            let offset = Self.stamp(now) &- c.big(Int32.self, at: 17)
            let base = clockBase ?? offset
            clockBase = base
            let under = Double(offset &- base)
            fastest = min(fastest + 0.0005, under)
            queue += (under - fastest - queue) * 0.1
        }
        guard id >= nextFrame, whole[id] == nil else { return [] }
        var p = arriving[id] ?? Picture(key: c.big(UInt8.self, at: 8) == 1, pts: Int64(bitPattern: c.big(UInt64.self, at: 9)), width: width, height: height,
                                        parts: Array(repeating: nil, count: count), left: count)
        guard index < p.parts.count, p.parts[index] == nil else { return [] }
        p.parts[index] = Data(c.dropFirst(Self.header))
        p.left -= 1
        guard p.left == 0 else { arriving[id] = p; return [] }
        arriving[id] = nil
        whole[id] = p
        return inOrder(now)
    }

    /// Pictures build on each other, so they come out in order; a hole is only skipped at a key frame.
    private func inOrder(_ now: Double) -> [VideoFrame] {
        var out: [VideoFrame] = []
        while var id = whole.keys.min() {
            if id != nextFrame || needKey {
                guard let fresh = whole.filter({ $0.value.key }).keys.min() else {
                    if blockedSince < 0 { blockedSince = now }
                    if now - blockedSince > Self.patience { needKey = true; whole = [:] } // no chance any more
                    return out
                }
                id = fresh
                whole = whole.filter { $0.key >= fresh }
            }
            guard let p = whole.removeValue(forKey: id) else { return out }
            nextFrame = id + 1
            needKey = false
            blockedSince = -1
            arriving = arriving.filter { $0.key >= nextFrame }
            var data = Data(capacity: p.parts.count * 1200)
            p.parts.forEach { if let part = $0 { data.append(part) } }
            out.append(VideoFrame(isKey: p.key, ptsUs: p.pts, width: p.width, height: p.height, annexB: data))
        }
        return out
    }

    /// What to tell the PC now, or nil if it can wait. Ask often: lost packets are wanted back quickly.
    func report(now: Double) -> Data? {
        lock.lock(); defer { lock.unlock() }
        var ask: [UInt32] = []
        for (seq, one) in lost.sorted(by: { $0.key < $1.key }) {
            let age = now - one.since
            if age > Self.patience { lost[seq] = nil; continue }
            // Packets may overtake each other by a little; and an answer needs its time.
            let wait = max(25, trip * 1.3) * Double(1 << max(0, one.times - 1))
            if age < 6 || (one.times > 0 && now - one.asked < wait) || ask.count == Self.mostAsked { continue }
            if one.times == 0 { missed += 1 }
            lost[seq]?.times += 1
            lost[seq]?.asked = now
            ask.append(UInt32(seq))
        }
        if ask.isEmpty, now - reported < 45 { return nil }
        reported = now
        if !whole.isEmpty, blockedSince >= 0, now - blockedSince > Self.patience { needKey = true; whole = [:]; blockedSince = -1 }
        var d = Data()
        d.append(big: Self.stamp(now))
        d.append(big: UInt16(min(received, 65535)))
        d.append(big: UInt16(min(missed, 65535)))
        d.append(big: UInt16(min(max(queue, 0), 60000)))
        d.append(contentsOf: [needKey && sawVideo ? 1 : 0, UInt8(ask.count)])
        ask.forEach { d.append(big: $0) }
        received = 0; missed = 0
        return d
    }
}

/// Decides when a decoded picture goes on the screen: holds the early ones back by just as much as the late ones
/// recently needed, and by nothing when the Wi-Fi is calm. Times in nanoseconds.
struct PlayoutClock {
    private var best: Double?, spread = 0.0

    mutating func due(ptsUs: Int64, now: UInt64) -> UInt64 {
        let offset = Double(now) - Double(ptsUs) * 1000
        if best == nil || abs(offset - (best ?? 0)) > 7e8 { best = offset; spread = 0 } // a new stream
        let base = min((best ?? offset) + 4000, offset) // lets the clocks of phone and PC drift apart
        best = base
        spread = max(spread * 0.993, offset - base)
        return max(now, UInt64(max(0, Double(ptsUs) * 1000 + base + min(spread, 20e6))))
    }
}
