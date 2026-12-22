import AVFoundation

/// Music under the whole reel. The file is the app's own copy, kept beside the footage copies.
struct Music: Codable, Equatable {
    var file: String
    var title: String
    var volume: Double?     // missing means as recorded
    var loudness: Double { min(1, max(0, volume ?? 1)) }
}

/// How one clip gives way to the next.
///
/// A crossfade shows two clips at once, so they overlap and the reel gets shorter by each overlap.
/// The other way, keeping the length, would need footage from outside the trim: moments someone chose
/// to cut, or that don't exist when a whole video is used. So each clip keeps its own length and
/// begins where its fade in begins. A fade through black has no overlap and never changes the length.
enum Fade: String, CaseIterable, Identifiable {
    case none, black, crossfade
    var id: String { rawValue }
    var name: String {
        switch self {
        case .none: return "None"
        case .black: return "Fade through black"
        case .crossfade: return "Crossfade"
        }
    }

    /// Seconds each join takes, given how long the clips last. Never more than a third of a clip,
    /// so even a very short one is seen on its own between two fades.
    func joins(_ lengths: [Double]) -> [Double] {
        self == .none ? [] : zip(lengths, lengths.dropFirst()).map { min(0.5, min($0, $1) / 3) }
    }

    /// How much sooner each clip after the first begins than it would with plain cuts.
    func overlaps(_ lengths: [Double]) -> [Double] { self == .crossfade ? joins(lengths) : [] }

    /// When a clip appears and disappears. Nothing for the very first start and the very last end.
    func edges(_ clips: [CMTimeRange], _ joins: [CMTime]) -> [(enter: CMTimeRange?, leave: CMTimeRange?)] {
        clips.enumerated().map { i, clip in
            let before = i > 0 && i <= joins.count ? joins[i - 1] : nil, after = i < joins.count ? joins[i] : nil
            guard self == .black else {
                return (before.map { CMTimeRange(start: clip.start, duration: $0) },
                        after.map { CMTimeRange(start: clip.end - $0, duration: $0) })
            }
            // Half of the time on each side, and black for a moment, so at least one frame is fully dark.
            func ramp(_ d: CMTime) -> CMTime { cm(d.seconds * 5 / 12) }
            return (before.map { CMTimeRange(start: clip.start + cm($0.seconds / 12), duration: ramp($0)) },
                    after.map { CMTimeRange(start: clip.end - cm($0.seconds / 2), duration: ramp($0)) })
        }
    }
}

/// What is added to the clips as a whole.
struct Finish: Equatable {
    var fade = Fade.none
    var music: Music?

    /// Where each clip begins and where the last one ends, for clips that last this long.
    func timeline(_ lengths: [Double]) -> (starts: [Double], end: Double) {
        let overlaps = fade.overlaps(lengths)
        var starts: [Double] = [], end = 0.0
        for (i, length) in lengths.enumerated() {
            if i > 0, !overlaps.isEmpty { end -= overlaps[i - 1] }
            starts.append(end)
            end += length
        }
        return (starts, end)
    }

    /// In words, what an untouched copy of these clips couldn't hold.
    func extras(clips: Int) -> String? {
        let fades = fade != .none && clips > 1
        return music != nil ? (fades ? "music and fades" : "music") : fades ? "fades" : nil
    }
}

/// highlights.json. Everything but the clips is left out when it isn't used, and other versions ignore it.
struct Project: Codable {
    var shots: [Shot]
    var music: Music?
    var fade: String?

    init(shots: [Shot], finish: Finish) {
        self.shots = shots
        music = finish.music
        fade = finish.fade == .none ? nil : finish.fade.rawValue
    }
    init(from decoder: Decoder) throws {
        let c = try decoder.container(keyedBy: CodingKeys.self)
        shots = try c.decode([Shot].self, forKey: .shots)
        // Something unexpected here must never cost anyone their list of clips.
        music = try? c.decodeIfPresent(Music.self, forKey: .music)
        fade = try? c.decodeIfPresent(String.self, forKey: .fade)
    }
    var finish: Finish { Finish(fade: fade.flatMap(Fade.init) ?? .none, music: music) }
}

extension Project {
    /// Drops copies no saved list still names. Called only after highlights.json has decoded.
    static func tidy(home: URL, copies: URL, data: Data, project: Project) {
        let fm = FileManager.default
        let marker = home.appendingPathComponent("highlights-empty")
        let backup = home.appendingPathComponent("highlights-backup.json")
        // Lists set aside because they couldn't be read. Nil if we can't tell.
        let damaged = (try? fm.contentsOfDirectory(atPath: home.path))?.filter { $0.hasPrefix("highlights-unreadable-") }
        // Next to a damaged list the backup may be the only good one left, so then an empty list doesn't count.
        if project.shots.isEmpty, damaged?.isEmpty == true {
            if fm.fileExists(atPath: marker.path) {
                // Second empty open in a row: the backup is the previous reel, and nothing on screen uses it.
                var cleared = true
                if fm.fileExists(atPath: backup.path) {
                    do { try fm.removeItem(at: backup) } catch { cleared = false }
                }
                // Leave the marker when the backup is still there, so the next open tries again.
                if cleared { try? fm.removeItem(at: marker) }
            } else {
                // First empty open keeps the backup, in case the next open still needs it.
                fm.createFile(atPath: marker.path, contents: Data())
                return
            }
        } else if fm.fileExists(atPath: marker.path) {
            try? fm.removeItem(at: marker)
        }

        var used = Set(project.shots.compactMap { $0.copy?.file })
        if let file = project.music?.file { used.insert(file) }
        var loose: [Data] = []
        var keepAll = damaged == nil
        if fm.fileExists(atPath: backup.path) {
            if let raw = try? Data(contentsOf: backup) {
                if let old = try? JSONDecoder().decode(Project.self, from: raw) {
                    used.formUnion(old.shots.compactMap { $0.copy?.file })
                    if let file = old.music?.file { used.insert(file) }
                } else {
                    loose.append(raw)     // names in a backup that will not decode still count
                }
            } else {
                keepAll = true     // unreadable bytes: we cannot tell which copies it names
            }
        }
        let files = (try? fm.contentsOfDirectory(atPath: copies.path)) ?? []
        for name in damaged ?? [] {
            // Broken JSON is still a list the person may repair, so its copy names have to stay.
            guard let raw = try? Data(contentsOf: home.appendingPathComponent(name)) else { keepAll = true; break }
            loose.append(raw)
        }
        if !keepAll {
            for raw in loose {
                let text = String(decoding: raw, as: UTF8.self)
                // A cut-off file still holds the name whole. Encoder writes "/" as "\/", and these names have none.
                for f in files where text.contains(f) { used.insert(f) }
            }
            // Not in the background: done later, it could take away a copy that was only just made.
            let ours = /[0-9a-f]{16}\.\w+|[0-9A-F\-]{36}-\d+-\d+\.mov|\.tmp-.+|music-[0-9A-F\-]{36}\..+/
            for f in files where !used.contains(f) && f.wholeMatch(of: ours) != nil {
                try? fm.removeItem(at: copies.appendingPathComponent(f))
            }
        }
        // The list as it was when the app opened, in case something goes wrong later.
        if !project.shots.isEmpty { try? data.write(to: backup, options: .atomic) }
    }
}

extension Engine {
    /// One clip as it sits in the finished reel.
    struct Placed {
        var track: Int              // which of the picture and sound tracks it is on
        var range: CMTimeRange
        var transform: CGAffineTransform
        var box: CGRect             // the part of the frame its picture covers
        var volume: Float
    }

    /// The picture for clips that overlap: each clip alone, then the two around each join.
    static func crossfades(_ clips: [Placed], _ edges: [(enter: CMTimeRange?, leave: CMTimeRange?)],
                           tracks: [AVCompositionTrack]) -> [AVMutableVideoCompositionInstruction] {
        func layer(_ c: Placed) -> AVMutableVideoCompositionLayerInstruction {
            let l = AVMutableVideoCompositionLayerInstruction(assetTrack: tracks[c.track])
            l.setTransform(c.transform, at: .zero)
            return l
        }
        func instruction(_ range: CMTimeRange, _ layers: [AVMutableVideoCompositionLayerInstruction]) -> AVMutableVideoCompositionInstruction {
            let i = AVMutableVideoCompositionInstruction()
            i.timeRange = range
            i.layerInstructions = layers
            return i
        }
        var all: [AVMutableVideoCompositionInstruction] = []
        for (i, clip) in clips.enumerated() {
            let alone = CMTimeRange(start: edges[i].enter?.end ?? clip.range.start, end: edges[i].leave?.start ?? clip.range.end)
            all.append(instruction(alone, [layer(clip)]))
            guard let join = edges[i].leave, i + 1 < clips.count else { continue }
            // The larger picture goes on top and changes, over a steady smaller one. That is an even mix
            // where they meet, and a fade to or from black around the smaller one, without a jump.
            let next = clips[i + 1], old = layer(clip), new = layer(next)
            if next.box.insetBy(dx: -1, dy: -1).contains(clip.box) {
                new.setOpacityRamp(fromStartOpacity: 0, toEndOpacity: 1, timeRange: join)
                all.append(instruction(join, [new, old]))
            } else {
                old.setOpacityRamp(fromStartOpacity: 1, toEndOpacity: 0, timeRange: join)
                // Neither covers the other, such as upright and wide in a square: both have to fade.
                if !clip.box.insetBy(dx: -1, dy: -1).contains(next.box) {
                    new.setOpacityRamp(fromStartOpacity: 0, toEndOpacity: 1, timeRange: join)
                }
                all.append(instruction(join, [old, new]))
            }
        }
        return all
    }

    /// A level ramp over every part of each clip. Single points would be blended into each other across the clips.
    static func levels(_ clips: [Placed], _ edges: [(enter: CMTimeRange?, leave: CMTimeRange?)],
                       tracks: [AVCompositionTrack]) -> [AVMutableAudioMixInputParameters] {
        let all = tracks.map { AVMutableAudioMixInputParameters(track: $0) }
        for (i, (clip, edge)) in zip(clips, edges).enumerated() {
            let p = all[clip.track], v = clip.volume
            // A track that starts later is at full level until told otherwise, which would let a click through.
            if i > 0, i < tracks.count { p.setVolumeRamp(fromStartVolume: 0, toEndVolume: 0, timeRange: CMTimeRange(start: .zero, end: clip.range.start)) }
            if let r = edge.enter { p.setVolumeRamp(fromStartVolume: 0, toEndVolume: v, timeRange: r) }
            p.setVolumeRamp(fromStartVolume: v, toEndVolume: v, timeRange:
                CMTimeRange(start: edge.enter?.end ?? clip.range.start, end: edge.leave?.start ?? clip.range.end))
            if let r = edge.leave { p.setVolumeRamp(fromStartVolume: v, toEndVolume: 0, timeRange: r) }
        }
        return all
    }

    /// Lays the music from the start to the end of the reel, again and again if it is shorter, and fades it out.
    static func lay(_ music: Music, copies: URL, under comp: AVMutableComposition, until end: CMTime) async throws -> AVMutableAudioMixInputParameters {
        let url = copies.appendingPathComponent(music.file, isDirectory: false)
        let asset = AVURLAsset(url: url, options: [AVURLAssetPreferPreciseDurationAndTimingKey: true])
        guard FileManager.default.fileExists(atPath: url.path),
              let source = try? await asset.loadTracks(withMediaType: .audio).first,
              case let whole = try await source.load(.timeRange), whole.duration > .zero,
              let track = comp.addMutableTrack(withMediaType: .audio, preferredTrackID: kCMPersistentTrackID_Invalid) else {
            throw EngineError.export("The music “\(music.title)” can't be found or played. Choose it again, or remove it from your highlights.")
        }
        var at = CMTime.zero
        while at < end {
            try Task.checkCancellation()
            let piece = CMTimeRange(start: whole.start, duration: min(whole.duration, end - at))
            try track.insertTimeRange(piece, of: source, at: at)
            at = at + piece.duration
        }
        let fade = cm(min(2, end.seconds / 3)), v = Float(music.loudness)
        let p = AVMutableAudioMixInputParameters(track: track)
        p.setVolumeRamp(fromStartVolume: v, toEndVolume: v, timeRange: CMTimeRange(start: .zero, end: end - fade))
        p.setVolumeRamp(fromStartVolume: v, toEndVolume: 0, timeRange: CMTimeRange(start: end - fade, end: end))
        return p
    }

    /// Copies music into the app's own folder, so the original can be moved or deleted.
    static func keepMusic(_ url: URL, copies: URL) async throws -> Music {
        let fm = FileManager.default, title = url.deletingPathExtension().lastPathComponent
        try fm.createDirectory(at: copies, withIntermediateDirectories: true)
        // Unlike a footage copy's, this name isn't one that earlier versions tidy away.
        let file = "music-\(UUID().uuidString).\(url.pathExtension)", out = copies.appendingPathComponent(file)
        do {
            try fm.copyItem(at: url, to: out)
            let asset = AVURLAsset(url: out)
            guard let track = try await asset.loadTracks(withMediaType: .audio).first,
                  try await asset.load(.isPlayable), try await !asset.load(.hasProtectedContent) else {
                throw EngineError.export("“\(title)” can't be used. It may be protected, or not a sound file this device can play.")
            }
            guard try await track.load(.timeRange).duration.seconds >= 1 else {
                throw EngineError.export("“\(title)” is too short to use as music.")
            }
        } catch {
            try? fm.removeItem(at: out)
            throw error
        }
        return Music(file: file, title: title, volume: 0.5)     // leaves room for the sound of the clips
    }
}
