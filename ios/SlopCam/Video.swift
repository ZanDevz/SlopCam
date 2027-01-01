import AVFoundation
import UIKit
import VideoToolbox

/// Compressed frames in the form Apple's decoder and file writer want.
struct StreamFormat {
    let description: CMVideoFormatDescription

    /// Every key frame carries the parameters of its stream.
    init?(keyFrame: VideoFrame) {
        let parts = H264.split(keyFrame.annexB)
        guard let sps = parts.first(where: { H264.type($0) == 7 }), let pps = parts.first(where: { H264.type($0) == 8 }) else { return nil }
        var made: CMVideoFormatDescription?
        sps.withUnsafeBytes { (s: UnsafeRawBufferPointer) in
            pps.withUnsafeBytes { (p: UnsafeRawBufferPointer) in
                guard let a = s.bindMemory(to: UInt8.self).baseAddress, let b = p.bindMemory(to: UInt8.self).baseAddress else { return }
                CMVideoFormatDescriptionCreateFromH264ParameterSets(allocator: nil, parameterSetCount: 2, parameterSetPointers: [a, b],
                    parameterSetSizes: [s.count, p.count], nalUnitHeaderLength: 4, formatDescriptionOut: &made)
            }
        }
        guard let format = made else { return nil }
        description = format
    }

    func sample(_ frame: VideoFrame) -> CMSampleBuffer? {
        var body = Data(capacity: frame.annexB.count)
        for part in H264.split(frame.annexB) where H264.type(part) != 7 && H264.type(part) != 8 {
            body.append(big: UInt32(part.count))
            body.append(part)
        }
        var block: CMBlockBuffer?
        guard !body.isEmpty, CMBlockBufferCreateWithMemoryBlock(allocator: nil, memoryBlock: nil, blockLength: body.count, blockAllocator: nil,
            customBlockSource: nil, offsetToData: 0, dataLength: body.count, flags: kCMBlockBufferAssureMemoryNowFlag, blockBufferOut: &block) == noErr, let buffer = block else { return nil }
        let copied = body.withUnsafeBytes { CMBlockBufferReplaceDataBytes(with: $0.baseAddress!, blockBuffer: buffer, offsetIntoDestination: 0, dataLength: $0.count) }
        guard copied == noErr else { return nil }
        var timing = CMSampleTimingInfo(duration: .invalid, presentationTimeStamp: CMTime(value: frame.ptsUs, timescale: 1_000_000), decodeTimeStamp: .invalid)
        var size = body.count
        var sample: CMSampleBuffer?
        CMSampleBufferCreateReady(allocator: nil, dataBuffer: buffer, formatDescription: description, sampleCount: 1, sampleTimingEntryCount: 1,
                                  sampleTimingArray: &timing, sampleSizeEntryCount: 1, sampleSizeArray: &size, sampleBufferOut: &sample)
        if !frame.isKey, let sample { sample.mark(kCMSampleAttachmentKey_NotSync) }
        return sample
    }
}

private extension CMSampleBuffer {
    func mark(_ key: CFString) {
        guard let list = CMSampleBufferGetSampleAttachmentsArray(self, createIfNecessary: true), CFArrayGetCount(list) > 0 else { return }
        let first = unsafeBitCast(CFArrayGetValueAtIndex(list, 0), to: CFMutableDictionary.self)
        CFDictionarySetValue(first, Unmanaged.passUnretained(key).toOpaque(), Unmanaged.passUnretained(kCFBooleanTrue).toOpaque())
    }
}

/// Decodes the stream and shows the pictures at an even pace.
final class VideoPlayer: @unchecked Sendable {
    let layer = AVSampleBufferDisplayLayer()
    private let lock = NSLock() // the decoder
    private var format: StreamFormat?
    private let onKeyNeeded: @Sendable () -> Void
    private var session: VTDecompressionSession?
    private var needKey = true
    private let shownLock = NSLock() // what it delivered; separate, because stopping the decoder waits for its last picture
    private var shown = 0
    private var clock = PlayoutClock()
    private var look = PhotoLook.original
    private let painter = LookPainter()

    init(onKeyNeeded: @escaping @Sendable () -> Void) { self.onKeyNeeded = onKeyNeeded }

    /// Shows the pictures the way the next photo will look.
    func set(look l: PhotoLook) { shownLock.withLock { look = l } }

    /// Pictures shown since the last call.
    func takeShownCount() -> Int { shownLock.withLock { defer { shown = 0 }; return shown } }

    func play(_ frame: VideoFrame) {
        lock.lock(); defer { lock.unlock() }
        if frame.isKey, let fresh = StreamFormat(keyFrame: frame) {
            if let session, !VTDecompressionSessionCanAcceptFormatDescription(session, formatDescription: fresh.description) { stop() } // another size
            format = fresh
        }
        guard let format, frame.isKey || !needKey, let sample = format.sample(frame) else { return }
        if session == nil {
            VTDecompressionSessionCreate(allocator: nil, formatDescription: format.description, decoderSpecification: nil,
                imageBufferAttributes: [kCVPixelBufferIOSurfacePropertiesKey: [:] as CFDictionary] as CFDictionary, outputCallback: nil, decompressionSessionOut: &session)
            if let session { VTSessionSetProperty(session, key: kVTDecompressionPropertyKey_RealTime, value: kCFBooleanTrue) }
        }
        guard let session else { return }
        needKey = false
        let status = VTDecompressionSessionDecodeFrame(session, sampleBuffer: sample, flags: [._EnableAsynchronousDecompression, ._1xRealTimePlayback],
                                                       infoFlagsOut: nil) { [weak self] status, _, image, pts, _ in
            if status == noErr, let image { self?.show(image, ptsUs: CMTimeConvertScale(pts, timescale: 1_000_000, method: .default).value) }
        }
        if status != noErr { stop(); onKeyNeeded() } // for example after a visit to the home screen
    }

    private func show(_ decoded: CVPixelBuffer, ptsUs: Int64) {
        let look = shownLock.withLock { self.look }, picture = look == .original ? decoded : painter.paint(decoded, look)
        var description: CMVideoFormatDescription?
        CMVideoFormatDescriptionCreateForImageBuffer(allocator: nil, imageBuffer: picture, formatDescriptionOut: &description)
        guard let format = description else { return }
        var timing = CMSampleTimingInfo(duration: .invalid, presentationTimeStamp: CMClockGetTime(CMClockGetHostTimeClock()), decodeTimeStamp: .invalid)
        var sample: CMSampleBuffer?
        CMSampleBufferCreateReadyWithImageBuffer(allocator: nil, imageBuffer: picture, formatDescription: format, sampleTiming: &timing, sampleBufferOut: &sample)
        guard let ready = sample else { return }
        ready.mark(kCMSampleAttachmentKey_DisplayImmediately)
        let due = shownLock.withLock { shown += 1; return clock.due(ptsUs: ptsUs, now: DispatchTime.now().uptimeNanoseconds) }
        DispatchQueue.main.asyncAfter(deadline: DispatchTime(uptimeNanoseconds: due), qos: .userInteractive) { [self] in
            if layer.status == .failed { layer.flush() }
            layer.enqueue(ready)
        }
    }

    private func stop() {
        if let session { VTDecompressionSessionInvalidate(session) }
        session = nil
        needKey = true
    }

    func reset() { lock.lock(); stop(); format = nil; lock.unlock() }
}
