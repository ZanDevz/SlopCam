import AVFoundation
import SwiftUI

/// Always upright, like filming for a phone screen: the picture on top, the controls under the thumb.
struct CameraView: View {
    @ObservedObject var model: CamModel
    @State private var tray = false
    @State private var wheel = false
    @State private var looks = false
    @State private var settingsOpen = false
    private let topBar: CGFloat = 46

    /// Otherwise there is nothing to fly through yet.
    private var ready: Bool { model.link == .connected && model.pc != .waitingForGame }

    var body: some View {
        GeometryReader { g in
            let full = CGSize(width: g.size.width, height: g.size.height + g.safeAreaInsets.top + g.safeAreaInsets.bottom)
            let height = min(full.height, full.width / model.aspect)
            // Below the top bar where the screen is tall enough, otherwise behind it.
            // A wide or square picture floats in the middle of the free space.
            let spare = full.height - g.safeAreaInsets.top - topBar - 230 - height
            let top = spare > 0 ? g.safeAreaInsets.top + topBar + spare / 2 : max(0, min(full.height - height, g.safeAreaInsets.top + topBar))
            ZStack(alignment: .top) {
                ZStack {
                    // More is filmed than shown, so that the corners stay filled when the picture leans.
                    VideoSurface(layer: model.player.layer, pose: model.pose, filmed: model.filmed).clipped()
                    if model.settings.grid { Grid() }
                }
                .frame(width: height * model.aspect, height: height).padding(.top, top)
                TouchSurface(onLook: model.drag, onPinch: { model.pinch(by: $0) }).frame(width: full.width, height: full.height).allowsHitTesting(model.tracking != .picking)
                Group {
                    if model.tracking == .picking { ObjectPicker(onPick: model.pick) } else if let mark = model.mark { TrackMark(mark: mark) }
                }
                .frame(width: height * model.aspect, height: height).clipped().padding(.top, top)
            }
            .frame(width: full.width, height: full.height, alignment: .top).ignoresSafeArea()

            VStack(spacing: 0) {
                TopBar(model: model) { settingsOpen = true }.frame(height: topBar)
                if CamModel.walkOffered { ControlModes(model: model) }
                Message(model: model).padding(.top, 10)
                Spacer(minLength: 0)
                if ready { flying }
                VStack(spacing: 0) {
                    Modes(model: model).padding(.top, 4)
                    Controls(model: model)
                }
                .frame(maxWidth: .infinity).background(Color.black.opacity(0.5).ignoresSafeArea(edges: .bottom))
            }
        }
        .sheet(isPresented: $settingsOpen) { SettingsView(model: model).presentationDetents([.medium, .large]) }
    }

    private var choosing: Bool { looks && model.photoMode }
    private func slide(_ change: () -> Void) { withAnimation(.spring(response: 0.3, dampingFraction: 1), change) }

    @ViewBuilder private var flying: some View {
        if tray {
            Tray(model: model).padding(.horizontal, 10).padding(.bottom, 10).transition(.move(edge: .bottom).combined(with: .opacity))
        } else if choosing {
            Looks(chosen: $model.look).padding(.vertical, 8).background(Color.black.opacity(0.55)).padding(.bottom, 10).transition(.move(edge: .bottom).combined(with: .opacity))
        } else {
            HStack(alignment: .bottom) {
                if model.photoMode {
                    VStack(spacing: 10) {
                        LastShot(model: model)
                        RoundButton(icon: "camera.filters", label: text("filters"), on: model.look != .original) { slide { looks = true } }
                    }
                }
                Spacer()
                VStack(spacing: 10) {
                    if CamModel.trackingOffered { RoundButton(icon: "viewfinder", label: text("track"), on: model.tracking != .off) { model.toggleTracking() } }
                    // Crouching and standing on tiptoe does the same with the phone.
                    if model.walkMode { WalkScale(scale: $model.settings.walkScale) } else { Lift(onLift: model.lift) }
                }.opacity(model.armed ? 1 : 0.4)
            }.padding(.horizontal, 12).padding(.bottom, 10).transition(.opacity)
        }
        ZStack(alignment: .bottom) {
            if !wheel {
                HStack {
                    if choosing { RoundButton(icon: "camera.filters", label: text("filters"), on: true) { slide { looks = false } } }
                    else { RoundButton(icon: "tortoise", label: text("slow"), on: model.slow) { model.slow.toggle() } }
                    Spacer()
                    RoundButton(icon: "sparkles", label: text("tools"), on: tray || model.shake != .off || model.dolly) { slide { tray.toggle(); looks = false } }
                }.padding(.horizontal, 12)
            }
            ZoomControl(zoom: model.zoom, open: $wheel) { model.setZoom(to: $0) }
        }.padding(.bottom, 10)
    }
}

// MARK: Picture and touches

private struct VideoSurface: UIViewRepresentable {
    let layer: AVSampleBufferDisplayLayer, pose: PoseBox, filmed: CGFloat

    func makeUIView(context: Context) -> Holder { Holder(layer, pose) }
    func updateUIView(_ view: Holder, context: Context) { view.filmed = filmed }
    static func dismantleUIView(_ view: Holder, coordinator: ()) { view.stop() }

    final class Holder: UIView {
        var filmed: CGFloat = 9.0 / 16 { didSet { if filmed != oldValue { setNeedsLayout() } } }
        private let video: CALayer, pose: PoseBox
        private var link: CADisplayLink?
        init(_ v: AVSampleBufferDisplayLayer, _ p: PoseBox) {
            video = v; pose = p
            super.init(frame: .zero)
            clipsToBounds = true
            v.videoGravity = .resizeAspectFill
            layer.addSublayer(v)
            link = CADisplayLink(target: self, selector: #selector(lean))
            link?.add(to: .main, forMode: .common)
        }
        required init?(coder: NSCoder) { fatalError("made in code only") }
        /// The display link holds on to this view until it is told to stop.
        func stop() { link?.invalidate(); link = nil }

        override func layoutSubviews() { super.layoutSubviews(); lean() }
        @objc private func lean() {
            guard bounds.width > 0, bounds.height > 0, filmed > 0 else { return }
            let all = filmed > bounds.width / bounds.height ? CGSize(width: bounds.height * filmed, height: bounds.height) : CGSize(width: bounds.width, height: bounds.width / filmed)
            CATransaction.begin(); CATransaction.setDisableActions(true)
            video.bounds = CGRect(origin: .zero, size: all)
            video.position = CGPoint(x: bounds.midX, y: bounds.midY)
            video.setAffineTransform(pose.now.transform(shown: bounds.size, all: all))
            CATransaction.commit()
        }
    }
}

/// One finger looks around, two fingers pinch to zoom.
private struct TouchSurface: UIViewRepresentable {
    let onLook: (CGSize, Bool) -> Void
    let onPinch: (Float) -> Void

    func makeCoordinator() -> Coordinator { Coordinator(self) }
    func updateUIView(_ view: UIView, context: Context) { context.coordinator.surface = self }
    func makeUIView(context: Context) -> UIView {
        let view = UIView()
        let pan = UIPanGestureRecognizer(target: context.coordinator, action: #selector(Coordinator.pan))
        pan.maximumNumberOfTouches = 1
        view.addGestureRecognizer(pan)
        view.addGestureRecognizer(UIPinchGestureRecognizer(target: context.coordinator, action: #selector(Coordinator.pinch)))
        return view
    }

    final class Coordinator: NSObject {
        var surface: TouchSurface
        init(_ s: TouchSurface) { surface = s }

        @objc func pan(_ g: UIPanGestureRecognizer) {
            guard let view = g.view, view.bounds.height > 0 else { return }
            let h = view.bounds.height
            switch g.state {
            case .changed:
                let d = g.translation(in: view)
                g.setTranslation(.zero, in: view)
                surface.onLook(CGSize(width: d.x / h, height: d.y / h), false)
            case .ended:
                let v = g.velocity(in: view)
                surface.onLook(CGSize(width: v.x / h, height: v.y / h), true)
            case .cancelled, .failed: surface.onLook(.zero, true)
            default: break
            }
        }

        @objc func pinch(_ g: UIPinchGestureRecognizer) {
            if g.state == .changed { surface.onPinch(Float(g.scale)); g.scale = 1 }
        }
    }
}

private struct Grid: View {
    var body: some View {
        Canvas { context, size in
            var p = Path()
            for i in 1...2 {
                let x = size.width * CGFloat(i) / 3, y = size.height * CGFloat(i) / 3
                p.move(to: CGPoint(x: x, y: 0)); p.addLine(to: CGPoint(x: x, y: size.height))
                p.move(to: CGPoint(x: 0, y: y)); p.addLine(to: CGPoint(x: size.width, y: y))
            }
            context.stroke(p, with: .color(.white.opacity(0.35)), lineWidth: 0.5)
        }.allowsHitTesting(false)
    }
}

// MARK: Bars

/// The two ways to use the app. Where the phone cannot tell where it is in the room, the second one is locked.
private struct ControlModes: View {
    @ObservedObject var model: CamModel
    var body: some View {
        HStack(spacing: 0) {
            mode("mode_joystick", icon: "dpad", walking: false)
            mode("walk", icon: model.walk == .unsupported ? "lock" : "figure.walk", walking: true).opacity(model.walk == .unsupported ? 0.5 : 1)
        }.padding(3).background(Look.glass, in: Capsule())
    }
    private func mode(_ key: String, icon: String, walking: Bool) -> some View {
        let on = model.walkMode == walking
        return Button { if !on { Haptic.tick(); model.toggleWalk() } } label: {
            Label(text(key), systemImage: icon).font(.system(size: 13, weight: .semibold)).lineLimit(1)
                .foregroundColor(on ? .black : .white).frame(width: 112, height: 34).background(on ? Color.white : .clear, in: Capsule())
        }.accessibilityAddTraits(on ? .isSelected : [])
    }
}

/// Whether the phone knows where it is at this moment.
private struct WalkPill: View {
    let walk: Walk
    var body: some View {
        HStack(spacing: 6) {
            Circle().fill(walk == .on ? Look.green : walk == .lost ? Look.red : Look.amber).frame(width: 7, height: 7)
            Text(text(walk == .on ? "walk_tracking" : walk == .lost ? "walk_lost" : walk == .starting ? "walk_starting" : "standby")).font(.system(size: 12, weight: .medium))
        }.padding(.horizontal, 11).padding(.vertical, 6).background(Look.glass, in: Capsule())
    }
}

/// How far the camera goes up and down with the phone; every tap takes the next size.
private struct WalkScale: View {
    @Binding var scale: Double
    private static let sizes = [0.5, 1, 1.5, 2, 3]
    var body: some View {
        Button { Haptic.tick(); scale = Self.sizes.first { $0 > scale + 0.01 } ?? Self.sizes[0] } label: {
            VStack(spacing: 1) {
                Text(scale.truncatingRemainder(dividingBy: 1) < 0.05 ? "\(Int(scale))×" : String(format: "%.1f×", scale)).font(.system(size: 15, weight: .semibold))
                Text(text("walk_steps")).font(.system(size: 9.5, weight: .medium))
            }.foregroundColor(.white).frame(width: 50, height: 50).background(Look.glass, in: Circle())
        }.accessibilityLabel(text("set_walk"))
    }
}

/// What this phone can do, before anything else. The first time it waits to be read, afterwards it only flashes by.
struct DeviceScanView: View {
    @ObservedObject var model: CamModel
    var body: some View {
        let walks = model.walk != .unsupported
        ScrollView {
            VStack(spacing: 14) {
                Text("Device Scan").font(.system(size: 26, weight: .semibold)).padding(.top, 60)
                Text(UIDevice.current.model).font(.system(size: 14)).foregroundColor(.secondary)
                VStack(alignment: .leading, spacing: 16) {
                    found("Gyro", model.hasGyro ? "scan_gyro" : "scan_no_gyro", model.hasGyro)
                    found("Tilt Sensor", model.hasTilt ? "scan_tilt" : "scan_no_tilt", model.hasTilt)
                    if CamModel.walkOffered {
                        found("ARKit", walks ? "scan_arcore" : "scan_no_arcore", walks)
                        found("LiDAR", WalkTracker.hasLidar ? "scan_lidar" : "scan_no_depth", WalkTracker.hasLidar ? true : nil)
                    }
                }.card()
                VStack(alignment: .leading, spacing: 16) {
                    found("Joystick", "scan_joystick", true)
                    if CamModel.walkOffered { found("AR Walk", walks ? "scan_walk" : "scan_walk_locked", walks) }
                }.card()
                if !model.checkedBefore {
                    Button { model.checked() } label: {
                        Text(text("scan_continue")).font(.system(size: 15, weight: .semibold)).foregroundColor(.black).padding(.horizontal, 20).padding(.vertical, 11).background(Look.amber, in: Capsule())
                    }
                }
            }.padding(.horizontal, 28).frame(maxWidth: .infinity)
        }
        .onTapGesture { if model.checkedBefore { model.checked() } }
        .task {
            guard model.checkedBefore else { return }
            try? await Task.sleep(nanoseconds: 1_300_000_000)
            if model.checking { model.checked() }
        }
    }
    /// One line of it. Nil: neither good nor bad.
    private func found(_ name: String, _ says: String, _ good: Bool?) -> some View {
        HStack(spacing: 12) {
            Image(systemName: good == nil ? "minus" : good == true ? "checkmark" : "xmark").font(.system(size: 15, weight: .semibold))
                .foregroundColor(good == nil ? .secondary : good == true ? Look.green : Look.red).frame(width: 18)
            VStack(alignment: .leading, spacing: 1) {
                Text(name).font(.system(size: 15, weight: .semibold))
                Text(text(says)).font(.system(size: 13)).foregroundColor(.secondary)
            }
        }
    }
}

private extension View {
    func card() -> some View { frame(maxWidth: 328, alignment: .leading).padding(16).background(Color(white: 0.11), in: RoundedRectangle(cornerRadius: 20)) }
}

private struct TopBar: View {
    @ObservedObject var model: CamModel
    let onSettings: () -> Void

    var body: some View {
        let live = model.link == .connected && ![.waitingForGame, .starting, .failed, .noFfmpeg, .unsupported].contains(model.pc)
        HStack {
            HStack(spacing: 6) {
                Circle().fill(live ? Look.green : model.link == .refused || model.link == .outdated ? Look.red : Look.amber).frame(width: 7, height: 7)
                Text(live ? "\(model.fps) fps · \(model.ping) ms" : text(model.link == .connected ? "standby" : "offline")).font(.system(size: 12, weight: .medium)).monospacedDigit()
            }
            .padding(.horizontal, 11).padding(.vertical, 6).background(Look.glass, in: Capsule())
            Spacer(minLength: 4)
            if model.walkMode { WalkPill(walk: model.walk) } else { GyroSwitch(model: model) }
            Spacer(minLength: 4)
            HStack(spacing: 0) {
                // The outline of the picture; every tap takes the next one.
                Button { Haptic.tick(); model.nextShape() } label: {
                    Text(["9:16", "16:9", "1:1", "Auto"][VideoShape.allCases.firstIndex(of: model.settings.shape) ?? 0]).font(.system(size: 13, weight: .semibold)).frame(minWidth: 44, minHeight: 44)
                }.foregroundColor(.white).accessibilityLabel(text("set_shape"))
                Button(action: onSettings) { Image(systemName: "gearshape").font(.system(size: 20)).frame(width: 44, height: 44) }
                    .foregroundColor(.white).accessibilityLabel(text("settings"))
            }
        }.padding(.horizontal, 12)
    }
}

/// Whether moving the phone turns and tilts the camera.
private struct GyroSwitch: View {
    @ObservedObject var model: CamModel
    var body: some View {
        Button { Haptic.tick(); model.toggleGyro() } label: {
            HStack(spacing: 4) {
                Image(systemName: "gyroscope").font(.system(size: 14, weight: .medium))
                Text(text(model.gyroOn ? "gyro_on" : "gyro_off")).font(.system(size: 12, weight: .semibold)).fixedSize()
            }
            .foregroundColor(model.gyroOn ? .black : .white).padding(.horizontal, 10).padding(.vertical, 7)
            .background(model.gyroOn ? Look.amber : Look.glass, in: Capsule()).frame(minHeight: 44).contentShape(Rectangle())
        }.opacity(model.hasGyro ? 1 : 0.4).accessibilityAddTraits(model.gyroOn ? .isSelected : [])
    }
}

/// Says what is missing before the shot can start, and what to do about it.
private struct Message: View {
    @ObservedObject var model: CamModel

    private var note: String? {
        switch model.note {
        case .saved: "note_saved"
        case .saveFailed: "note_save_failed"
        case .freecamOn: model.traits.tilts ? "note_freecam_on" : "note_freecam_on_picture"
        case .noGyro: "note_no_gyro"
        case .noTilt: "note_no_tilt"
        case .heldOddly: "note_held_oddly"
        case .freecamFirst: offer ? nil : "note_freecam_first"
        case .calibrated: "note_calibrated"
        case .calibrationFailed: "note_calibration_failed"
        case .trackLost: "note_track_lost"
        case .walkOn: "note_walk_on"
        case .walkLost: "note_walk_lost"
        case .walkFailed: "note_walk_failed"
        case .noWalk: "note_no_walk"
        case nil: nil
        }
    }

    /// The way in: the text above it already says that the freecam comes first.
    private var offer: Bool { model.link == .connected && !model.calibrating && (model.pc == .freecamOff || model.pc == .freecamMissing) }

    private var problem: String? {
        switch model.link {
        case .refused: return "msg_refused"
        case .outdated: return "msg_outdated"
        case .unreachable: return "msg_unreachable"
        case .connecting: return "msg_connecting"
        case .connected: break
        }
        if model.calibrating { return "msg_calibrating" }
        switch model.pc {
        case .waitingForGame: return "msg_no_game"
        case .starting: return "msg_starting"
        case .failed: return "msg_failed"
        case .noFfmpeg: return "msg_no_ffmpeg"
        case .unsupported: return "msg_pc_unsupported"
        case .freecamOff: return "msg_freecam_off"
        case .freecamChecking: return model.scan.step == "keys" ? "msg_scan_keys" : model.scan.step == "features" ? "msg_scan_features" : "msg_scan_look"
        case .freecamMissing: return "msg_freecam_missing"
        case .inputOff: return "msg_input_off"
        case .notFocused: return "msg_not_focused"
        case .ready: return model.tracking == .picking ? "msg_track_pick" : model.tracking == .searching ? "msg_track_searching" : nil
        }
    }

    var body: some View {
        if let key = note ?? problem {
            let scanning = note == nil && model.link == .connected && model.pc == .freecamChecking && !model.calibrating
            VStack(spacing: 4) {
                if scanning { Text(text("processing")).font(.system(size: 15, weight: .semibold)).foregroundColor(Look.amber) }
                if model.note == .freecamOn { Features(traits: model.traits) }
                Text(text(key, model.pairing?.name ?? "PC")).font(.system(size: 14, weight: .medium)).multilineTextAlignment(.center)
                if scanning {
                    ProgressView(value: model.scan.part).tint(Look.amber).frame(width: 220).padding(.top, 10)
                    if !model.scan.keys.isEmpty { Text(model.scan.keys).font(.system(size: 17, weight: .semibold)).padding(.top, 6) }
                    quiet("scan_cancel") { model.cancelScan() }
                }
                if note == nil, offer {
                    Button(text(model.pc == .freecamMissing ? "freecam_again" : "freecam_enter")) { model.enterFreecam() }.font(.system(size: 15, weight: .semibold)).foregroundColor(.black)
                        .padding(.horizontal, 20).padding(.vertical, 11).background(Look.amber, in: Capsule()).padding(.top, 6)
                    quiet("freecam_check") { model.checkFreecam() }
                    if model.pc == .freecamMissing { quiet("freecam_trust") { model.trustFreecam() } }
                }
                if note == nil, model.link != .connected, model.link != .connecting {
                    Button(text("scan_again")) { model.forget() }.font(.system(size: 14, weight: .semibold)).foregroundColor(Look.amber).padding(10)
                }
            }
            .padding(.horizontal, 18).padding(.vertical, 12).background(.ultraThinMaterial, in: RoundedRectangle(cornerRadius: 18, style: .continuous))
            .frame(maxWidth: 340).padding(.horizontal, 24).allowsHitTesting(model.tracking != .picking)
        }
    }

    /// A second choice: only words.
    private func quiet(_ key: String, _ action: @escaping () -> Void) -> some View {
        Button(text(key), action: action).font(.system(size: 14, weight: .medium)).foregroundColor(.white).padding(10)
    }
}

/// What this game's freecam can do, as the scan found out.
private struct Features: View {
    let traits: Traits
    var body: some View {
        Text(traits.keys.isEmpty ? "Freecam On" : "Freecam On · \(traits.keys)").font(.system(size: 15, weight: .semibold))
        HStack(spacing: 6) {
            chip("tilt", traits.tilts)
            chip("slow", true)
            chip("fast", traits.faster)
        }.padding(.vertical, 6)
    }
    private func chip(_ key: String, _ has: Bool) -> some View {
        Text((has ? "✓ " : "✕ ") + text(key)).font(.system(size: 13, weight: .medium)).foregroundColor(has ? .white : .secondary)
            .padding(.horizontal, 10).padding(.vertical, 5).background(has ? Look.green.opacity(0.25) : .white.opacity(0.12), in: Capsule())
    }
}

private struct Modes: View {
    @ObservedObject var model: CamModel
    var body: some View {
        HStack(spacing: 0) {
            ForEach([false, true], id: \.self) { photo in
                let on = model.photoMode == photo
                Button(text(photo ? "mode_photo" : "mode_live")) {
                    Haptic.tick()
                    withAnimation(.spring(response: 0.35, dampingFraction: 0.9)) { model.photoMode = photo }
                }
                .font(.system(size: 13, weight: on ? .semibold : .medium)).foregroundColor(on ? Look.amber : .white)
                .padding(.horizontal, 10).padding(.vertical, 9).accessibilityAddTraits(on ? .isSelected : [])
            }
        }
    }
}

/// The phone itself turns the camera, so one joystick is enough: it flies. Without the gyro a second one turns the camera.
/// In the middle is what the mode is about: flying, or the shutter.
private struct Controls: View {
    @ObservedObject var model: CamModel

    var body: some View {
        GeometryReader { g in
            let size = min(104, (g.size.width - 114) / 2)
            let dim = model.armed ? 1 : 0.4, turning = model.tracking.rawValue < Tracking.following.rawValue ? dim : 0.4 // otherwise the PC turns it
            let center = Button { Haptic.tick(); model.center() } label: { ToolFace(icon: "scope", key: "center", on: false) }.frame(width: 74).opacity(turning)
            if model.gyroOn {
                ZStack {
                    stick("move", model.photoMode ? size : 108, model.move).opacity(dim).frame(maxWidth: .infinity, alignment: model.photoMode ? .leading : .center)
                    if model.photoMode { Shutter { model.shutter() }.opacity(dim) }
                    center.frame(maxWidth: .infinity, alignment: .trailing)
                }.padding(.horizontal, 14).frame(height: g.size.height)
            } else {
                HStack {
                    stick("move", size, model.move).opacity(dim)
                    Spacer(minLength: 0)
                    if model.photoMode { Shutter { model.shutter() }.opacity(dim) } else { center }
                    Spacer(minLength: 0)
                    stick("look", size, model.turn).opacity(turning)
                }.padding(.horizontal, 14).frame(height: g.size.height)
            }
        }.frame(height: 126)
    }

    private func stick(_ key: String, _ size: CGFloat, _ onMove: @escaping (Float, Float) -> Void) -> some View {
        VStack(spacing: 3) {
            Joystick(name: text(key), size: size, onMove: onMove)
            Text(text(key)).font(.system(size: 11, weight: .medium)).foregroundColor(.white.opacity(0.7))
        }
    }
}

/// The last photo that arrived; a tap opens the library.
private struct LastShot: View {
    @ObservedObject var model: CamModel
    @Environment(\.openURL) private var openURL

    var body: some View {
        Button { if let photos = URL(string: "photos-redirect://") { openURL(photos) } } label: {
            Group { if let t = model.thumbnail { Image(uiImage: t).resizable().scaledToFill() } else { Color.white.opacity(0.12) } }
                .overlay { if let t = model.transfer { ZStack { Color.black.opacity(0.7); Text("\(Int(t * 100))%").font(.system(size: 13, weight: .semibold)).foregroundColor(.white) } } }
                .frame(width: 52, height: 52).clipShape(RoundedRectangle(cornerRadius: 9, style: .continuous))
        }.disabled(model.thumbnail == nil).accessibilityLabel(text("last_shot"))
    }
}

/// The looks for a photo, side by side on a small scene: an evening on the road.
private struct Looks: View {
    @Binding var chosen: PhotoLook

    var body: some View {
        ScrollViewReader { row in
            ScrollView(.horizontal, showsIndicators: false) {
                HStack(alignment: .top, spacing: 8) {
                    ForEach(PhotoLook.allCases, id: \.self) { look in
                        let on = look == chosen
                        Button { Haptic.tick(); chosen = look } label: {
                            VStack(spacing: 5) {
                                scene(look).frame(width: 54, height: 54).clipShape(RoundedRectangle(cornerRadius: 12, style: .continuous))
                                    .overlay(RoundedRectangle(cornerRadius: 12, style: .continuous).strokeBorder(on ? Look.amber : .white.opacity(0.3), lineWidth: on ? 2.5 : 1))
                                Text(look.title).font(.system(size: 10, weight: .medium)).foregroundColor(on ? Look.amber : .white.opacity(0.85)).multilineTextAlignment(.center)
                            }.frame(width: 62)
                        }.accessibilityAddTraits(on ? .isSelected : [])
                    }
                }.padding(.horizontal, 12)
            }.onAppear { row.scrollTo(chosen, anchor: .center) }
        }
    }

    private func scene(_ look: PhotoLook) -> some View {
        Canvas { c, size in
            let w = size.width, h = size.height
            c.fill(Path(CGRect(origin: .zero, size: size)), with: .color(look.colour(0.44, 0.66, 0.84)))
            c.fill(Path(ellipseIn: CGRect(x: w * 0.56, y: h * 0.14, width: w * 0.32, height: w * 0.32)), with: .color(look.colour(0.95, 0.71, 0.36)))
            c.fill(Path(ellipseIn: CGRect(x: -w * 0.3, y: h * 0.45, width: w * 1.1, height: h * 0.6)), with: .color(look.colour(0.31, 0.5, 0.26)))
            c.fill(Path(CGRect(x: 0, y: h * 0.74, width: w, height: h * 0.26)), with: .color(look.colour(0.36, 0.36, 0.38)))
            c.fill(Path(roundedRect: CGRect(x: w * 0.22, y: h * 0.58, width: w * 0.52, height: h * 0.2), cornerRadius: w * 0.07), with: .color(look.colour(0.78, 0.25, 0.18)))
            for x in [CGFloat(0.28), 0.55] { c.fill(Path(ellipseIn: CGRect(x: w * x, y: h * 0.72, width: w * 0.14, height: w * 0.14)), with: .color(look.colour(0.12, 0.12, 0.13))) }
        }
    }
}

// MARK: Controls

/// The knob stays under the finger and springs back on release.
private struct Joystick: View {
    let name: String, size: CGFloat
    let onMove: (Float, Float) -> Void
    @State private var knob = CGSize.zero
    @GestureState private var touching = false

    var body: some View {
        let reach = size * 0.32
        ZStack {
            Circle().fill(Look.glass).overlay(Circle().fill(.white.opacity(0.1))).overlay(Circle().stroke(.white.opacity(0.22)))
            Circle().fill(.white.opacity(0.92)).frame(width: size * 0.4, height: size * 0.4).offset(knob)
        }
        .frame(width: size, height: size).contentShape(Circle())
        .gesture(DragGesture(minimumDistance: 0).updating($touching) { _, on, _ in on = true }.onChanged { g in
            let k = min(1, reach / max(hypot(g.translation.width, g.translation.height), 0.001))
            knob = CGSize(width: g.translation.width * k, height: g.translation.height * k)
            onMove(Float(knob.width / reach), Float(-knob.height / reach))
        })
        // Also runs when the system takes the touch away, unlike onEnded.
        .onChange(of: touching) { on in
            guard !on else { return }
            onMove(0, 0)
            withAnimation(.spring(response: 0.3, dampingFraction: 0.75)) { knob = .zero }
        }
        .accessibilityLabel(name)
    }
}

/// Waits for a tap on something, or for a box drawn around it. Answers from the middle, in heights of the picture.
private struct ObjectPicker: View {
    let onPick: (CGPoint, CGSize) -> Void
    @State private var drawn: CGRect?

    var body: some View {
        GeometryReader { g in
            ZStack(alignment: .topLeading) {
                Color.black.opacity(0.25)
                if let r = drawn { Rectangle().stroke(Look.amber, lineWidth: 2).frame(width: r.width, height: r.height).offset(x: r.minX, y: r.minY) }
            }
            .contentShape(Rectangle())
            .gesture(DragGesture(minimumDistance: 0).onChanged { d in
                guard drawn != nil || hypot(d.translation.width, d.translation.height) > 10 else { return }
                drawn = CGRect(x: min(d.startLocation.x, d.location.x), y: min(d.startLocation.y, d.location.y), width: abs(d.translation.width), height: abs(d.translation.height))
            }.onEnded { d in
                let r = drawn ?? CGRect(origin: d.startLocation, size: .zero), h = max(g.size.height, 1)
                drawn = nil
                Haptic.press()
                onPick(CGPoint(x: (r.midX - g.size.width / 2) / h, y: (r.midY - g.size.height / 2) / h), CGSize(width: r.width / h, height: r.height / h))
            })
        }.accessibilityLabel(text("track_pick"))
    }
}

/// Four corners around what the camera follows, like the focus frame of a camera. White while it is out of sight.
private struct TrackMark: View {
    let mark: Mark

    var body: some View {
        Canvas { context, size in
            let c = CGPoint(x: size.width / 2 + mark.x * size.height, y: size.height / 2 + mark.y * size.height)
            let w = max(mark.w * size.height / 2, 16), h = max(mark.h * size.height / 2, 16), arm = min(w, h, 18)
            var p = Path()
            for sx in [CGFloat(-1), 1] {
                for sy in [CGFloat(-1), 1] {
                    let corner = CGPoint(x: c.x + w * sx, y: c.y + h * sy)
                    p.move(to: CGPoint(x: corner.x - arm * sx, y: corner.y)); p.addLine(to: corner)
                    p.addLine(to: CGPoint(x: corner.x, y: corner.y - arm * sy))
                }
            }
            context.stroke(p, with: .color(mark.searching ? .white.opacity(0.6) : Look.amber), style: StrokeStyle(lineWidth: 2.5, lineCap: .round, lineJoin: .round))
        }.allowsHitTesting(false)
    }
}

/// Reports while a finger is down on it.
private struct Hold: ViewModifier {
    let label: String
    let onHold: (Bool) -> Void
    @GestureState private var touching = false

    func body(content: Content) -> some View {
        content.opacity(touching ? 0.6 : 1).contentShape(Rectangle())
            .gesture(DragGesture(minimumDistance: 0).updating($touching) { _, on, _ in on = true })
            .onChange(of: touching, perform: onHold)
            .accessibilityLabel(label).accessibilityAddTraits(.isButton)
    }
}

/// Raises and lowers the camera while held.
private struct Lift: View {
    let onLift: (Float) -> Void
    var body: some View {
        VStack(spacing: 0) {
            half("chevron.up", "rise", 1)
            half("chevron.down", "sink", -1)
        }.background(Look.glass, in: Capsule()).overlay(Capsule().stroke(.white.opacity(0.22)))
    }
    private func half(_ icon: String, _ key: String, _ z: Float) -> some View {
        Image(systemName: icon).font(.system(size: 18, weight: .semibold)).foregroundColor(.white).frame(width: 46, height: 52)
            .modifier(Hold(label: text(key)) { onLift($0 ? z : 0) })
    }
}

private struct Shutter: View {
    let onTap: () -> Void

    private struct Press: ButtonStyle {
        func makeBody(configuration: Configuration) -> some View {
            configuration.label.scaleEffect(configuration.isPressed ? 0.92 : 1).animation(.easeOut(duration: 0.1), value: configuration.isPressed)
        }
    }

    var body: some View {
        Button { Haptic.press(); onTap() } label: {
            ZStack {
                Circle().stroke(.white, lineWidth: 4).frame(width: 70, height: 70)
                Circle().fill(.white).frame(width: 60, height: 60)
            }.frame(width: 74, height: 74).contentShape(Circle())
        }
        .buttonStyle(Press()).accessibilityLabel(text("take_photo"))
    }
}

private struct RoundButton: View {
    let icon: String, label: String, on: Bool
    let action: () -> Void
    var body: some View {
        Button { Haptic.tick(); action() } label: {
            VStack(spacing: 1) {
                Image(systemName: icon).font(.system(size: 17, weight: .medium)).frame(height: 21)
                Text(label).font(.system(size: 9.5, weight: .medium)).lineLimit(1)
            }
            .foregroundColor(on ? .black : .white).frame(width: 50, height: 50).background(on ? Look.amber : Look.glass, in: Circle())
        }.accessibilityLabel(label).accessibilityAddTraits(on ? .isSelected : [])
    }
}

private struct ToolFace: View {
    let icon: String, key: String, on: Bool
    var body: some View {
        VStack(spacing: 5) {
            Image(systemName: icon).font(.system(size: 18, weight: .medium)).foregroundColor(on ? .black : .white)
                .frame(width: 46, height: 46).background(on ? Look.amber : .white.opacity(0.14), in: Circle())
            Text(text(key)).font(.system(size: 11, weight: .medium)).lineLimit(1).minimumScaleFactor(0.7).foregroundColor(on ? Look.amber : .white.opacity(0.85))
        }.frame(maxWidth: .infinity)
    }
}

/// Effects and the rarer controls, one tap away so that they do not cover the picture.
private struct Tray: View {
    @ObservedObject var model: CamModel

    var body: some View {
        VStack(spacing: 8) {
            HStack(spacing: 0) {
                ForEach(Shake.allCases, id: \.self) { kind in
                    let on = model.shake == kind
                    Button { Haptic.tick(); model.shake = kind } label: {
                        Text(text(["shake_off", "shake_hand", "shake_walk", "shake_car"][kind.rawValue])).font(.system(size: 12, weight: .semibold))
                            .foregroundColor(on ? .black : .white).frame(maxWidth: .infinity).padding(.vertical, 10)
                            .background(on ? Look.amber : .clear, in: Capsule()).contentShape(Capsule())
                    }.accessibilityAddTraits(on ? .isSelected : [])
                }
            }.padding(3).background(.white.opacity(0.1), in: Capsule())
            HStack(spacing: 0) {
                if model.photoMode, !model.gyroOn { tap("scope", "center") { model.center() } }
                tap("arrow.left.and.right.square", "dolly", on: model.dolly) { model.dolly.toggle() }
                tap("level", "stabilizer", on: model.settings.steady) { model.settings.steady.toggle() }
                tap("grid", "grid", on: model.settings.grid) { model.settings.grid.toggle() }
                tap("video", "freecam", on: model.armed) { model.toggleFreecam() }
            }
        }.padding(8).background(.ultraThinMaterial, in: RoundedRectangle(cornerRadius: 24, style: .continuous))
    }

    private func tap(_ icon: String, _ key: String, on: Bool = false, _ action: @escaping () -> Void) -> some View {
        Button { Haptic.tick(); action() } label: { ToolFace(icon: icon, key: key, on: on) }.accessibilityAddTraits(on ? .isSelected : [])
    }
}
