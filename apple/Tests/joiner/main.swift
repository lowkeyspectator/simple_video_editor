import AVFoundation
import CoreText
import VideoToolbox
// Joins numbered, beeping clips and reads the results back. Usage: joiner <empty folder> [part of a test's name]
// Build: swiftc -O -swift-version 5 -enable-bare-slash-regex Sources/Engine.swift Sources/Joiner.swift Tests/joiner/main.swift
setvbuf(stdout, nil, _IOLBF, 0)
let dir = URL(fileURLWithPath: CommandLine.arguments[1]), only = CommandLine.arguments.dropFirst(2).first
try FileManager.default.createDirectory(at: dir, withIntermediateDirectories: true)
var passed = 0, failed = 0
func expect(_ ok: Bool, _ what: String, _ detail: String = "") { if ok { passed += 1 } else { failed += 1 }; print(ok ? "PASS" : "FAIL", what, detail) }
func file(_ n: String) -> URL { dir.appendingPathComponent(n) }
func remove(_ u: URL) { try? FileManager.default.removeItem(at: u) }

// MARK: Making clips

struct Recipe {
    var name: String, codec = AVVideoCodecType.h264, profile: Any? = AVVideoProfileLevelH264HighAutoLevel, reorder = false, key = 40, base = 0, frames = 240
    var width = 640, height = 360, turned = false, rate = 44100.0, channels = 1, sound = true, pcm = false, hdr = false, deep = false, wobble = false, scale: Int32 = 30, step: Int64 = 1
    var url: URL { file(name + (pcm ? ".mov" : ".mp4")) }
    /// With `wobble`, pictures come at uneven times, as from a phone.
    func time(_ i: Int) -> CMTime { wobble ? CMTime(value: Int64(i) * 20 + Int64(i * 7 % 5) * 2, timescale: 600) : CMTime(value: Int64(i) * step, timescale: scale) }
}

func draw(_ p: CVPixelBuffer, _ n: Int) {
    CVPixelBufferLockBaseAddress(p, []); defer { CVPixelBufferUnlockBaseAddress(p, []) }
    let w = CVPixelBufferGetWidth(p), h = CVPixelBufferGetHeight(p)
    let c = CGContext(data: CVPixelBufferGetBaseAddress(p), width: w, height: h, bitsPerComponent: 8, bytesPerRow: CVPixelBufferGetBytesPerRow(p), space: CGColorSpaceCreateDeviceRGB(),
                      bitmapInfo: CGImageAlphaInfo.premultipliedFirst.rawValue | CGBitmapInfo.byteOrder32Little.rawValue)!
    c.setFillColor(CGColor(red: 0.25, green: 0.4, blue: 0.3, alpha: 1)); c.fill(CGRect(x: 0, y: 0, width: w, height: h))
    for k in 0..<24 {       // moving detail, so a poor encoding would show
        c.setFillColor(CGColor(red: Double(k * 37 % 100) / 100, green: Double(k * 61 % 100) / 100, blue: Double(k * 17 % 100) / 100, alpha: 1))
        c.fillEllipse(in: CGRect(x: (k * 97 + n * (k % 5 + 1)) % w, y: h / 4 + k * 53 % (h / 2), width: h / 12, height: h / 12))
    }
    for b in 0..<10 { c.setFillColor(CGColor(gray: (n >> (9 - b)) & 1 == 1 ? 1 : 0, alpha: 1)); c.fill(CGRect(x: b * w / 10, y: 0, width: w / 10, height: h / 5)) }
    let text = NSAttributedString(string: "\(n)", attributes: [.init(kCTFontAttributeName as String): CTFontCreateWithName("Menlo-Bold" as CFString, CGFloat(h) / 3, nil), .init(kCTForegroundColorAttributeName as String): CGColor(gray: 1, alpha: 1)])
    c.textPosition = CGPoint(x: w / 3, y: h * 2 / 5)
    CTLineDraw(CTLineCreateWithAttributedString(text), c)
}

/// The encoder takes 10-bit colour only from 10-bit pictures.
func deepen(_ from: CVPixelBuffer, _ to: CVPixelBuffer) {
    CVPixelBufferLockBaseAddress(from, .readOnly); CVPixelBufferLockBaseAddress(to, []); defer { CVPixelBufferUnlockBaseAddress(from, .readOnly); CVPixelBufferUnlockBaseAddress(to, []) }
    let s = CVPixelBufferGetBaseAddress(from)!.assumingMemoryBound(to: UInt8.self), row = CVPixelBufferGetBytesPerRow(from)
    let y = CVPixelBufferGetBaseAddressOfPlane(to, 0)!.assumingMemoryBound(to: UInt16.self), yr = CVPixelBufferGetBytesPerRowOfPlane(to, 0) / 2
    let c = CVPixelBufferGetBaseAddressOfPlane(to, 1)!.assumingMemoryBound(to: UInt16.self), cr = CVPixelBufferGetBytesPerRowOfPlane(to, 1) / 2
    for j in 0..<CVPixelBufferGetHeight(from) { for i in 0..<CVPixelBufferGetWidth(from) {
        let b = Double(s[j * row + i * 4]), g = Double(s[j * row + i * 4 + 1]), r = Double(s[j * row + i * 4 + 2]), l = 0.2627 * r + 0.678 * g + 0.0593 * b
        y[j * yr + i] = UInt16(64 + l * 876 / 255) << 6
        if i % 2 == 0, j % 2 == 0 { c[j / 2 * cr + i] = UInt16(512 + (b - l) / 1.8814 * 896 / 255) << 6; c[j / 2 * cr + i + 1] = UInt16(512 + (r - l) / 1.4746 * 896 / 255) << 6 }
    } }
}

func make(_ r: Recipe) async throws {
    let half = file("half-" + r.url.lastPathComponent)      // an interrupted test mustn't leave a broken clip behind
    remove(half); remove(r.url)
    let writer = try AVAssetWriter(outputURL: half, fileType: r.pcm ? .mov : .mp4)
    var props: [String: Any] = [AVVideoMaxKeyFrameIntervalKey: r.key, AVVideoAllowFrameReorderingKey: r.reorder, AVVideoAverageBitRateKey: r.width * r.height * 6]
    if let p = r.profile { props[AVVideoProfileLevelKey] = p }
    var settings: [String: Any] = [AVVideoCodecKey: r.codec, AVVideoWidthKey: r.width, AVVideoHeightKey: r.height]
    if r.codec != .proRes422 { settings[AVVideoCompressionPropertiesKey] = props }
    settings[AVVideoColorPropertiesKey] = r.hdr ? [AVVideoColorPrimariesKey: AVVideoColorPrimaries_ITU_R_2020, AVVideoTransferFunctionKey: AVVideoTransferFunction_ITU_R_2100_HLG, AVVideoYCbCrMatrixKey: AVVideoYCbCrMatrix_ITU_R_2020]
        : [AVVideoColorPrimariesKey: AVVideoColorPrimaries_ITU_R_709_2, AVVideoTransferFunctionKey: AVVideoTransferFunction_ITU_R_709_2, AVVideoYCbCrMatrixKey: AVVideoYCbCrMatrix_ITU_R_709_2]
    let v = AVAssetWriterInput(mediaType: .video, outputSettings: settings)
    if r.turned { v.transform = CGAffineTransform(a: 0, b: 1, c: -1, d: 0, tx: CGFloat(r.height), ty: 0) }
    let feed = AVAssetWriterInputPixelBufferAdaptor(assetWriterInput: v, sourcePixelBufferAttributes: [kCVPixelBufferPixelFormatTypeKey as String: r.deep ? kCVPixelFormatType_420YpCbCr10BiPlanarVideoRange : kCVPixelFormatType_32BGRA, kCVPixelBufferWidthKey as String: r.width, kCVPixelBufferHeightKey as String: r.height])
    writer.add(v)
    let format = AVAudioFormat(commonFormat: .pcmFormatInt16, sampleRate: r.rate, channels: AVAudioChannelCount(r.channels), interleaved: true)!
    let a = AVAssetWriterInput(mediaType: .audio, outputSettings: r.pcm ? [AVFormatIDKey: kAudioFormatLinearPCM, AVSampleRateKey: r.rate, AVNumberOfChannelsKey: r.channels, AVLinearPCMBitDepthKey: 16, AVLinearPCMIsFloatKey: false, AVLinearPCMIsBigEndianKey: false, AVLinearPCMIsNonInterleaved: false]
        : [AVFormatIDKey: kAudioFormatMPEG4AAC, AVSampleRateKey: r.rate, AVNumberOfChannelsKey: r.channels, AVEncoderBitRateKey: 64000 * r.channels])
    if r.sound { writer.add(a) }
    writer.startWriting(); writer.startSession(atSourceTime: .zero)
    let length = r.time(r.frames).seconds
    var i = 0, s = 0
    let all = Int(length * r.rate)
    while i < r.frames || (r.sound && s < all) {
        var idle = true
        if i < r.frames, v.isReadyForMoreMediaData {
            idle = false
            guard let pool = feed.pixelBufferPool else { print("can't make", r.name, writer.error ?? "?"); exit(1) }
            autoreleasepool {
                var p: CVPixelBuffer?; CVPixelBufferPoolCreatePixelBuffer(nil, pool, &p)
                if r.deep {
                    var plain: CVPixelBuffer?; CVPixelBufferCreate(nil, r.width, r.height, kCVPixelFormatType_32BGRA, nil, &plain)
                    draw(plain!, r.base + i); deepen(plain!, p!)
                } else { draw(p!, r.base + i) }
                feed.append(p!, withPresentationTime: r.time(i))
            }
            i += 1; if i == r.frames { v.markAsFinished() }
        }
        if r.sound, s < all, a.isReadyForMoreMediaData {
            idle = false
            let n = min(4410, all - s), rate = Int(r.rate)
            var pcm: [Int16] = []
            for k in s..<s + n { let x = k % rate < rate / 20 ? Int16(16000 * sin(Double(k) * 2000 * .pi / r.rate)) : 0; for _ in 0..<r.channels { pcm.append(x) } }
            var block: CMBlockBuffer?, b: CMSampleBuffer?
            CMBlockBufferCreateWithMemoryBlock(allocator: nil, memoryBlock: nil, blockLength: pcm.count * 2, blockAllocator: nil, customBlockSource: nil, offsetToData: 0, dataLength: pcm.count * 2, flags: 0, blockBufferOut: &block)
            CMBlockBufferReplaceDataBytes(with: &pcm, blockBuffer: block!, offsetIntoDestination: 0, dataLength: pcm.count * 2)
            CMAudioSampleBufferCreateReadyWithPacketDescriptions(allocator: nil, dataBuffer: block!, formatDescription: format.formatDescription, sampleCount: n, presentationTimeStamp: CMTime(value: CMTimeValue(s), timescale: CMTimeScale(r.rate)), packetDescriptions: nil, sampleBufferOut: &b)
            a.append(b!); s += n
            if s >= all { a.markAsFinished() }
        }
        if idle { try await Task.sleep(for: .milliseconds(2)) }
    }
    writer.endSession(atSourceTime: r.time(r.frames))
    await writer.finishWriting()
    guard writer.status == .completed else { throw writer.error! }
    try FileManager.default.moveItem(at: half, to: r.url)
}

// MARK: Reading them back

struct Seen { var time: Double, number: Int, luma: [UInt8] }
func number(_ p: CVPixelBuffer) -> Int {
    CVPixelBufferLockBaseAddress(p, .readOnly); defer { CVPixelBufferUnlockBaseAddress(p, .readOnly) }
    let w = CVPixelBufferGetWidthOfPlane(p, 0), h = CVPixelBufferGetHeightOfPlane(p, 0), row = CVPixelBufferGetBytesPerRowOfPlane(p, 0), d = CVPixelBufferGetBaseAddressOfPlane(p, 0)!.assumingMemoryBound(to: UInt8.self)
    return (0..<10).reduce(0) { $0 * 2 + (d[(h * 9 / 10) * row + $1 * w / 10 + w / 20] > 128 ? 1 : 0) }
}
func pictures(_ u: URL, luma: Bool = true) async throws -> [Seen] {
    let a = AVURLAsset(url: u), r = try AVAssetReader(asset: a)
    let o = AVAssetReaderTrackOutput(track: try await a.loadTracks(withMediaType: .video)[0], outputSettings: [kCVPixelBufferPixelFormatTypeKey as String: kCVPixelFormatType_420YpCbCr8BiPlanarVideoRange])
    r.add(o); r.startReading()
    var list: [Seen] = []
    while let b = o.copyNextSampleBuffer() {
        guard let p = b.imageBuffer else { continue }
        let n = number(p)
        CVPixelBufferLockBaseAddress(p, .readOnly)
        let w = CVPixelBufferGetWidthOfPlane(p, 0), h = CVPixelBufferGetHeightOfPlane(p, 0), row = CVPixelBufferGetBytesPerRowOfPlane(p, 0), d = CVPixelBufferGetBaseAddressOfPlane(p, 0)!.assumingMemoryBound(to: UInt8.self)
        var l: [UInt8] = []
        if luma { l.reserveCapacity(w * h); for y in 0..<h { l.append(contentsOf: UnsafeBufferPointer(start: d + y * row, count: w)) } }
        CVPixelBufferUnlockBaseAddress(p, .readOnly)
        list.append(Seen(time: b.presentationTimeStamp.seconds, number: n, luma: l))
    }
    if r.status != .completed { print("  reading stopped:", r.error.map { "\($0)" } ?? "?") }
    return list
}
/// When something can be heard.
func loud(_ u: URL) async throws -> [(from: Double, to: Double)] {
    let a = AVURLAsset(url: u), r = try AVAssetReader(asset: a)
    let o = AVAssetReaderTrackOutput(track: try await a.loadTracks(withMediaType: .audio)[0], outputSettings: [AVFormatIDKey: kAudioFormatLinearPCM, AVLinearPCMBitDepthKey: 32, AVLinearPCMIsFloatKey: true, AVLinearPCMIsNonInterleaved: false, AVSampleRateKey: 44100, AVNumberOfChannelsKey: 1])
    r.add(o); r.startReading()
    var list: [(from: Double, to: Double)] = []
    while let b = o.copyNextSampleBuffer() {
        let t = b.presentationTimeStamp.seconds
        try b.withAudioBufferList { l, _ in for (k, x) in UnsafeBufferPointer<Float>(l[0]).enumerated() where abs(x) > 0.1 {
            let at = t + Double(k) / 44100
            if let last = list.last, at - last.to < 0.01 { list[list.count - 1].to = at } else { list.append((at, at)) }
        } }
    }
    return list
}
func beeps(_ u: URL) async throws -> [Double] { try await loud(u).filter { $0.to - $0.from > 0.03 }.map(\.from) }
func psnr(_ a: [UInt8], _ b: [UInt8]) -> Double {
    var s = 0; for i in a.indices { let d = Int(a[i]) - Int(b[i]); s += d * d }
    return s == 0 ? 99 : 10 * log10(255 * 255 * Double(a.count) / Double(s))
}

// MARK: Reading the boxes, separately from the code that wrote them

func int(_ d: Data, _ at: Int, _ n: Int = 4) -> Int { (0..<n).reduce(0) { $0 << 8 | Int(d[d.startIndex + at + $1]) } }
func inside(_ d: Data, _ path: String) -> [Data] {
    var here = [d]
    for name in path.split(separator: "/") {
        here = here.flatMap { box -> [Data] in
            var found: [Data] = [], at = 0
            while at + 8 <= box.count {
                var n = int(box, at), head = 8
                if n == 1 { n = int(box, at + 8, 8); head = 16 }
                if n < head { break }
                if String(decoding: box[box.startIndex + at + 4..<box.startIndex + at + 8], as: UTF8.self) == name { found.append(Data(box[box.startIndex + at + head..<box.startIndex + min(at + n, box.count)])) }
                at += n
            }
            return found
        }
    }
    return here
}
struct Table { var entries = 0, edits: [(length: Int, media: Int)]?, scale = 0, length = 0, offsets: [Int] = [], sizes: [Int] = [], pts: [Int] = [], dts: [Int] = [], shifts: Set<Int> = [], version = 0, keys: Set<Int> = [], entry = Data() }
func table(_ trak: Data) -> Table {
    var t = Table()
    let m = inside(trak, "mdia/mdhd")[0], s = inside(trak, "mdia/minf/stbl")[0]
    (t.scale, t.length) = m[0] == 1 ? (int(m, 20), int(m, 24, 8)) : (int(m, 12), int(m, 16))
    let stsd = inside(s, "stsd")[0]; t.entries = int(stsd, 4); t.entry = Data(stsd.dropFirst(8))
    if let e = inside(trak, "edts/elst").first { t.edits = (0..<int(e, 4)).map { e[0] == 1 ? (int(e, 8 + $0 * 20, 8), int(e, 16 + $0 * 20, 8)) : (int(e, 8 + $0 * 12), int(e, 12 + $0 * 12)) } }
    let sz = inside(s, "stsz")[0]; t.sizes = (0..<int(sz, 8)).map { int(sz, 12 + $0 * 4) }
    let st = inside(s, "stts")[0]; var at = 0
    for i in 0..<int(st, 4) { for _ in 0..<int(st, 8 + i * 8) { t.dts.append(at); at += int(st, 12 + i * 8) } }
    t.pts = t.dts
    if let c = inside(s, "ctts").first { t.version = Int(c[0]); var k = 0; for i in 0..<int(c, 4) { let x = int(c, 12 + i * 8); t.shifts.insert(x); for _ in 0..<int(c, 8 + i * 8) { t.pts[k] += x; k += 1 } } }
    if let k = inside(s, "stss").first { t.keys = Set((0..<int(k, 4)).map { int(k, 8 + $0 * 4) - 1 }) }
    let wide = inside(s, "co64").first, co = wide ?? inside(s, "stco")[0], sc = inside(s, "stsc")[0], n = int(sc, 4)
    var row = 0, k = 0
    for c in 0..<int(co, 4) {
        while row + 1 < n, int(sc, 8 + (row + 1) * 12) <= c + 1 { row += 1 }
        var o = int(co, 8 + c * (wide == nil ? 4 : 8), wide == nil ? 4 : 8)
        for _ in 0..<int(sc, 12 + row * 12) { t.offsets.append(o); o += t.sizes[k]; k += 1 }
    }
    return t
}
/// The bytes of a slice, without escapes, and naming settings number 0 again if the join gave it another number.
func plain(_ u: Data) -> Data {
    var b: [UInt8] = [], zeros = 0
    for v in u { if zeros >= 2, v == 3 { zeros = 0; continue }; zeros = v == 0 ? zeros + 1 : 0; b.append(v) }
    let type = b[0] >> 1 & 63, flags: UInt8 = (16...23).contains(type) ? 2 : 1, rest: UInt8 = 8 - flags       // the number is 0000 1xxxx
    if type < 32, (b[2] << flags) >> 4 == 0 { b[2] = (b[2] & ~(0xff >> flags)) | (1 << (rest - 1)) | (b[3] & (0xff >> (flags + 1))); b.remove(at: 3) }
    return Data(b)
}
/// A packet without the settings in front, and with a key picture's mark as it was recorded.
func bare(_ d: Data, hevc: Bool) -> Data {
    var out = Data(), at = 0
    while at + 4 < d.count {
        let n = int(d, at), type = hevc ? Int(d[d.startIndex + at + 4] >> 1) & 63 : Int(d[d.startIndex + at + 4]) & 31
        if !(hevc ? [32, 33, 34] : [7, 8]).contains(type) { var u = Data(d[d.startIndex + at..<d.startIndex + at + 4 + n]); if hevc, type == 18 { u[4] = u[4] & 0x81 | 21 << 1 }; out += hevc && type < 32 ? plain(u.dropFirst(4)) : u }
        at += 4 + n
    }
    return out
}
func types(_ d: Data, hevc: Bool) -> [Int] {
    var l: [Int] = [], at = 0
    while at + 4 < d.count { l.append(hevc ? Int(d[d.startIndex + at + 4] >> 1) & 63 : Int(d[d.startIndex + at + 4]) & 31); at += 4 + int(d, at) }
    return l
}

/// Raising nothing must give the same bytes back, and raising must give what was asked for.
func limits(_ r: Recipe) async throws {
    _ = try await source(r)
    let f = try await AVURLAsset(url: r.url).loadTracks(withMediaType: .video)[0].load(.formatDescriptions)[0], sets = try Joiner.Look(f, name: r.name).sets
    var same = 0, right = 0, found: [Joiner.Needs] = []
    for u in sets { if let n = Joiner.Variant.limits(u) {
        found.append(n); if try Joiner.Variant(needs: n, vps: nil).adapted(u) == u { same += 1 }
        let more = Joiner.Needs(level: n.level + 3, kept: n.kept + 5, reordered: n.reordered + 4), v = try Joiner.Variant(needs: more, vps: nil).adapted(u)
        if Joiner.Variant.limits(v) == more { right += 1 }
    } }
    expect(found.count == 2 && same == 2 && right == 2, r.name + ": limits are read, kept and raised", "\(found)")
}

// MARK: Checking a join

struct Cut { var clip: Recipe, from: Double, to: Double }
nonisolated(unsafe) var known: [String: (seen: [Int: Seen], times: [Double], packets: Set<Data>, keys: [Double])] = [:]
func source(_ r: Recipe) async throws -> (seen: [Int: Seen], times: [Double], packets: Set<Data>, keys: [Double]) {
    if let k = known[r.name] { return k }
    if !FileManager.default.fileExists(atPath: r.url.path) { try await make(r) }
    let seen = try await pictures(r.url), file = try Data(contentsOf: r.url, options: .alwaysMapped)
    guard seen.map(\.number) == Array(r.base..<r.base + r.frames) else { fatalError("\(r.name) itself is wrong") }
    let t = inside(file, "moov/trak").first { !inside($0, "mdia/minf/vmhd").isEmpty }.map(table)!
    let shift = t.edits?.first(where: { $0.media >= 0 })?.media ?? 0
    var keys: [Double] = [], packets = Set<Data>()
    for i in t.sizes.indices {
        packets.insert(Data(file[t.offsets[i]..<t.offsets[i] + t.sizes[i]]))
        if t.keys.contains(i) { keys.append(Double(t.pts[i] - shift) / Double(t.scale)) }
    }
    let k = (Dictionary(uniqueKeysWithValues: seen.map { ($0.number, $0) }), seen.map(\.time), packets, keys)
    known[r.name] = k
    return k
}

func check(_ name: String, _ cuts: [Cut], sound: Bool = true, output: String? = nil) async throws {
    if let only, !name.contains(only) { return }
    print("--", name)
    let out = file((output ?? "out-" + name.replacingOccurrences(of: " ", with: "-")) + ".mp4"); remove(out)
    let parts = cuts.map { (url: $0.clip.url, range: CMTimeRange(start: cm($0.from), end: cm($0.to))) }
    for c in cuts { _ = try await source(c.clip) }
    let why = try await Joiner.problem(parts)
    expect(why == nil, name + ": can be joined", why ?? "")
    let began = Date()
    do { try await Joiner.join(parts, to: out) { _ in } } catch { return expect(false, name + ": joins", "\(error.localizedDescription)") }
    let took = Date().timeIntervalSince(began)

    // What should be there: every picture shown for at least half its time, at its own distance from the cut.
    var want: [(time: Double, number: Int, copied: Bool)] = [], bells: [(from: Double, to: Double, sure: Bool)] = [], leaks: [(from: Double, to: Double)] = [], at = 0.0, ends: [Double] = []
    for (c, part) in zip(cuts, parts) {
        let s = try await source(c.clip), a = part.range.start.seconds, b = part.range.end.seconds, mine = want.count
        let key = s.keys.filter { $0 > a - 0.002 }.min() ?? .infinity
        for (i, t) in s.times.enumerated() {
            let next = i + 1 < s.times.count ? s.times[i + 1] : c.clip.time(c.clip.frames).seconds
            if min(next, b) - max(t, a) >= (next - t) / 2 - 1e-6 { want.append((at + (want.count == mine ? 0 : t - a), c.clip.base + i, t >= key - 1e-6)) }
        }
        // The last pictures may need later ones, and short stretches aren't copied.
        for i in want.indices.suffix(min(c.clip.reorder ? 4 : 0, want.count - mine)) { want[i].copied = false }
        if want[mine...].filter(\.copied).count < 5 { for i in mine..<want.count { want[i].copied = false } }
        // Each packet of sound leans on the one before, so the first 23 ms after a cut fade in and prove nothing.
        if c.clip.sound { for k in 0...Int(b) { let x = max(a, Double(k)), y = min(b, Double(k) + 0.05); if y > x { bells.append((at + x - a, at + y - a, y - x > 0.035 && (x - a > 0.036 || at + x - a == 0))) } } }
        // Whole packets are copied: half a one (12 ms) and the one that blends into the next (23 ms) can reach past a cut.
        if c.clip.sound { for (edge, place) in [(a, at), (b, at + b - a)] {
            let from = edge - 0.012, to = edge + 0.036, k = to.rounded(.down)
            if from < k + 0.05, k >= 0 { leaks.append((place - 0.012, place + 0.036)) }
        } }
        at += b - a; ends.append(at)
    }
    let got = try await pictures(out)
    let wrong = zip(got, want).filter { $0.number != $1.number || abs($0.time - $1.time) > 0.0001 }
    expect(got.count == want.count && wrong.isEmpty, name + ": every picture, in order and on time", "\(got.count) of \(want.count), wrong \(wrong.count) \(wrong.prefix(4).map { "\($0.0.number)@\($0.0.time) for \($0.1.number)@\($0.1.time)" })")

    let data = try Data(contentsOf: out, options: .alwaysMapped), traks = inside(data, "moov/trak")
    let vt = traks.filter { !inside($0, "mdia/minf/vmhd").isEmpty }.map(table), at2 = traks.filter { !inside($0, "mdia/minf/smhd").isEmpty }.map(table)
    guard vt.count == 1 else { return expect(false, name + ": one picture track") }
    let v = vt[0], hevc = cuts[0].clip.codec == .hevc
    expect(v.entries == 1 && v.edits == nil && at2.allSatisfy { $0.entries == 1 }, name + ": one sample entry, no picture edits")
    expect(v.pts.min() == 0 && v.pts[0] == 0 && v.version == 0 && v.shifts.allSatisfy { $0 >= 0 && $0 < 1 << 31 } && zip(v.dts, v.dts.dropFirst()).allSatisfy(<) && zip(v.pts, v.dts).allSatisfy(>=),
           name + ": first picture at 0, decoding never late", "first steps \(v.dts.prefix(4)) of \(v.scale)")
    expect(abs(Double(v.length) / Double(v.scale) - at) < 0.0001, name + ": exact length", "\(Double(v.length) / Double(v.scale)) of \(at)")
    if sound {
        guard let a = at2.first, at2.count == 1 else { return expect(false, name + ": one sound track") }
        let movie = inside(data, "moov/mvhd")[0], unit = movie[0] == 1 ? int(movie, 20) : int(movie, 12)
        expect(a.edits?.count == 1 && a.edits![0].media == 0 && abs(Double(a.edits![0].length) / Double(unit) - Double(a.length) / Double(a.scale)) < 0.0002, name + ": one plain sound edit")
        expect(abs(Double(a.length) / Double(a.scale) - at) < 0.013, name + ": sound as long as the pictures", "\(Double(a.length) / Double(a.scale)) of \(at)")
        let heard = try await loud(out), sure = bells.filter(\.sure)
        let off = sure.map { b in heard.map { $0.from - b.from }.min { abs($0) < abs($1) } ?? 99 }, fine = bells.map { ($0.from - 0.015, $0.to + 0.015) } + leaks
        // Every moment that can be heard must be in a beep or a leak.
        let stray = heard.filter { h in stride(from: h.from, through: h.to, by: 0.001).contains { t in !fine.contains { t >= $0.0 && t <= $0.1 } } }
        expect(!sure.isEmpty && off.allSatisfy { abs($0) < 0.015 } && stray.isEmpty, name + ": beeps on time", "\(sure.count) beeps off by \(Int((off.min() ?? 0) * 1000)) to \(Int((off.max() ?? 0) * 1000)) ms, \(stray.count) stray \(stray.prefix(3))")
    } else { expect(at2.isEmpty, name + ": no sound track") }

    // Which packets are the recording's own?
    var same = 0, settings = 0, made = 0, missed: [Int] = [], kinds: Set<Int> = [], noSettings = 0, worst = 99.0, sum = 0.0, sudden = 0.0
    let order = v.pts.indices.sorted { v.pts[$0] < v.pts[$1] }, many = try await { () async throws -> Set<Data> in var s = Set<Data>(); for c in cuts { s.formUnion(try await source(c.clip).packets) }; return s }()
    let bareOnes = Set(many.map { bare($0, hevc: hevc) })
    for (n, i) in order.enumerated() where n < want.count && n < got.count {
        let p = Data(data[v.offsets[i]..<v.offsets[i] + v.sizes[i]]), t = types(p, hevc: hevc)
        let isKey = v.keys.contains(i)
        if isKey { t.filter { hevc ? $0 < 32 : $0 < 6 }.forEach { kinds.insert($0) }; if !t.contains(hevc ? 33 : 7) || !t.contains(hevc ? 34 : 8) { noSettings += 1 } }
        if many.contains(p) { same += 1 } else if isKey || hevc, bareOnes.contains(bare(p, hevc: hevc)) { settings += 1 } else {
            made += 1
            if want[n].copied { missed.append(want[n].number) }
            for c in cuts { if let s = try await source(c.clip).seen[got[n].number] { let q = psnr(got[n].luma, s.luma); worst = min(worst, q); sum += q; break } }
            continue
        }
        for c in cuts { if let s = try await source(c.clip).seen[got[n].number] { sudden = max(sudden, 99 - psnr(got[n].luma, s.luma)); break } }
    }
    expect(missed.isEmpty, name + ": everything away from the cuts is copied", "\(same) identical, \(settings) key pictures with settings added, \(made) encoded \(missed.prefix(6)), key types \(kinds.sorted())")
    expect(sudden == 0, name + ": copied pictures decode exactly as in the recording", sudden == 0 ? "" : "PSNR \(99 - sudden)")
    if made > 0 { expect(worst > 38, name + ": encoded pictures look the same", String(format: "PSNR worst %.1f, average %.1f dB", worst, sum / Double(made)))
        expect(noSettings == 0, name + ": settings in front of every key picture") }
    if hevc, made > 0 {     // Android loses pictures where a recording asks for other limits than the header
        let f = try await AVURLAsset(url: out).loadTracks(withMediaType: .video)[0].load(.formatDescriptions)[0]
        var sets = try Joiner.Look(f, name: "out").sets
        for i in v.keys { let p = Data(data[v.offsets[i]..<v.offsets[i] + v.sizes[i]]); var at = 0; while at + 4 < p.count { sets.append(Data(p[at + 4..<at + 4 + int(p, at)])); at += 4 + int(p, at) } }
        let limits = sets.compactMap(Joiner.Variant.limits)
        expect(limits.count >= 2 * (v.keys.count + 1) && limits.allSatisfy { $0 == limits[0] }, name + ": the same limits everywhere", "\(limits.count) of \(Set(limits.map { "\($0)" }))")
    }

    if hevc {       // the kind of every key picture, as the header gives it
        let trak = traks.first { !inside($0, "mdia/minf/vmhd").isEmpty }!
        let d = inside(trak, "mdia/minf/stbl/sgpd").first ?? Data(), b = inside(trak, "mdia/minf/stbl/sbgp").first ?? Data()
        var told: [Int] = []
        if d.count > 16, b.count >= 12, d.dropFirst(4).prefix(4) == Data("sync".utf8), b.dropFirst(4).prefix(4) == Data("sync".utf8) {
            for i in 0..<int(b, 8) { let e = int(b, 16 + i * 8); told += [Int](repeating: e == 0 ? -1 : Int(d[d.startIndex + 15 + e]), count: int(b, 12 + i * 8)) }
        }
        let real = v.pts.indices.map { i in v.keys.contains(i) ? types(Data(data[v.offsets[i]..<v.offsets[i] + v.sizes[i]]), hevc: true).first { $0 < 32 } ?? -2 : -1 }
        expect(told == real, name + ": the header names the kind of every key picture", "\(Set(real).sorted())")
    }

    // Jumping straight to a time must give the right picture too, above all at the start and around the cuts.
    let g = AVAssetImageGenerator(asset: AVURLAsset(url: out)); g.requestedTimeToleranceBefore = .zero; g.requestedTimeToleranceAfter = .zero
    var bad: [String] = []
    // In HEVC every picture is tried, because those shown just before an open key picture need the one before it.
    let spots = hevc && want.count < 400 ? Array(want.indices) : [0, 1, 2, 3] + ends.dropLast().prefix(6).flatMap { e in let k = want.firstIndex { $0.time > e - 0.0001 } ?? 0; return [k - 1, k, k + 1] } + [want.count - 1]
    for k in Set(spots).sorted() where want.indices.contains(k) {
        let next = k + 1 < want.count ? want[k + 1].time : at
        guard let image = try? await g.image(at: CMTime(seconds: (want[k].time + next) / 2, preferredTimescale: 60000)).image else { bad.append("nothing for \(want[k].number)"); continue }
        let n = read(image)
        if n != want[k].number { bad.append("\(n) for \(want[k].number)") }
    }
    expect(bad.isEmpty, name + ": jumping lands on the right picture", "\(Set(spots).count) tried, \(bad.count) wrong " + bad.prefix(5).joined(separator: ", "))
    print(String(format: "   took %.2f s", took))
}
func read(_ image: CGImage) -> Int {
    let w = image.width, h = image.height
    var px = [UInt8](repeating: 0, count: w * h)
    CGContext(data: &px, width: w, height: h, bitsPerComponent: 8, bytesPerRow: w, space: CGColorSpaceCreateDeviceGray(), bitmapInfo: 0)!.draw(image, in: CGRect(x: 0, y: 0, width: w, height: h))
    return (0..<10).reduce(0) { $0 * 2 + (px[(h * 9 / 10) * w + $1 * w / 10 + w / 20] > 128 ? 1 : 0) }
}
func refuses(_ name: String, _ cuts: [Cut], _ word: String) async throws {
    if let only, !name.contains(only) { return }
    for c in cuts where !FileManager.default.fileExists(atPath: c.clip.url.path) { try await make(c.clip) }
    let parts = cuts.map { (url: $0.clip.url, range: CMTimeRange(start: cm($0.from), end: cm($0.to))) }, out = file("refused.mp4")
    let why = try await Joiner.problem(parts) ?? "no reason"
    var threw = false
    do { try await Joiner.join(parts, to: out) { _ in } } catch { threw = true }
    expect(threw && why.contains(word) && !FileManager.default.fileExists(atPath: out.path), "refuses " + name, why)
}
func leftovers() -> [String] { ((try? FileManager.default.contentsOfDirectory(atPath: dir.path)) ?? []).filter { $0.hasPrefix(".simple_video_editor") } }

// MARK: The tests

let hevcMain = kVTProfileLevel_HEVC_Main_AutoLevel as String, hevc10 = kVTProfileLevel_HEVC_Main10_AutoLevel as String
let a = Recipe(name: "a-h264"), b = Recipe(name: "b-h264", base: 300)
let ab = Recipe(name: "a-h264-reorder", reorder: true), bb = Recipe(name: "b-h264-reorder", reorder: true, base: 300)
let plain = Recipe(name: "baseline", profile: AVVideoProfileLevelH264BaselineAutoLevel, key: 25, base: 600)
let e = Recipe(name: "a-hevc", codec: .hevc, profile: hevcMain, reorder: true), f = Recipe(name: "b-hevc", codec: .hevc, profile: hevcMain, key: 25, base: 300)
let t = Recipe(name: "a-hdr", codec: .hevc, profile: hevc10, reorder: true, hdr: true, deep: true), u = Recipe(name: "b-hdr", codec: .hevc, profile: hevc10, reorder: true, key: 30, base: 300, hdr: true, deep: true)
func three(_ a: Recipe, _ b: Recipe) -> [Cut] { [Cut(clip: a, from: 0.5, to: 3.5), Cut(clip: b, from: 1.7, to: 5.2), Cut(clip: a, from: 4.1, to: 7.4)] }

try await check("h264", three(a, b))
try await check("h264 with reordering", three(ab, bb))
try await check("hevc", three(e, f))
try await check("hevc hdr", three(t, u))
if only == nil || "hevc hdr".contains(only!) {      // the export window warns about HDR, because other qualities don't keep it
    func shot(_ r: Recipe) async throws -> Shot { _ = try await source(r); return Shot(path: r.url.path, title: r.name, start: 0, end: 1, sourceDuration: try await Engine.videoDuration(r.url), sourceSize: fileSize(r.url.path)!) }
    let plain = try await shot(Recipe(name: "plain")), bright = try await shot(t), none = file("no copies")
    let one = try await Engine.makeReel([plain], copies: none).hdr, two = try await Engine.makeReel([plain, bright], copies: none).hdr
    expect(!one && two, "hdr: is noticed in one of several clips, and only there", "\(one) \(two)")
    let out = file("hdr-480.mp4"); remove(out)
    try await Engine.export([bright], copies: none, to: out, settings: ExportSettings(height: 480)) { _ in }
    let f = try await AVURLAsset(url: out).loadTracks(withMediaType: .video)[0].load(.formatDescriptions)[0]
    let curve = CMFormatDescriptionGetExtension(f, extensionKey: kCMFormatDescriptionExtension_TransferFunction) as? String
    expect(curve == AVVideoTransferFunction_ITU_R_709_2, "hdr: gets normal colours in 480p", curve ?? "none")
}
try await check("two encoders", three(ab, plain))
try await check("two encoders, other way round", three(plain, ab))
try await check("from the very start", [Cut(clip: ab, from: 0, to: 8), Cut(clip: e.codec == .hevc ? bb : bb, from: 0, to: 8)])
try await check("very short clips", [Cut(clip: ab, from: 1, to: 1.1), Cut(clip: bb, from: 2, to: 2.2), Cut(clip: ab, from: 1.05, to: 1.4), Cut(clip: bb, from: 0, to: 0.5)])
// 40 clips with awkward lengths: any drift would add up.
try await check("forty clips", (0..<40).map { i in let c = [ab, bb, plain][i % 3], s = Double(i * 37 % 60) / 10; return Cut(clip: c, from: s, to: s + 1.1 + Double(i % 7) / 30) })
try await check("forty hevc clips", (0..<40).map { i in let c = [e, f][i % 2], s = Double(i * 41 % 60) / 10; return Cut(clip: c, from: s, to: s + 1.1 + Double(i % 7) / 30) })

let ntsc = Recipe(name: "ntsc", reorder: true, scale: 30000, step: 1001), wobble = Recipe(name: "wobble", reorder: true, base: 300, wobble: true)
try await check("uneven times", [Cut(clip: wobble, from: 0.41, to: 3.3), Cut(clip: ntsc, from: 1.333, to: 4.777), Cut(clip: wobble, from: 5, to: 7.2)])

let mute = Recipe(name: "mute", reorder: true, sound: false), mute2 = Recipe(name: "mute2", base: 300, sound: false)
try await check("no sound", three(mute, mute2), sound: false)
try await check("some without sound", three(ab, mute2))
try await check("first without sound", three(mute, bb))
let stereo = Recipe(name: "stereo", base: 300, rate: 48000, channels: 2), pcm = Recipe(name: "pcm", base: 600, rate: 48000, channels: 2, pcm: true)
try await check("different kinds of sound", [Cut(clip: ab, from: 0.5, to: 3.5), Cut(clip: stereo, from: 1.7, to: 5.2), Cut(clip: pcm, from: 0.3, to: 3.4)])
try await check("uncompressed sound", [Cut(clip: pcm, from: 0.5, to: 3.5), Cut(clip: pcm, from: 4.7, to: 7.2)])

let turned = Recipe(name: "turned", reorder: true, turned: true), turned2 = Recipe(name: "turned2", base: 300, turned: true)
try await check("turned", three(turned, turned2))
if only == nil {
    let x = try await AVURLAsset(url: file("out-turned.mp4")).loadTracks(withMediaType: .video)[0].load(.preferredTransform, .naturalSize)
    let y = try await AVURLAsset(url: turned.url).loadTracks(withMediaType: .video)[0].load(.preferredTransform, .naturalSize)
    expect(x.0 == y.0 && x.1 == y.1, "turned: still turned the same way", "\(x)")
}
try await refuses("another rotation", [Cut(clip: ab, from: 0, to: 1), Cut(clip: turned, from: 0, to: 1)], "turned")
try await refuses("another codec", [Cut(clip: ab, from: 0, to: 1), Cut(clip: e, from: 0, to: 1)], "HEVC")
try await refuses("another size", [Cut(clip: ab, from: 0, to: 1), Cut(clip: Recipe(name: "small", frames: 60, width: 320, height: 180), from: 0, to: 1)], "320×180")
try await refuses("another depth", [Cut(clip: e, from: 0, to: 1), Cut(clip: t, from: 0, to: 1)], "bit")
try await refuses("other colours", [Cut(clip: t, from: 0, to: 1), Cut(clip: Recipe(name: "ten", codec: .hevc, profile: hevc10, frames: 60, deep: true), from: 0, to: 1)], "colour")
try await refuses("another kind of video", [Cut(clip: Recipe(name: "prores", codec: .proRes422, profile: nil, frames: 30, pcm: true), from: 0, to: 1)], "isn't H.264")

if only == nil || "past the end".contains(only!) {
    let out = file("out-past.mp4"); remove(out); _ = try await source(ab)
    try await Joiner.join([(ab.url, CMTimeRange(start: cm(6), end: cm(9.5))), (ab.url, CMTimeRange(start: cm(1), end: cm(2)))], to: out) { _ in }
    let got = try await pictures(out)
    expect(got.map(\.number) == Array(180..<240) + Array(30..<60) && got.enumerated().allSatisfy { abs($1.time - Double($0) / 30) < 0.0001 }, "past the end: the clip stops with its recording", "\(got.count)")
}
if only == nil || "split clip".contains(only!) {
    // A clip that was only split stays whole.
    let out = file("out-split.mp4"); remove(out); _ = try await source(ab)
    try await Joiner.join([(ab.url, CMTimeRange(start: .zero, end: cm(3.1))), (ab.url, CMTimeRange(start: cm(3.1), end: cm(8)))], to: out) { _ in }
    let v = inside(try Data(contentsOf: out), "moov/trak").map(table)[0], file = try Data(contentsOf: out), mine = try await source(ab).packets
    expect(v.sizes.indices.allSatisfy { mine.contains(Data(file[v.offsets[$0]..<v.offsets[$0] + v.sizes[$0]])) }, "split clip: every packet is copied untouched")
}
if only == nil || "limits".contains(only!) { for r in [e, f, t, u] { try await limits(r) } }
// Footage from other encoders than the one that joins it. Apple's decoder reads only the header's settings, so
// this fails if theirs aren't all in there. These videos are part of macOS; where they are missing, nothing is checked.
func luma(_ u: URL, _ r: CMTimeRange?) async throws -> [(Double, [UInt8])] {
    let a = AVURLAsset(url: u), rd = try AVAssetReader(asset: a), o = AVAssetReaderTrackOutput(track: try await a.loadTracks(withMediaType: .video)[0], outputSettings: [kCVPixelBufferPixelFormatTypeKey as String: kCVPixelFormatType_420YpCbCr8BiPlanarVideoRange])
    if let r { rd.timeRange = r }; rd.add(o); rd.startReading()
    var l: [(Double, [UInt8])] = []
    while let b = o.copyNextSampleBuffer() { autoreleasepool { if let p = b.imageBuffer {
        CVPixelBufferLockBaseAddress(p, .readOnly); defer { CVPixelBufferUnlockBaseAddress(p, .readOnly) }
        let q = CVPixelBufferGetBaseAddressOfPlane(p, 0)!.assumingMemoryBound(to: UInt8.self), n = CVPixelBufferGetBytesPerRowOfPlane(p, 0), h = CVPixelBufferGetHeightOfPlane(p, 0), w = CVPixelBufferGetWidthOfPlane(p, 0)
        l.append((b.presentationTimeStamp.seconds, (0..<64).flatMap { y in (0..<64).map { x in q[y * h / 64 * n + x * w / 64] } }))
    } } }
    if let e = rd.error { throw e }
    return l
}
func others() async {
    let walls = "/System/Library/Desktop Pictures/.wallpapers/Sonoma/Sonoma Graphic "
    for (name, files) in [("one", ["/System/Library/PrivateFrameworks/AuthKitUI.framework/Versions/A/Resources/ProximityPairingLoop.mov"]), ("two", [walls + "Light Landscape.mov", walls + "Dark Landscape.mov"])]
        where files.allSatisfy(FileManager.default.fileExists) {
        let out = file("other-\(name).mp4"); remove(out)
        let parts: [Joiner.Part] = [0.7, 2.3, 1.45, 0.31].enumerated().map { (URL(fileURLWithPath: files[$0 % files.count]), CMTimeRange(start: cm($1), duration: cm(0.8))) }
        do {
            try await Joiner.join(parts, to: out) { _ in }
            let got = try await luma(out, nil); var worst = 99.0, place = 0.0, seen = 0
            for p in parts {
                let src = try await luma(p.url, CMTimeRange(start: p.range.start - cm(0.1), duration: p.range.duration + cm(0.2)))
                for g in got where g.0 >= place - 0.0001 && g.0 < place + 0.7999 {
                    let t = p.range.start.seconds + g.0 - place
                    worst = min(worst, src.filter { abs($0.0 - t) < 0.0012 || (g.0 - place < 0.0001 && abs($0.0 - t) < 0.02) }.map { psnr($0.1, g.1) }.max() ?? 0); seen += 1
                }
                place += 0.8
            }
            expect(seen == got.count && got.count > 150 && worst > 38, "other encoders, \(name): every picture is right", String(format: "%d pictures, PSNR worst %.1f dB", got.count, worst))
            let v = try await AVURLAsset(url: out).loadTracks(withMediaType: .video)[0].load(.formatDescriptions)
            expect(v.count == 1, "other encoders, \(name): one sample entry", "\(try Joiner.Look(v[0], name: "out").sets.count) settings in it")
        } catch { expect(false, "other encoders, \(name): joins and plays", "\(error.localizedDescription)") }
    }
}
if only == nil || "other encoders".contains(only!) { await others() }
if only == nil || "settle".contains(only!) {
    // The app's usual exports start late on some Windows versions. Rewriting them mustn't change a picture.
    for (name, k) in [("h264", ExportSettings(height: 480, compatible: true)), ("hevc", ExportSettings(height: 480))] {
        for c in [ab, bb] { _ = try await source(c) }
        let shots = [ab, bb].map { Shot(path: $0.url.path, title: $0.name, start: 1, end: 3, sourceDuration: 8, sourceSize: fileSize($0.url.path)!) }
        let before = file("export-\(name).mp4"), after = file("settled-\(name).mp4"); remove(before); remove(after)
        try await Engine.export(shots, copies: dir, to: before, settings: k) { _ in }
        try await Joiner.settle(before, to: after)
        let x = try await pictures(before), y = try await pictures(after), d = try Data(contentsOf: after), old = try Data(contentsOf: before)
        let v = inside(d, "moov/trak").map(table)[0], w = inside(old, "moov/trak").map(table).first { $0.keys.count > 0 && $0.keys.count < $0.sizes.count }!
        let packets = Set(w.sizes.indices.map { Data(old[w.offsets[$0]..<w.offsets[$0] + w.sizes[$0]]) })
        expect(x.count == y.count && zip(x, y).allSatisfy { $0.number == $1.number && $0.luma == $1.luma && abs($0.time - $1.time) < 0.0001 }, "settle \(name): same pictures at the same times", "\(y.count) pictures, edits before \(w.edits?.map(\.media) ?? [])")
        expect(v.edits == nil && v.pts[0] == 0 && v.version == 0 && v.entries == 1, "settle \(name): starts at 0 without an edit")
        expect(v.sizes.count == w.sizes.count && v.sizes.indices.allSatisfy { packets.contains(Data(d[v.offsets[$0]..<v.offsets[$0] + v.sizes[$0]])) }, "settle \(name): every packet is copied untouched")
        let p = try await beeps(before), q = try await beeps(after)
        expect(p.count == q.count && zip(p, q).allSatisfy { abs($0 - $1) < 0.013 }, "settle \(name): beeps stay in place", "\(zip(p, q).map { Int(($1 - $0) * 1000) }) ms")
    }
}
// An export of three clips made by the app, with three sound edits. Give its path in SETTLE_SAMPLE.
if only == nil || "settle".contains(only!), let path = ProcessInfo.processInfo.environment["SETTLE_SAMPLE"] {
    let before = URL(fileURLWithPath: path), after = file("sample-settled.mp4"); remove(after)
    try await Joiner.settle(before, to: after)
    let got = try await pictures(after), want = Array(45...134) + Array(165...269) + Array(21...110), old = try Data(contentsOf: before), d = try Data(contentsOf: after)
    expect(got.map(\.number) == want && got.enumerated().allSatisfy { abs($1.time - Double($0) / 30) < 0.0001 }, "settle sample: 285 pictures, one every 1/30 s", "\(got.count)")
    let v = inside(d, "moov/trak").filter { !inside($0, "mdia/minf/vmhd").isEmpty }.map(table)[0], w = inside(old, "moov/trak").filter { !inside($0, "mdia/minf/vmhd").isEmpty }.map(table)[0]
    let s = inside(d, "moov/trak").filter { !inside($0, "mdia/minf/smhd").isEmpty }.map(table)[0]
    expect(v.sizes == w.sizes && v.sizes.indices.allSatisfy { d[v.offsets[$0]..<v.offsets[$0] + v.sizes[$0]] == old[w.offsets[$0]..<w.offsets[$0] + w.sizes[$0]] }, "settle sample: picture packets are byte for byte the same, in the same order", "\(v.sizes.count)")
    expect(v.edits == nil && v.pts[0] == 0 && v.pts.min() == 0 && v.version == 0 && v.entries == 1, "settle sample: starts at 0 without an edit", "before \(w.edits?.map(\.media) ?? []) of \(w.scale)")
    expect(s.entries == 1 && s.edits?.count == 1 && s.edits?[0].media == 0, "settle sample: one plain sound edit")
    let heard = try await beeps(after), due = [0.5, 1.5, 2.5, 3.5, 4.5, 5.5, 6.8, 7.8, 8.8], was = try await beeps(before)
    expect(heard.count == 9 && zip(heard, due).allSatisfy { abs($0 - $1) < 0.004 }, "settle sample: beeps on time", "off by \(zip(heard, due).map { (($0 - $1) * 10000).rounded() / 10 }) ms, before \(zip(was, due).map { (($0 - $1) * 10000).rounded() / 10 }) ms")
}
if only == nil || "older files".contains(only!) {
    // An earlier "Original" export, with hidden pictures and several edits, can itself be cut and joined.
    for c in [ab, plain] { _ = try await source(c) }
    let shots = [Shot(path: ab.url.path, title: "a", start: 0.5, end: 3, sourceDuration: 8, sourceSize: fileSize(ab.url.path)!), Shot(path: plain.url.path, title: "b", start: 2.5, end: 6, sourceDuration: 8, sourceSize: fileSize(plain.url.path)!)]
    let old = file("old.mp4"), out = file("out-old.mp4"); remove(old); remove(out)
    try await Engine.export(shots, copies: dir, to: old, settings: .original) { _ in }
    try await Joiner.join([(old, CMTimeRange(start: cm(1), end: cm(5))), (ab.url, CMTimeRange(start: cm(1), end: cm(2)))], to: out) { _ in }
    let want = Array(45..<90) + Array(675..<750) + Array(30..<60), got = try await pictures(out)
    expect(got.map(\.number) == want && got.enumerated().allSatisfy { abs($1.time - Double($0) / 30) < 0.0001 }, "older files: right pictures and times", "\(got.count) of \(want.count)")
    expect(inside(try Data(contentsOf: out), "moov/trak").map(table).allSatisfy { $0.entries == 1 }, "older files: one sample entry")
}
if only == nil || "cancelling".contains(only!) {
    let out = file("cancelled.mp4"); remove(out); _ = try await source(ab)
    try Data("old".utf8).write(to: out)
    final class Flag: @unchecked Sendable { var task: Task<Void, Error>? }
    let flag = Flag(), parts = (0..<60).map { i in (url: ab.url, range: CMTimeRange(start: cm(Double(i % 5) + 0.3), end: cm(Double(i % 5) + 2.9))) }
    let task = Task { try await Task.sleep(for: .milliseconds(50)); try await Joiner.join(parts, to: out) { if $0 > 0.1 { flag.task?.cancel() } } }
    flag.task = task
    let result = await task.result
    var stopped = false
    if case .failure(let e) = result { stopped = e is CancellationError }
    expect(stopped, "cancelling: stops")
    expect(try Data(contentsOf: out) == Data("old".utf8) && leftovers().isEmpty, "cancelling: the old file stays, nothing is left behind", "\(leftovers())")
}
expect(leftovers().isEmpty, "no temporary files left")
print("DONE passed", passed, "failed", failed)
exit(failed == 0 ? 0 : 1)
