import SwiftUI

struct SettingsView: View {
    @ObservedObject var model: CamModel
    @Environment(\.dismiss) private var dismiss

    var body: some View {
        Form {
            Section(text("set_motion")) {
                if model.walk != .unsupported {
                    Toggle(isOn: $model.settings.walk) {
                        Text(text("walk"))
                        Text(text("walk_hint")).font(.footnote).foregroundColor(.secondary)
                    }
                    if model.settings.walk { amount("set_walk", $model.settings.walkScale, 0.5...3) { String(format: "%.1f×", $0) } }
                }
                if model.hasGyro { amount("set_gyro", $model.settings.gyro, 0.2...4) { String(format: "%.1f×", $0) } }
                else { Text(text("note_no_gyro")).font(.footnote).foregroundColor(Look.red) }
                amount("set_drag", $model.settings.drag, 0.2...4) { String(format: "%.1f×", $0) }
                let fastest = model.traits.faster || !model.armed ? CamModel.fastest : 1
                amount("set_speed", Binding(get: { min(model.settings.speed, fastest) }, set: { model.settings.speed = $0 }), 0.25...fastest) { "\(Int($0 * 100))%" }
                if fastest == 1 { Text(text("set_speed_hint")).font(.footnote).foregroundColor(.secondary) }
                amount("set_slow", $model.settings.slowSpeed, 0.05...0.8) { "\(Int($0 * 100))%" }
                Toggle(isOn: $model.settings.steady) {
                    Text(text("stabilizer"))
                    Text(text("stabilizer_hint")).font(.footnote).foregroundColor(.secondary)
                }
                if model.settings.steady { amount("set_stabilizer", $model.settings.stabilizer, 0.2...1) { "\(Int($0 * 100))%" } }
                amount("set_shake", $model.settings.shakeAmount, 0.1...1) { "\(Int($0 * 100))%" }
                if model.hasTilt {
                    Toggle(isOn: $model.settings.tilt) {
                        Text(text("tilt"))
                        Text(text("tilt_hint")).font(.footnote).foregroundColor(.secondary)
                    }
                }
                Toggle(isOn: $model.settings.holdRight) {
                    Text(text("set_right"))
                    Text(text("set_right_hint")).font(.footnote).foregroundColor(.secondary)
                }
                Toggle(text("set_invert"), isOn: $model.settings.invertDrag)
            }
            Section {
                Button(text("set_calibrate")) { dismiss(); model.calibrate() }
                Button(text("set_turn")) { model.motion.turn(by: 90) }.foregroundColor(.white)
            } header: { Text(text("set_match")) } footer: {
                Text(text(model.calibrated ? "set_match_done" : "set_match_hint")).foregroundColor(model.calibrated ? Look.green : .secondary)
            }
            Section {
                choice("set_shape", $model.settings.shape, VideoShape.allCases) { text("shape_\($0.rawValue)") }
                choice("set_quality", $model.settings.quality, Quality.allCases) { text("quality_\($0.rawValue)") }
            } header: { Text(text("set_video")) } footer: { Text(text("set_shape_hint") + "\n" + text("set_video_hint")) }
            Section {
                choice("set_clip", $model.settings.clip, ClipQuality.allCases) { text(["clip_small", "clip_high", "clip_best"][$0.rawValue]) }
            }
            Section("PC") { Button(text("set_forget"), role: .destructive) { dismiss(); model.forget() } }
        }.tint(Look.amber)
    }

    private func amount(_ key: String, _ value: Binding<Double>, _ range: ClosedRange<Double>, _ shown: (Double) -> String) -> some View {
        VStack(alignment: .leading) {
            HStack { Text(text(key)); Spacer(); Text(shown(value.wrappedValue)).foregroundColor(.secondary).monospacedDigit() }
            Slider(value: value, in: range) { Text(text(key)) }
        }
    }

    private func choice<T: Hashable>(_ key: String, _ value: Binding<T>, _ options: [T], _ shown: @escaping (T) -> String) -> some View {
        VStack(alignment: .leading) {
            Text(text(key))
            Picker(text(key), selection: value) { ForEach(options, id: \.self) { Text(shown($0)).tag($0) } }.pickerStyle(.segmented).labelsHidden()
        }
    }
}
