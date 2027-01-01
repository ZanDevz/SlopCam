import SwiftUI

@main
struct SlopCamApp: App {
    @StateObject private var model = CamModel()
    @Environment(\.scenePhase) private var phase

    var body: some Scene {
        WindowGroup {
            ZStack {
                Color.black.ignoresSafeArea()
                if model.checking { DeviceScanView(model: model) }
                else if model.pairing == nil { PairingView(onPaired: model.pair) } else { CameraView(model: model) }
                if !model.checking, model.pairing != nil, model.intro { IntroView { model.intro = false } }
            }
            .preferredColorScheme(.dark)
            .statusBarHidden()
            .persistentSystemOverlays(.hidden)
            // The phone's own camera app can also read the code and open it here.
            .onOpenURL { url in if let p = Pairing(link: url.absoluteString) { model.offer(p) } }
            .alert(text("ask_pair", model.offered?.name ?? ""), isPresented: Binding(get: { model.offered != nil }, set: { if !$0 { model.offered = nil } }), presenting: model.offered) { p in
                Button(text("ask_pair_yes")) { model.pair(p) }
                Button(text("ask_pair_no"), role: .cancel) {}
            } message: { p in Text(text("ask_pair_hint", p.hosts.first ?? "")) }
        }
        .onChange(of: phase) { now in
            UIApplication.shared.isIdleTimerDisabled = now == .active
            // Not on .inactive: a permission question or a notification must not break the connection.
            if now == .active { model.connect() } else if now == .background { model.disconnect() }
        }
    }
}

/// A text from Localizable.strings. The keys are the same as in the Android app.
func text(_ key: String, _ arguments: CVarArg...) -> String {
    String(format: NSLocalizedString(key, comment: ""), arguments: arguments)
}

enum Look {
    static let amber = Color(red: 1, green: 0.84, blue: 0.04)
    static let red = Color(red: 1, green: 0.23, blue: 0.19)
    static let green = Color(red: 0.19, green: 0.82, blue: 0.35)
    static let glass = Color.black.opacity(0.45)
}

@MainActor
enum Haptic {
    private static let light = UISelectionFeedbackGenerator()
    private static let firm = UIImpactFeedbackGenerator(style: .medium)
    static func tick() { light.selectionChanged() }
    static func press() { firm.impactOccurred() }
}
