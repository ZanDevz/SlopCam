import SwiftUI

private let lenses: [Float] = [0.5, 1, 2, 3]
private let marks: [Float] = lenses + [5]
/// Every line on the wheel: tenths up to 2, then coarser, so the lines keep a similar distance.
private let ticks: [Float] = (5...20).map { Float($0) / 10 } + (9...20).map { Float($0) / 4 }
private let radius: CGFloat = 330
private let radiansPerDoubling: CGFloat = 17 * .pi / 180

func zoomText(_ zoom: Float) -> String {
    let tenths = Int((zoom * 10).rounded())
    if tenths < 10 { return ".\(tenths)" }
    return tenths % 10 == 0 ? "\(tenths / 10)" : "\(tenths / 10).\(tenths % 10)"
}

/// Tap a lens to glide to it. Slide sideways and a wheel opens that zooms continuously under the finger.
struct ZoomControl: View {
    let zoom: Float
    @Binding var open: Bool
    let onZoom: (Float) -> Void
    @State private var from: Float?
    @State private var last: Float = 1
    @State private var closing: Task<Void, Never>?

    var body: some View {
        ZStack(alignment: .bottom) {
            if open { Wheel(zoom: zoom).frame(maxWidth: .infinity).frame(height: 116).transition(.opacity.combined(with: .offset(y: 28))) }
            else { row.transition(.opacity) }
        }
        .contentShape(Rectangle())
        .simultaneousGesture(DragGesture(minimumDistance: 8, coordinateSpace: .global).onChanged { g in
            closing?.cancel()
            // The wheel's rim passes under the finger, so the zoom changes by the angle it was turned.
            let start = from ?? log2(zoom) + Float(g.translation.width / (radius * radiansPerDoubling))
            from = start
            if !open { withAnimation(.easeOut(duration: 0.2)) { open = true }; last = zoom }
            let now = min(max(pow(2, start - Float(g.translation.width / (radius * radiansPerDoubling))), MotionEngine.minZoom), MotionEngine.maxZoom)
            if marks.contains(where: { ($0 > last) != ($0 > now) }) { Haptic.tick() }
            last = now
            onZoom(now)
        }.onEnded { _ in
            from = nil
            closing = Task {
                try? await Task.sleep(nanoseconds: 1_100_000_000)
                if !Task.isCancelled { withAnimation(.easeOut(duration: 0.25)) { open = false } }
            }
        })
    }

    private var row: some View {
        // Like on a phone, a lens stays selected until the zoom reaches the next one.
        let current = lenses.last { zoom >= $0 - 0.04 } ?? lenses[0]
        return HStack(spacing: 2) {
            ForEach(lenses, id: \.self) { lens in
                let on = lens == current
                Button { Haptic.tick(); onZoom(lens) } label: {
                    Text(on ? zoomText(zoom) + "×" : zoomText(lens)).font(.system(size: on ? 13 : 11, weight: .semibold)).monospacedDigit()
                        .foregroundColor(on ? Look.amber : .white).frame(width: on ? 38 : 28, height: on ? 38 : 28)
                        .background(.black.opacity(0.5), in: Circle()).frame(width: 40, height: 40).contentShape(Circle())
                }.accessibilityLabel("\(text("zoom")) \(zoomText(lens))×").accessibilityAddTraits(on ? .isSelected : [])
            }
        }.padding(3).background(Look.glass, in: Capsule()).animation(.spring(response: 0.25, dampingFraction: 0.9), value: current)
    }
}

private struct Wheel: View {
    let zoom: Float

    var body: some View {
        ZStack(alignment: .top) {
            Canvas { context, size in
                let c = CGPoint(x: size.width / 2, y: 34 + radius)
                context.fill(Path(ellipseIn: CGRect(x: c.x - radius, y: c.y - radius, width: radius * 2, height: radius * 2)), with: .color(.black.opacity(0.55)))
                func rim(_ value: Float, _ inset: CGFloat) -> CGPoint {
                    let a = CGFloat(log2(value) - log2(zoom)) * radiansPerDoubling
                    return CGPoint(x: c.x + sin(a) * (radius - inset), y: c.y - cos(a) * (radius - inset))
                }
                for t in ticks {
                    let mark = marks.contains(t)
                    var line = Path()
                    line.move(to: rim(t, 9)); line.addLine(to: rim(t, mark ? 21 : 17))
                    context.stroke(line, with: .color(.white.opacity(mark ? 1 : 0.45)), style: StrokeStyle(lineWidth: mark ? 2 : 1, lineCap: .round))
                    if mark { context.draw(Text(zoomText(t)).font(.system(size: 12, weight: .semibold)).foregroundColor(.white), at: rim(t, 34)) }
                }
                var pointer = Path()
                pointer.move(to: CGPoint(x: c.x - 5, y: 32)); pointer.addLine(to: CGPoint(x: c.x + 5, y: 32)); pointer.addLine(to: CGPoint(x: c.x, y: 40)); pointer.closeSubpath()
                context.fill(pointer, with: .color(Look.amber))
            }
            Text(zoomText(zoom) + "×").font(.system(size: 15, weight: .semibold)).monospacedDigit().foregroundColor(Look.amber)
                .padding(.horizontal, 10).padding(.vertical, 4).background(Look.glass, in: Capsule())
        }.clipped()
    }
}
