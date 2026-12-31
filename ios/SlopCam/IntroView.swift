import SwiftUI

/// The logo draws itself, then its ring opens like an iris and the live picture is behind it.
/// A tap skips it. With Reduce Motion on, the finished logo only fades.
struct IntroView: View {
    static let seconds = 2.1
    let onDone: () -> Void
    @Environment(\.accessibilityReduceMotion) private var calm
    @State private var began = Date()
    @State private var faded = false

    var body: some View {
        TimelineView(.animation(paused: calm)) { timeline in
            IntroFrame(at: calm ? 0.7 : min(timeline.date.timeIntervalSince(began) / Self.seconds, 1))
        }
        .opacity(faded ? 0 : 1)
        .contentShape(Rectangle())
        .onTapGesture(perform: onDone)
        .task {
            began = Date()
            if calm {
                try? await Task.sleep(nanoseconds: 700_000_000)
                withAnimation(.easeOut(duration: 0.25)) { faded = true }
                try? await Task.sleep(nanoseconds: 250_000_000)
            } else {
                try? await Task.sleep(nanoseconds: UInt64(Self.seconds * 1e9))
            }
            onDone()
        }
    }
}

/// One moment of the intro, from 0 to 1.
struct IntroFrame: View {
    let at: Double

    private func part(_ from: Double, _ to: Double) -> Double { min(max((at - from) / (to - from), 0), 1) }
    private func out(_ t: Double) -> Double { 1 - pow(1 - t, 4) }
    private func inOut(_ t: Double) -> Double { t < 0.5 ? 4 * t * t * t : 1 - pow(-2 * t + 2, 3) / 2 }

    var body: some View {
        let open = inOut(part(0.74, 1))
        ZStack {
            Canvas { context, size in
                let draw = inOut(part(0.04, 0.42)), lens = out(part(0.26, 0.56))
                let middle = CGPoint(x: size.width / 2, y: size.height / 2 - 26)
                let radius = 46 + (hypot(size.width, size.height) * 0.62 - 46) * open
                func circle(_ r: Double) -> CGRect { CGRect(x: middle.x - r, y: middle.y - r, width: r * 2, height: r * 2) }

                // Everything outside the ring is black; inside, the black fades as the iris opens.
                var outside = Path(CGRect(origin: .zero, size: size))
                outside.addEllipse(in: circle(radius))
                context.fill(outside, with: .color(.black), style: FillStyle(eoFill: true))
                context.fill(Path(ellipseIn: circle(radius)), with: .color(.black.opacity(1 - open)))
                var ring = Path()
                ring.addArc(center: middle, radius: radius, startAngle: .degrees(-90), endAngle: .degrees(-90 + 360 * draw), clockwise: false)
                context.stroke(ring, with: .color(.white.opacity(1 - open)), style: StrokeStyle(lineWidth: 9 * (1 - open * 0.6), lineCap: .round))
                let dot = 30 * (0.55 + 0.45 * lens) * (1 + open * 1.4)
                context.fill(Path(ellipseIn: circle(dot)), with: .color(Look.amber.opacity(max(0, lens * (1 - open * 1.6)))))
            }
            let rise = out(part(0.38, 0.66))
            Text(text("app_name")).font(.system(size: 26, weight: .semibold)).tracking(-0.3).foregroundColor(.white)
                .opacity(rise * (1 - part(0.72, 0.82))).offset(y: 59 + (1 - rise) * 10)
        }
        .ignoresSafeArea()
    }
}
