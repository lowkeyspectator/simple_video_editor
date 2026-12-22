import AVFoundation
import SwiftUI

struct FrameRequest: Hashable {
    let url: URL
    var time: Double = 0
    var width = 256
    var tolerance: Double = 1
    var modified: Date?
}

// An actor alone doesn't bound parallel decodes: image(at:) suspends. Lend
// each request an exclusive generator until AVFoundation has finished with it.
private actor Frames {
    static let shared = Frames()
    private final class Decoder {
        var url: URL?
        var modified: Date?
        var generator: AVAssetImageGenerator?

        func prepare(_ request: FrameRequest) -> AVAssetImageGenerator {
            if url == request.url, modified == request.modified, let generator { return generator }
            let next = AVAssetImageGenerator(asset: AVURLAsset(url: request.url))
            next.appliesPreferredTrackTransform = true
            generator = next
            url = request.url
            modified = request.modified
            return next
        }
    }

    private var free = [Decoder(), Decoder()]
    private var pending: [CheckedContinuation<Decoder, Never>] = []
    private let cache: NSCache<WrappedKey, CGImage> = {
        let cache = NSCache<WrappedKey, CGImage>()
        cache.totalCostLimit = 48 * 1024 * 1024
        cache.countLimit = 320
        return cache
    }()
    private final class WrappedKey: NSObject {
        let value: FrameRequest
        init(_ value: FrameRequest) { self.value = value }
        override var hash: Int { value.hashValue }
        override func isEqual(_ other: Any?) -> Bool { (other as? WrappedKey)?.value == value }
    }

    func frame(_ request: FrameRequest) async -> CGImage? {
        let key = WrappedKey(request)
        if let hit = cache.object(forKey: key) { return hit }
        guard !Task.isCancelled else { return nil }
        let decoder: Decoder
        if let index = free.firstIndex(where: { $0.url == request.url }) {
            decoder = free.remove(at: index)
        } else if let available = free.popLast() {
            decoder = available
        } else {
            decoder = await withCheckedContinuation { pending.append($0) }
        }
        defer {
            if pending.isEmpty { free.append(decoder) }
            else { pending.removeFirst().resume(returning: decoder) }
        }
        guard !Task.isCancelled else { return nil }
        if let hit = cache.object(forKey: key) { return hit }
        let generator = decoder.prepare(request)
        generator.maximumSize = CGSize(width: request.width, height: request.width)
        generator.requestedTimeToleranceBefore = cm(request.tolerance)
        generator.requestedTimeToleranceAfter = cm(request.tolerance)
        let image = await withTaskCancellationHandler {
            try? await generator.image(at: cm(request.time)).image
        } onCancel: {
            generator.cancelAllCGImageGeneration()
        }
        guard let image, !Task.isCancelled else { return nil }
        cache.setObject(image, forKey: key, cost: image.bytesPerRow * image.height)
        return image
    }
}

struct Thumbnail: View {
    let request: FrameRequest
    var settle = false
    @ViewState private var frame: CGImage?
    @ViewState private var source: URL?
    @ViewState private var failed = false
    var body: some View {
        Color(white: 0.14)
            .overlay {
                if let frame, source == request.url {
                    Image(decorative: frame, scale: 1)
                        .resizable().scaledToFill()
                } else if failed {
                    Image(systemName: "video.slash").foregroundStyle(.white)
                }
            }
            .clipped()
            .task(id: request, priority: .utility) {
                // Avoid starting a strip of decoders on every pinch sample.
                if settle { try? await Task.sleep(for: .milliseconds(95)) }
                guard !Task.isCancelled else { return }
                let result = await Frames.shared.frame(request)
                guard !Task.isCancelled else { return }
                source = request.url
                frame = result
                failed = result == nil
            }
            .accessibilityHidden(true)
    }
}
