import Accelerate
import AVFoundation
import QuartzCore

/// Reads how loud a video is, a stretch at a time, so even one of several hours shows its sound at once.
/// Levels are kept in one fine resolution: zooming then never has to listen again.
actor SoundLevels {
    static let shared = SoundLevels()
    static let rate = 400           // levels a second, enough for the closest zoom
    static let seconds = 8          // in one block
    static let count = rate * seconds
    private static let samples = 8000

    static func blocks(from: Double, to: Double) -> ClosedRange<Int> {
        let first = max(0, Int(from / Double(seconds)))
        return first...max(first, Int(max(0, to) / Double(seconds)))
    }

    private struct Key: Hashable { let file: String, block: Int }
    private struct Source { let file: String, asset: AVURLAsset, track: AVAssetTrack?, end: Double }
    private var source: Source?
    private var cache: [Key: (levels: [Float], used: Int)] = [:]
    private var uses = 0
    private let limit: Int
    private(set) var reads = 0      // for the tests
    var cached: Int { cache.count }

    /// 256 blocks are about half an hour of sound and 3 MB.
    init(limit: Int = 256) { self.limit = limit }

    /// The loudest sample (0 to 1) in every 1/400 s, by block. Nil when the video has no sound.
    /// Reading happens on this actor: one at a time, off the main thread, and given up when cancelled.
    func levels(_ url: URL, _ blocks: ClosedRange<Int>) async throws -> [Int: [Float]]? {
        try Task.checkCancellation()
        // The size and date are part of the name, so a replaced file isn't drawn with its old sound.
        let info = try? FileManager.default.attributesOfItem(atPath: url.path)
        let date = (info?[.modificationDate] as? Date)?.timeIntervalSince1970 ?? 0
        let file = "\(url.path)|\(info?[.size] as? Int64 ?? 0)|\(date)"
        var current = source
        if current?.file != file {
            let asset = AVURLAsset(url: url)
            let track = try await asset.loadTracks(withMediaType: .audio).first
            current = Source(file: file, asset: asset, track: track, end: try await track?.load(.timeRange).end.seconds ?? 0)
            source = current
        }
        guard let current, let track = current.track else { return nil }

        var result: [Int: [Float]] = [:]
        var from: Int?      // where a run of unknown blocks began; each run is read in one go
        for block in blocks.lowerBound...blocks.upperBound + 1 {
            // Nothing to read after the sound has ended.
            let known = block > blocks.upperBound ? nil : Double(block * Self.seconds) >= current.end
                ? [Float](repeating: 0, count: Self.count) : cache[Key(file: file, block: block)]?.levels
            if let known {
                result[block] = known
                if cache[Key(file: file, block: block)] != nil { keep(known, Key(file: file, block: block)) }    // used again
            }
            if known == nil, block <= blocks.upperBound { from = from ?? block; continue }
            guard let first = from else { continue }
            from = nil
            for (i, levels) in try read(track, of: current, first..<block) { result[i] = levels }
        }
        return result
    }

    private func keep(_ levels: [Float], _ key: Key) {
        uses += 1
        cache[key] = (levels, uses)
        if cache.count > limit {
            for (old, _) in cache.sorted(by: { $0.value.used < $1.value.used }).prefix(max(1, limit / 8)) { cache[old] = nil }
        }
    }

    private func read(_ track: AVAssetTrack, of source: Source, _ blocks: Range<Int>) throws -> [Int: [Float]] {
        try Task.checkCancellation()
        reads += 1
        let reader = try AVAssetReader(asset: source.asset)
        reader.timeRange = CMTimeRange(start: cm(Double(blocks.lowerBound * Self.seconds)), end: cm(Double(blocks.upperBound * Self.seconds)))
        // All channels are kept: mixing them into one would make stereo look louder than it is.
        let output = AVAssetReaderTrackOutput(track: track, outputSettings: [
            AVFormatIDKey: kAudioFormatLinearPCM, AVLinearPCMBitDepthKey: 32, AVLinearPCMIsFloatKey: true,
            AVLinearPCMIsBigEndianKey: false, AVLinearPCMIsNonInterleaved: false,
            AVSampleRateKey: Self.samples])
        output.alwaysCopiesSampleData = false
        guard reader.canAdd(output) else { throw EngineError.noVideo(source.asset.url.lastPathComponent) }
        reader.add(output)
        guard reader.startReading() else { throw reader.error ?? EngineError.noVideo(source.asset.url.lastPathComponent) }
        defer { reader.cancelReading() }

        let width = Self.samples / Self.rate, begin = blocks.lowerBound * Self.count
        var levels = [Float](repeating: 0, count: blocks.count * Self.count)
        while let buffer = output.copyNextSampleBuffer() {
            try Task.checkCancellation()
            // Placed by its own time, so a gap or a late start in the sound doesn't shift what follows.
            var at = Int((buffer.presentationTimeStamp.seconds * Double(Self.samples)).rounded())
            try? buffer.withAudioBufferList { list, _ in
                for part in list {
                    let sound = UnsafeBufferPointer<Float>(part)
                    let channels = max(1, Int(part.mNumberChannels)), frames = sound.count / channels
                    guard let base = sound.baseAddress else { continue }
                    var i = max(0, begin * width - at)
                    while i < frames {
                        let slot = (at + i) / width
                        guard slot - begin < levels.count else { break }
                        let end = min(frames, (slot + 1) * width - at)
                        var peak: Float = 0
                        vDSP_maxmgv(base + i * channels, 1, &peak, vDSP_Length((end - i) * channels))
                        levels[slot - begin] = max(levels[slot - begin], min(1, peak))
                        i = end
                    }
                    at += frames
                }
            }
        }
        if reader.status == .failed { throw reader.error ?? EngineError.noVideo(source.asset.url.lastPathComponent) }
        var result: [Int: [Float]] = [:]
        for (i, block) in blocks.enumerated() {
            let part = Array(levels[i * Self.count..<(i + 1) * Self.count])
            result[block] = part
            keep(part, Key(file: source.file, block: block))
        }
        return result
    }
}

/// The sound along the trim strip: one path, redrawn only when the strip moves, zooms or more sound was read.
@MainActor final class Waveform {
    static let height: CGFloat = 26
    let layer = CALayer()
    private let bars = CAShapeLayer()
    private var url: URL?
    private var held: [Int: [Float]] = [:]
    private var wanted: ClosedRange<Int>?
    private var loading: Task<Void, Never>?
    private struct Place: Equatable { var origin = 0.0, span = 1.0, frame = CGRect.zero }
    private var place = Place()
    private(set) var drawings = 0

    init() {
        // White on a dark band stays readable over snow as well as at night.
        layer.backgroundColor = CGColor(gray: 0, alpha: 0.55)
        layer.masksToBounds = true
        layer.isHidden = true
        bars.fillColor = CGColor(gray: 1, alpha: 0.95)
        bars.contentsScale = 3
        layer.addSublayer(bars)
    }
    deinit { loading?.cancel() }

    /// `frame` is the part of the strip that shows `origin` to `origin + span`.
    func show(_ url: URL?, origin: Double, span: Double, in frame: CGRect) {
        if url != self.url {
            loading?.cancel()
            self.url = url
            held = [:]; wanted = nil
            layer.isHidden = true
        }
        let next = Place(origin: origin, span: span, frame: frame)
        if next != place { place = next; draw() }
        guard let url, span > 0, frame.width > 1 else { return }

        let visible = SoundLevels.blocks(from: origin, to: origin + span)
        let wide = SoundLevels.blocks(from: origin - span / 2, to: origin + span * 1.5)
        guard wide != wanted else { return }
        let first = wanted == nil
        wanted = wide
        loading?.cancel()
        if wide.allSatisfy({ held[$0] != nil }) { return }
        loading = Task(priority: .utility) { [weak self] in
            // A pinch asks many times a second; only where it rests is worth reading.
            if !first { try? await Task.sleep(for: .milliseconds(60)) }
            for part in [visible, wide] {
                guard !Task.isCancelled, let found = try? await SoundLevels.shared.levels(url, part),
                      !Task.isCancelled, let self else { return }
                self.held = self.held.filter { wide.contains($0.key) }.merging(found) { $1 }
                self.draw()
            }
        }
    }

    private func draw() {
        CATransaction.begin()
        CATransaction.setDisableActions(true)
        defer { CATransaction.commit() }
        layer.isHidden = held.isEmpty
        layer.frame = place.frame
        bars.frame = layer.bounds
        guard !held.isEmpty else { return }
        drawings += 1
        #if os(macOS)
        let down = false
        #else
        let down = true
        #endif
        bars.path = Self.path(held, origin: place.origin, span: place.span, size: place.frame.size, down: down)
    }

    /// Bars stand at fixed times, so they move with the pictures instead of flickering as the strip scrolls.
    nonisolated static func path(_ blocks: [Int: [Float]], origin: Double, span: Double, size: CGSize, down: Bool) -> CGPath {
        let path = CGMutablePath(), rate = Double(SoundLevels.rate), count = SoundLevels.count
        guard span > 0, size.width > 1 else { return path }
        let points = size.width / (span * rate)     // for one level
        var each = 1
        while Double(each) * points < 3 { each *= 2 }
        let base: CGFloat = 4, room = size.height - base - 2     // clear of the selection's outline
        for bar in Int(max(0, origin) * rate) / each...Int((origin + span) * rate) / each {
            var level: Float?
            var i = bar * each
            while i < (bar + 1) * each {
                let end = min((bar + 1) * each, (i / count + 1) * count)
                if let block = blocks[i / count] {
                    let part = block[i % count..<i % count + end - i]
                    level = max(level ?? 0, part.max() ?? 0)
                }
                i = end
            }
            guard let level else { continue }
            // The square root lets speech show next to a cheer.
            let tall = max(1, CGFloat(level.squareRoot()) * room)
            path.addRect(CGRect(x: (Double(bar * each) - origin * rate) * points, y: down ? size.height - base - tall : base,
                                width: Double(each) * points - 1, height: tall))
        }
        return path
    }
}
