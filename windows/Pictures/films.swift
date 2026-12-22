// Makes the small sample films for the store pictures. Each repeats 24 seconds that our own scenes.metal draws, but they
// are in the file only once: its tables name the same pictures again and again. So a film of 12 minutes takes a few MB.
// Players on a Mac play it like any other. Windows can't jump in it, so Program.cs makes a usual film of it first.
//
//   swiftc -O films.swift -o films-maker && ./films-maker <folder with scenes.metal and videos.txt> <folder for the films> [part of a name]
//
// Each line of videos.txt: scene | seconds | Mbit/s | width | height | where the scene starts | date | name.
// The dates are written as the time in London. GitHub's Arm machines show the time in California, so before 08:00 it would
// still be the day before there.

import AVFoundation
import Metal

let footage = CommandLine.arguments[1], folder = URL(fileURLWithPath: CommandLine.arguments[2]), only = CommandLine.arguments.dropFirst(3).first
let fps = 30, round = 24, hertz = 48_000, packet = 1024       // A packet of AAC sound holds 1024 samples, and 1125 of them are exactly 24 s.
let beat = 45, beats = 1125 / 45                              // Sound is stored in pieces of 45 packets, 0.96 s.

struct Film {
    let scene: Int32, seconds: Int, rate: Double, width: Int, height: Int, start: Double, date: Date, name: String
    init(_ line: Substring) {
        let f = line.split(separator: "|").map(String.init), clock = DateFormatter()
        (clock.locale, clock.timeZone, clock.dateFormat) = (Locale(identifier: "en_US_POSIX"), .gmt, "yyyyMMddHHmm")
        (scene, seconds, width, height, start, date, name) = (Int32(f[0])!, Int(f[1])!, Int(f[3])!, Int(f[4])!, Double(f[5])!, clock.date(from: f[6])!, f[7])
        // Three of them have fine details and fill the window in the pictures. The others look good with less.
        rate = ["Balloon festival", "Sunday match", "Fireworks over the bay"].contains(name) ? 3.5 : 1.5
    }
}

/// The same numbers every time, so that the same films come out.
struct Dice: RandomNumberGenerator {
    var state: UInt64
    mutating func next() -> UInt64 {
        state &+= 0x9E37_79B9_7F4A_7C15
        var z = state
        z = (z ^ (z >> 30)) &* 0xBF58_476D_1CE4_E5B9
        z = (z ^ (z >> 27)) &* 0x94D0_49BB_1331_11EB
        return z ^ (z >> 31)
    }
}

// MARK: Sound

/// Soft noise for one round, twice: first with bangs (fireworks) or cheers (everything else), then without them.
/// Also says when the loud parts are, in seconds of the round.
func sound(_ film: Film) -> (samples: [Float], loud: [ClosedRange<Double>]) {
    var dice = Dice(state: UInt64(film.scene) + 1), low: Float = 0, mid: Float = 0
    let count = round * hertz
    var quiet = [Float](repeating: 0, count: count), loud = [ClosedRange<Double>]()
    for i in 0..<count {
        let n = Float.random(in: -1...1, using: &dice)
        low += 0.02 * (n - low)
        mid += 0.15 * (n - mid)
        quiet[i] = low * 0.10 + mid * 0.008 * (1 + sin(Float(i) / 9000))
    }
    var full = quiet
    func add(_ at: Double, _ length: Double, _ wave: (Double, Float) -> Float) {
        for i in max(0, Int(at * Double(hertz)))..<max(0, min(count, Int((at + length) * Double(hertz)))) {
            full[i] += wave(Double(i) / Double(hertz) - at, Float.random(in: -1...1, using: &dice))
        }
        loud.append(max(0, at)...min(Double(round), at + length))
    }
    if film.scene == 1 {
        // When scenes.metal lights the first and the fourth of its six rockets.
        for (k, every, which) in [(0.0, 3, 0), (3.0, 4, 1)] {
            for n in 0..<20 where n % every == which {
                let at = Double(n) * (3.4 + 0.37 * k) + 0.75 - 1.13 * k - film.start
                if at > 0 && at < Double(round) - 1.4 { add(at, 1.4) { t, r in Float(exp(-t * 7)) * (r * 0.42 + 0.5 * Float(sin(2 * .pi * 58 * t * (1 - 0.2 * t)))) } }
            }
        }
    } else {
        for part in [0.21, 0.52, 0.83] {
            var soft: Float = 0
            add(part * Double(round), 2.4) { t, r in
                soft += 0.30 * (r - soft)
                return soft * Float(min(1, t * 4) * min(1, (2.4 - t) * 0.9)) * 0.5 * (1 + 0.35 * Float(sin(2 * .pi * 5.5 * t)))
            }
        }
    }
    // A little more at the end, because the encoder keeps the last bit to itself.
    return (full + quiet + quiet[..<8192], loud)
}

/// Which loud parts of the film can be heard. All of them would be too many, and as regular as a clock. In the football
/// match, one of these is the goal after 4:12.
func heard(_ film: Film, _ loud: [ClosedRange<Double>]) -> [ClosedRange<Double>] {
    let all = (0...film.seconds / round).flatMap { r in loud.map { Double(r * round) + $0.lowerBound...Double(r * round) + $0.upperBound } }.sorted { $0.lowerBound < $1.lowerBound }
    var chosen = [ClosedRange<Double>](), next = 0
    for step in repeatElement([5, 8, 4, 14], count: 20).joined() {
        next += step
        if next < all.count && all[next].upperBound < Double(film.seconds) { chosen.append(all[next]) }
    }
    return chosen
}

// MARK: One round, drawn and encoded

let device = MTLCreateSystemDefaultDevice()!, queue = device.makeCommandQueue()!
let library = try device.makeLibrary(source: String(contentsOfFile: footage + "/scenes.metal", encoding: .utf8), options: nil)
let drawing = try device.makeComputePipelineState(function: library.makeFunction(name: "draw")!)
struct Arguments { var size: SIMD2<Float>, time: Float, scene: Int32 }       // As in scenes.metal.

func draw(_ film: Film, _ samples: [Float], to file: URL) async throws {
    try? FileManager.default.removeItem(at: file)
    let writer = try AVAssetWriter(outputURL: file, fileType: .mp4)
    let pictures = AVAssetWriterInput(mediaType: .video, outputSettings: [
        AVVideoCodecKey: AVVideoCodecType.h264, AVVideoWidthKey: film.width, AVVideoHeightKey: film.height,
        AVVideoColorPropertiesKey: [AVVideoColorPrimariesKey: AVVideoColorPrimaries_ITU_R_709_2, AVVideoTransferFunctionKey: AVVideoTransferFunction_ITU_R_709_2, AVVideoYCbCrMatrixKey: AVVideoYCbCrMatrix_ITU_R_709_2],
        // Every picture is stored when it is shown. Otherwise the file would need an edit list, which not every Windows follows.
        AVVideoCompressionPropertiesKey: [AVVideoAverageBitRateKey: Int(film.rate * 1_000_000), AVVideoProfileLevelKey: AVVideoProfileLevelH264HighAutoLevel, AVVideoAllowFrameReorderingKey: false, AVVideoMaxKeyFrameIntervalKey: fps, AVVideoExpectedSourceFrameRateKey: fps]])
    let feed = AVAssetWriterInputPixelBufferAdaptor(assetWriterInput: pictures, sourcePixelBufferAttributes: [
        kCVPixelBufferPixelFormatTypeKey as String: kCVPixelFormatType_32BGRA, kCVPixelBufferWidthKey as String: film.width, kCVPixelBufferHeightKey as String: film.height, kCVPixelBufferMetalCompatibilityKey as String: true])
    nonisolated(unsafe) let sound = AVAssetWriterInput(mediaType: .audio, outputSettings: [AVFormatIDKey: kAudioFormatMPEG4AAC, AVSampleRateKey: hertz, AVNumberOfChannelsKey: 2, AVEncoderBitRateKey: 64_000])
    writer.add(pictures)
    writer.add(sound)
    writer.startWriting()
    writer.startSession(atSourceTime: .zero)

    let format = AVAudioFormat(commonFormat: .pcmFormatFloat32, sampleRate: Double(hertz), channels: 2, interleaved: true)!
    async let heard: Void = {
        for from in stride(from: 0, to: samples.count, by: 4800) {
            let n = min(4800, samples.count - from), buffer = AVAudioPCMBuffer(pcmFormat: format, frameCapacity: AVAudioFrameCount(n))!
            buffer.frameLength = AVAudioFrameCount(n)
            for i in 0..<n { buffer.floatChannelData![0][i * 2] = samples[from + i]; buffer.floatChannelData![0][i * 2 + 1] = samples[from + i] }
            while !sound.isReadyForMoreMediaData { try? await Task.sleep(for: .milliseconds(2)) }
            var piece: CMSampleBuffer?
            CMAudioSampleBufferCreateWithPacketDescriptions(allocator: nil, dataBuffer: nil, dataReady: false, makeDataReadyCallback: nil, refcon: nil, formatDescription: format.formatDescription, sampleCount: n, presentationTimeStamp: CMTime(value: Int64(from), timescale: Int32(hertz)), packetDescriptions: nil, sampleBufferOut: &piece)
            CMSampleBufferSetDataBufferFromAudioBufferList(piece!, blockBufferAllocator: nil, blockBufferMemoryAllocator: nil, flags: 0, bufferList: buffer.audioBufferList)
            sound.append(piece!)
        }
        sound.markAsFinished()
    }()

    var textures: CVMetalTextureCache?
    CVMetalTextureCacheCreate(nil, nil, device, nil, &textures)
    for i in 0..<round * fps {
        while !pictures.isReadyForMoreMediaData { try await Task.sleep(for: .milliseconds(1)) }
        autoreleasepool {
            var pixels: CVPixelBuffer?, texture: CVMetalTexture?
            CVPixelBufferPoolCreatePixelBuffer(nil, feed.pixelBufferPool!, &pixels)
            CVMetalTextureCacheCreateTextureFromImage(nil, textures!, pixels!, [kCVMetalTextureUsage: MTLTextureUsage.shaderWrite.rawValue] as CFDictionary, .bgra8Unorm, film.width, film.height, 0, &texture)
            let work = queue.makeCommandBuffer()!, pass = work.makeComputeCommandEncoder()!
            var what = Arguments(size: .init(Float(film.width), Float(film.height)), time: Float(film.start + Double(i) / Double(fps)), scene: film.scene), smooth: Int32 = 4
            pass.setComputePipelineState(drawing)
            pass.setTexture(CVMetalTextureGetTexture(texture!)!, index: 0)
            pass.setBytes(&what, length: MemoryLayout<Arguments>.stride, index: 0)
            pass.setBytes(&smooth, length: 4, index: 1)
            pass.dispatchThreads(MTLSize(width: film.width, height: film.height, depth: 1), threadsPerThreadgroup: MTLSize(width: 16, height: 16, depth: 1))
            pass.endEncoding()
            work.commit()
            work.waitUntilCompleted()
            feed.append(pixels!, withPresentationTime: CMTime(value: Int64(i), timescale: Int32(fps)))
        }
    }
    pictures.markAsFinished()
    await heard
    await writer.finishWriting()
    guard writer.status == .completed else { throw writer.error! }
}

// MARK: MP4

/// What an encoded round holds: how to start a decoder, and every picture or packet.
struct Track { var entry = [UInt8](), samples = [ArraySlice<UInt8>](), keys = Set<Int>() }

func read(_ file: URL) throws -> [String: Track] {
    let d = [UInt8](try Data(contentsOf: file))
    func number(_ at: Int, _ size: Int = 4) -> Int { d[at..<at + size].reduce(0) { $0 << 8 | Int($1) } }
    func text(_ at: Int) -> String { String(decoding: d[at..<at + 4], as: UTF8.self) }
    func boxes(_ range: Range<Int>) -> [(String, Range<Int>)] {
        var at = range.lowerBound, found = [(String, Range<Int>)]()
        while at + 8 <= range.upperBound {
            let wide = number(at) == 1, size = wide ? number(at + 8, 8) : number(at)
            found.append((text(at + 4), at + (wide ? 16 : 8)..<at + size))
            at += size
        }
        return found
    }
    func find(_ range: Range<Int>, _ path: String...) -> Range<Int>? { path.reduce(range) { at, name in at.flatMap { boxes($0).first { $0.0 == name }?.1 } } }
    func list(_ box: Range<Int>, _ head: Int, _ each: Int, _ size: Int = 4) -> [Int] { (0..<number(box.lowerBound + head - 4)).map { number(box.lowerBound + head + $0 * each, size) } }

    var tracks = [String: Track]()
    for (name, trak) in boxes(find(0..<d.count, "moov")!) where name == "trak" {
        let table = find(trak, "mdia", "minf", "stbl")!, sizes = list(find(table, "stsz")!, 12, 4), entries = find(table, "stsd")!, map = find(table, "stsc")!
        var track = Track(entry: Array(d[(entries.lowerBound + 8)...][..<entries.upperBound]))
        let chunks = find(table, "stco").map { list($0, 8, 4) } ?? list(find(table, "co64")!, 8, 8, 8)
        let first = list(map, 8, 12), counts = first.indices.map { number(map.lowerBound + 12 + $0 * 12) }
        for (c, start) in chunks.enumerated() {
            var at = start
            for _ in 0..<counts[first.lastIndex { $0 <= c + 1 }!] where track.samples.count < sizes.count {
                let size = sizes[track.samples.count]
                track.samples.append(d[at..<at + size])
                at += size
            }
        }
        if let keys = find(table, "stss") { track.keys = Set(list(keys, 8, 4).map { $0 - 1 }) }
        tracks[text(find(trak, "mdia", "hdlr")!.lowerBound + 8)] = track
    }
    return tracks
}

func bytes(_ values: Int..., size: Int = 4) -> [UInt8] { values.flatMap { v in (0..<size).reversed().map { UInt8(truncatingIfNeeded: v >> ($0 * 8)) } } }
func box(_ name: String, _ parts: [UInt8]...) -> [UInt8] { bytes(8 + parts.reduce(0) { $0 + $1.count }) + Array(name.utf8) + parts.flatMap { $0 } }
/// A table: how many rows it has, and the numbers in them.
func table(_ name: String, _ rows: Int, _ values: [Int]) -> [UInt8] { box(name, bytes(0, rows), values.flatMap { bytes($0) }) }

/// Writes the film: its pictures and sounds once, and tables that repeat them until it is over.
func write(_ film: Film, _ tracks: [String: Track], _ heard: [ClosedRange<Double>], to file: URL) throws {
    let video = tracks["vide"]!, sound = tracks["soun"]!
    // The encoder starts its sound 2112 samples early. Two packets later is as good as on time: 1.3 ms.
    let packets = Array(sound.samples[2..<2 + 2 * beat * beats])
    precondition(video.samples.count == round * fps && (0..<round).allSatisfy { video.keys.contains($0 * fps) })

    // What is stored: a second of pictures, then the sound for it, with and without what is loud.
    var data = [UInt8](), seconds = [Int](), sounds = [[Int](), [Int]()]
    for s in 0..<beats {
        if s < round {
            seconds.append(data.count)
            video.samples[s * fps..<(s + 1) * fps].forEach { data += $0 }
        }
        for quiet in 0...1 {
            sounds[quiet].append(data.count)
            packets[(quiet * beats + s) * beat..<(quiet * beats + s + 1) * beat].forEach { data += $0 }
        }
    }
    // What is played: every second of the film, and every piece of sound.
    let played = (0..<film.seconds).map { $0 % round }
    let count = film.seconds * hertz / packet
    let pieces = stride(from: 0, to: count, by: beat).map { p -> (quiet: Int, beat: Int) in
        let from = Double(p * packet) / Double(hertz), to = from + Double(beat * packet) / Double(hertz)
        return (heard.contains { $0.lowerBound < to && from < $0.upperBound } ? 0 : 1, p / beat % beats)
    }

    // Where they are stored. The last ones are stored once more behind everything else, because Windows stops playing at
    // the place where a film's last piece is.
    var places = (pictures: played.map { seconds[$0] }, sound: pieces.map { sounds[$0.quiet][$0.beat] })
    places.pictures[played.count - 1] = data.count
    video.samples[played.last! * fps..<(played.last! + 1) * fps].forEach { data += $0 }
    places.sound[pieces.count - 1] = data.count
    packets[(pieces.last!.quiet * beats + pieces.last!.beat) * beat..<(pieces.last!.quiet * beats + pieces.last!.beat + 1) * beat].forEach { data += $0 }

    let date = Int(film.date.timeIntervalSince1970) + 2_082_844_800       // MP4 counts from 1904.
    let turned = bytes(0x10000, 0, 0, 0, 0x10000, 0, 0, 0, 0x4000_0000)

    func track(_ id: Int, _ kind: String, _ scale: Int, _ duration: Int, _ size: (Int, Int), _ header: [UInt8], _ tables: [UInt8]...) -> [UInt8] {
        box("trak",
            box("tkhd", bytes(3, date, date, id, 0, film.seconds * 1000, 0, 0), bytes(0, 0, kind == "soun" ? 0x100 : 0, 0, size: 2), turned, bytes(size.0 << 16, size.1 << 16)),
            box("mdia",
                box("mdhd", bytes(0, date, date, scale, duration), bytes(0x55C4, 0, size: 2)),
                box("hdlr", bytes(0, 0), Array(kind.utf8), bytes(0, 0, 0), Array((kind == "soun" ? "Sound\0" : "Pictures\0").utf8)),
                box("minf", header, box("dinf", box("dref", bytes(0, 1), box("url ", bytes(1)))), box("stbl", tables.flatMap { $0 }))))
    }
    /// Everything but the places in the file depends on nothing else, so the index can be made twice: to see how long it is, and for good.
    func index(_ start: Int) -> [UInt8] {
        let sizes = played.flatMap { s in video.samples[s * fps..<(s + 1) * fps].map(\.count) }
        let heardSizes = Array(pieces.flatMap { p in packets[(p.quiet * beats + p.beat) * beat..<(p.quiet * beats + p.beat + 1) * beat].map(\.count) }[..<count])
        let rest = count % beat
        return box("moov",
            box("mvhd", bytes(0, date, date, 1000, film.seconds * 1000, 0x10000), bytes(0x100, 0, size: 2), bytes(0, 0), turned, bytes(0, 0, 0, 0, 0, 0, 3)),
            track(1, "vide", fps * 1000, film.seconds * fps * 1000, (film.width, film.height), box("vmhd", bytes(1), bytes(0, 0, 0, 0, size: 2)),
                box("stsd", bytes(0, 1), video.entry), table("stts", 1, [sizes.count, 1000]),
                table("stss", film.seconds, (0..<film.seconds).map { $0 * fps + 1 }), table("stsc", 1, [1, fps, 1]),
                box("stsz", bytes(0, 0, sizes.count), sizes.flatMap { bytes($0) }), table("stco", played.count, places.pictures.map { start + $0 })),
            track(2, "soun", hertz, count * packet, (0, 0), box("smhd", bytes(0, 0)),
                box("stsd", bytes(0, 1), sound.entry), table("stts", 1, [count, packet]),
                rest == 0 ? table("stsc", 1, [1, beat, 1]) : table("stsc", 2, [1, beat, 1, pieces.count, rest, 1]),
                box("stsz", bytes(0, 0, count), heardSizes.flatMap { bytes($0) }), table("stco", pieces.count, places.sound.map { start + $0 })))
    }
    let kind = box("ftyp", Array("isom".utf8), bytes(0x200), Array("isomiso2avc1mp41".utf8)), start = kind.count + index(0).count + 8
    try Data(kind + index(start) + box("mdat", data)).write(to: file)
    try FileManager.default.setAttributes([.modificationDate: film.date], ofItemAtPath: file.path)
}

// MARK: All of them

try FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
for film in try String(contentsOfFile: footage + "/videos.txt", encoding: .utf8).split(separator: "\n").map(Film.init) where only.map(film.name.contains) ?? true {
    let part = FileManager.default.temporaryDirectory.appendingPathComponent("round-\(ProcessInfo.processInfo.processIdentifier).mp4"), file = folder.appendingPathComponent(film.name + ".mp4")
    let (samples, loud) = sound(film), heard = heard(film, loud)
    try await draw(film, samples, to: part)
    try write(film, read(part), heard, to: file)
    try FileManager.default.removeItem(at: part)
    let size = try file.resourceValues(forKeys: [.fileSizeKey]).fileSize!
    print("\(film.name): \(film.seconds / 60):\(String(film.seconds % 60 + 100).dropFirst()), \(String(format: "%.1f", Double(size) / 1_000_000)) MB, loud at", heard.map { String(format: "%.0f", $0.lowerBound) }.joined(separator: " "))
}
