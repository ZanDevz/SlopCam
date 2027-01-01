import CoreImage
import SwiftUI

/// The looks a photo can have, in the order the PC counts them. The PC gives them to the photo, this shows them live. Both make
/// the same matrix from the same settings, so a change here belongs into Look.cs and PhotoLook.kt too.
enum PhotoLook: UInt8, CaseIterable, Sendable {
    case original, vivid, vividWarm, vividCool, dramatic, dramaticWarm, dramaticCool, mono, silvertone, noir

    var title: String {
        switch self {
        case .original: "Original"
        case .vivid: "Vivid"
        case .vividWarm: "Vivid Warm"
        case .vividCool: "Vivid Cool"
        case .dramatic: "Dramatic"
        case .dramaticWarm: "Dramatic Warm"
        case .dramaticCool: "Dramatic Cool"
        case .mono: "Mono"
        case .silvertone: "Silvertone"
        case .noir: "Noir"
        }
    }

    private var tone: (saturation: Double, contrast: Double, light: Double) {
        switch self {
        case .original: (1, 1, 0)
        case .vivid, .vividWarm, .vividCool: (1.35, 1.12, 0.01)
        case .dramatic, .dramaticWarm, .dramaticCool: (0.82, 1.32, -0.05)
        case .mono: (0, 1.06, 0.01)
        case .silvertone: (0, 1.28, 0.05)
        case .noir: (0, 1.65, -0.07)
        }
    }

    private var tint: [Double] {
        switch self {
        case .vividWarm: [1.07, 1.01, 0.88]
        case .vividCool: [0.92, 1, 1.1]
        case .dramaticWarm: [1.08, 1, 0.86]
        case .dramaticCool: [0.9, 0.99, 1.1]
        default: [1, 1, 1]
        }
    }

    /// Three rows, for red, green and blue: shares of red, green and blue, and what is added, for colours from 0 to 1.
    var matrix: [[Double]] {
        let grey = [0.2126, 0.7152, 0.0722], tone = self.tone, tint = self.tint
        return (0..<3).map { row in
            let shares = (0..<3).map { c -> Double in
                let own = row == c ? tone.saturation : 0
                return tint[row] * tone.contrast * (grey[c] * (1 - tone.saturation) + own)
            }
            return shares + [tint[row] * (0.5 - 0.5 * tone.contrast + tone.light)]
        }
    }

    /// One colour as it would look.
    func colour(_ r: Double, _ g: Double, _ b: Double) -> Color {
        let out = matrix.map { row in min(max(row[0] * r + row[1] * g + row[2] * b + row[3], 0), 1) }
        return Color(red: out[0], green: out[1], blue: out[2])
    }
}

/// Gives the live pictures the look of the next photo. Only used by the decoder, one picture after the other.
final class LookPainter {
    // No colour management: the PC does its sums with the colours as they are stored, too.
    private let context = CIContext(options: [.workingColorSpace: NSNull(), .cacheIntermediates: false])
    private var pool: CVPixelBufferPool?
    private var size = CGSize.zero

    /// The picture itself if it cannot be painted.
    func paint(_ picture: CVPixelBuffer, _ look: PhotoLook) -> CVPixelBuffer {
        let now = CGSize(width: CVPixelBufferGetWidth(picture), height: CVPixelBufferGetHeight(picture))
        if pool == nil || now != size {
            let wanted: [CFString: Any] = [kCVPixelBufferPixelFormatTypeKey: kCVPixelFormatType_32BGRA, kCVPixelBufferWidthKey: Int(now.width),
                                           kCVPixelBufferHeightKey: Int(now.height), kCVPixelBufferIOSurfacePropertiesKey: [CFString: Any]()]
            pool = nil
            CVPixelBufferPoolCreate(nil, nil, wanted as CFDictionary, &pool)
            size = now
        }
        var made: CVPixelBuffer?
        guard let pool, CVPixelBufferPoolCreatePixelBuffer(nil, pool, &made) == kCVReturnSuccess, let out = made,
              let filter = CIFilter(name: "CIColorMatrix") else { return picture }
        let m = look.matrix
        filter.setValue(CIImage(cvPixelBuffer: picture, options: [.colorSpace: NSNull()]), forKey: kCIInputImageKey)
        for (row, name) in ["inputRVector", "inputGVector", "inputBVector"].enumerated() {
            filter.setValue(CIVector(x: m[row][0], y: m[row][1], z: m[row][2], w: 0), forKey: name)
        }
        filter.setValue(CIVector(x: m[0][3], y: m[1][3], z: m[2][3], w: 0), forKey: "inputBiasVector")
        guard let image = filter.outputImage else { return picture }
        context.render(image, to: out, bounds: CGRect(origin: .zero, size: now), colorSpace: nil)
        CVBufferPropagateAttachments(picture, out)
        return out
    }
}
