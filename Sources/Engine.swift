import AVFoundation
import CryptoKit
import Foundation

/// One piece of the highlights reel: a range of a video file.
struct Shot: Codable, Identifiable, Equatable {
    var id = UUID()
    var path: String
    var title: String
    var start: Double
    var end: Double
    var sourceDuration: Double
    var sourceSize: Int64
    var copy: SafeCopy?
    var duration: Double { max(0, end - start) }
}

/// A private copy of the footage, so the reel survives the download being deleted.
struct SafeCopy: Codable, Equatable {
    var file: String
    var offset: Double      // where the copy begins, in source time
    var duration: Double
    func covers(_ s: Shot) -> Bool { offset <= s.start + 0.03 && offset + duration >= s.end - 0.06 }
}

struct Resolved: Equatable {
    var url: URL
    var offset: Double      // source time = file time + offset
}

enum EngineError: LocalizedError {
    case missing([String]), empty, noVideo(String), export(String)
    var errorDescription: String? {
        switch self {
        case .missing(let names): return "Can't find the footage for: " + names.joined(separator: ", ")
        case .empty: return "There are no clips in your highlights yet."
        case .noVideo(let n): return "\(n) has no video that this Mac can play."
        case .export(let m): return m
        }
    }
}

func fileSize(_ path: String) -> Int64? {
    ((try? FileManager.default.attributesOfItem(atPath: path))?[.size] as? NSNumber)?.int64Value
}

func cm(_ s: Double) -> CMTime { CMTime(seconds: s, preferredTimescale: 600) }

func clock(_ s: Double, tenths: Bool = false) -> String {
    guard s.isFinite else { return "–" }
    let v = max(0, s), t = tenths ? Int((v * 10).rounded(.down)) : Int(v.rounded()) * 10
    let sec = t / 10
    let base = sec >= 3600 ? String(format: "%d:%02d:%02d", sec / 3600, sec / 60 % 60, sec % 60)
                           : String(format: "%d:%02d", sec / 60, sec % 60)
    return tenths ? base + ".\(t % 10)" : base
}

/// Reads "Video name [youtubeID] 1080p [clip 39m37s-1h7m0s].mp4" style names.
struct ClipName {
    var title: String
    var videoID: String?
    var clipStart: Double?
    var clipLabel: String?

    init(_ url: URL) {
        var name = url.deletingPathExtension().lastPathComponent.replacingOccurrences(of: "⧸", with: "/")
        func seconds(_ s: Substring) -> Double {
            var total = 0.0, n = ""
            for c in s {
                if c.isNumber { n.append(c) } else {
                    total += (Double(n) ?? 0) * (c == "h" ? 3600 : c == "m" ? 60 : 1); n = ""
                }
            }
            return total
        }
        if let m = name.firstMatch(of: /\s*\[clip ([0-9hms]+)-([0-9hms]+)\]/) {
            let a = seconds(m.1), b = seconds(m.2)
            clipStart = a
            clipLabel = "\(clock(a)) – \(clock(b))"
            name.removeSubrange(m.range)
        }
        if let m = name.firstMatch(of: /\s*\[([A-Za-z0-9_\-]{11})\]/) {
            videoID = String(m.1)
            name.removeSubrange(m.range)
        }
        if let m = name.firstMatch(of: /\s+\d{3,4}p\d*\s*$/) { name.removeSubrange(m.range) }
        title = name.trimmingCharacters(in: .whitespaces)
    }
}

/// Same video together, in the order its clips were played; videos in the order they were downloaded.
func matchOrder(_ urls: [URL]) -> [URL] {
    func date(_ u: URL) -> Date {
        (try? u.resourceValues(forKeys: [.contentModificationDateKey]))?.contentModificationDate ?? .distantPast
    }
    let items = urls.map { u -> (url: URL, key: String, at: Double, date: Date) in
        let n = ClipName(u)
        return (u, n.videoID ?? u.path, n.clipStart ?? 0, date(u))
    }
    let first = Dictionary(items.map { ($0.key, $0.date) }, uniquingKeysWith: min)
    return items.sorted {
        $0.key == $1.key ? $0.at < $1.at : (first[$0.key]!, $0.key) < (first[$1.key]!, $1.key)
    }.map(\.url)
}

struct ExportSettings: Equatable {
    var height: Int?    // nil copies the original video and audio data; otherwise re-encoded at this picture height
    var fps: Int?       // nil keeps the footage's own frame rate; only possible to change when re-encoding
    var isOriginal: Bool { height == nil }
    static let original = ExportSettings()
    /// Megabits a second for the small sizes. Without a limit they can come out bigger than the original.
    func limit(at rate: Double) -> Double? {
        guard let height, height <= 720 else { return nil }
        return height <= 480 ? (rate > 30 ? 2 : 1.5) : (rate > 30 ? 5 : 3.5)
    }
    static let heights = [2160, 1440, 1080, 720, 480]
    static let rates = [24, 25, 30, 50, 60]
}

struct Reel {
    var needsConversion: [String]   // clips whose shape or rotation can't be joined untouched
    var composition: AVMutableComposition
    var video: AVMutableVideoComposition
    var starts: [Double]     // where each shot begins in the reel
    var duration: Double
    var directPlayback: Bool
}

enum Engine {
    // One asset and one set of track loads per source, even for a hundred cuts.
    private struct Source {
        let asset: AVURLAsset
        let video: AVAssetTrack
        let audio: AVAssetTrack?
        let audioRange: CMTimeRange
        let natural: CGSize
        let transform: CGAffineTransform
        let fps: Float
        let range: CMTimeRange

        init(_ url: URL, title: String) async throws {
            let asset = AVURLAsset(url: url, options: [AVURLAssetPreferPreciseDurationAndTimingKey: true])
            self.asset = asset
            guard let v = try await asset.loadTracks(withMediaType: .video).first else {
                throw EngineError.noVideo(title)
            }
            video = v
            (natural, transform, fps, range) = try await v.load(.naturalSize, .preferredTransform, .nominalFrameRate, .timeRange)
            audio = try await asset.loadTracks(withMediaType: .audio).first
            audioRange = try await audio?.load(.timeRange) ?? .invalid
        }
    }

    private static func sources(_ urls: [URL: String]) async throws -> [URL: Source] {
        try await withThrowingTaskGroup(of: (URL, Source).self) { group in
            var loaded: [URL: Source] = [:]
            var pending = urls.makeIterator()
            func enqueue() {
                if let (url, title) = pending.next() {
                    group.addTask {
                        try Task.checkCancellation()
                        return (url, try await Source(url, title: title))
                    }
                }
            }
            for _ in 0..<4 { enqueue() }
            while let (url, source) = try await group.next() {
                loaded[url] = source
                enqueue()
            }
            return loaded
        }
    }

    struct Locations {
        var found: [UUID: Resolved] = [:]
        var safe: Set<UUID> = []
    }

    static func locations(_ shots: [Shot], copies: URL, checkBackups: Bool) -> Locations {
        var sizes: [String: Int64] = [:]
        var originals: [String: URL] = [:]
        var result = Locations()
        for shot in shots {
            let size = sizes[shot.path] ?? fileSize(shot.path) ?? -1
            sizes[shot.path] = size
            if size >= 0, size == shot.sourceSize {
                let url = originals[shot.path] ?? URL(fileURLWithPath: shot.path, isDirectory: false)
                originals[shot.path] = url
                result.found[shot.id] = Resolved(url: url, offset: 0)
                if !checkBackups { continue }
            }
            if let copy = shot.copy, copy.covers(shot) {
                let url = copies.appendingPathComponent(copy.file, isDirectory: false)
                if FileManager.default.fileExists(atPath: url.path) {
                    result.safe.insert(shot.id)
                    if result.found[shot.id] == nil {
                        result.found[shot.id] = Resolved(url: url, offset: copy.offset)
                    }
                }
            }
        }
        return result
    }

    /// The original file if it is still there and unchanged, otherwise the safe copy.
    static func resolve(_ s: Shot, copies: URL) -> Resolved? {
        if let size = fileSize(s.path), size == s.sourceSize {
            return Resolved(url: URL(fileURLWithPath: s.path), offset: 0)
        }
        if let c = s.copy, c.covers(s) {
            let u = copies.appendingPathComponent(c.file)
            if FileManager.default.fileExists(atPath: u.path) { return Resolved(url: u, offset: c.offset) }
        }
        return nil
    }

    static func makeReel(_ shots: [Shot], copies: URL, settings: ExportSettings = .original) async throws -> Reel {
        guard !shots.isEmpty else { throw EngineError.empty }
        let locations = locations(shots, copies: copies, checkBackups: false)
        let places = shots.map { locations.found[$0.id] }
        let missing = zip(shots, places).filter { $0.1 == nil }.map(\.0)
        guard missing.isEmpty else { throw EngineError.missing(Array(Set(missing.map(\.title))).sorted()) }

        let resolved = places.compactMap { $0 }
        let titles = Dictionary(zip(resolved.map(\.url), shots.map(\.title)), uniquingKeysWith: { first, _ in first })
        let assets = try await sources(titles)
        let comp = AVMutableComposition()
        let vTrack = comp.addMutableTrack(withMediaType: .video, preferredTrackID: 1)!
        let aTrack = comp.addMutableTrack(withMediaType: .audio, preferredTrackID: 2)!
        let layer = AVMutableVideoCompositionLayerInstruction(assetTrack: vTrack)
        var rates: [Int: Double] = [:]
        var starts: [Double] = []
        var cursor = CMTime.zero
        var hasAudio = false
        var shapes: [(title: String, natural: CGSize, transform: CGAffineTransform, at: CMTime)] = []

        for (shot, r) in zip(shots, resolved) {
            try Task.checkCancellation()
            guard let source = assets[r.url] else { throw EngineError.noVideo(shot.title) }
            let want = CMTimeRange(start: cm(shot.start - r.offset), end: cm(shot.end - r.offset))
            let range = want.intersection(source.range)
            guard range.duration > .zero else { throw EngineError.noVideo(shot.title) }

            starts.append(cursor.seconds)
            try vTrack.insertTimeRange(range, of: source.video, at: cursor)
            if let a = source.audio {
                let aRange = range.intersection(source.audioRange)
                if aRange.duration > .zero {
                    try aTrack.insertTimeRange(aRange, of: a, at: cursor + (aRange.start - range.start))
                    hasAudio = true
                }
            }

            shapes.append((shot.title, source.natural, source.transform, cursor))
            let fps = source.fps
            rates[Int((fps > 0 ? fps : 30).rounded()), default: 0] += range.duration.seconds
            cursor = cursor + range.duration
        }
        if !hasAudio { comp.removeTrack(aTrack) }

        // Never shrink: the frame is as big as the largest source. Others are fitted and centred.
        var size = CGSize(width: 1920, height: 1080)
        for s in shapes {
            let box = CGRect(origin: .zero, size: s.natural).applying(s.transform)
            if box.width > size.width { size = CGSize(width: box.width, height: (box.width * 9 / 16 / 2).rounded() * 2) }
        }
        if let h = settings.height {
            size = CGSize(width: (size.width * CGFloat(h) / size.height / 2).rounded() * 2, height: CGFloat(h))
        }
        for s in shapes {
            let box = CGRect(origin: .zero, size: s.natural).applying(s.transform)
            let k = min(size.width / box.width, size.height / box.height)
            layer.setTransform(s.transform
                .concatenating(CGAffineTransform(translationX: -box.minX, y: -box.minY))
                .concatenating(CGAffineTransform(scaleX: k, y: k))
                .concatenating(CGAffineTransform(translationX: (size.width - box.width * k) / 2,
                                                 y: (size.height - box.height * k) / 2)), at: s.at)
        }
        let first = shapes[0]
        vTrack.preferredTransform = first.transform
        let odd = shapes.filter {
            $0.transform != first.transform ||
            abs($0.natural.width / $0.natural.height - first.natural.width / first.natural.height) > 0.01
        }

        // Use the frame rate most of the reel already has, so it doesn't stutter.
        let fps = settings.fps ?? min(60, rates.max { $0.value < $1.value }?.key ?? 50)
        let ins = AVMutableVideoCompositionInstruction()
        ins.timeRange = CMTimeRange(start: .zero, duration: cursor)
        ins.layerInstructions = [layer]
        let vc = AVMutableVideoComposition()
        vc.renderSize = size
        vc.frameDuration = CMTime(value: 1, timescale: CMTimeScale(fps))
        vc.instructions = [ins]
        vc.colorPrimaries = AVVideoColorPrimaries_ITU_R_709_2
        vc.colorTransferFunction = AVVideoTransferFunction_ITU_R_709_2
        vc.colorYCbCrMatrix = AVVideoYCbCrMatrix_ITU_R_709_2
        return Reel(needsConversion: Array(Set(odd.map(\.title))).sorted(),
                    composition: comp, video: vc, starts: starts, duration: cursor.seconds,
                    directPlayback: shapes.allSatisfy { $0.natural == first.natural && $0.transform == first.transform })
    }

    /// Writes to a hidden temporary file first, so a failed or cancelled export never leaves half a video.
    static func export(_ shots: [Shot], copies: URL, to dest: URL, settings: ExportSettings,
                       progress: @escaping @Sendable (Double) -> Void) async throws {
        let reel = try await makeReel(shots, copies: copies, settings: settings)
        if settings.isOriginal, !reel.needsConversion.isEmpty {
            throw EngineError.export("These clips are a different shape or rotation, so they can't be joined untouched: "
                + reel.needsConversion.joined(separator: ", ") + ". Remove them or choose another quality.")
        }
        let preset = settings.isOriginal ? AVAssetExportPresetPassthrough : AVAssetExportPresetHEVCHighestQuality
        guard let s = AVAssetExportSession(asset: reel.composition, presetName: preset) else {
            throw EngineError.export("This Mac couldn't start the export.")
        }
        if !settings.isOriginal {
            s.videoComposition = reel.video
            if let m = settings.limit(at: 1 / reel.video.frameDuration.seconds) { s.fileLengthLimit = Int64(reel.duration * m * 1_000_000 / 8) }
        }
        s.shouldOptimizeForNetworkUse = true
        let tmp = dest.deletingLastPathComponent().appendingPathComponent(".simple_video_editor-\(UUID().uuidString).mp4")
        defer { try? FileManager.default.removeItem(at: tmp) }
        let watcher = Task {
            for await state in s.states(updateInterval: 0.25) {
                if case .exporting(let p) = state { progress(p.fractionCompleted) }
            }
        }
        defer { watcher.cancel() }
        try await s.export(to: tmp, as: .mp4)
        try Task.checkCancellation()
        try await check(tmp, against: reel)
        try Task.checkCancellation()
        if FileManager.default.fileExists(atPath: dest.path) {
            _ = try FileManager.default.replaceItemAt(dest, withItemAt: tmp)
        } else {
            try FileManager.default.moveItem(at: tmp, to: dest)
        }
    }

    /// Nothing replaces an existing video until the new one is known to be complete and playable.
    private static func check(_ url: URL, against reel: Reel) async throws {
        let a = AVURLAsset(url: url)
        let problem = EngineError.export("The finished video didn't pass its check, so nothing was saved. Please try again.")
        guard try await a.load(.isPlayable),
              let v = try await a.loadTracks(withMediaType: .video).first, try await v.load(.isDecodable),
              abs(try await v.load(.timeRange).duration.seconds - reel.duration) < 0.1 else { throw problem }
        if !reel.composition.tracks(withMediaType: .audio).isEmpty, try await a.loadTracks(withMediaType: .audio).isEmpty { throw problem }
        let g = AVAssetImageGenerator(asset: a)
        for t in reel.starts.suffix(3) + [max(0, reel.duration - 0.1)] { _ = try await g.image(at: cm(t)) }
    }

    /// Length of the picture itself; sound can run a few milliseconds longer.
    static func videoDuration(_ url: URL) async throws -> Double {
        guard let v = try await AVURLAsset(url: url).loadTracks(withMediaType: .video).first else {
            throw EngineError.noVideo(url.lastPathComponent)
        }
        return try await v.load(.timeRange).end.seconds
    }

    static func frameRate(_ url: URL) async -> Double {
        guard let v = try? await AVURLAsset(url: url).loadTracks(withMediaType: .video).first,
              let r = try? await v.load(.nominalFrameRate), r > 0 else { return 30 }
        return Double(r)
    }

    /// Keeps the footage a shot needs. Long videos: just the clip plus a few spare seconds, without
    /// re-encoding. Otherwise the whole file (takes no extra space while the original exists).
    static func makeCopy(_ s: Shot, copies: URL) async throws -> SafeCopy? {
        guard fileSize(s.path) == s.sourceSize else { return s.copy }
        let fm = FileManager.default
        try fm.createDirectory(at: copies, withIntermediateDirectories: true)
        let src = URL(fileURLWithPath: s.path)

        if s.sourceDuration > 60, s.duration < s.sourceDuration / 2 {
            let from = max(0, s.start - 5), to = min(s.sourceDuration, s.end + 5)
            let file = "\(s.id.uuidString)-\(Int(from * 100))-\(Int(to * 100)).mov"
            let out = copies.appendingPathComponent(file)
            if !fm.fileExists(atPath: out.path) {
                let asset = AVURLAsset(url: src)
                guard let e = AVAssetExportSession(asset: asset, presetName: AVAssetExportPresetPassthrough) else { return nil }
                e.timeRange = CMTimeRange(start: cm(from), end: cm(to))
                let tmp = copies.appendingPathComponent(".tmp-\(UUID().uuidString).mov")
                defer { try? fm.removeItem(at: tmp) }
                try await e.export(to: tmp, as: .mov)
                try fm.moveItem(at: tmp, to: out)
            }
            let d = try await AVURLAsset(url: out).load(.duration).seconds
            return SafeCopy(file: file, offset: from, duration: d)
        }

        let key = SHA256.hash(data: Data("\(s.path)|\(s.sourceSize)".utf8)).prefix(8).map { String(format: "%02x", $0) }.joined()
        let file = "\(key).\(src.pathExtension)"
        let out = copies.appendingPathComponent(file)
        if !fm.fileExists(atPath: out.path) {
            let tmp = copies.appendingPathComponent(".tmp-\(UUID().uuidString).\(src.pathExtension)")
            defer { try? fm.removeItem(at: tmp) }
            try fm.copyItem(at: src, to: tmp)
            try fm.moveItem(at: tmp, to: out)
        }
        return SafeCopy(file: file, offset: 0, duration: s.sourceDuration)
    }
}
