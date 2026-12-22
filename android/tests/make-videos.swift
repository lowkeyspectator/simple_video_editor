// Makes the small videos and the music the Android tests use. Run on a Mac:
//   swiftc -O make-videos.swift -o /tmp/make-videos && /tmp/make-videos ../app/src/androidTest/assets
// Every frame carries its own number as 16 black or white blocks along the top, and every whole
// second starts with a short tone, so a test can tell exactly which frame and sound it is looking at.
import AVFoundation
import CoreText
import Foundation
import VideoToolbox

struct Recipe {
    var name: String
    var width = 320, height = 180
    var fps = 30
    var seconds = 10.0
    var hevc = false
    var openGOP = false
    var simple = false          // the plainest settings an encoder has, as cheap phones and messaging apps use
    var deep = false            // ten bits a colour instead of eight
    var keyEvery = 30
    var bitrate = 200_000
    var rotated = false
    var channels = 2            // 0 for no sound
    var sampleRate = 48_000.0
    var audioBitrate = 64_000
    var cheers: [Double] = []   // loud noise instead of tones
    var scene: Int?             // a drawn scene for looking at, instead of the numbered pattern
}

func draw(_ c: CGContext, _ r: Recipe, frame: Int) {
    let w = CGFloat(r.width), h = CGFloat(r.height), t = Double(frame) / Double(r.fps)
    if let scene = r.scene { return drawScene(c, w, h, t, scene, r) }
    c.setFillColor(CGColor(red: 0.15 + 0.1 * sin(t), green: 0.35, blue: 0.3 + 0.1 * cos(t * 0.7), alpha: 1))
    c.fill(CGRect(x: 0, y: 0, width: w, height: h))
    c.setFillColor(CGColor(red: 0.9, green: 0.7, blue: 0.2, alpha: 1))
    c.fillEllipse(in: CGRect(x: (w - 40) * (0.5 + 0.5 * sin(t * 1.3)), y: h * 0.2, width: 40, height: 40))
    let block = w / 16
    for bit in 0..<16 {
        let on = (frame >> (15 - bit)) & 1 == 1
        c.setFillColor(CGColor(gray: on ? 1 : 0, alpha: 1))
        c.fill(CGRect(x: CGFloat(bit) * block, y: h * 0.75, width: block, height: h * 0.25))
    }
}

func text(_ c: CGContext, _ s: String, _ size: CGFloat, _ at: CGPoint, _ color: CGColor) {
    let font = CTFontCreateWithName("HelveticaNeue-Bold" as CFString, size, nil)
    let line = CTLineCreateWithAttributedString(NSAttributedString(string: s, attributes: [
        .init(kCTFontAttributeName as String): font, .init(kCTForegroundColorAttributeName as String): color]))
    c.textPosition = at
    CTLineDraw(line, c)
}

/// A pitch under a changing sky, with players and a ball.
func drawScene(_ c: CGContext, _ w: CGFloat, _ h: CGFloat, _ t: Double, _ scene: Int, _ r: Recipe) {
    let skies: [(CGColor, CGColor)] = [
        (CGColor(red: 0.27, green: 0.55, blue: 0.86, alpha: 1), CGColor(red: 0.93, green: 0.84, blue: 0.70, alpha: 1)),
        (CGColor(red: 0.13, green: 0.12, blue: 0.33, alpha: 1), CGColor(red: 0.96, green: 0.47, blue: 0.32, alpha: 1)),
        (CGColor(red: 0.05, green: 0.09, blue: 0.20, alpha: 1), CGColor(red: 0.20, green: 0.36, blue: 0.55, alpha: 1)),
        (CGColor(red: 0.45, green: 0.72, blue: 0.80, alpha: 1), CGColor(red: 0.95, green: 0.95, blue: 0.90, alpha: 1)),
    ]
    let sky = skies[scene % skies.count]
    let space = CGColorSpaceCreateDeviceRGB()
    let g = CGGradient(colorsSpace: space, colors: [sky.1, sky.0] as CFArray, locations: [0, 1])!
    c.drawLinearGradient(g, start: CGPoint(x: 0, y: h * 0.42), end: CGPoint(x: 0, y: h), options: [.drawsBeforeStartLocation])
    // Floodlights and stands
    c.setFillColor(CGColor(gray: 0.12, alpha: 1))
    c.fill(CGRect(x: 0, y: h * 0.42, width: w, height: h * 0.07))
    for i in 0..<60 {
        c.setFillColor(CGColor(red: 0.4 + 0.5 * abs(sin(Double(i) * 3.1)), green: 0.3 + 0.4 * abs(cos(Double(i) * 1.7)), blue: 0.5, alpha: 1))
        let bob = 2 * sin(t * 5 + Double(i))
        c.fillEllipse(in: CGRect(x: w * CGFloat(i) / 60, y: h * 0.465 + bob, width: w / 90, height: w / 90))
    }
    // Grass in mown stripes
    for i in 0..<12 {
        c.setFillColor(CGColor(red: 0.20, green: i % 2 == 0 ? 0.52 : 0.46, blue: 0.22, alpha: 1))
        c.fill(CGRect(x: w * CGFloat(i) / 12, y: 0, width: w / 12 + 1, height: h * 0.42))
    }
    // The pitch
    c.setFillColor(CGColor(red: 0.80, green: 0.70, blue: 0.48, alpha: 1))
    c.move(to: CGPoint(x: w * 0.40, y: 0)); c.addLine(to: CGPoint(x: w * 0.60, y: 0))
    c.addLine(to: CGPoint(x: w * 0.54, y: h * 0.40)); c.addLine(to: CGPoint(x: w * 0.46, y: h * 0.40)); c.fillPath()
    // Players
    func player(_ x: CGFloat, _ y: CGFloat, _ s: CGFloat, _ shirt: CGColor, _ swing: Double) {
        c.setFillColor(CGColor(gray: 0, alpha: 0.22))
        c.fillEllipse(in: CGRect(x: x - s * 0.5, y: y - s * 0.1, width: s, height: s * 0.2))
        c.setFillColor(CGColor(gray: 0.96, alpha: 1))
        c.fill(CGRect(x: x - s * 0.18, y: y, width: s * 0.14, height: s * 0.7))
        c.fill(CGRect(x: x + s * 0.04, y: y, width: s * 0.14, height: s * 0.7))
        c.setFillColor(shirt)
        c.fill(CGRect(x: x - s * 0.24, y: y + s * 0.65, width: s * 0.48, height: s * 0.75))
        c.setFillColor(CGColor(red: 0.62, green: 0.43, blue: 0.30, alpha: 1))
        c.fillEllipse(in: CGRect(x: x - s * 0.17, y: y + s * 1.42, width: s * 0.34, height: s * 0.36))
        c.saveGState()
        c.translateBy(x: x + s * 0.2, y: y + s * 1.05); c.rotate(by: swing)
        c.setFillColor(CGColor(red: 0.85, green: 0.66, blue: 0.36, alpha: 1))
        c.fill(CGRect(x: 0, y: -s * 0.06, width: s * 0.9, height: s * 0.13))
        c.restoreGState()
    }
    let blue = CGColor(red: 0.10, green: 0.28, blue: 0.72, alpha: 1), red = CGColor(red: 0.80, green: 0.15, blue: 0.18, alpha: 1)
    let run = CGFloat(t.truncatingRemainder(dividingBy: 6) / 6)
    player(w * 0.5, h * (0.36 - 0.05 * run), h * 0.09, red, t * 6)
    player(w * 0.5 + w * 0.01 * sin(t), h * 0.07, h * 0.24, blue, -1.2 + 1.6 * max(0, sin(t * 1.05)))
    player(w * 0.18, h * 0.24, h * 0.12, red, 0.3 * sin(t)); player(w * 0.84, h * 0.28, h * 0.11, red, 0.3 * cos(t))
    // The ball
    let p = CGFloat((t * 0.5).truncatingRemainder(dividingBy: 1))
    let bx = w * (0.5 + (p < 0.5 ? 0 : (p - 0.5) * 0.9)), by = h * (0.40 - 0.24 * min(1, p * 2)) + (p > 0.5 ? h * 1.1 * (p - 0.5) * (1.05 - p) : 0)
    c.setFillColor(CGColor(red: 0.75, green: 0.07, blue: 0.09, alpha: 1))
    c.fillEllipse(in: CGRect(x: bx, y: by, width: h * 0.028, height: h * 0.028))
    // Score
    c.setFillColor(CGColor(gray: 0, alpha: 0.55))
    c.fill(CGRect(x: w * 0.03, y: h * 0.90, width: min(w, h * 1.78) * 0.30, height: h * 0.065))
    let s = Int(t)
    text(c, "IND 1\(40 + s / 7)/\(3 + s / 60)   \(16 + s / 90).\(s / 15 % 6)", h * 0.036, CGPoint(x: w * 0.04, y: h * 0.92), CGColor(gray: 1, alpha: 1))
}

func samples(_ r: Recipe, from: Int, count: Int) -> [Int16] {
    var out = [Int16](); out.reserveCapacity(count * r.channels)
    for i in from..<(from + count) {
        let t = Double(i) / r.sampleRate
        var v: Double
        if r.cheers.isEmpty {
            let into = t - t.rounded(.down)
            v = into < 0.06 ? 0.6 * sin(2 * .pi * 1000 * t) : 0.002 * sin(2 * .pi * 220 * t)
        } else {
            var level = 0.012
            for c in r.cheers {
                let d = t - c
                if d > 0 && d < 3 { level = max(level, 0.45 * min(1, d * 4) * (1 - d / 3.2)) }
            }
            v = level * Double.random(in: -1...1)
        }
        v = max(-1, min(1, v))
        for _ in 0..<r.channels { out.append(Int16(v * 32000)) }
    }
    return out
}

func make(_ r: Recipe, in folder: URL) async throws {
    let url = folder.appendingPathComponent(r.name)
    try? FileManager.default.removeItem(at: url)
    let writer = try AVAssetWriter(outputURL: url, fileType: .mp4)
    var props: [String: Any] = [
        AVVideoAverageBitRateKey: r.bitrate, AVVideoMaxKeyFrameIntervalKey: r.keyEvery,
        AVVideoAllowFrameReorderingKey: !r.simple,
        kVTCompressionPropertyKey_AllowOpenGOP as String: r.openGOP]
    if !r.hevc { props[AVVideoProfileLevelKey] = r.simple ? AVVideoProfileLevelH264BaselineAutoLevel : AVVideoProfileLevelH264HighAutoLevel }
    if r.deep { props[AVVideoProfileLevelKey] = kVTProfileLevel_HEVC_Main10_AutoLevel }
    let video = AVAssetWriterInput(mediaType: .video, outputSettings: [
        AVVideoCodecKey: r.hevc ? AVVideoCodecType.hevc : .h264, AVVideoWidthKey: r.width, AVVideoHeightKey: r.height,
        AVVideoCompressionPropertiesKey: props,
        AVVideoColorPropertiesKey: [AVVideoColorPrimariesKey: AVVideoColorPrimaries_ITU_R_709_2,
                                    AVVideoTransferFunctionKey: AVVideoTransferFunction_ITU_R_709_2,
                                    AVVideoYCbCrMatrixKey: AVVideoYCbCrMatrix_ITU_R_709_2]])
    if r.rotated { video.transform = CGAffineTransform(rotationAngle: .pi / 2) }
    let adaptor = AVAssetWriterInputPixelBufferAdaptor(assetWriterInput: video, sourcePixelBufferAttributes: [
        kCVPixelBufferPixelFormatTypeKey as String: kCVPixelFormatType_32BGRA,
        kCVPixelBufferWidthKey as String: r.width, kCVPixelBufferHeightKey as String: r.height])
    writer.add(video)
    var audio: AVAssetWriterInput?
    var format: CMAudioFormatDescription?
    if r.channels > 0 {
        let a = AVAssetWriterInput(mediaType: .audio, outputSettings: [
            AVFormatIDKey: kAudioFormatMPEG4AAC, AVSampleRateKey: r.sampleRate,
            AVNumberOfChannelsKey: r.channels, AVEncoderBitRateKey: r.audioBitrate])
        writer.add(a); audio = a
        var d = AudioStreamBasicDescription(mSampleRate: r.sampleRate, mFormatID: kAudioFormatLinearPCM,
            mFormatFlags: kAudioFormatFlagIsSignedInteger | kAudioFormatFlagIsPacked, mBytesPerPacket: UInt32(2 * r.channels),
            mFramesPerPacket: 1, mBytesPerFrame: UInt32(2 * r.channels), mChannelsPerFrame: UInt32(r.channels), mBitsPerChannel: 16, mReserved: 0)
        CMAudioFormatDescriptionCreate(allocator: nil, asbd: &d, layoutSize: 0, layout: nil, magicCookieSize: 0, magicCookie: nil, extensions: nil, formatDescriptionOut: &format)
    }
    guard writer.startWriting() else { throw writer.error! }
    writer.startSession(atSourceTime: .zero)
    let frames = Int(r.seconds * Double(r.fps)), total = Int(r.seconds * r.sampleRate)
    var f = 0, s = 0
    while f < frames || (audio != nil && s < total) {
        var moved = false
        let ahead = audio == nil || s >= total || Double(f) / Double(r.fps) <= Double(s) / r.sampleRate + 0.5
        if f < frames, ahead, video.isReadyForMoreMediaData {
            var buffer: CVPixelBuffer?
            guard let pool = adaptor.pixelBufferPool else { throw writer.error! }
            CVPixelBufferPoolCreatePixelBuffer(nil, pool, &buffer)
            CVPixelBufferLockBaseAddress(buffer!, [])
            let c = CGContext(data: CVPixelBufferGetBaseAddress(buffer!), width: r.width, height: r.height, bitsPerComponent: 8,
                              bytesPerRow: CVPixelBufferGetBytesPerRow(buffer!), space: CGColorSpaceCreateDeviceRGB(),
                              bitmapInfo: CGImageAlphaInfo.premultipliedFirst.rawValue | CGBitmapInfo.byteOrder32Little.rawValue)!
            if r.rotated {     // drawn upright, stored on its side
                c.translateBy(x: 0, y: CGFloat(r.height)); c.rotate(by: -.pi / 2)
                var up = r; up.width = r.height; up.height = r.width
                c.translateBy(x: CGFloat(r.height), y: CGFloat(r.width)); c.rotate(by: .pi)
                draw(c, up, frame: f)
            } else { draw(c, r, frame: f) }
            CVPixelBufferUnlockBaseAddress(buffer!, [])
            adaptor.append(buffer!, withPresentationTime: CMTime(value: Int64(f), timescale: Int32(r.fps)))
            f += 1; moved = true
            if f == frames { video.markAsFinished() }
        }
        if let audio, s < total, audio.isReadyForMoreMediaData {
            let n = min(4096, total - s)
            var data = samples(r, from: s, count: n)
            var block: CMBlockBuffer?
            let bytes = data.count * 2
            CMBlockBufferCreateWithMemoryBlock(allocator: nil, memoryBlock: nil, blockLength: bytes, blockAllocator: nil, customBlockSource: nil, offsetToData: 0, dataLength: bytes, flags: 0, blockBufferOut: &block)
            CMBlockBufferReplaceDataBytes(with: &data, blockBuffer: block!, offsetIntoDestination: 0, dataLength: bytes)
            var sample: CMSampleBuffer?
            CMAudioSampleBufferCreateReadyWithPacketDescriptions(allocator: nil, dataBuffer: block!, formatDescription: format!, sampleCount: n,
                presentationTimeStamp: CMTime(value: Int64(s), timescale: Int32(r.sampleRate)), packetDescriptions: nil, sampleBufferOut: &sample)
            audio.append(sample!)
            s += n; moved = true
            if s == total { audio.markAsFinished() }
        }
        if !moved { try await Task.sleep(for: .milliseconds(1)) }
    }
    await writer.finishWriting()
    if let e = writer.error { throw e }
    let size = (try FileManager.default.attributesOfItem(atPath: url.path)[.size] as! NSNumber).intValue
    print("\(r.name)  \(size / 1024) KB")
}

/// Joins the first seconds of videos the way Apple's own apps do, which gives every part its own settings in the file's header.
func join(_ names: [String], seconds: Double, into name: String, in folder: URL) async throws {
    let reel = AVMutableComposition()
    let video = reel.addMutableTrack(withMediaType: .video, preferredTrackID: kCMPersistentTrackID_Invalid)!
    for n in names {
        let asset = AVURLAsset(url: folder.appendingPathComponent(n))
        let range = CMTimeRange(start: .zero, duration: CMTime(seconds: seconds, preferredTimescale: 600))
        try video.insertTimeRange(range, of: try await asset.loadTracks(withMediaType: .video)[0], at: reel.duration)
    }
    let url = folder.appendingPathComponent(name)
    try? FileManager.default.removeItem(at: url)
    try await AVAssetExportSession(asset: reel, presetName: AVAssetExportPresetPassthrough)!.export(to: url, as: .mp4)
    print(name)
}

/// Three seconds of music: a steady tone, but silent for the last second, so a test can tell where it begins again.
func music(_ name: String, in folder: URL) throws {
    let url = folder.appendingPathComponent(name)
    try? FileManager.default.removeItem(at: url)
    let file = try AVAudioFile(forWriting: url, settings: [
        AVFormatIDKey: kAudioFormatMPEG4AAC, AVSampleRateKey: 44_100, AVNumberOfChannelsKey: 1, AVEncoderBitRateKey: 48_000])
    let sound = AVAudioPCMBuffer(pcmFormat: file.processingFormat, frameCapacity: 3 * 44_100)!
    sound.frameLength = sound.frameCapacity
    for i in 0..<Int(sound.frameLength) { sound.floatChannelData![0][i] = i < 2 * 44_100 ? 0.5 * sin(2 * .pi * Float(i) / 100) : 0 }
    try file.write(from: sound)
    print(name)
}

let folder = URL(fileURLWithPath: CommandLine.arguments[1], isDirectory: true)
try FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
var recipes = [
    Recipe(name: "camera.mp4", seconds: 20),
    Recipe(name: "open.mp4", fps: 25, seconds: 16, hevc: true, openGOP: true, keyEvery: 50),
    Recipe(name: "upright.mp4", fps: 30, seconds: 8, rotated: true, channels: 1, sampleRate: 44_100),
    Recipe(name: "silent.mp4", seconds: 6, channels: 0),
    // The same size as the first two, from encoders set up differently.
    Recipe(name: "simple.mp4", fps: 25, seconds: 8, simple: true, keyEvery: 40, bitrate: 120_000),
    Recipe(name: "simple-hevc.mp4", fps: 30, seconds: 8, hevc: true, simple: true, keyEvery: 45, bitrate: 90_000),
    Recipe(name: "deep.mp4", fps: 25, seconds: 2, hevc: true, deep: true, bitrate: 60_000),
    // Two recordings from one maker's encoder are too much alike for some mistakes to show. The twin of this one, android-encoder.mp4,
    // has 25 frames a second and was made from such a video in H.264 by the Android 17 emulator's own HEVC encoder.
    Recipe(name: "apple-encoder.mp4", width: 160, height: 96, seconds: 4, hevc: true, openGOP: true, keyEvery: 40, bitrate: 60_000),
    Recipe(name: "cheers.mp4", width: 160, height: 90, fps: 10, seconds: 90, keyEvery: 50, bitrate: 20_000, channels: 1, sampleRate: 16_000, audioBitrate: 24_000, cheers: [20, 45, 70]),
]
if CommandLine.arguments.contains("scenes") {   // bigger ones, for looking at the app
    recipes = [
        Recipe(name: "Final over [dQw4w9WgXcQ] 1080p [clip 39m37s-41m37s].mp4", width: 1920, height: 1080, seconds: 120, keyEvery: 60, bitrate: 6_000_000, cheers: [22, 58, 96], scene: 0),
        Recipe(name: "Sunset nets session.mp4", width: 1280, height: 720, fps: 60, seconds: 75, hevc: true, openGOP: true, keyEvery: 120, bitrate: 3_000_000, cheers: [30], scene: 1),
        Recipe(name: "Night match highlights.mp4", width: 1280, height: 720, seconds: 64, bitrate: 2_500_000, cheers: [12, 40], scene: 2),
        Recipe(name: "20261219_164210.mp4", width: 1920, height: 1080, seconds: 24, bitrate: 6_000_000, rotated: true, channels: 1, sampleRate: 44_100, cheers: [9], scene: 3),
        Recipe(name: "Practice.mp4", width: 1280, height: 720, seconds: 12, bitrate: 2_000_000, cheers: [6], scene: 0),
    ]
}
for r in recipes { try await make(r, in: folder) }
if !CommandLine.arguments.contains("scenes") {
    try await join(["camera.mp4", "simple.mp4"], seconds: 1, into: "two-settings.mp4", in: folder)
    try music("music.m4a", in: folder)
}
