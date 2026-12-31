import SwiftUI

struct SettingsView: View {
    @ObservedObject var model: CamModel
    @Environment(\.dismiss) private var dismiss

    var body: some View {
        Form {
            Section {
                Button(text("set_calibrate")) { dismiss(); model.calibrate() }
                Button(text("set_turn")) { model.motion.turn(by: 90) }.foregroundColor(.white)
            } header: { Text(text("set_match")) } footer: {
                Text(text(model.calibrated ? "set_match_done" : "set_match_hint")).foregroundColor(model.calibrated ? Look.green : .secondary)
            }
            Section(text("set_motion")) {
                if model.hasGyro { amount("set_gyro", $model.settings.gyro, 0.2...4) { String(format: "%.1f×", $0) } }
                else { Text(text("note_no_gyro")).font(.footnote).foregroundColor(Look.red) }
                amount("set_drag", $model.settings.drag, 0.2...4) { String(format: "%.1f×", $0) }
                amount("set_stabilizer", $model.settings.stabilizer, 0...1) { "\(Int($0 * 100))%" }
                amount("set_shake", $model.settings.shakeAmount, 0.1...1.5) { "\(Int($0 * 100))%" }
                amount("set_speed", $model.settings.speed, 0.2...1) { "\(Int($0 * 100))%" }
                if model.hasTilt {
                    Toggle(isOn: $model.settings.followRoll) {
                        Text(text("follow_tilt"))
                        Text(text("follow_tilt_hint")).font(.footnote).foregroundColor(.secondary)
                    }
                }
                Toggle(isOn: $model.settings.holdRight) {
                    Text(text("set_right"))
                    Text(text("set_right_hint")).font(.footnote).foregroundColor(.secondary)
                }
                Toggle(text("set_invert"), isOn: $model.settings.invertDrag)
            }
            Section {
                choice("set_shape", $model.settings.shape, VideoShape.allCases) { text("shape_\($0.rawValue)") }
                choice("set_quality", $model.settings.quality, Quality.allCases) { text("quality_\($0.rawValue)") }
            } header: { Text(text("set_video")) } footer: { Text(text("set_shape_hint") + "\n" + text("set_video_hint")) }
            Section {
                choice("set_clip", $model.settings.clip, ClipQuality.allCases) { text(["clip_small", "clip_high", "clip_best"][$0.rawValue]) }
            } footer: { Text(text("set_clip_hint")) }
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
