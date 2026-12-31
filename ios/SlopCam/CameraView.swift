import AVFoundation
import SwiftUI

/// Always upright, like filming for a phone screen: the picture on top, the controls under the thumb.
struct CameraView: View {
    @ObservedObject var model: CamModel
    @State private var tray = false
    @State private var wheel = false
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
                TouchSurface(onLook: model.look, onPinch: { model.pinch(by: $0) }).frame(width: full.width, height: full.height).allowsHitTesting(model.tracking != .picking)
                Group {
                    if model.tracking == .picking { ObjectPicker(onPick: model.pick) } else if let mark = model.mark { TrackMark(mark: mark) }
                }
                .frame(width: height * model.aspect, height: height).clipped().padding(.top, top)
            }
            .frame(width: full.width, height: full.height, alignment: .top).ignoresSafeArea()

            VStack(spacing: 0) {
                TopBar(model: model) { settingsOpen = true }.frame(height: topBar)
                Message(model: model).padding(.top, 12)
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

    @ViewBuilder private var flying: some View {
        if tray {
            Tray(model: model).padding(.horizontal, 10).padding(.bottom, 10).transition(.move(edge: .bottom).combined(with: .opacity))
        } else {
            HStack(alignment: .bottom) {
                let free = model.tracking.rawValue < Tracking.following.rawValue // otherwise the PC steers
                Steer(onSteer: model.steer).opacity(model.armed && free ? 1 : 0.4)
                Spacer()
                VStack(spacing: 10) {
                    RoundButton(icon: "viewfinder", label: text(model.tracking == .off ? "track" : "track_stop"), on: model.tracking != .off) { model.toggleTracking() }
                    Lift(onLift: model.lift)
                }.opacity(model.armed ? 1 : 0.4)
            }.padding(.horizontal, 12).padding(.bottom, 10).transition(.opacity)
        }
        ZStack(alignment: .bottom) {
            if !wheel {
                HStack {
                    RoundButton(icon: model.gyroOn ? "gyroscope" : "hand.draw", label: text(model.gyroOn ? "gyro_on" : "gyro_off"), on: model.gyroOn) { model.toggleGyro() }
                        .opacity(model.hasGyro ? 1 : 0.4)
                    Spacer()
                    RoundButton(icon: "sparkles", label: text("tools"), on: tray || model.shake != .off || model.dolly || model.slow) {
                        withAnimation(.spring(response: 0.3, dampingFraction: 1)) { tray.toggle() }
                    }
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

private struct TopBar: View {
    @ObservedObject var model: CamModel
    let onSettings: () -> Void

    var body: some View {
        let live = model.link == .connected && ![.waitingForGame, .starting, .failed, .noFfmpeg, .unsupported].contains(model.pc)
        ZStack {
            HStack(spacing: 6) {
                Circle().fill(live ? Look.green : model.link == .refused || model.link == .outdated ? Look.red : Look.amber).frame(width: 7, height: 7)
                Text(live ? "\(model.fps) fps · \(model.ping) ms" : text(model.link == .connected ? "standby" : "offline")).font(.system(size: 12, weight: .medium)).monospacedDigit()
            }
            .padding(.horizontal, 11).padding(.vertical, 6).background(Look.glass, in: Capsule()).frame(maxWidth: .infinity, alignment: .leading)
            if !model.photoMode || model.recordingSince != nil {
                TimelineView(.periodic(from: .now, by: 0.25)) { t in
                    let s = model.recordingSince.map { max(0, Int(t.date.timeIntervalSince($0))) } ?? 0
                    Text(String(format: "%02d:%02d:%02d", s / 3600, s / 60 % 60, s % 60)).font(.system(size: 15, weight: .medium)).monospacedDigit()
                        .padding(.horizontal, 8).padding(.vertical, 4)
                        .background(model.recordingSince != nil ? Look.red : Look.glass, in: RoundedRectangle(cornerRadius: 5))
                }
            }
            HStack(spacing: 0) {
            // The outline of the picture; every tap takes the next one.
            Button { Haptic.tick(); model.nextShape() } label: {
                Text(["9:16", "16:9", "1:1", "Auto"][VideoShape.allCases.firstIndex(of: model.settings.shape) ?? 0]).font(.system(size: 13, weight: .semibold)).frame(minWidth: 44, minHeight: 44)
            }.foregroundColor(.white).accessibilityLabel(text("set_shape"))
            Button(action: onSettings) { Image(systemName: "gearshape").font(.system(size: 20)).frame(width: 44, height: 44) }
                .foregroundColor(.white).accessibilityLabel(text("settings"))
            }.frame(maxWidth: .infinity, alignment: .trailing)
        }.padding(.horizontal, 12)
    }
}

/// Says what is missing before the shot can start, and what to do about it.
private struct Message: View {
    @ObservedObject var model: CamModel

    private var note: String? {
        switch model.note {
        case .saved: "note_saved"
        case .saveFailed: "note_save_failed"
        case .recordFailed: "note_record_failed"
        case .noGyro: "note_no_gyro"
        case .noTilt: "note_no_tilt"
        case .heldOddly: "note_held_oddly"
        case .freecamFirst: offer ? nil : "note_freecam_first"
        case .calibrated: "note_calibrated"
        case .calibrationFailed: "note_calibration_failed"
        case .trackLost: "note_track_lost"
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
        case .freecamChecking: return "msg_freecam_checking"
        case .freecamMissing: return "msg_freecam_missing"
        case .inputOff: return "msg_input_off"
        case .notFocused: return "msg_not_focused"
        case .ready: return model.tracking == .picking ? "msg_track_pick" : model.tracking == .searching ? "msg_track_searching" : nil
        }
    }

    var body: some View {
        if let key = note ?? problem {
            VStack(spacing: 4) {
                Text(text(key, model.pairing?.name ?? "PC")).font(.system(size: 14, weight: .medium)).multilineTextAlignment(.center)
                if note == nil, offer {
                    Button(text("freecam_enter")) { model.enterFreecam() }.font(.system(size: 15, weight: .semibold)).foregroundColor(.black)
                        .padding(.horizontal, 20).padding(.vertical, 11).background(Look.amber, in: Capsule()).padding(.top, 6)
                    if model.pc == .freecamMissing { Button(text("freecam_trust")) { model.trustFreecam() }.font(.system(size: 14, weight: .medium)).foregroundColor(.white).padding(10) }
                }
                if note == nil, model.link != .connected, model.link != .connecting {
                    Button(text("scan_again")) { model.forget() }.font(.system(size: 14, weight: .semibold)).foregroundColor(Look.amber).padding(10)
                }
            }
            .padding(.horizontal, 18).padding(.vertical, 12).background(.ultraThinMaterial, in: RoundedRectangle(cornerRadius: 18, style: .continuous))
            .frame(maxWidth: 340).padding(.horizontal, 24).allowsHitTesting(model.tracking != .picking)
        }
    }
}

private struct Modes: View {
    @ObservedObject var model: CamModel
    var body: some View {
        HStack(spacing: 0) {
            ForEach([false, true], id: \.self) { photo in
                let on = model.photoMode == photo
                Button(text(photo ? "mode_photo" : "mode_video")) {
                    Haptic.tick()
                    withAnimation(.spring(response: 0.35, dampingFraction: 0.9)) { model.photoMode = photo }
                }
                .font(.system(size: 13, weight: on ? .semibold : .medium)).foregroundColor(on ? Look.amber : .white)
                .padding(.horizontal, 10).padding(.vertical, 9).accessibilityAddTraits(on ? .isSelected : [])
            }
        }.disabled(model.recordingSince != nil)
    }
}

/// Video: last shot, joystick, record button. Photo: last shot, shutter in the middle, joystick on the right.
private struct Controls: View {
    @ObservedObject var model: CamModel
    @Environment(\.openURL) private var openURL

    var body: some View {
        GeometryReader { g in
            let middle = g.size.width / 2, edge = max(g.size.width * 0.155, 54), y = g.size.height / 2
            Button { if let photos = URL(string: "photos-redirect://") { openURL(photos) } } label: {
                Group { if let t = model.thumbnail { Image(uiImage: t).resizable().scaledToFill() } else { Color.white.opacity(0.12) } }
                    .overlay { if let t = model.transfer { ZStack { Color.black.opacity(0.7); Text("\(Int(t * 100))%").font(.system(size: 13, weight: .semibold)).foregroundColor(.white) } } }
                    .frame(width: 52, height: 52).clipShape(RoundedRectangle(cornerRadius: 9, style: .continuous))
            }
            .disabled(model.thumbnail == nil).accessibilityLabel(text("last_shot")).position(x: edge, y: y)
            Joystick(onMove: model.move).opacity(model.armed ? 1 : 0.4).scaleEffect(model.photoMode ? 0.82 : 1).position(x: model.photoMode ? g.size.width - edge : middle, y: y)
            Shutter(photo: model.photoMode, recording: model.recordingSince != nil) { model.shutter() }.opacity(model.armed || model.recordingSince != nil ? 1 : 0.4)
                .position(x: model.photoMode ? middle : g.size.width - edge, y: y)
        }.frame(height: 124)
    }
}

// MARK: Controls

/// Moves the camera through the scene. The knob stays under the finger and springs back on release.
private struct Joystick: View {
    let onMove: (Float, Float) -> Void
    @State private var knob = CGSize.zero
    @GestureState private var touching = false
    private let size: CGFloat = 112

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
        .accessibilityLabel(text("move"))
    }
}

/// A steering wheel laid flat: the further from the middle, the tighter the bend. Springs back to straight ahead.
private struct Steer: View {
    let onSteer: (Float) -> Void
    @State private var knob: CGFloat = 0
    @GestureState private var touching = false
    private let width: CGFloat = 164, height: CGFloat = 52

    var body: some View {
        let reach = (width - height) / 2
        ZStack {
            HStack {
                Image(systemName: "arrow.turn.up.left"); Spacer(); Image(systemName: "arrow.turn.up.right")
            }.font(.system(size: 16, weight: .medium)).foregroundColor(.white.opacity(0.8)).padding(.horizontal, 14)
            Circle().fill(.white.opacity(0.92)).frame(width: 40, height: 40).offset(x: knob)
        }
        .frame(width: width, height: height).background(Look.glass, in: Capsule()).overlay(Capsule().stroke(.white.opacity(0.22))).contentShape(Capsule())
        .gesture(DragGesture(minimumDistance: 0).updating($touching) { _, on, _ in on = true }.onChanged { g in
            knob = min(max(g.location.x - width / 2, -reach), reach)
            onSteer(Float(knob / reach))
        })
        .onChange(of: touching) { on in
            guard !on else { return }
            onSteer(0)
            withAnimation(.spring(response: 0.25, dampingFraction: 0.8)) { knob = 0 }
        }
        .accessibilityLabel(text("steer"))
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

/// White for photos. For video, red, and it turns into a square while recording.
private struct Shutter: View {
    let photo: Bool, recording: Bool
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
                RoundedRectangle(cornerRadius: recording ? 7 : 30, style: .continuous).fill(photo ? .white : Look.red)
                    .frame(width: recording ? 30 : 60, height: recording ? 30 : 60)
            }.frame(width: 74, height: 74).contentShape(Circle()).animation(.spring(response: 0.3, dampingFraction: 0.85), value: recording)
        }
        .buttonStyle(Press()).accessibilityLabel(text(photo ? "take_photo" : recording ? "stop" : "record"))
    }
}

private struct RoundButton: View {
    let icon: String, label: String, on: Bool
    let action: () -> Void
    var body: some View {
        Button { Haptic.tick(); action() } label: {
            Image(systemName: icon).font(.system(size: 19, weight: .medium)).foregroundColor(on ? .black : .white)
                .frame(width: 46, height: 46).background(on ? Look.amber : Look.glass, in: Circle())
        }.accessibilityLabel(label).accessibilityAddTraits(on ? .isSelected : [])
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
                tap("scope", "center") { model.center() }
                tap("bolt", "hit") { model.hit() }
                tap("arrow.left.and.right.square", "dolly", on: model.dolly) { model.dolly.toggle() }
                tap("grid", "grid", on: model.settings.grid) { model.settings.grid.toggle() }
                tap("video", "freecam", on: model.armed) { model.toggleFreecam() }
            }
            HStack(spacing: 0) {
                tap("rectangle.portrait.rotate", "follow_tilt", on: model.settings.followRoll && model.hasTilt) { model.toggleTilt() }
                hold("rotate.left", "roll_left", -1)
                hold("rotate.right", "roll_right", 1)
                tap("level", "level") { model.straighten() }
                tap("tortoise", "slow", on: model.slow) { model.slow.toggle() }
            }
        }.padding(8).background(.ultraThinMaterial, in: RoundedRectangle(cornerRadius: 24, style: .continuous))
    }

    private func face(_ icon: String, _ key: String, _ on: Bool) -> some View {
        VStack(spacing: 5) {
            Image(systemName: icon).font(.system(size: 18, weight: .medium)).foregroundColor(on ? .black : .white)
                .frame(width: 46, height: 46).background(on ? Look.amber : .white.opacity(0.14), in: Circle())
            Text(text(key)).font(.system(size: 11, weight: .medium)).lineLimit(1).minimumScaleFactor(0.7).foregroundColor(on ? Look.amber : .white.opacity(0.85))
        }.frame(maxWidth: .infinity)
    }
    private func tap(_ icon: String, _ key: String, on: Bool = false, _ action: @escaping () -> Void) -> some View {
        Button { Haptic.tick(); action() } label: { face(icon, key, on) }.accessibilityAddTraits(on ? .isSelected : [])
    }
    private func hold(_ icon: String, _ key: String, _ direction: Double) -> some View {
        face(icon, key, false).modifier(Hold(label: text(key)) { model.tilt($0 ? direction : 0) })
    }
}
