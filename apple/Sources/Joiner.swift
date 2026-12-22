import AVFoundation
import Foundation
import VideoToolbox

/// Joins recordings without encoding them again. The recorded pictures are copied as they are; only the few
/// between a cut and the next key picture are encoded, because they can't be decoded on their own.
///
/// The system's own exporter can do this too, but it hides the pictures before a cut with an edit list and adds
/// a sample entry for each kind of footage. Windows and Android read such files wrongly. So this writes the file
/// itself: one sample entry, no edit list on the pictures, and times that need no correction.
enum Joiner {
    typealias Part = (url: URL, range: CMTimeRange)

    struct Failure: LocalizedError {
        var message: String
        init(_ message: String) { self.message = message }
        var errorDescription: String? { message }
    }

    /// Why these clips can't be joined untouched, in plain words, or nil if they can. Reads only the headers.
    static func problem(_ parts: [Part]) async throws -> String? {
        do { _ = try await sources(parts); return nil } catch let e as Failure { return e.message }
    }

    /// Writes to a hidden temporary file first, so a failed or cancelled join leaves nothing behind.
    static func join(_ parts: [Part], to dest: URL, progress: @escaping @Sendable (Double) -> Void) async throws {
        try await join(parts, to: dest, exact: false, progress: progress)
    }

    private static func join(_ parts: [Part], to dest: URL, exact: Bool, progress: @escaping @Sendable (Double) -> Void) async throws {
        let sources = try await sources(parts)
        // A clip can't be longer than its recording's pictures, even where the sound goes on.
        let parts = try merged(parts.map { p in
            let edits = sources[p.url]!.pictures.edits.map(\.shown), all = CMTimeRange(start: edits.first?.start ?? .zero, end: edits.last?.end ?? .zero), range = p.range.intersection(all)
            guard range.duration > .zero else { throw EngineError.noVideo(sources[p.url]!.name) }
            return (p.url, range)
        })
        let picture = try Picture(parts, sources), sound = try Sound(parts, sources, exact: exact)
        try Task.checkCancellation()
        let fm = FileManager.default
        let tmp = dest.deletingLastPathComponent().appendingPathComponent(".simple_video_editor-\(UUID().uuidString).mp4")
        defer { try? fm.removeItem(at: tmp) }
        try write(picture, sound, to: tmp, progress: progress)
        try Task.checkCancellation()
        if fm.fileExists(atPath: dest.path) { _ = try fm.replaceItemAt(dest, withItemAt: tmp) }
        else { try fm.moveItem(at: tmp, to: dest) }
    }

    /// Rewrites a finished video so that its first picture is at 0 without an edit list, which some Windows
    /// versions ignore. Every picture is copied, and so is the sound if it is in one piece. Exports of several
    /// clips have an edit for each, skipping less than a packet, so their sound is encoded again to stay exact.
    /// `dest` may be the same file.
    static func settle(_ url: URL, to dest: URL, progress: @escaping @Sendable (Double) -> Void = { _ in }) async throws {
        guard let v = try await AVURLAsset(url: url).loadTracks(withMediaType: .video).first else { throw EngineError.noVideo(url.lastPathComponent) }
        try await join([(url, try await v.load(.timeRange))], to: dest, exact: true, progress: progress)
    }

    /// A recording that was only split, with nothing removed, needs no work at the split.
    private static func merged(_ parts: [Part]) -> [Part] {
        parts.reduce(into: []) { done, p in
            if let last = done.last, last.url == p.url, last.range.end == p.range.start { done[done.count - 1].range.duration = last.range.duration + p.range.duration }
            else { done.append(p) }
        }
    }

    // MARK: Reading the recordings

    struct Packet {
        var offset: Int64, size: Int, pts: Int64, length: Int64   // times in the track's own units
        var format: Int32, sync: Bool, full: Bool
    }

    /// Every packet of a track in decoding order, and how the file's edit list places them in time.
    final class Track {
        let timescale: Int32, formats: [CMFormatDescription], packets: [Packet]
        let edits: [(media: CMTimeRange, shown: CMTimeRange)]
        /// Packet numbers in the order they are shown.
        lazy var order = packets.indices.sorted { packets[$0].pts < packets[$1].pts }

        init(_ track: AVAssetTrack, name: String) async throws {
            let (scale, formats, segments) = try await track.load(.naturalTimeScale, .formatDescriptions, .segments)
            (timescale, self.formats) = (scale, formats)
            edits = try segments.filter { !$0.isEmpty }.map {
                let m = $0.timeMapping
                guard abs(m.source.duration.seconds - m.target.duration.seconds) < 0.001 else { throw Failure("“\(name)” has parts that play faster or slower, so it can't be copied untouched.") }
                return (m.source, m.target)
            }
            var list: [Packet] = [], last: CMFormatDescription?, kind: Int32 = 0
            guard try await track.load(.canProvideSampleCursors), let c = track.makeSampleCursorAtFirstSampleInDecodeOrder(), c.currentChunkStorageURL != nil else { throw Failure("“\(name)” can't be read piece by piece.") }
            repeat {
                if formats.count > 1 {
                    let f = c.copyCurrentSampleFormatDescription()
                    if last == nil || !CFEqual(f, last!) { kind = Int32(formats.firstIndex { CFEqual($0, f) } ?? 0); last = f }
                }
                let at = c.currentSampleStorageRange, sync = c.currentSampleSyncInfo
                list.append(Packet(offset: at.offset, size: Int(at.length), pts: c.presentationTimeStamp.convertScale(scale, method: .default).value,
                                   length: c.currentSampleDuration.convertScale(scale, method: .default).value, format: kind,
                                   sync: sync.sampleIsFullSync.boolValue || sync.sampleIsPartialSync.boolValue, full: sync.sampleIsFullSync.boolValue))
            } while c.stepInDecodeOrder(byCount: 1) == 1
            packets = list
        }

        func time(_ value: Int64) -> CMTime { CMTime(value: value, timescale: timescale) }

        /// The pieces of the recording that are shown in this range, and how far into the range each begins.
        func pieces(_ range: CMTimeRange) -> [(media: CMTimeRange, after: CMTime)] {
            edits.compactMap { e in
                let r = range.intersection(e.shown)
                guard r.duration > .zero else { return nil }
                return (CMTimeRange(start: e.media.start + (r.start - e.shown.start), duration: r.duration), r.start - range.start)
            }
        }
    }

    final class Source {
        let url: URL, name: String, asset: AVURLAsset, video: AVAssetTrack, audio: AVAssetTrack?
        let natural: CGSize, transform: CGAffineTransform, looks: [Look], formats: [CMFormatDescription]
        private(set) var pictures: Track!, sounds: Track?

        init(_ url: URL) async throws {
            let name = url.deletingPathExtension().lastPathComponent
            (self.url, self.name) = (url, name)
            asset = AVURLAsset(url: url, options: [AVURLAssetPreferPreciseDurationAndTimingKey: true])
            guard let v = try await asset.loadTracks(withMediaType: .video).first else { throw Failure("“\(name)” has no video that this device can play.") }
            video = v
            audio = try await asset.loadTracks(withMediaType: .audio).first
            (natural, transform, formats) = try await v.load(.naturalSize, .preferredTransform, .formatDescriptions)
            looks = try formats.map { try Look($0, name: name) }
            guard !looks.isEmpty else { throw Failure("“\(name)” has no video that this device can play.") }
        }

        func index() async throws {
            pictures = try await Track(video, name: name)
            if let audio { sounds = try await Track(audio, name: name) }
        }
    }

    private static func sources(_ parts: [Part]) async throws -> [URL: Source] {
        guard !parts.isEmpty else { throw EngineError.empty }
        var all: [URL: Source] = [:], first: Source?
        for p in parts where all[p.url] == nil {
            try Task.checkCancellation()
            let s = try await Source(p.url)
            for l in s.looks { if let why = l.difference(from: (first ?? s).looks[0]) { throw Failure("“\(s.name)” \(why), so these clips can't be joined untouched.") } }
            if let first {
                let (t, u) = (s.transform, first.transform)
                guard t.a == u.a, t.b == u.b, t.c == u.c, t.d == u.d else { throw Failure("“\(s.name)” is turned a different way, so these clips can't be joined untouched.") }
                guard abs(s.natural.width - first.natural.width) < 1, abs(s.natural.height - first.natural.height) < 1
                else { throw Failure("“\(s.name)” is a different shape, so these clips can't be joined untouched.") }
            } else { first = s }
            try await s.index()
            all[p.url] = s
        }
        return all
    }

    /// What two recordings must have in common to share one sample entry.
    struct Look {
        let hevc: Bool, size: CMVideoDimensions, depth: Int, profile: Int, prefix: Int
        let sets: [Data]            // SPS and PPS, with VPS first in HEVC
        let entry: Data             // the sample entry, as MP4 stores it
        let full: Bool, colours: [String?], aspect: [Int], format: CMFormatDescription

        init(_ f: CMFormatDescription, name: String) throws {
            func no(_ why: String) -> Failure { Failure("“\(name)” \(why), so it can't be copied untouched.") }
            let hevc: Bool
            switch CMFormatDescriptionGetMediaSubType(f) {
            case kCMVideoCodecType_H264, 0x61766333: hevc = false     // avc1, avc3
            case kCMVideoCodecType_HEVC, 0x68657631: hevc = true      // hvc1, hev1
            default: throw no("isn't H.264 or HEVC video")
            }
            var block: CMBlockBuffer?
            CMVideoFormatDescriptionCopyAsBigEndianImageDescriptionBlockBuffer(allocator: nil, videoFormatDescription: f, stringEncoding: CFStringGetSystemEncoding(), flavor: .isoFamily, blockBufferOut: &block)
            guard var e = try block?.dataBytes(), e.count > 86 else { throw no("has an unusual video format") }
            e.replaceSubrange(4..<16, with: Data((hevc ? "hvc1" : "avc1").utf8) + number(1, 8))   // the media is in this file
            let boxes = Joiner.boxes(e, from: 86)
            guard let config = boxes.first(where: { $0.type == (hevc ? "hvcC" : "avcC") }).map({ [UInt8]($0.body) }), config.count > (hevc ? 22 : 6) else { throw no("has an unusual video format") }
            if boxes.contains(where: { ["lhvC", "vexu"].contains($0.type) }) { throw no("is a spatial video") }

            var count = 0, length: Int32 = 4, found: [Data] = [], i = 0
            repeat {
                var p: UnsafePointer<UInt8>?, n = 0
                let s = hevc ? CMVideoFormatDescriptionGetHEVCParameterSetAtIndex(f, parameterSetIndex: i, parameterSetPointerOut: &p, parameterSetSizeOut: &n, parameterSetCountOut: &count, nalUnitHeaderLengthOut: &length)
                             : CMVideoFormatDescriptionGetH264ParameterSetAtIndex(f, parameterSetIndex: i, parameterSetPointerOut: &p, parameterSetSizeOut: &n, parameterSetCountOut: &count, nalUnitHeaderLengthOut: &length)
                if s == noErr, let p, n > 0, hevc ? (32...34).contains(p[0] >> 1 & 63) : (7...8).contains(p[0] & 31) { found.append(Data(bytes: p, count: n)) }
                i += 1
            } while i < count
            if hevc, found.contains(where: { $0[0] & 1 != 0 || $0[1] >> 3 != 0 }) { throw no("has a second layer, such as a see-through background") }
            guard found.count >= (hevc ? 3 : 2) else { throw no("doesn't say how to decode it") }

            var chroma = 1, progressive = true
            if hevc {
                (profile, chroma, depth) = (Int(config[1]) & 31, Int(config[16]) & 3, 8 + Int(max(config[17] & 7, config[18] & 7)))
            } else {
                guard let sps = found.first(where: { $0[0] & 31 == 7 }) else { throw no("doesn't say how to decode it") }
                let s = H264Setup(sps)
                (profile, chroma, depth, progressive) = (s.profile, s.chroma, s.depth, s.progressive)
            }
            let ext = CMFormatDescriptionGetExtensions(f) as? [String: Any] ?? [:]
            if let n = ext[kCMFormatDescriptionExtension_FieldCount as String] as? Int, n > 1 { progressive = false }
            guard progressive else { throw no("is interlaced") }
            guard chroma == 1 else { throw no("stores its colours in an unusual way") }
            guard depth == 8 || (hevc && depth == 10) else { throw no("has \(depth)-bit colour that this device can't write") }
            full = (ext[kCMFormatDescriptionExtension_FullRangeVideo as String] as? Bool) ?? false
            colours = [kCMFormatDescriptionExtension_ColorPrimaries, kCMFormatDescriptionExtension_TransferFunction, kCMFormatDescriptionExtension_YCbCrMatrix].map { ext[$0 as String] as? String }
            let p = ext[kCMFormatDescriptionExtension_PixelAspectRatio as String] as? [String: Any]
            aspect = [kCMFormatDescriptionKey_PixelAspectRatioHorizontalSpacing, kCMFormatDescriptionKey_PixelAspectRatioVerticalSpacing].map { p?[$0 as String] as? Int ?? 1 }
            (self.hevc, size, format, entry, sets, prefix) = (hevc, CMVideoFormatDescriptionGetDimensions(f), f, e, found, Int(length))
        }

        func difference(from o: Look) -> String? {
            if hevc != o.hevc { return "is \(hevc ? "HEVC" : "H.264") video and the first clip is \(o.hevc ? "HEVC" : "H.264")" }
            if size.width != o.size.width || size.height != o.size.height { return "is \(size.width)×\(size.height) and the first clip is \(o.size.width)×\(o.size.height)" }
            if aspect[0] * o.aspect[1] != aspect[1] * o.aspect[0] { return "is a different shape" }
            if depth != o.depth { return "has \(depth)-bit colour and the first clip has \(o.depth)-bit colour" }
            // Players take untagged HD footage as BT.709, so it may be joined with footage that says so.
            let usual = [AVVideoColorPrimaries_ITU_R_709_2, AVVideoTransferFunction_ITU_R_709_2, AVVideoYCbCrMatrix_ITU_R_709_2]
            func named(_ l: Look) -> [String?] { zip(l.colours, usual).map { $0 ?? (max(size.width, size.height) >= 1280 ? $1 : nil) } }
            if named(self) != named(o) || full != o.full { return "has different colour settings, such as HDR" }
            if prefix != o.prefix { return "is stored differently inside its file" }
            return nil
        }
    }

    /// The few facts needed from an H.264 sequence parameter set.
    private struct H264Setup {
        var profile = 0, chroma = 1, depth = 8, progressive = true

        init(_ data: Data) {
            var bytes: [UInt8] = [], zeros = 0
            for b in data.dropFirst() {     // 00 00 03 is an escape
                if zeros >= 2, b == 3 { zeros = 0; continue }
                zeros = b == 0 ? zeros + 1 : 0
                bytes.append(b)
            }
            var at = 0
            func bit() -> Int { defer { at += 1 }; return at / 8 < bytes.count ? Int(bytes[at / 8] >> (7 - at % 8)) & 1 : 1 }
            func bits(_ n: Int) -> Int { (0..<n).reduce(0) { v, _ in v * 2 + bit() } }
            func number() -> Int { var n = 0; while bit() == 0, n < 32 { n += 1 }; return (1 << n) - 1 + bits(n) }
            func signed() -> Int { let v = number(); return v % 2 == 1 ? (v + 1) / 2 : -v / 2 }
            profile = bits(8); _ = bits(16); _ = number()
            if [100, 110, 122, 244, 44, 83, 86, 118, 128, 138, 139, 134, 135].contains(profile) {
                chroma = number()
                if chroma == 3 { _ = bit() }
                depth = 8 + max(number(), number())
                _ = bit()
                if bit() == 1 {
                    for i in 0..<(chroma == 3 ? 12 : 8) where bit() == 1 {
                        var last = 8, next = 8
                        for _ in 0..<(i < 6 ? 16 : 64) { if next != 0 { next = (last + signed() + 256) % 256 }; last = next == 0 ? last : next }
                    }
                }
            }
            _ = number()
            switch number() {
            case 0: _ = number()
            case 1: _ = bit(); _ = signed(); _ = signed(); for _ in 0..<min(256, number()) { _ = signed() }
            default: break
            }
            _ = number(); _ = bit(); _ = number(); _ = number()
            progressive = bit() == 1
        }
    }

    /// The most any of the joined recordings asks of a decoder.
    struct Needs: Equatable { var level: Int, kept: Int, reordered: Int }

    /// The bits of an HEVC unit, without the escapes between them.
    private struct Bits {
        var bits: [UInt8] = [], at = 0      // one bit each

        init(_ unit: Data) {
            var zeros = 0
            for v in unit {
                if zeros >= 2, v == 3 { zeros = 0; continue }
                zeros = v == 0 ? zeros + 1 : 0
                for i in (0..<8).reversed() { bits.append(v >> i & 1) }
            }
        }

        mutating func take(_ n: Int) -> Int {
            defer { at += n }
            return (at..<at + n).reduce(0) { $0 << 1 | ($1 < bits.count ? Int(bits[$1]) : 1) }
        }
        mutating func number() -> Int {
            var zeros = 0
            while zeros < 32, take(1) == 0 { zeros += 1 }
            return (1 << zeros) - 1 + take(zeros)
        }
        static func coded(_ v: Int) -> [UInt8] {
            let b = String(v + 1, radix: 2)
            return [UInt8](repeating: 0, count: b.count - 1) + b.utf8.map { $0 - 48 }
        }
        /// Reads a number and puts another in its place.
        mutating func change(_ new: (Int) -> Int) -> Int {
            let from = at, old = number(), v = new(old)
            guard v != old, at <= bits.count else { return old }
            let c = Self.coded(v)
            bits.replaceSubrange(from..<at, with: c)
            at = from + c.count
            return v
        }
        mutating func put(_ v: Int, at place: Int, _ n: Int) { for i in 0..<n where place + i < bits.count { bits[place + i] = UInt8(v >> (n - 1 - i) & 1) } }

        func unit() -> Data? {
            guard at <= bits.count, let end = bits.lastIndex(of: 1) else { return nil }
            var b = bits[...end]
            while b.count % 8 != 0 { b.append(0) }      // after the last 1 comes only filling
            return Self.escaped(stride(from: 0, to: b.count, by: 8).map { b[$0..<$0 + 8].reduce(0) { $0 << 1 | $1 } })
        }
        static func escaped(_ bytes: [UInt8]) -> Data {
            var out = Data(capacity: bytes.count + 16), zeros = 0
            for v in bytes {
                if zeros >= 2, v <= 3 { out.append(3); zeros = 0 }
                zeros = v == 0 ? zeros + 1 : 0
                out.append(v)
            }
            if zeros > 0 { out.append(3) }              // a unit never ends with a 0
            return out
        }
    }

    /// One recording's HEVC settings, changed so that they can stand in one header next to the others'. Apple's
    /// decoder reads only the header's, and most recordings number theirs 0. So each gets numbers of its own, and
    /// its pictures are told the new one. That makes a slice longer, but leaves everything else in it as it was.
    struct Variant {
        var needs: Needs, vps: Int? = nil, sps: [Int: Int] = [:], pps: [Int: Int] = [:]
        var sets: [Data] = []

        static func limits(_ unit: Data) -> Needs? {
            guard unit.count > 16, [32, 33].contains(unit.first! >> 1 & 63) else { return nil }
            var b = Bits(unit)
            let n = Variant(needs: Needs(level: 0, kept: 0, reordered: 0)).walk(&b)
            return b.at <= b.bits.count ? n : nil
        }

        /// Goes through a VPS or SPS, renumbers it, and raises its limits. They say how much could be needed at
        /// most, so raising them is always allowed.
        private func walk(_ b: inout Bits) -> Needs {
            let isVPS = b.bits[1..<7].reduce(0) { $0 << 1 | $1 } == 32
            if let vps { b.put(vps, at: 16, 4) }
            b.at = isVPS ? 28 : 20
            let layers = b.take(3)
            b.at += (isVPS ? 17 : 1) + 88
            var found = Needs(level: b.take(8), kept: 0, reordered: 0)
            if found.level < needs.level { b.put(needs.level, at: b.at - 8, 8); found.level = needs.level }
            if layers > 0 {
                let more = (0..<layers).reduce(0) { n, _ in n + b.take(1) * 88 + b.take(1) * 8 }
                b.at += 2 * (8 - layers) + more
            }
            if !isVPS {
                _ = b.change { sps[$0] ?? $0 }
                if b.number() == 3 { b.at += 1 }
                _ = b.number(); _ = b.number()
                if b.take(1) == 1 { for _ in 0..<4 { _ = b.number() } }
                for _ in 0..<3 { _ = b.number() }
            }
            if b.take(1) == 1 { for _ in 0..<layers * 3 { _ = b.number() } }     // the lower layers never need more than the last
            found.kept = b.change { max($0, needs.kept) }
            found.reordered = b.change { max($0, needs.reordered) }
            return found
        }

        /// The number a PPS or SPS goes by.
        static func number(_ unit: Data) -> Int {
            var b = Bits(unit)
            b.at = 16
            if unit.first! >> 1 & 63 == 33 {
                b.at = 20
                let layers = b.take(3)
                b.at += 97
                if layers > 0 { let more = (0..<layers).reduce(0) { n, _ in n + b.take(1) * 88 + b.take(1) * 8 }; b.at += 2 * (8 - layers) + more }
            }
            return b.number()
        }

        /// A VPS, SPS, PPS or slice, as it must be in the joined video.
        func adapted(_ unit: Data) throws -> Data {
            guard unit.count > 3 else { return unit }
            let bad = Failure("These clips store their pictures in an unusual way, so they can't be joined untouched.")
            switch unit.first! >> 1 & 63 {
            case 32, 33:
                var b = Bits(unit)
                _ = walk(&b)
                guard let u = b.unit() else { throw bad }
                return u
            case 34:
                guard vps != nil else { return unit }
                var b = Bits(unit)
                b.at = 16
                _ = b.change { pps[$0] ?? $0 }; _ = b.change { sps[$0] ?? $0 }
                guard let u = b.unit() else { throw bad }
                return u
            case 0..<32:
                guard vps != nil else { return unit }
                // The number is in the first byte after the unit's own two. The new one is exactly 8 bits longer, so
                // the rest only moves along by a byte.
                let i = unit.startIndex, head = unit[i + 2], skip = (16...23).contains(unit[i] >> 1 & 63) ? 2 : 1       // one or two flags come first
                var b = Bits(Data([head]))
                b.at = skip
                let old = b.number(), end = b.at
                guard end <= 8, let new = pps[old] else { throw bad }
                let c = Array(b.bits[..<skip]) + Bits.coded(new) + b.bits[end...]
                guard c.count == 16 else { throw bad }
                let two = [c[..<8], c[8...]].map { $0.reduce(0) { $0 << 1 | $1 } }
                if two[1] != 0 || unit[i + 3] > 3 { return unit[i..<i + 2] + Data(two) + unit[(i + 3)...] }
                var bytes = [UInt8](unit[i..<i + 2]) + two, zeros = 0
                for v in unit[(i + 3)...] {
                    if zeros >= 2, v == 3 { zeros = 0; continue }
                    zeros = v == 0 ? zeros + 1 : 0
                    bytes.append(v)
                }
                return Bits.escaped(bytes)
            default: return unit
            }
        }
    }

    /// Reads packets straight from the recordings. Keeps few files open, however many clips there are.
    final class Files {
        private var open: [URL: FileHandle] = [:]

        func read(_ s: Source, _ offset: Int64, _ size: Int) throws -> Data {
            if open[s.url] == nil {
                if open.count > 8 { open.removeAll() }
                open[s.url] = try FileHandle(forReadingFrom: s.url)
            }
            let fd = open[s.url]!.fileDescriptor
            var data = Data(count: size), done = 0
            while done < size {
                let n = data.withUnsafeMutableBytes { pread(fd, $0.baseAddress! + done, size - done, off_t(offset) + off_t(done)) }
                guard n > 0 else { throw Failure("“\(s.name)” couldn't be read to the end.") }
                done += n
            }
            return data
        }
        func read(_ s: Source, _ p: Packet) throws -> Data { try read(s, p.offset, p.size) }
    }

    // MARK: Planning the pictures

    /// A key picture decoding can really start at. (Files also mark others.) In HEVC an open one can be followed
    /// by pictures that are shown before it and need what came earlier.
    private static func isKey(_ files: Files, _ s: Source, _ p: Packet) throws -> Bool {
        guard p.sync else { return false }
        let look = s.looks[Int(p.format)]
        var at = 0
        while at + look.prefix < p.size {
            let head = try files.read(s, p.offset + Int64(at), look.prefix + 1)
            let type = look.hevc ? Int(head.last! >> 1) & 63 : Int(head.last!) & 31
            if look.hevc, type < 32 { return (16...21).contains(type) }
            if !look.hevc, (1...5).contains(type) { return type == 5 }
            at += look.prefix + head.dropLast().reduce(0) { $0 << 8 | Int($1) }
        }
        return false
    }

    struct Frame { var source: Source, packet: Int, at: Int64 }     // `at` is the time in the finished video

    enum Step {
        case copy(Frame, first: Bool)       // `first` follows something other than what it was recorded after
        case encode(Int)                    // the next picture of the piece with this number
    }

    final class Picture {
        var steps: [Step] = [], times: [Int64] = [], keys: [Bool] = []      // in decoding order
        var pieces: [[Frame]] = []      // in the order shown
        var timescale: Int32, length: Int64 = 0, inBand = false, entry: Data
        var variants: [[Data]: Variant] = [:], encoded: [Data] = []
        let first: Source, looks: [Look]
        /// A key picture at least this often inside a long encoded piece, so it can be searched.
        static let spacing = 120

        init(_ parts: [Part], _ sources: [URL: Source]) throws {
            first = sources[parts[0].url]!
            looks = sources.values.flatMap(\.looks)
            entry = first.looks[0].entry
            // One unit of time that fits every recording exactly, so nothing is rounded.
            var scale = Set(sources.values.map { Int($0.pictures.timescale) }).reduce(600) { a, b in
                var (x, y) = (a, b); while y > 0 { (x, y) = (y, x % y) }; return min(a / x * b, 1 << 31) }
            while scale < 10_000 { scale *= 10 }
            timescale = Int32(scale > 1_000_000 ? 90_000 : scale)

            let files = Files()
            var open: [Frame] = [], total = CMTime.zero, kinds: Set<[Data]> = [first.looks[0].sets]
            func close() {
                guard !open.isEmpty else { return }
                for (i, f) in open.enumerated() { steps.append(.encode(pieces.count)); times.append(f.at); keys.append(i % Self.spacing == 0) }
                pieces.append(open)
                open = []
            }
            for part in parts {
                try Task.checkCancellation()
                let s = sources[part.url]!, track = s.pictures!, spans = track.pieces(part.range)
                guard !spans.isEmpty else { throw EngineError.noVideo(s.name) }
                for (n, span) in spans.enumerated() {
                    // A clip lasts exactly as long as asked, so the sound can't drift away from it.
                    let begin = total + (n == 0 ? .zero : span.after), shown = Self.shown(track, span.media)
                    var at: [Int: Int64] = [:]
                    for (i, p) in shown.enumerated() { at[p] = ticks(i == 0 ? begin : begin + (track.time(track.packets[p].pts) - span.media.start)) }
                    func gather(_ p: Int) { open.append(Frame(source: s, packet: p, at: at[p]!)) }
                    guard let run = try Self.run(files, s, shown) else { shown.forEach(gather); continue }
                    let start = track.packets[run.packets[0]].pts
                    for p in shown where track.packets[p].pts < start { gather(p) }
                    close()     // the end of the last clip and the start of this one make one piece
                    for (i, p) in run.packets.enumerated() {
                        let key = track.packets[p].full || i == 0 ? try Joiner.isKey(files, s, track.packets[p]) : false
                        steps.append(.copy(Frame(source: s, packet: p, at: at[p]!), first: i == 0))
                        times.append(at[p]!); keys.append(key)
                        if key { kinds.insert(s.looks[Int(track.packets[p].format)].sets) }
                    }
                    for p in shown where track.packets[p].pts > run.last { gather(p) }
                }
                total = total + part.range.duration
            }
            close()
            length = ticks(total)
            inBand = kinds.count > 1 || !pieces.isEmpty
            // Encoded pictures don't have the extra Dolby Vision data, so then everything plays as the HDR underneath.
            if !pieces.isEmpty { entry = Joiner.without(["dvcC", "dvvC", "dvwC"], entry) }
        }

        /// Makes the settings of all HEVC recordings, and of the encoder, fit into one header.
        ///
        /// Android's decoder can't change how many pictures it keeps before it has shown one, and loses all up to the
        /// next key picture if a recording asks for another number than the one before. So all ask for the same.
        func agree(_ files: Files) throws {
            let base = first.looks[0]
            guard base.hevc, inBand else { return }
            var kinds = [base.sets]
            for l in looks where !kinds.contains(l.sets) { kinds.append(l.sets) }
            if !pieces.isEmpty {        // what the encoder will ask for is only known once it has made a picture
                let d = try Encoder(self, files).next(0, key: true)
                encoded = try Joiner.units(d, prefix: base.prefix).map { Data(d[$0]) }.filter { (32...34).contains($0[0] >> 1 & 63) }
                if !kinds.contains(encoded) { kinds.append(encoded) }
            }
            let all = kinds.joined().compactMap(Variant.limits)
            guard all.count >= 2 * kinds.count, let level = all.map(\.level).max(), let kept = all.map(\.kept).max(), let reordered = all.map(\.reordered).max()
            else { throw Failure("These clips describe their pictures in an unusual way, so they can't be joined untouched.") }
            let needs = Needs(level: level, kept: kept, reordered: reordered)

            func numbers(_ sets: [Data], _ type: UInt8) -> [Int] { sets.filter { $0[0] >> 1 & 63 == type }.map(Variant.number) }
            var made: [(plain: [Data], variant: Variant)] = [], header: [Data] = []
            var usedVPS = Set(base.sets.filter { $0[0] >> 1 & 63 == 32 }.map { Int($0[2] >> 4) }), usedSPS = Set(numbers(base.sets, 33)), usedPPS = Set(numbers(base.sets, 34))
            for k in kinds {
                var v = Variant(needs: needs, vps: nil)
                let plain = try k.map(v.adapted)
                if let same = made.first(where: { $0.plain == plain }) { variants[k] = same.variant; continue }
                if !made.isEmpty {
                    func free(_ used: inout Set<Int>, _ range: ClosedRange<Int>) throws -> Int {
                        guard let n = range.first(where: { !used.contains($0) }) else { throw Failure("These clips come from too many different cameras or apps to be joined untouched.") }
                        used.insert(n)
                        return n
                    }
                    v.vps = try free(&usedVPS, 0...15)
                    for n in numbers(k, 33) { v.sps[n] = try free(&usedSPS, 0...15) }
                    // The new number must take 8 bits more than the old one.
                    for n in numbers(k, 34) { v.pps[n] = try free(&usedPPS, n == 0 ? 15...30 : n < 3 ? 31...62 : 0...0) }
                }
                v.sets = try k.map(v.adapted)
                variants[k] = v
                made.append((plain, v))
                header += v.sets
            }
            entry = try Joiner.entry(entry, sets: header, level: level)
        }

        private func ticks(_ t: CMTime) -> Int64 { t.convertScale(timescale, method: .roundHalfAwayFromZero).value }

        /// The packets seen in a range. One seen for less than half its time (or a fiftieth of a second) is left
        /// out and its neighbour stays longer: cuts are often a rounding error away from the picture meant.
        private static func shown(_ track: Track, _ range: CMTimeRange) -> [Int] {
            let order = track.order, (a, b) = (range.start.seconds, range.end.seconds), unit = 1 / Double(track.timescale)
            func start(_ i: Int) -> Double { Double(track.packets[order[i]].pts) * unit }
            func end(_ i: Int) -> Double { i + 1 < order.count ? start(i + 1) : start(i) + Double(track.packets[order[i]].length) * unit }
            var low = 0, high = order.count
            while low < high { let m = (low + high) / 2; if end(m) <= a { low = m + 1 } else { high = m } }
            var chosen: [Int] = [], best = (0.0, order[min(low, order.count - 1)]), i = low
            while i < order.count, start(i) < b {
                let seen = min(end(i), b) - max(start(i), a)
                if seen > best.0 { best = (seen, order[i]) }
                if seen > 0, seen + 1e-6 >= min((end(i) - start(i)) / 2, 0.02) { chosen.append(order[i]) }
                i += 1
            }
            return chosen.isEmpty ? [best.1] : chosen
        }

        /// The stretch that can be copied: from the first key picture, up to where a picture would need one that is cut off.
        private static func run(_ files: Files, _ s: Source, _ shown: [Int]) throws -> (packets: [Int], last: Int64)? {
            let all = s.pictures.packets, wanted = Set(shown), from = all[shown[0]].pts
            for k in shown.sorted() where all[k].sync && all[k].pts >= from {
                guard try Joiner.isKey(files, s, all[k]) else { continue }
                let start = all[k].pts
                var list: [Int] = []
                for p in k..<all.count {
                    if p > k, all[p].pts < start { continue }       // shown before the key picture: encoded instead
                    guard wanted.contains(p) else { break }
                    list.append(p)
                }
                // Everything kept must be shown before everything that isn't.
                let kept = Set(list)
                var next = shown.filter { all[$0].pts > start && !kept.contains($0) }.map { all[$0].pts }.min() ?? .max
                var most = list.map { all[$0].pts }
                for i in most.indices.dropFirst() { most[i] = max(most[i], most[i - 1]) }
                while let l = list.last, most[list.count - 1] > next { next = min(next, all[l].pts); list.removeLast() }
                // A very short stretch isn't worth two changes of encoder.
                return list.count < 5 ? nil : (list, most[list.count - 1])
            }
            return nil
        }

        /// Without an edit list the first picture must be shown at 0, and no picture may be shown before it is
        /// decoded. So the ones decoded early, to be ready for reordering, take small steps at the start.
        func decodingTimes() throws -> [Int64] {
            let order = times.indices.sorted { times[$0] < times[$1] }, sorted = order.map { times[$0] }
            var depth = 0
            for (rank, i) in order.enumerated() { depth = max(depth, i - rank) }
            guard sorted.first == 0, zip(sorted, sorted.dropFirst()).allSatisfy(<), length > sorted.last!, depth == 0 || sorted[1] > depth
            else { throw Failure("The pictures in these clips have unusual times, so they can't be joined untouched.") }
            return depth == 0 ? sorted : sorted.indices.map { $0 > depth ? sorted[$0 - depth] : Int64($0) * sorted[1] / Int64(depth + 1) }
        }
    }

    // MARK: Encoding around the cuts

    /// Decodes a piece's pictures and encodes them like the recording, a few at a time to save memory.
    private final class Encoder {
        private let files: Files, picture: Picture
        private var decoder: VTDecompressionSession?, decoding: CMFormatDescription?, encoder: VTCompressionSession?
        private var piece = -1, frame = 0, source: Source?, packet = Int.max, begin: Int64 = 0, needed: Set<Int> = [], known = 0
        private var ready: [Int: CVPixelBuffer] = [:], done: [CMSampleBuffer] = [], failed: OSStatus = noErr
        private let lock = NSLock()
        private static let batch = 4

        init(_ picture: Picture, _ files: Files) { (self.picture, self.files) = (picture, files) }
        deinit {
            if let decoder { VTDecompressionSessionInvalidate(decoder) }
            if let encoder { VTCompressionSessionInvalidate(encoder) }
        }

        func next(_ number: Int, key: Bool) throws -> Data {
            if number != piece { (piece, frame, known) = (number, 0, 0) }
            let list = picture.pieces[number]
            if done.isEmpty {
                let encoder = try encoder ?? start(), from = frame
                while frame < min(list.count, from + Self.batch) {
                    if frame >= known { look(ahead: list) }
                    let f = list[frame], image = try decoded(f)
                    let options = frame % Picture.spacing == 0 ? [kVTEncodeFrameOptionKey_ForceKeyFrame: true] as CFDictionary : nil
                    let end = frame + 1 < list.count ? list[frame + 1].at : f.at + max(1, Int64(picture.timescale) / 30)
                    let s = VTCompressionSessionEncodeFrame(encoder, imageBuffer: image, presentationTimeStamp: CMTime(value: f.at, timescale: picture.timescale),
                        duration: CMTime(value: end - f.at, timescale: picture.timescale), frameProperties: options, infoFlagsOut: nil) { [self] status, _, buffer in
                        lock.withLock { if let buffer, status == noErr { done.append(buffer) } else { failed = status == noErr ? -1 : status } }
                    }
                    guard s == noErr else { throw problem(s) }
                    frame += 1
                }
                VTCompressionSessionCompleteFrames(encoder, untilPresentationTimeStamp: .invalid)
                guard failed == noErr, done.count == frame - from else { throw problem(failed) }
            }
            let b = done.removeFirst(), notes = (CMSampleBufferGetSampleAttachmentsArray(b, createIfNecessary: false) as? [[CFString: Any]])?.first
            let isKey = !(notes?[kCMSampleAttachmentKey_NotSync] as? Bool ?? false), want = picture.first.looks[0]
            guard let format = b.formatDescription, let data = try b.dataBuffer?.dataBytes(), isKey || !key else { throw problem(-1) }
            guard key else { return try Joiner.prepared(data, want, from: 4, to: want.prefix, picture.variants[picture.encoded], key: false, sets: false, first: false) }
            let look = try Look(format, name: "The new piece")
            guard look.size.width == want.size.width, look.size.height == want.size.height, look.depth == want.depth, look.prefix == 4 else { throw problem(-1) }
            guard picture.encoded.isEmpty || look.sets == picture.encoded else { throw problem(-2) }
            return try Joiner.prepared(data, look, from: 4, to: want.prefix, picture.variants[look.sets], key: true, sets: true, first: true)
        }

        private func problem(_ s: OSStatus) -> Failure { Failure("This device couldn't encode the pictures around a cut (\(s)). Choose another quality.") }

        /// Notes which pictures the next ones in a row from one recording are, so others needn't be kept.
        private func look(ahead list: [Frame]) {
            let s = list[frame].source
            func time(_ i: Int) -> Int64 { s.pictures.packets[list[i].packet].pts }
            known = frame + 1
            while known < list.count, list[known].source === s, time(known) > time(known - 1) { known += 1 }
            needed = Set(list[frame..<known].map(\.packet))
        }

        private func decoded(_ f: Frame) throws -> CVPixelBuffer {
            let track = f.source.pictures!, want = track.packets[f.packet].pts
            func lost() -> Failure { Failure("“\(f.source.name)” can't be decoded where it is cut.") }
            if source !== f.source { (source, packet, ready) = (f.source, .max, [:]) }
            if ready[f.packet] == nil {
                // Start from the last key picture before this one, unless decoding is already past it.
                let going = packet <= f.packet
                var k = f.packet
                while !(going && k < packet) {
                    if try track.packets[k].pts <= want && Joiner.isKey(files, f.source, track.packets[k]) {
                        if !going { ready = [:] }
                        (packet, begin) = (k, track.packets[k].pts)
                        break
                    }
                    k -= 1
                    guard k >= 0 else { throw lost() }
                }
            }
            while ready[f.packet] == nil {
                try Task.checkCancellation()
                guard packet <= f.packet else { throw lost() }
                var fed = 0
                while fed < Self.batch, packet <= f.packet {
                    if track.packets[packet].pts >= begin { try decode(f.source, packet, show: needed.contains(packet)); fed += 1 }
                    packet += 1
                }
                if let decoder { VTDecompressionSessionWaitForAsynchronousFrames(decoder) }
                guard failed == noErr else { throw lost() }
            }
            return ready.removeValue(forKey: f.packet)!
        }

        private func decode(_ s: Source, _ number: Int, show: Bool) throws {
            let p = s.pictures.packets[number], format = s.formats[Int(p.format)], look = s.looks[Int(p.format)]
            if decoder == nil || !CFEqual(decoding!, format) {
                if let decoder { VTDecompressionSessionWaitForAsynchronousFrames(decoder); VTDecompressionSessionInvalidate(decoder); self.decoder = nil }
                // The recording's own kind of pixels, so no colour is converted.
                let kind = look.depth == 10 ? (look.full ? kCVPixelFormatType_420YpCbCr10BiPlanarFullRange : kCVPixelFormatType_420YpCbCr10BiPlanarVideoRange)
                                            : (look.full ? kCVPixelFormatType_420YpCbCr8BiPlanarFullRange : kCVPixelFormatType_420YpCbCr8BiPlanarVideoRange)
                let made = VTDecompressionSessionCreate(allocator: nil, formatDescription: format, decoderSpecification: nil,
                    imageBufferAttributes: [kCVPixelBufferPixelFormatTypeKey: kind, kCVPixelBufferIOSurfacePropertiesKey: [:] as CFDictionary] as CFDictionary, outputCallback: nil, decompressionSessionOut: &decoder)
                guard made == noErr else { throw Failure("This device couldn't decode the pictures around a cut (\(made)).") }
                decoding = format
            }
            let data = try files.read(s, p)
            var block: CMBlockBuffer?, buffer: CMSampleBuffer?, size = data.count
            CMBlockBufferCreateWithMemoryBlock(allocator: nil, memoryBlock: nil, blockLength: size, blockAllocator: nil, customBlockSource: nil, offsetToData: 0, dataLength: size, flags: kCMBlockBufferAssureMemoryNowFlag, blockBufferOut: &block)
            guard let block else { throw Failure("There isn't enough memory for this video.") }
            _ = data.withUnsafeBytes { CMBlockBufferReplaceDataBytes(with: $0.baseAddress!, blockBuffer: block, offsetIntoDestination: 0, dataLength: size) }
            var timing = CMSampleTimingInfo(duration: s.pictures.time(p.length), presentationTimeStamp: s.pictures.time(p.pts), decodeTimeStamp: .invalid)
            CMSampleBufferCreateReady(allocator: nil, dataBuffer: block, formatDescription: format, sampleCount: 1, sampleTimingEntryCount: 1, sampleTimingArray: &timing, sampleSizeEntryCount: 1, sampleSizeArray: &size, sampleBufferOut: &buffer)
            var flags: VTDecodeFrameFlags = [._EnableAsynchronousDecompression]
            if !show { flags.insert(._DoNotOutputFrame) }
            let status = VTDecompressionSessionDecodeFrame(decoder!, sampleBuffer: buffer!, flags: flags, infoFlagsOut: nil) { [self] status, _, image, _, _ in
                lock.withLock { if status != noErr { failed = status } else if show, let image { ready[number] = image } }
            }
            guard status == noErr else { throw Failure("“\(s.name)” can't be decoded where it is cut (\(status)).") }
        }

        private func start() throws -> VTCompressionSession {
            let look = picture.first.looks[0]
            var made: VTCompressionSession?
            let s = VTCompressionSessionCreate(allocator: nil, width: look.size.width, height: look.size.height, codecType: look.hevc ? kCMVideoCodecType_HEVC : kCMVideoCodecType_H264,
                encoderSpecification: nil, imageBufferAttributes: nil, compressedDataAllocator: nil, outputCallback: nil, refcon: nil, compressionSessionOut: &made)
            guard s == noErr, let made else { throw problem(s) }
            let profile = look.hevc ? (look.depth == 10 ? kVTProfileLevel_HEVC_Main10_AutoLevel : kVTProfileLevel_HEVC_Main_AutoLevel)
                : look.profile == 66 ? kVTProfileLevel_H264_Baseline_AutoLevel : look.profile == 77 ? kVTProfileLevel_H264_Main_AutoLevel : kVTProfileLevel_H264_High_AutoLevel
            // Needed: without these the piece wouldn't fit between the copied ones.
            for (k, v) in [(kVTCompressionPropertyKey_ProfileLevel, profile as CFTypeRef), (kVTCompressionPropertyKey_AllowFrameReordering, kCFBooleanFalse as CFTypeRef)] {
                let s = VTSessionSetProperty(made, key: k, value: v)
                guard s == noErr else { throw problem(s) }
            }
            func set(_ k: CFString, _ v: CFTypeRef?) { if let v { VTSessionSetProperty(made, key: k, value: v) } }
            set(kVTCompressionPropertyKey_AllowOpenGOP, kCFBooleanFalse)
            set(kVTCompressionPropertyKey_RealTime, kCFBooleanFalse)
            set(kVTCompressionPropertyKey_MaxKeyFrameInterval, 100_000 as CFNumber)
            set(kVTCompressionPropertyKey_ColorPrimaries, look.colours[0] as CFString?)
            set(kVTCompressionPropertyKey_TransferFunction, look.colours[1] as CFString?)
            set(kVTCompressionPropertyKey_YCbCrMatrix, look.colours[2] as CFString?)
            for (k, e) in [(kVTCompressionPropertyKey_PixelAspectRatio, kCMFormatDescriptionExtension_PixelAspectRatio), (kVTCompressionPropertyKey_CleanAperture, kCMFormatDescriptionExtension_CleanAperture),
                           (kVTCompressionPropertyKey_MasteringDisplayColorVolume, kCMFormatDescriptionExtension_MasteringDisplayColorVolume), (kVTCompressionPropertyKey_ContentLightLevelInfo, kCMFormatDescriptionExtension_ContentLightLevelInfo)] {
                set(k, CMFormatDescriptionGetExtension(look.format, extensionKey: e))
            }
            // Generous, so the change between copied and encoded pictures can't be seen. There are few of them.
            if VTSessionSetProperty(made, key: kVTCompressionPropertyKey_Quality, value: 0.85 as CFNumber) != noErr {
                set(kVTCompressionPropertyKey_AverageBitRate, Int(look.size.width) * Int(look.size.height) * 8 as CFNumber)
            }
            encoder = made
            return made
        }
    }

    // MARK: Changing packets

    private static func units(_ data: Data, prefix: Int) throws -> [Range<Int>] {
        var list: [Range<Int>] = [], at = data.startIndex
        while at + prefix < data.endIndex {
            let n = data[at..<at + prefix].reduce(0) { $0 << 8 | Int($1) }
            guard n > 0, at + prefix + n <= data.endIndex else { throw Failure("A key picture in these clips is damaged, so they can't be joined untouched.") }
            list.append(at + prefix..<at + prefix + n)
            at += prefix + n
        }
        return list
    }

    private static func sized(_ unit: Data, _ prefix: Int) throws -> Data {
        guard unit.count >> (8 * prefix) == 0 else { throw Failure("These clips are stored in a way that can't hold the new pictures. Choose another quality.") }
        return number(unit.count, prefix) + unit
    }

    /// A packet as it goes into the finished video. In front of a key picture come the settings a decoder needs. An
    /// open one that starts a stretch is marked as following a cut, so that players don't look for the pictures that
    /// came before it.
    private static func prepared(_ data: Data, _ look: Look, from: Int, to: Int, _ variant: Variant?, key: Bool, sets: Bool, first: Bool) throws -> Data {
        guard key || from != to || variant?.vps != nil else { return data }
        var out = Data(capacity: data.count + 256), waiting = key && sets
        func settings() throws { if waiting { for u in variant?.sets ?? look.sets { out += try sized(u, to) } }; waiting = false }
        for r in try units(data, prefix: from) {
            let type = look.hevc ? data[r.lowerBound] >> 1 & 63 : data[r.lowerBound] & 31
            if type != (look.hevc ? 35 : 9) { try settings() }      // an access unit delimiter must stay in front
            var u = data[r]
            if let variant { u = try variant.adapted(u) }
            if look.hevc, key, first, [16, 17, 21].contains(type) { u = Data(u); u[0] = u[0] & 0x81 | 18 << 1 }
            out += try sized(u, to)
        }
        return out
    }

    /// Puts these settings into the hvcC box of a sample entry, in place of its own.
    private static func entry(_ entry: Data, sets: [Data], level: Int) throws -> Data {
        guard let box = boxes(entry, from: 86).first(where: { $0.type == "hvcC" }), box.body.count > 22 else { return entry }
        var new = Data(box.body.prefix(22))
        new[12] = UInt8(max(Int(new[12]), level))
        new.append(3)
        for type in 32...34 {
            let mine = sets.filter { Int($0.first! >> 1 & 63) == type }
            new.append(UInt8(0x80 | type))
            new += number(mine.count, 2)
            for u in mine { new += number(u.count, 2) + u }
        }
        var e = entry
        e.replaceSubrange(box.range, with: Joiner.box("hvcC", new))
        e.replaceSubrange(0..<4, with: number(e.count))
        return e
    }

    // MARK: Planning the sound

    /// Sound packets are copied too. Each clip starts with the packet nearest its place, so a cut can be up to
    /// 12 ms off but never adds up. Clips without sound get silence, and clips with another kind of sound are
    /// encoded to match the first one's.
    final class Sound {
        enum Step { case copy(Source, Int), silence, encode(Source, CMTime, Int) }   // from this time, this many packets
        var steps: [Step] = [], count = 0, entry = Data(), rate = 44_100, channels = 2, frames = 1024
        private var target = Data()

        /// With `exact`, sound in several edits is encoded as a whole instead of being placed packet by packet.
        init(_ parts: [Part], _ sources: [URL: Source], exact: Bool) throws {
            let kinds = parts.compactMap { sources[$0.url]!.sounds?.formats.first }
            guard let any = kinds.first else { return }
            let whole = exact && sources.values.contains { ($0.sounds?.edits.count ?? 0) > 1 }
            if !whole, let (f, setup) = kinds.lazy.compactMap({ f in Self.setup(f).map { (f, $0) } }).first, let a = f.audioStreamBasicDescription {
                (rate, channels, frames, target) = (Int(a.mSampleRate), Int(a.mChannelsPerFrame), Int(a.mFramesPerPacket), setup)
                entry = try Self.entry(f)
                plan(parts, sources)
                let made = steps.contains { if case .copy = $0 { return false } else { return true } }
                if !made || (try? AAC(rate: rate, channels: channels).setup) == target { return }
            }
            // That kind of sound can't be made here, so all of it is encoded the same way.
            let a = any.audioStreamBasicDescription
            (rate, channels, frames, target) = (a?.mSampleRate == 44_100 ? 44_100 : 48_000, min(2, max(1, Int(a?.mChannelsPerFrame ?? 2))), 1024, Data())
            entry = try Self.entry(AAC(rate: rate, channels: channels).format())
            plan(parts, sources, whole: whole)
        }

        private func plan(_ parts: [Part], _ sources: [URL: Source], whole: Bool = false) {
            (steps, count) = ([], 0)
            var total = CMTime.zero
            let packet = Double(frames)
            func fill(to place: Double) {
                for _ in 0..<max(0, Int(((place - Double(count * frames)) / packet).rounded())) { steps.append(.silence); count += 1 }
            }
            for part in parts {
                let s = sources[part.url]!
                for (media, after) in whole ? [(media: part.range, after: CMTime.zero)] : s.sounds?.pieces(part.range) ?? [] {
                    let track = s.sounds!, start = (total + after).seconds * Double(rate), end = start + media.duration.seconds * Double(rate)
                    if track.formats.count == 1, !target.isEmpty, Self.setup(track.formats[0]) == target {
                        let unit = Double(rate) / Double(track.timescale), from = media.start.seconds * Double(rate)
                        // Packets are in order of time, so the first one can be found quickly.
                        var low = 0, high = track.packets.count
                        while low < high { let m = (low + high) / 2; if Double(track.packets[m].pts) * unit < from - 2 * packet { low = m + 1 } else { high = m } }
                        for i in low..<track.packets.count {
                            let place = start + Double(track.packets[i].pts) * unit - from
                            if place - Double(count * frames) < -packet / 2 { continue }
                            if place + packet / 2 > end { break }
                            fill(to: place)
                            steps.append(.copy(s, i)); count += 1
                        }
                    } else {
                        fill(to: start)
                        let n = Int(((end - Double(count * frames)) / packet).rounded())
                        let late = CMTime(value: Int64(count * frames) - Int64(start.rounded()), timescale: Int32(rate))
                        if n > 0 { steps.append(.encode(s, part.range.start + after + late, n)); count += n }
                    }
                }
                total = total + part.range.duration
            }
            fill(to: total.seconds * Double(rate))
        }

        static func entry(_ f: CMFormatDescription) throws -> Data {
            var block: CMBlockBuffer?
            CMAudioFormatDescriptionCopyAsBigEndianSoundDescriptionBlockBuffer(allocator: nil, audioFormatDescription: f, flavor: .isoFamily, blockBufferOut: &block)
            guard var d = try block?.dataBytes(), d.count > 36 else { throw Failure("The sound in these clips can't be copied.") }
            d.replaceSubrange(8..<16, with: number(1, 8))        // the media is in this file
            return d
        }

        /// The part of an AAC track's settings that decoding depends on. Nil for other kinds of sound.
        static func setup(_ f: CMFormatDescription) -> Data? {
            guard let a = f.audioStreamBasicDescription, [kAudioFormatMPEG4AAC, kAudioFormatMPEG4AAC_HE, kAudioFormatMPEG4AAC_HE_V2].contains(a.mFormatID), a.mFramesPerPacket > 0 else { return nil }
            var size = 0
            guard let p = CMAudioFormatDescriptionGetMagicCookie(f, sizeOut: &size), size > 0 else { return nil }
            return setup(cookie: Data(bytes: p, count: size))
        }

        static func setup(cookie: Data) -> Data? {
            let b = [UInt8](cookie)
            var at = b.starts(with: [0, 0, 0, 0]) ? 4 : 0
            while at < b.count {
                let tag = b[at]
                var n = 0
                at += 1
                while at < b.count { n = n << 7 | Int(b[at] & 127); at += 1; if b[at - 1] < 128 { break } }
                switch tag {
                case 3: at += 3
                case 4: at += 13
                case 5: return at + n <= b.count ? Data(b[at..<at + n]) : nil
                default: at += n
                }
            }
            return nil
        }
    }

    /// The system's AAC encoder, lined up so that the first packet out holds the first sound in.
    private final class AAC {
        let converter: AVAudioConverter, input: AVAudioFormat, setup: Data
        private var pcm: [Float], finished = false, skip = 3
        private let source: () throws -> [Float]?

        /// `source` gives the sound piece by piece, and nil at the end.
        init(rate: Int, channels: Int, source: @escaping () throws -> [Float]? = { nil }) throws {
            var out = AudioStreamBasicDescription(mSampleRate: Double(rate), mFormatID: kAudioFormatMPEG4AAC, mFormatFlags: 0, mBytesPerPacket: 0, mFramesPerPacket: 1024, mBytesPerFrame: 0, mChannelsPerFrame: UInt32(channels), mBitsPerChannel: 0, mReserved: 0)
            guard let input = AVAudioFormat(commonFormat: .pcmFormatFloat32, sampleRate: Double(rate), channels: AVAudioChannelCount(channels), interleaved: true),
                  let output = AVAudioFormat(streamDescription: &out), let c = AVAudioConverter(from: input, to: output) else { throw Failure("This device can't encode the sound of these clips.") }
            c.bitRate = (c.applicableEncodeBitRates?.map(\.intValue) ?? []).filter { $0 <= 128_000 * channels }.max() ?? c.bitRate
            guard let cookie = c.magicCookie, let setup = Sound.setup(cookie: cookie) else { throw Failure("This device can't encode the sound of these clips.") }
            (converter, self.input, self.setup, self.source) = (c, input, setup, source)
            // The encoder is 2112 samples late. With 960 more that is exactly three packets, which are thrown away.
            pcm = [Float](repeating: 0, count: 960 * channels)
        }

        func format() throws -> CMFormatDescription {
            var f: CMAudioFormatDescription?, a = converter.outputFormat.streamDescription.pointee
            let cookie = converter.magicCookie!
            _ = cookie.withUnsafeBytes { CMAudioFormatDescriptionCreate(allocator: nil, asbd: &a, layoutSize: 0, layout: nil, magicCookieSize: cookie.count, magicCookie: $0.baseAddress, extensions: nil, formatDescriptionOut: &f) }
            guard let f else { throw Failure("This device can't encode the sound of these clips.") }
            return f
        }

        func next() throws -> Data {
            while true {
                let out = AVAudioCompressedBuffer(format: converter.outputFormat, packetCapacity: 1, maximumPacketSize: converter.maximumOutputPacketSize)
                var problem: Error?, bad: NSError?
                let status = converter.convert(to: out, error: &bad) { [self] _, state in
                    let want = 1024 * Int(input.channelCount)
                    do {
                        while pcm.count < want, !finished { if let more = try source() { pcm += more } else { finished = true } }
                    } catch { problem = error; finished = true }
                    // Silence after the end pushes the last sound out of the encoder.
                    if pcm.count < want { pcm += [Float](repeating: 0, count: want - pcm.count) }
                    let b = AVAudioPCMBuffer(pcmFormat: input, frameCapacity: 1024)!
                    b.frameLength = 1024
                    pcm.withUnsafeBufferPointer { b.floatChannelData![0].update(from: $0.baseAddress!, count: want) }
                    pcm.removeFirst(want)
                    state.pointee = .haveData
                    return b
                }
                if let problem { throw problem }
                guard status == .haveData, out.packetCount == 1 else { throw bad ?? Failure("This device couldn't encode the sound of these clips.") }
                if skip > 0 { skip -= 1; continue }
                return Data(bytes: out.data, count: Int(out.byteLength))
            }
        }
    }

    /// Hands out the planned sound packets one after another.
    private final class SoundReader {
        let sound: Sound, files: Files
        private var step = 0, left = 0, aac: AAC?, quiet: Data?
        init(_ sound: Sound, _ files: Files) { (self.sound, self.files) = (sound, files) }

        func next() throws -> Data {
            if left > 0 { left -= 1; return try aac!.next() }
            defer { step += 1 }
            switch sound.steps[step] {
            case .copy(let s, let i): return try files.read(s, s.sounds!.packets[i])
            case .silence:
                if quiet == nil { let a = try AAC(rate: sound.rate, channels: sound.channels); for _ in 0..<4 { quiet = try a.next() } }
                return quiet!
            case .encode(let s, let from, let n):
                aac = try AAC(rate: sound.rate, channels: sound.channels, source: Self.pcm(s, from, n * sound.frames, sound))
                left = n - 1
                return try aac!.next()
            }
        }

        private static func pcm(_ s: Source, _ from: CMTime, _ count: Int, _ sound: Sound) throws -> () throws -> [Float]? {
            let reader = try AVAssetReader(asset: s.asset), ch = sound.channels, rate = Double(sound.rate)
            let o = AVAssetReaderTrackOutput(track: s.audio!, outputSettings: [AVFormatIDKey: kAudioFormatLinearPCM, AVLinearPCMBitDepthKey: 32, AVLinearPCMIsFloatKey: true,
                AVLinearPCMIsBigEndianKey: false, AVLinearPCMIsNonInterleaved: false, AVSampleRateKey: rate, AVNumberOfChannelsKey: ch])
            guard reader.canAdd(o) else { throw Failure("The sound of “\(s.name)” can't be read.") }
            reader.add(o)
            reader.timeRange = CMTimeRange(start: from, duration: CMTime(value: Int64(count), timescale: Int32(sound.rate)))
            guard reader.startReading() else { throw reader.error ?? Failure("The sound of “\(s.name)” can't be read.") }
            var given = 0
            return {
                guard given < count, let b = o.copyNextSampleBuffer() else {
                    if reader.status == .failed { throw reader.error ?? Failure("The sound of “\(s.name)” can't be read.") }
                    return nil
                }
                var part: [Float] = []
                // Sound that starts late, or has a gap, keeps its place.
                let place = Int(((b.presentationTimeStamp - from).seconds * rate).rounded())
                if place > given { part = [Float](repeating: 0, count: (min(place, count) - given) * ch) }
                try b.withAudioBufferList { list, _ in for x in list { part.append(contentsOf: UnsafeBufferPointer<Float>(x)) } }
                if place < given { part.removeFirst(min(part.count, (given - place) * ch)) }
                part = Array(part.prefix((count - given) * ch))
                given += part.count / ch
                return part
            }
        }
    }

    // MARK: Writing the file

    private static func write(_ picture: Picture, _ sound: Sound, to url: URL, progress: @escaping @Sendable (Double) -> Void) throws {
        let decode = try picture.decodingTimes(), total = picture.steps.count
        // Pictures and sound take turns, half a second each. Everything but the sizes is known by now, so the
        // index gets its place at the front straight away, and the video can start before it has all arrived.
        var chunks: [(video: Bool, count: Int)] = [], v = 0, a = 0, turn = 1
        while v < total || a < sound.count {
            let end = Double(turn) * 0.5, v0 = v, a0 = a
            while v < total, Double(decode[v]) / Double(picture.timescale) < end { v += 1 }
            while a < sound.count, Double(a * sound.frames) / Double(sound.rate) < end { a += 1 }
            if v > v0 { chunks.append((true, v - v0)) }
            if a > a0 { chunks.append((false, a - a0)) }
            turn += 1
        }
        let files = Files(), look = picture.first.looks[0]
        try picture.agree(files)
        let most = picture.steps.reduce(Int64(sound.count) * 8192) { n, s in
            switch s {
            case .copy(let f, _): return n + Int64(f.source.pictures.packets[f.packet].size + 4096)
            case .encode: return n + Int64(look.size.width) * Int64(look.size.height) * 2
            }
        }
        let wide = most > 4_000_000_000
        var sizes: (video: [Int], audio: [Int]) = ([], []), offsets: [Int64] = [], kinds: [Int] = []       // of the key pictures, HEVC only
        let type = box("ftyp", Data("mp42".utf8) + number(1) + Data("isommp42".utf8))
        let space = index(picture, sound, decode, chunks, ([Int](repeating: 0, count: total), [Int](repeating: 0, count: sound.count)), [Int64](repeating: 0, count: chunks.count), [], wide)

        guard FileManager.default.createFile(atPath: url.path, contents: nil) else { throw Failure("The video couldn't be saved there.") }
        let file = try FileHandle(forWritingTo: url)
        defer { try? file.close() }
        var waiting = type + Data(count: space.count + 16), at = Int64(waiting.count)
        func put(_ d: Data) throws {
            waiting += d
            at += Int64(d.count)
            if waiting.count > 1 << 20 { try file.write(contentsOf: waiting); waiting.removeAll(keepingCapacity: true) }
        }
        let encoder = Encoder(picture, files), sounds = SoundReader(sound, files)
        var step = 0, told = 0.0
        for c in chunks {
            offsets.append(at)
            for _ in 0..<c.count {
                try Task.checkCancellation()
                try autoreleasepool {
                    guard c.video else { let d = try sounds.next(); sizes.audio.append(d.count); return try put(d) }
                    var d: Data
                    let key = picture.keys[step]
                    switch picture.steps[step] {
                    case .encode(let piece): d = try encoder.next(piece, key: key)
                    case .copy(let f, let first):
                        let p = f.source.pictures.packets[f.packet], look = f.source.looks[Int(p.format)]
                        d = try files.read(f.source, p)
                        d = try prepared(d, look, from: look.prefix, to: look.prefix, picture.variants[look.sets], key: key, sets: picture.inBand, first: first)
                    }
                    if key, look.hevc { kinds.append(try units(d, prefix: look.prefix).map { Int(d[$0.lowerBound] >> 1 & 63) }.first { $0 < 32 } ?? 0) }
                    sizes.video.append(d.count)
                    try put(d)
                    step += 1
                }
            }
            let now = Double(step) / Double(total)
            if now - told > 0.005 { told = now; progress(now) }
        }
        try file.write(contentsOf: waiting)
        guard wide || at < 1 << 32 else { throw Failure("The finished video is larger than expected. Please try again.") }
        let body = at - Int64(type.count + space.count) - 16, done = index(picture, sound, decode, chunks, sizes, offsets, kinds, wide)
        guard done.count == space.count else { throw Failure("The finished video didn't pass its check, so nothing was saved. Please try again.") }
        // A small body has the usual short header, after an empty box that fills the room for a long one.
        let head = body + 8 < 1 << 32 ? box("free") + number(Int(body + 8)) + Data("mdat".utf8) : number(1) + Data("mdat".utf8) + number(Int(body + 16), 8)
        try file.seek(toOffset: UInt64(type.count))
        try file.write(contentsOf: done + head)
        try file.synchronize()
        progress(1)
    }

    private static func number(_ v: Int, _ bytes: Int = 4) -> Data { Data((0..<bytes).reversed().map { UInt8(truncatingIfNeeded: v >> (8 * $0)) }) }

    private static func box(_ type: String, _ parts: Data...) -> Data {
        var d = number(parts.reduce(8) { $0 + $1.count }) + Data(type.utf8)
        for p in parts { d += p }
        return d
    }

    /// The boxes inside another box, or inside a sample entry.
    static func boxes(_ d: Data, from: Int) -> [(type: String, body: Data, range: Range<Int>)] {
        var list: [(String, Data, Range<Int>)] = [], at = d.startIndex + from
        while at + 8 <= d.endIndex {
            let n = d[at..<at + 4].reduce(0) { $0 << 8 | Int($1) }
            guard n >= 8, at + n <= d.endIndex else { break }
            list.append((String(decoding: d[at + 4..<at + 8], as: UTF8.self), Data(d[at + 8..<at + n]), at..<at + n))
            at += n
        }
        return list
    }

    private static func without(_ types: [String], _ entry: Data) -> Data {
        var e = entry
        for b in boxes(entry, from: 86).reversed() where types.contains(b.type) { e.removeSubrange(b.range) }
        e.replaceSubrange(0..<4, with: number(e.count))
        return e
    }

    /// Equal neighbours are stored once, with how many there are.
    private static func runs(_ values: [Int]) -> Data {
        var d = Data(), n = 0, i = 0
        while i < values.count {
            var j = i + 1
            while j < values.count, values[j] == values[i] { j += 1 }
            d += number(j - i) + number(values[i])
            (i, n) = (j, n + 1)
        }
        return number(0) + number(n) + d
    }

    private static func index(_ p: Picture, _ s: Sound, _ decode: [Int64], _ chunks: [(video: Bool, count: Int)],
                              _ sizes: (video: [Int], audio: [Int]), _ offsets: [Int64], _ kinds: [Int], _ wide: Bool) -> Data {
        let now = Int(Date().timeIntervalSince1970) + 2_082_844_800, movie = Int(p.timescale)
        let heard = Int((Double(s.count * s.frames) / Double(s.rate) * Double(movie)).rounded())
        func matrix(_ t: CGAffineTransform) -> Data {
            func f(_ v: CGFloat) -> Data { number(Int((v * 65536).rounded())) }
            var d = f(t.a); d += f(t.b); d += number(0); d += f(t.c); d += f(t.d); d += number(0); d += f(t.tx); d += f(t.ty); d += number(1 << 30)
            return d
        }
        /// Long videos need times of 64 bits.
        func times(_ length: Int, flags: Int = 0, _ middle: Data) -> Data {
            let n = length >= 1 << 32 ? 8 : 4
            var d = number(n == 8 ? 1 << 24 | flags : flags); d += number(now, n); d += number(now, n); d += middle; d += number(length, n)
            return d
        }
        func track(_ video: Bool, _ entry: Data, scale: Int, length: Int, shown: Int, edit: Data, timing: Data, sizes: [Int], extra: Data = Data()) -> Data {
            let mine = zip(chunks, offsets).filter { $0.0.video == video }
            var groups = Data(), n = 0, last = 0, table = Data(capacity: sizes.count * 4), places = number(0) + number(mine.count)
            for (i, c) in mine.enumerated() {
                if c.0.count != last { groups += number(i + 1) + number(c.0.count) + number(1); (n, last) = (n + 1, c.0.count) }
                places += number(Int(c.1), wide ? 8 : 4)
            }
            for v in sizes { table += number(v) }
            let stbl = box("stbl", box("stsd", number(0) + number(1) + entry), timing, box("stsc", number(0) + number(n) + groups),
                           box("stsz", number(0) + number(0) + number(sizes.count) + table), box(wide ? "co64" : "stco", places), extra)
            var header = times(shown, flags: 3, number(video ? 1 : 2) + number(0))
            header += Data(count: 12)
            header += number(video ? 0 : 0x0100, 2) + number(0, 2)
            header += matrix(video ? p.first.transform : .identity)
            header += number(video ? Int((p.first.natural.width * 65536).rounded()) : 0) + number(video ? Int((p.first.natural.height * 65536).rounded()) : 0)
            let kind = number(0) + number(0) + Data((video ? "vide" : "soun").utf8) + Data(count: 12) + Data((video ? "Video\0" : "Sound\0").utf8)
            let place = box("dinf", box("dref", number(0) + number(1) + box("url ", number(1))))
            let info = box("minf", video ? box("vmhd", number(1) + Data(count: 8)) : box("smhd", Data(count: 8)), place, stbl)
            return box("trak", box("tkhd", header), edit, box("mdia", box("mdhd", times(length, number(scale)) + number(0x55c4, 2) + number(0, 2)), box("hdlr", kind), info))
        }
        var timing = box("stts", runs(zip(decode, decode.dropFirst() + [p.length]).map { Int($1 - $0) }))
        let early = zip(p.times, decode).map { Int($0 - $1) }
        if early.contains(where: { $0 != 0 }) { timing += box("ctts", runs(early)) }
        let keys = p.keys.indices.filter { p.keys[$0] }
        timing += box("stss", keys.reduce(into: number(0) + number(keys.count)) { $0 += number($1 + 1) })
        var kind = Data()
        if p.first.looks[0].hevc {
            // Says which kind each key picture is. Without it Apple's players start at an open one to show the few
            // pictures just before it, which need the key picture before that, and fail. All kinds are listed and
            // every key picture has a run of its own, so that the size doesn't depend on the kinds.
            var runs = Data(), n = 0, next = 0
            for (i, k) in keys.enumerated() {
                if k > next { runs += number(k - next) + number(0); n += 1 }
                runs += number(1) + number(i < kinds.count && (16...21).contains(kinds[i]) ? kinds[i] - 15 : 0)
                (n, next) = (n + 1, k + 1)
            }
            if p.keys.count > next { runs += number(p.keys.count - next) + number(0); n += 1 }
            kind = box("sgpd", number(1 << 24) + Data("sync".utf8) + number(1) + number(6) + Data(16...21)) + box("sbgp", number(0) + Data("sync".utf8) + number(n) + runs)
        }
        let length = Int(p.length)
        let video = track(true, p.entry, scale: movie, length: length, shown: length, edit: Data(), timing: timing, sizes: sizes.video, extra: kind)
        var audio = Data()
        if s.count > 0 {
            // Says plainly that the sound starts at 0, and that a packet needs the one before it. Unless a file
            // says both, Apple's players leave out the first 2112 samples.
            let far = heard >= 1 << 32
            var edit = number(far ? 1 << 24 : 0) + number(1)
            edit += number(heard, far ? 8 : 4) + number(0, far ? 8 : 4) + number(1 << 16)
            let roll = box("sgpd", number(1 << 24) + Data("roll".utf8) + number(2) + number(1) + number(-1, 2)) + box("sbgp", number(0) + Data("roll".utf8) + number(1) + number(s.count) + number(1))
            audio = track(false, s.entry, scale: s.rate, length: s.count * s.frames, shown: heard, edit: box("edts", box("elst", edit)),
                          timing: box("stts", runs([Int](repeating: s.frames, count: s.count))), sizes: sizes.audio, extra: roll)
        }
        var header = times(max(length, heard), number(movie))
        header += number(1 << 16) + number(1 << 8, 2) + Data(count: 10)
        header += matrix(.identity) + Data(count: 24) + number(3)
        return box("moov", box("mvhd", header), video, audio)
    }
}
