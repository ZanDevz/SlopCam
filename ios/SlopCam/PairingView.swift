import AVFoundation
import SwiftUI

/// The first screen: point the phone at the QR code in the PC window.
struct PairingView: View {
    let onPaired: (Pairing) -> Void
    @State private var allowed = AVCaptureDevice.authorizationStatus(for: .video) == .authorized
    @State private var wrongCode = false
    @Environment(\.openURL) private var openURL

    var body: some View {
        ZStack {
            if allowed {
                Scanner { code in
                    if let p = Pairing(link: code) { onPaired(p) } else { wrongCode = true }
                }.ignoresSafeArea()
                GeometryReader { g in
                    let side = min(g.size.width, g.size.height) * 0.62
                    let frame = RoundedRectangle(cornerRadius: 28, style: .continuous)
                    Rectangle().fill(.black.opacity(0.55)).overlay(frame.frame(width: side, height: side).blendMode(.destinationOut)).compositingGroup()
                    frame.stroke(Look.amber, lineWidth: 3).frame(width: side, height: side).position(x: g.size.width / 2, y: g.size.height / 2)
                }.ignoresSafeArea()
            }
            VStack(spacing: 6) {
                Text(text("app_name")).font(.system(size: 28, weight: .semibold))
                Text(text("pair_title"))
                Spacer()
                if allowed {
                    Text(text(wrongCode ? "pair_wrong" : "pair_hint")).foregroundColor(wrongCode ? Look.amber : .white)
                } else {
                    Text(text("pair_permission")).foregroundColor(.secondary).padding(.bottom, 10)
                    Button(text("pair_allow"), action: ask).font(.headline).foregroundColor(.black)
                        .padding(.horizontal, 26).padding(.vertical, 14).background(Look.amber, in: Capsule())
                }
            }.multilineTextAlignment(.center).padding(28)
        }.onAppear(perform: ask)
    }

    private func ask() {
        if AVCaptureDevice.authorizationStatus(for: .video) == .denied, let settings = URL(string: UIApplication.openSettingsURLString) { openURL(settings); return }
        AVCaptureDevice.requestAccess(for: .video) { ok in DispatchQueue.main.async { allowed = ok } }
    }
}

/// The live camera, reading QR codes.
private struct Scanner: UIViewRepresentable {
    let onCode: (String) -> Void

    func makeCoordinator() -> Coordinator { Coordinator(onCode) }

    func makeUIView(context: Context) -> Preview {
        let view = Preview()
        let session = context.coordinator.session
        view.layerForVideo.session = session
        view.layerForVideo.videoGravity = .resizeAspectFill
        guard let camera = AVCaptureDevice.default(for: .video), let input = try? AVCaptureDeviceInput(device: camera), session.canAddInput(input) else { return view }
        session.addInput(input)
        let output = AVCaptureMetadataOutput()
        guard session.canAddOutput(output) else { return view }
        session.addOutput(output)
        output.setMetadataObjectsDelegate(context.coordinator, queue: .main)
        output.metadataObjectTypes = [.qr]
        context.coordinator.queue.async { session.startRunning() } // blocks for a moment
        return view
    }

    func updateUIView(_ view: Preview, context: Context) {}
    static func dismantleUIView(_ view: Preview, coordinator: Coordinator) { coordinator.queue.async { coordinator.session.stopRunning() } }

    final class Preview: UIView {
        override class var layerClass: AnyClass { AVCaptureVideoPreviewLayer.self }
        var layerForVideo: AVCaptureVideoPreviewLayer { layer as! AVCaptureVideoPreviewLayer } // set by layerClass above
    }

    final class Coordinator: NSObject, AVCaptureMetadataOutputObjectsDelegate {
        let session = AVCaptureSession()
        let queue = DispatchQueue(label: "cam-scanner")
        private let onCode: (String) -> Void
        init(_ onCode: @escaping (String) -> Void) { self.onCode = onCode }
        func metadataOutput(_ output: AVCaptureMetadataOutput, didOutput objects: [AVMetadataObject], from connection: AVCaptureConnection) {
            if let code = (objects.first as? AVMetadataMachineReadableCodeObject)?.stringValue { onCode(code) }
        }
    }
}
