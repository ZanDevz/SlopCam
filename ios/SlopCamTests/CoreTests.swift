import XCTest
@testable import SlopCam

final class CoreTests: XCTestCase {
    private let key = Data((0..<16).map { UInt8($0) })
    private lazy var keys = SessionKeys(id: Data(repeating: 0x66, count: 16), key: key, serverNonce: Data(repeating: 0x11, count: 16), clientNonce: Data(repeating: 0x22, count: 16),
        serverPublic: Data(repeating: 0x33, count: 65), clientPublic: Data(repeating: 0x44, count: 65), shared: Data(repeating: 0x55, count: 32))
    private func hex(_ d: Data) -> String { d.map { String(format: "%02x", $0) }.joined() }

    // The expected values come from a separate Node.js implementation; the PC's and Android's tests check the same ones.
    func testProtocolMatchesTheReferenceVectors() throws {
        XCTAssertEqual(hex(keys.clientProof), "0a2805ed30cebd8e68adcfca09c06c3aa181b7bc31d2a8b7a39c70d43240fd3d")
        XCTAssertEqual(hex(keys.serverProof), "4a357a930ca67711455db25c4e1ac00bbf402161246a4989982280790aef91a9")
        XCTAssertEqual(hex(keys.identity.id), "2a73ae3953b82327ee96bca8997b9a51"); XCTAssertEqual(hex(keys.identity.key), "51c8bd4676c51b067fabbc00796579ba")
        XCTAssertEqual(Identity(text: keys.identity.text), keys.identity)
        for bad in ["", "12", String(repeating: "zz", count: 32), String(repeating: "1", count: 63)] { XCTAssertNil(Identity(text: bad)) }
        var sender = UdpCipher(key: keys.udpUp, session: keys.sessionId)
        let state = ControlState(epoch: 3, flags: [.aim, .walk, .holdRight], yaw: 12.5, pitch: -7.25, moveX: 0.5, moveY: -1, moveZ: 0, zoom: 3,
                                 pose: Pose(angle: -20, x: 0.01, y: -0.02, room: 0.03), speed: 0.25, walkRight: 1.5, walkUp: -0.25, walkAhead: 2.75)
        XCTAssertEqual(state.bytes.count, 59)
        for _ in 0..<5 { _ = try sender.seal(1, state.bytes) }
        let packet = try sender.seal(UdpCipher.Kind.control, state.bytes)
        XCTAssertEqual(hex(packet), "534301bf991575000000059d9d65828679bbedcf9d4a3a84c957f9bf5f67159e22b81e54d8888dd20dbfe856bd0ed5b7a08c982eff74926a03918930283b0bb0c6153c0196f7655d7b90d73ebad453a2783492852d54")
        XCTAssertEqual(sender.open(packet)?.content, state.bytes)
        for i in packet.indices { var bad = packet; bad[i] ^= 0x40; XCTAssertNil(sender.open(bad)) }
        let mark = Data(stride(from: 0, to: 88, by: 2).map { i in UInt8(Array("534305bf991575000000096eac89b0237983bf33d1762fcbaab49d5b9e32f88f76a87cb1dea90c6afbbd9109")[i...i + 1].map(String.init).joined(), radix: 16)! })
        let opened = try XCTUnwrap(UdpCipher(key: keys.udpDown, session: keys.sessionId).open(mark))
        XCTAssertEqual(opened.kind, UdpCipher.Kind.track); XCTAssertEqual(opened.seq, 9)
        XCTAssertEqual(Box(packet: opened.content), Box(x: 0.25, y: 0.625, w: 0.1, h: 0.2, searching: true))
        XCTAssertEqual(hex(Box(x: 0.25, y: 0.625, w: 0.1, h: 0.2).bytes), "3e8000003f2000003dcccccd3e4ccccd")
        XCTAssertNil(Box(packet: Data(count: 17)))
        var records = RecordCipher(key: keys.clientToServer)
        _ = try records.seal(2, Data())
        XCTAssertEqual(hex(try records.seal(2, Data([0xAA, 0xBB]))), "000000132f556011e617cd79301a99b0af0baec2b387fc")
        var out = RecordCipher(key: keys.udpDown), back = RecordCipher(key: keys.udpDown)
        XCTAssertEqual(try back.open(Data(try out.seal(7, Data([1, 2])).dropFirst(4))), Data([7, 1, 2]))
    }

    func testReadsOnlyProperPairingCodes() throws {
        let good = "slopcam://pair?v=1&h=192.168.1.5,10.0.0.2&p=47800&k=AAECAwQFBgcICQoLDA0ODw&n=PC%20Studio"
        let p = try XCTUnwrap(Pairing(link: good))
        XCTAssertEqual(p.hosts, ["192.168.1.5", "10.0.0.2"])
        XCTAssertEqual(p.name, "PC Studio")
        XCTAssertEqual(p.key, key)
        XCTAssertNil(Pairing(link: "https://example.com/?v=1&h=1.2.3.4&p=1&k=AAECAwQFBgcICQoLDA0ODw"))
        for (from, to) in [("v=1", "v=2"), ("AAECAwQFBgcICQoLDA0ODw", "AAEC"), ("192.168.1.5,10.0.0.2", "evil.example"), ("192.168.1.5,10.0.0.2", "8.8.8.8"), ("47800", "99999")] {
            XCTAssertNil(Pairing(link: good.replacingOccurrences(of: from, with: to)), to)
        }
    }

    func testOneTimeKeysAgreeAndBadPointsAreRefused() throws {
        let a = Ephemeral(), b = Ephemeral()
        XCTAssertEqual(try a.agree(b.publicKey), try b.agree(a.publicKey))
        XCTAssertEqual(try a.agree(b.publicKey).count, 32)
        XCTAssertThrowsError(try a.agree(Data(count: 65)))
        XCTAssertThrowsError(try a.agree(Data([4]) + Data(repeating: 0xFF, count: 64)))
    }

    func testPicturesComeOutWholeAndInOrder() throws {
        func parts(_ id: UInt32, key: Bool) -> [Data] {
            (0..<2).map { i in
                var d = Data()
                d.append(big: id); d.append(big: UInt16(i)); d.append(big: UInt16(2)); d.append(key ? 1 : 0); d.append(big: UInt64(id) * 16_667)
                d.append(big: UInt32(0)); d.append(big: UInt16(608)); d.append(big: UInt16(1080)); d.append(UInt8(i + 1))
                return d
            }
        }
        let v = VideoReceiver(), packets = parts(0, key: true) + parts(1, key: false) + parts(2, key: false)
        var out: [VideoFrame] = []
        for i in [0, 1, 3, 4, 5] { out += v.take(kind: 3, seq: UInt32(i), packets[i], now: Double(i)) } // number 2 got lost
        XCTAssertEqual(out.map(\.ptsUs), [0])
        let report = try XCTUnwrap(v.report(now: 60))
        XCTAssertEqual(report.count, 16); XCTAssertEqual(report.big(UInt32.self, at: 12), 2)
        out += v.take(kind: 3, seq: 2, packets[2], now: 70)
        XCTAssertEqual(out.map(\.ptsUs), [0, 16_667, 33_334])
        XCTAssertEqual(out[1].annexB, Data([1, 2])); XCTAssertEqual(out[1].height, 1080)
    }

    func testLeaningThePhoneLeansTheCamera() {
        func lean(_ degrees: Double) -> Float {
            let m = engine(), a = degrees * .pi / 180
            m.onGravity((-sin(a), cos(a), 0))
            return settle(m, 3).pose.angle
        }
        XCTAssertEqual(lean(1.5), 0, accuracy: 0.4); XCTAssertEqual(lean(20), 20, accuracy: 0.1)
        XCTAssertEqual(lean(-20), -20, accuracy: 0.1)
        XCTAssertEqual(lean(60), 60, accuracy: 0.1); XCTAssertEqual(lean(-90), -90, accuracy: 0.1)
    }

    func testAWholeTurnNeverSpinsBack() {
        let m = engine()
        var last: Float = 0
        for d in Array(0...360) + Array((0...360).reversed()) {
            let a = Double(d) * .pi / 180
            for _ in 0..<4 {
                m.onGravity((-sin(a), cos(a), 0))
                let now = m.step(1 / 120, forward: 0).pose.angle
                XCTAssertLessThan(abs(now - last), 3, "at \(d)")
                last = now
            }
            if d == 180 { XCTAssertEqual(last, 180, accuracy: 25) }
        }
        XCTAssertEqual(settle(m, 2).pose.angle, 0, accuracy: 1)
    }

    func testAGameThatTiltsItselfGetsTheAngleAndThePictureStays() {
        let m = engine(), a = 70 * Double.pi / 180
        m.set(leansItself: true); m.set(shake: .walk); m.onGravity((-sin(a), cos(a), 0))
        settle(m, 2)
        let path = (0..<360).map { _ in m.step(1 / 120, forward: 1) }
        XCTAssertTrue(path.allSatisfy { abs($0.roll - 70) < 0.2 && abs($0.pose.angle) < 5 })
        m.set(leansItself: false); m.set(shake: .off)
        XCTAssertEqual(settle(m, 4).pose.angle, 70, accuracy: 0.2)
        XCTAssertEqual(m.step(1 / 120, forward: 0).pose.least, Pose.steady, accuracy: 0.001)
    }

    func testCenterIsStraightAndLevelAtOnce() {
        let m = engine(gyro: false), a = 24 * Double.pi / 180
        m.onGravity((-sin(a), cos(a), 0))
        m.drag(yaw: 370, pitch: 30); m.release(yawSpeed: 0, pitchSpeed: 0); settle(m, 3)
        m.center()
        let o = settle(m, 0.5)
        XCTAssertEqual(o.pose.angle, 0, accuracy: 0.3); XCTAssertEqual(o.yaw, 360, accuracy: 0.1); XCTAssertEqual(o.pitch, 10, accuracy: 0.3)
    }

    func testALensIsReachedWhateverThePcSaysMeanwhile() {
        for after in [5, 20, 40] {
            let m = MotionEngine()
            m.zoomedOnPc(0.2); m.zoom(to: 3); settle(m, 2)
            m.zoom(to: 0.5); settle(m, Double(after) / 120)
            m.zoomedOnPc(0); settle(m, 0.05); m.zoomedOnPc(-0.1); settle(m, 2)
            XCTAssertEqual(m.zoomFactor, 0.5, accuracy: 0.005)
        }
    }

    func testLooksAreTheOnesOfThePc() {
        XCTAssertEqual(PhotoLook.allCases.map(\.title), ["Original", "Vivid", "Vivid Warm", "Vivid Cool", "Dramatic", "Dramatic Warm", "Dramatic Cool", "Mono", "Silvertone", "Noir"])
        for (have, want) in zip(PhotoLook.vividWarm.matrix[0], [1.5287, -0.3, -0.0303, -0.0535]) { XCTAssertEqual(have, want, accuracy: 1e-4) }
        XCTAssertEqual(PhotoLook.original.matrix, [[1, 0, 0, 0], [0, 1, 0, 0], [0, 0, 1, 0]])
    }

    private typealias Axis = (x: Double, y: Double, z: Double)
    private func engine(gyro: Bool = true) -> MotionEngine {
        let m = MotionEngine()
        m.set(.init(gyroGain: 1, stabilizer: 0, shakeAmount: 0.5))
        m.set(gyroOn: gyro)
        return m
    }
    /// Turns the phone at 90 degrees per second for one second around an axis given in its own frame.
    private func turn(_ m: MotionEngine, _ a: Axis, up: Axis) {
        for i in 0...200 { m.onGyro((a.x * .pi / 2, a.y * .pi / 2, a.z * .pi / 2), up: up, at: 1 + Double(i) * 0.005) }
    }
    @discardableResult private func settle(_ m: MotionEngine, _ seconds: Double = 0.1) -> MotionEngine.Output {
        var o = m.step(1 / 120, forward: 0)
        for _ in 0..<Int(seconds * 120) { o = m.step(1 / 120, forward: 0) }
        return o
    }

    func testTurningThePhoneTurnsTheCameraHoweverItIsHeld() {
        let ups: [Axis] = [(0, 1, 0), (1, 0, 0), (sin(0.6), cos(0.6), 0), (0, cos(0.7), sin(0.7))]
        for up in ups {
            let m = engine()
            turn(m, (-up.x, -up.y, -up.z), up: up) // clockwise from above
            let o = settle(m)
            XCTAssertEqual(o.yaw, 90, accuracy: 0.1); XCTAssertEqual(o.pitch, 0, accuracy: 0.1)
        }
        let rolled = engine()
        turn(rolled, (0, 0, -1), up: (0, cos(0.5), sin(0.5)))
        let o = settle(rolled)
        XCTAssertEqual(o.yaw, 0, accuracy: 0.1); XCTAssertEqual(o.pitch, 0, accuracy: 0.1)
    }

    func testAnUprightPhoneLooksStraightAheadWhereverItWasWhenTheFreecamStarted() {
        for began in [90.0, 68, 50, 30, 0, -55] {
            let m = engine()
            var clock = 1.0
            func hold(_ back: Double, _ speed: Double = 0) {
                clock += 0.005
                m.onGyro((speed, 0, 0), up: (0, cos(back * .pi / 180), sin(back * .pi / 180)), at: clock)
            }
            for _ in 0..<100 { hold(began) }
            m.reset()
            for _ in 0..<100 { hold(began) }
            settle(m, 3)
            let n = Int(abs(began) / 0.6)
            for i in 0..<n { hold(began * (1 - Double(i + 1) / Double(n)), (began > 0 ? 120 : -120) * .pi / 180) }
            XCTAssertEqual(settle(m, 3).pitch, 10, accuracy: 1) // counted from the 10 degrees down of the start
        }
    }

    func testWorksWithoutGyro() {
        let m = engine(gyro: false)
        turn(m, (0, 1, 0), up: (0, 1, 0)) // ignored
        XCTAssertFalse(settle(m, 1).aiming)
        m.drag(yaw: 10, pitch: 5)
        let held = settle(m)
        XCTAssertEqual(held.yaw, 10, accuracy: 0.01); XCTAssertEqual(held.pitch, 5, accuracy: 0.01); XCTAssertTrue(held.aiming)
        m.release(yawSpeed: 50, pitchSpeed: 0)
        let glided = settle(m, 2)
        XCTAssertEqual(glided.yaw, 10 + 50 * 0.28, accuracy: 0.8) // coasts, then stops
        XCTAssertFalse(glided.aiming)
    }

    func testZoomIsOneSmoothMovement() throws {
        let m = MotionEngine()
        m.zoom(to: 3)
        let path = (0..<120).map { _ in m.step(1 / 120, forward: 0).zoom }
        let steps = zip(path.dropFirst(), path).map { $0 - $1 }
        XCTAssertTrue(steps.allSatisfy { $0 >= 0 }); XCTAssertLessThanOrEqual(try XCTUnwrap(path.last), 1.585)
        XCTAssertLessThan(steps[0], try XCTUnwrap(steps.max()) / 2)
        m.zoom(to: 99); settle(m, 2)
        XCTAssertEqual(m.zoomFactor, MotionEngine.maxZoom, accuracy: 0.01)
        m.zoom(to: 0.1); settle(m, 2)
        XCTAssertEqual(m.zoomFactor, MotionEngine.minZoom, accuracy: 0.01)
    }

    func testCarAndWalkingShakeUpAndDownAndStop() {
        func span(_ kind: Shake, _ move: Float) -> (side: Float, up: Float) {
            let m = engine(gyro: false)
            m.set(shake: kind)
            let path = (0..<3600).map { _ in m.step(1 / 120, forward: move) }.dropFirst(120)
            let x = path.map(\.pose.x), y = path.map(\.pose.y)
            m.set(shake: .off)
            XCTAssertEqual(settle(m, 6).pose.y, 0, accuracy: 0.0001)
            return (x.max()! - x.min()!, y.max()! - y.min()!)
        }
        for kind in [Shake.walk, .car] {
            let moving = span(kind, 1)
            XCTAssertGreaterThan(moving.up, span(kind, 0).up * 1.8); XCTAssertGreaterThan(moving.up, moving.side * 1.2)
        }
    }

    func testTheSecondJoystickTurnsTheCamera() {
        let m = engine(gyro: false)
        m.turn(x: 1, y: 0)
        let path = (0..<120).map { _ in m.step(1 / 120, forward: 0) }
        XCTAssertLessThan((path[1].yaw - path[0].yaw) * 120, 15)
        XCTAssertEqual((path[119].yaw - path[118].yaw) * 120, 110, accuracy: 2); XCTAssertTrue(path[119].aiming)
        m.turn(x: 0, y: 0)
        let end = settle(m, 2).yaw
        XCTAssertEqual(settle(m, 1).yaw, end, accuracy: 0.001)
        func turned(_ x: Float, _ y: Float) -> MotionEngine.Output { let m = engine(gyro: false); m.turn(x: x, y: y); return settle(m, 0.8) }
        XCTAssertGreaterThan(turned(0, 1).pitch, 30); XCTAssertLessThan(turned(0, -1).pitch, -30)
        XCTAssertEqual(turned(0.9, 0.1).pitch, 0, accuracy: 0.01) // nobody pushes exactly sideways
    }

    func testWhileThePcFollowsThePhoneDoesNotTurnTheCamera() {
        let m = engine()
        turn(m, (0, -1, 0), up: (0, 1, 0))
        let before = settle(m)
        m.follow(); m.turn(x: 1, y: 0); m.drag(yaw: 30, pitch: 10); m.release(yawSpeed: 50, pitchSpeed: 0); m.center()
        turn(m, (0, -1, 0), up: (0, 1, 0))
        let during = settle(m, 1)
        XCTAssertEqual(during.yaw, before.yaw, accuracy: 0.01); XCTAssertEqual(during.pitch, before.pitch, accuracy: 0.01); XCTAssertTrue(during.aiming)
        m.turn(x: 0, y: 0); m.land(yaw: 120, pitch: 15)
        let after = m.step(1 / 120, forward: 0)
        XCTAssertEqual(after.landings, during.landings + 1)
        XCTAssertEqual(after.yaw, 120, accuracy: 0.1); XCTAssertEqual(after.pitch, 15, accuracy: 0.1)
        turn(m, (0, -1, 0), up: (0, 1, 0))
        let end = settle(m, 1)
        XCTAssertEqual(end.yaw, 210, accuracy: 0.5); XCTAssertLessThan(end.pitch, 6) // and finds back to its own height
    }

    func testAFingerFindsThePointItTouches() {
        for filmed in [CGFloat(0.76), 0.5625, 0.4] {
            for pose in [Pose(), Pose(angle: 20, x: 0.01, y: -0.02, room: 0.02), Pose(angle: -170, x: 0, y: 0, room: 0.05)] {
                let p = CGPoint(x: 0.2, y: 0.7), back = pose.inPicture(pose.onScreen(p, shown: 0.5625, filmed: filmed), shown: 0.5625, filmed: filmed)
                XCTAssertEqual(back.x, p.x, accuracy: 1e-4); XCTAssertEqual(back.y, p.y, accuracy: 1e-4)
            }
        }
    }

    func testSplitsParameterSets() {
        let parts = H264.split(Data([0, 0, 0, 1, 0x67, 1, 2, 0, 0, 0, 1, 0x68, 9]))
        XCTAssertEqual(parts.map(H264.type), [7, 8])
        XCTAssertEqual(parts.map(\.count), [3, 2])
    }

    func testZoomTextLooksLikeACamera() {
        XCTAssertEqual([0.5, 1, 1.5, 2.04, 5].map { zoomText($0) }, [".5", "1", "1.5", "2", "5"])
    }

    /// The same as in WalkTest.kt.
    func testOnlyUpAndDownCount() {
        var rise = Rise(), time = 0.0
        func at(_ x: Double, _ y: Double, _ z: Double) { time += 0.033; rise.at([x, y, z], time: time) }
        at(0, 0, 0)
        for i in 1...40 { at(0.05 * Double(i), 0, -0.04 * Double(i)) } // walks two metres
        XCTAssertEqual(rise.up, 0, accuracy: 0.001)
        for i in 1...20 { at(2, -0.025 * Double(i), -1.6) } // crouches
        XCTAssertEqual(rise.up, -0.5, accuracy: 0.002)
        for i in 1...24 { at(2, -0.5 + 0.025 * Double(i), -1.6) } // up again, and on tiptoe
        XCTAssertEqual(rise.up, 0.1, accuracy: 0.002)
        XCTAssertEqual(rise.step(0.008, slow: nil), 0.1, accuracy: 0.002)
        at(2, 1.1, -1.6) // it recognised the room
        XCTAssertEqual(rise.up, 0.1, accuracy: 0.002)
        rise.lost(); at(0, 3, 0)
        XCTAssertEqual(rise.up, 0.1, accuracy: 0.002)
    }

    func testSlowGoesAsFarOnlyLaterAndWithoutAJump() {
        var rise = Rise(), time = 0.0, before = 0.0, fastest = 0.0
        func at(_ y: Double) { time += 0.033; rise.at([0, y, 0], time: time) }
        func run(_ seconds: Double, _ slow: Double?) {
            for _ in 0..<Int(seconds / 0.008) { let now = rise.step(0.008, slow: slow); fastest = max(fastest, abs(now - before) / 0.008); before = now }
        }
        at(0)
        for i in 1...20 { at(-0.025 * Double(i)) }
        run(1, 0.25)
        XCTAssertEqual(before, -0.25, accuracy: 0.02); XCTAssertLessThan(fastest, 0.26)
        run(3, 0.25); XCTAssertEqual(before, -0.5, accuracy: 0.005)
        for i in 1...20 { at(-0.5 + 0.025 * Double(i)) }
        run(0.5, 0.25); fastest = 0; run(1, nil)
        XCTAssertEqual(before, 0, accuracy: 0.001); XCTAssertLessThan(fastest, 3)
    }
}
