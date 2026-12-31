import AVFoundation
import Foundation
import Photos
import UIKit

/// A recording or photo on the PC, as it tells the phone about it.
struct ClipNews: Decodable { let id: UInt32, stage: String, photo: Bool, size: Int64, seconds: Double }

/// Fetches finished clips from the PC and puts them into the photo library. The PC records at full quality,
/// so weak Wi-Fi only makes the download slower. After a lost connection it carries on where it stopped.
final class ClipCollector: @unchecked Sendable {
    struct Events {
        var fetch: @Sendable (UInt32, Int64) -> Void
        var got: @Sendable (UInt32) -> Void
        var progress: @Sendable (Double?) -> Void
        /// The picture for the button, if it worked.
        var saved: @Sendable (Bool, UIImage?) -> Void
    }
    private final class Job { let news: ClipNews; var file: FileHandle?, url: URL?, have: Int64 = 0, asked: Int64 = 0; init(_ n: ClipNews) { news = n } }

    private static let askEvery: Int64 = 64 * 1024, most: Int64 = 64 << 30
    private let disk = DispatchQueue(label: "cam-clips", qos: .utility)
    private let events: Events
    // Only touched on the queue.
    private var jobs: [Job] = [], done: Set<UInt32> = []

    init(events: Events) { self.events = events }

    /// The PC repeats this after every reconnect until it knows that the phone has the clip.
    func offered(_ n: ClipNews) {
        disk.async { [self] in
            if done.contains(n.id) { events.got(n.id); return }
            guard n.size > 0, n.size < Self.most else { return }
            if !jobs.contains(where: { $0.news.id == n.id }) { jobs.append(Job(n)) }
            if jobs.first?.news.id == n.id { next(again: true) }
        }
    }

    private func next(again: Bool = false) {
        guard let job = jobs.first else { events.progress(nil); return }
        if job.file == nil {
            let url = FileManager.default.temporaryDirectory.appendingPathComponent("SlopCam_\(UUID().uuidString).\(job.news.photo ? "jpg" : "mp4")")
            let free = (try? url.deletingLastPathComponent().resourceValues(forKeys: [.volumeAvailableCapacityForImportantUsageKey]))?.volumeAvailableCapacityForImportantUsage ?? .max
            guard free > job.news.size * 2, FileManager.default.createFile(atPath: url.path, contents: nil), let file = try? FileHandle(forWritingTo: url) else { fail(job); return } // it stays on the PC
            job.file = file; job.url = url
        }
        if again || job.have == 0 { job.asked = job.have; events.fetch(job.news.id, job.have) }
        events.progress(Double(job.have) / Double(job.news.size))
    }

    func chunk(id: UInt32, offset: Int64, _ data: Data) {
        disk.async { [self] in
            guard let job = jobs.first(where: { $0.news.id == id }), let file = job.file, let url = job.url,
                  offset == job.have, job.have + Int64(data.count) <= job.news.size else { return } // a leftover from before a reconnect
            do { try file.write(contentsOf: data) } catch { fail(job); return }
            job.have += Int64(data.count)
            if job.have < job.news.size {
                if job.have - job.asked >= Self.askEvery { job.asked = job.have; events.fetch(id, job.have); events.progress(Double(job.have) / Double(job.news.size)) }
                return
            }
            try? file.close()
            jobs.removeAll { $0 === job }
            events.fetch(id, job.have)
            save(url, job.news)
            next()
        }
    }

    private func fail(_ job: Job) {
        discard(job)
        jobs.removeAll { $0 === job }
        events.saved(false, nil)
        next()
    }

    private func discard(_ job: Job) {
        try? job.file?.close()
        if let url = job.url { try? FileManager.default.removeItem(at: url) }
    }

    private func save(_ url: URL, _ news: ClipNews) {
        let small = news.photo ? UIImage(contentsOfFile: url.path) : firstPicture(url)
        PHPhotoLibrary.requestAuthorization(for: .addOnly) { [self] status in
            guard status == .authorized || status == .limited else {
                try? FileManager.default.removeItem(at: url)
                events.saved(false, nil)
                return
            }
            PHPhotoLibrary.shared().performChanges({ PHAssetCreationRequest.forAsset().addResource(with: news.photo ? .photo : .video, fileURL: url, options: nil) }) { [self] ok, _ in
                try? FileManager.default.removeItem(at: url)
                if ok { disk.async { [self] in done.insert(news.id); events.got(news.id) } }
                events.saved(ok, small)
            }
        }
    }

    private func firstPicture(_ url: URL) -> UIImage? {
        let g = AVAssetImageGenerator(asset: AVURLAsset(url: url))
        g.maximumSize = CGSize(width: 300, height: 300)
        return (try? g.copyCGImage(at: .zero, actualTime: nil)).map { UIImage(cgImage: $0) }
    }

    func close() { disk.async { [self] in jobs.forEach(discard); jobs = []; events.progress(nil) } }
}
