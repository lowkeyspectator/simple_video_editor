import AVFoundation
import Foundation

/// What can be told about a video without comparing every byte.
struct Footage: Equatable {
    var url: URL
    var size: Int64
    var duration: Double
    var picture: CGSize     // as shown, so upright for a phone video

    static func read(_ url: URL) async throws -> Footage {
        guard let track = try await AVURLAsset(url: url).loadTracks(withMediaType: .video).first,
              let size = fileSize(url.path) else { throw EngineError.noVideo(url.lastPathComponent) }
        let (natural, transform, range, playable) = try await track.load(.naturalSize, .preferredTransform, .timeRange, .isDecodable)
        guard playable else { throw EngineError.noVideo(url.lastPathComponent) }
        let box = CGRect(origin: .zero, size: natural).applying(transform)
        return Footage(url: url, size: size, duration: range.end.seconds, picture: CGSize(width: box.width.rounded(), height: box.height.rounded()))
    }
}

/// The rules for pointing clips at a video that was moved or renamed.
enum Relink {
    enum Fit: Equatable { case same, unsure(String), different(String) }

    /// Missing clips cut from the same original as this one, itself included.
    static func family(of shot: Shot, in shots: [Shot], missing: Set<UUID>) -> [Shot] {
        shots.filter { missing.contains($0.id) && $0.path == shot.path && $0.sourceSize == shot.sourceSize }
    }

    /// `picture` is the lost video's, when a copy of some part of it is left to tell.
    static func fit(_ found: Footage, for clips: [Shot], picture: CGSize?) -> Fit {
        guard let lost = clips.first else { return .different("There is no clip to find footage for.") }
        let name = found.url.lastPathComponent, apart = abs(found.duration - lost.sourceDuration)
        if apart > 1 {
            return .different("“\(name)” is \(clock(found.duration, tenths: true)) long, but the missing video was \(clock(lost.sourceDuration, tenths: true)). It isn't the same video, so the clips would show the wrong moments.")
        }
        if clips.contains(where: { $0.start > found.duration - 0.1 }) {
            return .different("“\(name)” ends before one of the clips begins, so it can't be used.")
        }
        if found.size == lost.sourceSize { return .same }
        if apart > 0.1 {
            return .unsure("“\(name)” is almost as long as the missing video, but not exactly. The clips may be slightly off.")
        }
        guard let picture else {
            return .unsure("“\(name)” is as long as the missing video, but it isn't the same file. It may be another version, or a different video.")
        }
        if picture == found.picture { return .same }
        func text(_ s: CGSize) -> String { "\(Int(s.width)) × \(Int(s.height))" }
        return .unsure("“\(name)” is as long as the missing video, but its picture is \(text(found.picture)) instead of \(text(picture)). It may be another version, or a different video.")
    }

    /// The list doesn't store the picture size, but any clip's own copy of the same original still has it.
    static func picture(of lost: Shot, in shots: [Shot], copies: URL) async -> CGSize? {
        for s in shots where s.path == lost.path && s.sourceSize == lost.sourceSize {
            if let copy = s.copy, let known = try? await Footage.read(copies.appendingPathComponent(copy.file)) { return known.picture }
        }
        return nil
    }

    /// Clips that now come from `found`. They get a new identity: a safe copy belongs to a clip, and one
    /// made from a video chosen by mistake must never be used again after undo.
    static func apply(_ found: Footage, to ids: Set<UUID>, in shots: [Shot]) -> [Shot] {
        shots.map { s in
            guard ids.contains(s.id) else { return s }
            var s = s
            s.id = UUID()
            s.path = found.url.path
            s.sourceSize = found.size
            s.sourceDuration = found.duration
            s.end = min(s.end, found.duration)
            s.copy = nil
            return s
        }
    }

    /// The obvious fix: a video with the same name and size in the folder on screen. Nil when there is none.
    static func automatic(_ shots: [Shot], missing: Set<UUID>, videos: [URL]) async -> [Shot]? {
        let named = Dictionary(videos.map { ($0.lastPathComponent, $0) }, uniquingKeysWith: { first, _ in first })
        var moved: [String: String] = [:], tried: Set<String> = []
        var list = shots
        for (i, s) in shots.enumerated() where missing.contains(s.id) {
            let key = "\(s.path)|\(s.sourceSize)"
            if tried.insert(key).inserted, let url = named[(s.path as NSString).lastPathComponent], url.path != s.path,
               fileSize(url.path) == s.sourceSize, let found = try? await Footage.read(url),
               fit(found, for: [s], picture: nil) == .same { moved[key] = url.path }
            if let path = moved[key] { list[i].path = path }     // the same footage, so everything else stays
        }
        return moved.isEmpty ? nil : list
    }
}
