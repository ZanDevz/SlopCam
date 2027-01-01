import UIKit

/// How the picture sits in the camera right now: leaned over and shaken. Every freecam smooths a shake away,
/// and some have no key for leaning, so that is done to the picture: here at once, and on the PC in photos.
///
/// The angle is how far the camera leans, clockwise, in degrees. x and y move the view right and down, in heights of the shown
/// picture, by at most the room; the picture is enlarged by as much, so that no edge ever shows.
/// Least is how much it is always enlarged, so that leaning does not make it grow and shrink. The same as Tilt.kt on Android.
struct Pose: Equatable {
    var angle: Float = 0, x: Float = 0, y: Float = 0, room: Float = 0, least: Float = 1
    /// Enlarged by this much, an upright picture stays filled at every angle. The PC zooms the freecam out by as much.
    static let steady: Float = 1.2

    /// How much a picture has to be enlarged to stay filled, given all that was filmed. The PC uses the same formula.
    func enlarge(shown: CGSize, all: CGSize) -> CGFloat {
        let a = CGFloat(angle) * .pi / 180, c = abs(cos(a)), s = abs(sin(a)), edge = 2 * CGFloat(min(max(room, 0), 0.2)) * shown.height
        return max(1, CGFloat(least), (shown.width * c + shown.height * s) / (all.width - edge), (shown.height * c + shown.width * s) / (all.height - edge))
    }

    /// Width and height of all that is filmed, in heights of the shown picture, given both shapes (width by height).
    static func all(shown: CGFloat, filmed: CGFloat) -> CGSize {
        filmed > shown ? CGSize(width: filmed, height: 1) : CGSize(width: shown, height: shown / filmed)
    }

    /// Where a point of the filmed picture, from 0 to 1, shows on the screen: from the middle, in heights of the shown picture.
    func onScreen(_ p: CGPoint, shown: CGFloat, filmed: CGFloat) -> CGPoint {
        let all = Self.all(shown: shown, filmed: filmed), s = enlarge(shown: CGSize(width: shown, height: 1), all: all), a = CGFloat(angle) * .pi / 180
        let px = (p.x - 0.5) * all.width - CGFloat(x), py = (p.y - 0.5) * all.height - CGFloat(y)
        return CGPoint(x: s * (px * cos(a) + py * sin(a)), y: s * (py * cos(a) - px * sin(a)))
    }

    /// The other way round: which point of the filmed picture lies under the finger.
    func inPicture(_ p: CGPoint, shown: CGFloat, filmed: CGFloat) -> CGPoint {
        let all = Self.all(shown: shown, filmed: filmed), s = enlarge(shown: CGSize(width: shown, height: 1), all: all), a = CGFloat(angle) * .pi / 180
        let px = (p.x * cos(a) - p.y * sin(a)) / s + CGFloat(x), py = (p.x * sin(a) + p.y * cos(a)) / s + CGFloat(y)
        return CGPoint(x: px / all.width + 0.5, y: py / all.height + 0.5)
    }

    /// For a layer that shows everything that was filmed and turns about its middle.
    func transform(shown: CGSize, all: CGSize) -> CGAffineTransform {
        guard shown.width > 0, shown.height > 0, all.width > 0, all.height > 0 else { return .identity }
        let s = enlarge(shown: shown, all: all), a = CGFloat(angle) * .pi / 180
        let dx = CGFloat(x) * shown.height * s, dy = CGFloat(y) * shown.height * s
        // A camera that leans clockwise sees the world lean the other way.
        return CGAffineTransform(translationX: -(dx * cos(a) + dy * sin(a)), y: -(dy * cos(a) - dx * sin(a))).rotated(by: -a).scaledBy(x: s, y: s)
    }
}

/// The newest pose, written by the network thread and read for every picture.
final class PoseBox: @unchecked Sendable {
    private let lock = NSLock()
    private var pose = Pose(), yaw: Float = 0, pitch: Float = 0
    var now: Pose { lock.withLock { pose } }
    /// Where the camera was when the phone last steered.
    var last: (yaw: Float, pitch: Float) { lock.withLock { (yaw, pitch) } }
    func set(_ o: MotionEngine.Output) { lock.withLock { pose = o.pose; yaw = o.yaw; pitch = o.pitch } }
    /// The PC stopped following something and left the camera here.
    func landed(yaw y: Float, pitch p: Float) { lock.withLock { yaw = y; pitch = p } }
    func level() { lock.withLock { pose = Pose() } }
}
