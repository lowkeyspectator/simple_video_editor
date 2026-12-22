// Draws the sample videos that the tour of the app shows: swift make.swift <folder> [only these scenes] (on a Mac).
// Simple landscapes, so the files stay tiny while the screenshots still look like someone's own videos.
import AVFoundation
import CoreGraphics

let out = URL(fileURLWithPath: CommandLine.arguments[1])
let space = CGColorSpace(name: CGColorSpace.sRGB)!
func rgb(_ hex: Int, _ a: CGFloat = 1) -> CGColor {
    CGColor(colorSpace: space, components: [CGFloat(hex >> 16 & 255) / 255, CGFloat(hex >> 8 & 255) / 255, CGFloat(hex & 255) / 255, a])!
}

/// Draws one picture at a time. The origin is at the bottom left.
struct Pen {
    let c: CGContext, w: CGFloat, h: CGFloat, t: CGFloat
    func sky(_ colors: [Int], from: CGFloat = 1, to: CGFloat = 0) {
        let g = CGGradient(colorsSpace: space, colors: colors.map { rgb($0) } as CFArray, locations: nil)!
        c.saveGState(); c.clip(to: CGRect(x: 0, y: h * to, width: w, height: h * (from - to)))
        c.drawLinearGradient(g, start: CGPoint(x: 0, y: h * from), end: CGPoint(x: 0, y: h * to), options: [])
        c.restoreGState()
    }
    func glow(_ x: CGFloat, _ y: CGFloat, _ r: CGFloat, _ color: Int, _ core: Int) {
        let g = CGGradient(colorsSpace: space, colors: [rgb(color, 0.75), rgb(color, 0)] as CFArray, locations: nil)!
        let p = CGPoint(x: w * x, y: h * y)
        c.drawRadialGradient(g, startCenter: p, startRadius: 0, endCenter: p, endRadius: h * r * 4, options: [])
        dot(x, y, r, core)
    }
    func dot(_ x: CGFloat, _ y: CGFloat, _ r: CGFloat, _ color: Int, _ a: CGFloat = 1) {
        c.setFillColor(rgb(color, a)); c.fillEllipse(in: CGRect(x: w * x - h * r, y: h * (y - r), width: h * r * 2, height: h * r * 2))
    }
    func box(_ x: CGFloat, _ y: CGFloat, _ bw: CGFloat, _ bh: CGFloat, _ color: Int, _ a: CGFloat = 1) {
        c.setFillColor(rgb(color, a)); c.fill(CGRect(x: w * x, y: h * y, width: w * bw, height: h * bh))
    }
    func hills(_ y: CGFloat, _ size: CGFloat, _ color: Int, seed: CGFloat, sharp: CGFloat = 0, shift: CGFloat = 0) {
        let p = CGMutablePath(); p.move(to: .zero)
        for i in 0...160 {
            let u = CGFloat(i) / 160, v = u + shift
            let smooth = sin(v * 5.1 + seed) * 0.5 + sin(v * 11.7 + seed * 2.3) * 0.27 + sin(v * 23.3 + seed * 4.1) * 0.12
            let peak = abs((v * 3.3 + seed).truncatingRemainder(dividingBy: 1) - 0.5) * 2 + sin(v * 41 + seed) * 0.1 - 0.5
            p.addLine(to: CGPoint(x: w * u, y: h * (y + size * (smooth * (1 - sharp) + peak * sharp))))
        }
        p.addLine(to: CGPoint(x: w, y: 0)); p.closeSubpath()
        c.addPath(p); c.setFillColor(rgb(color)); c.fillPath()
    }
    func cloud(_ x: CGFloat, _ y: CGFloat, _ s: CGFloat, _ a: CGFloat) {
        for (dx, dy, r) in [(-0.09, 0, 0.05), (-0.03, 0.03, 0.07), (0.04, 0.02, 0.06), (0.1, 0, 0.045)] as [(CGFloat, CGFloat, CGFloat)] {
            dot(x + dx * s, y + dy * s, r * s, 0xffffff, a)
        }
    }
}

func scene(_ name: String, _ p: Pen) {
    let t = p.t
    switch name {
    case "lake":
        p.sky([0x2b1e4f, 0x8a3f6d, 0xf0744f, 0xffc56e], to: 0.42)
        p.glow(0.62, 0.5 - t * 0.0004, 0.055, 0xffd98a, 0xfff2c9)
        p.hills(0.5, 0.1, 0x5b2f5e, seed: 1.2); p.hills(0.45, 0.06, 0x3a1f47, seed: 4.4)
        p.sky([0xd9684f, 0x7a3a66, 0x231a40], from: 0.42)
        for i in 0..<26 {
            let y = 0.405 - CGFloat(i) * 0.0155, wide = 0.05 + CGFloat(i) * 0.006 + sin(t * 1.7 + CGFloat(i) * 1.9) * 0.018
            p.box(0.62 - wide / 2, y, wide, 0.005, 0xffe2a0, 0.62 - CGFloat(i) * 0.02)
        }
        let x = 0.12 + t * 0.006, bob = sin(t * 1.3) * 0.004
        p.c.setFillColor(rgb(0x160f26))
        p.c.move(to: CGPoint(x: p.w * x, y: p.h * (0.3 + bob))); p.c.addLine(to: CGPoint(x: p.w * (x + 0.1), y: p.h * (0.3 + bob)))
        p.c.addLine(to: CGPoint(x: p.w * (x + 0.082), y: p.h * (0.268 + bob))); p.c.addLine(to: CGPoint(x: p.w * (x + 0.018), y: p.h * (0.268 + bob))); p.c.fillPath()
        p.c.setFillColor(rgb(0xf7e9d0, 0.92))
        p.c.move(to: CGPoint(x: p.w * (x + 0.05), y: p.h * (0.48 + bob))); p.c.addLine(to: CGPoint(x: p.w * (x + 0.05), y: p.h * (0.312 + bob)))
        p.c.addLine(to: CGPoint(x: p.w * (x + 0.095), y: p.h * (0.312 + bob))); p.c.fillPath()
    case "ride":
        p.sky([0x2f7fd1, 0x9fd3f2, 0xe9f5fb], to: 0.3)
        p.cloud(0.25 + t * 0.004, 0.82, 1.3, 0.85); p.cloud(0.78 + t * 0.006, 0.74, 0.9, 0.7)
        p.hills(0.6, 0.3, 0x8fb4cf, seed: 0.3, sharp: 0.8, shift: t * 0.002); p.hills(0.44, 0.24, 0x5b8aa8, seed: 0.7, sharp: 0.7, shift: t * 0.006)
        p.hills(0.3, 0.1, 0x3e7a4e, seed: 2.2, shift: t * 0.02); p.hills(0.16, 0.06, 0x2a5a37, seed: 5, shift: t * 0.05)
        p.box(0, 0, 1, 0.09, 0x4a4a50); for i in 0..<9 { p.box((CGFloat(i) * 0.14 - t * 0.35).truncatingRemainder(dividingBy: 1.26) + 0.13, 0.04, 0.06, 0.008, 0xf3e7b0) }
    case "city":
        p.sky([0x070a1c, 0x141a3a, 0x3a2b5c], to: 0.1)
        for i in 0..<60 { let k = CGFloat(i); p.dot((k * 0.377).truncatingRemainder(dividingBy: 1), 0.6 + (k * 0.213).truncatingRemainder(dividingBy: 0.4), 0.0016, 0xffffff, 0.7) }
        p.glow(0.8, 0.84, 0.04, 0xcfd8ff, 0xf4f6ff)
        for i in 0..<15 {
            let k = CGFloat(i), tall = 0.3 + (k * 0.283).truncatingRemainder(dividingBy: 0.38), x = k * 0.07 - 0.02
            p.box(x, 0.1, 0.062, tall, i % 2 == 0 ? 0x10142b : 0x181d3a)
            for r in 0..<Int(tall / 0.045) { for s in 0..<4 where (i * 7 + r * 5 + s * 11) % 3 != 0 { p.box(x + 0.007 + CGFloat(s) * 0.0135, 0.12 + CGFloat(r) * 0.045, 0.008, 0.022, 0xffd27a, 0.85) } }
        }
        p.box(0, 0, 1, 0.1, 0x0b0d18)
        for i in 0..<6 { let x = (CGFloat(i) * 0.19 + t * 0.12).truncatingRemainder(dividingBy: 1.1) - 0.05; p.dot(x, 0.045, 0.009, 0xfff3c4); p.dot(1 - x, 0.07, 0.007, 0xff5a4a) }
    case "beach":
        p.sky([0x37a6e0, 0xbfe9f7], to: 0.55); p.glow(0.2, 0.84, 0.05, 0xfff1b8, 0xfffbe6)
        p.cloud(0.6 + t * 0.005, 0.8, 1.2, 0.9); p.cloud(0.9 + t * 0.004, 0.88, 0.8, 0.8)
        p.sky([0x0f86ad, 0x5cd0d2], from: 0.55, to: 0.25); p.hills(0.27 + sin(t * 0.7) * 0.008, 0.02, 0xffffff, seed: 1 + t * 0.1); p.hills(0.25 + sin(t * 0.7) * 0.008, 0.02, 0xf1d9a6, seed: 1 + t * 0.1)
        p.box(0.7, 0.1, 0.006, 0.34, 0xffffff)
        for i in 0..<6 {
            p.c.setFillColor(rgb(i % 2 == 0 ? 0xe8463c : 0xffffff)); let a = CGFloat.pi * CGFloat(i) / 6
            p.c.move(to: CGPoint(x: p.w * 0.703, y: p.h * 0.42)); p.c.addArc(center: CGPoint(x: p.w * 0.703, y: p.h * 0.42), radius: p.h * 0.2, startAngle: a, endAngle: a + .pi / 6, clockwise: false); p.c.fillPath()
        }
    case "pitch":
        for i in 0..<10 { p.box(CGFloat(i) * 0.1, 0, 0.1, 1, i % 2 == 0 ? 0x2f8f45 : 0x37a04f) }
        p.c.setStrokeColor(rgb(0xffffff, 0.85)); p.c.setLineWidth(p.h * 0.006)
        p.c.stroke(CGRect(x: p.w * 0.04, y: p.h * 0.07, width: p.w * 0.92, height: p.h * 0.86)); p.c.strokeEllipse(in: CGRect(x: p.w * 0.5 - p.h * 0.15, y: p.h * 0.35, width: p.h * 0.3, height: p.h * 0.3))
        p.c.move(to: CGPoint(x: p.w * 0.5, y: p.h * 0.07)); p.c.addLine(to: CGPoint(x: p.w * 0.5, y: p.h * 0.93)); p.c.strokePath()
        for i in 0..<20 { let k = CGFloat(i); p.dot(0.12 + (k * 0.157).truncatingRemainder(dividingBy: 0.76) + sin(t * 0.8 + k) * 0.03, 0.15 + (k * 0.271).truncatingRemainder(dividingBy: 0.7) + cos(t * 0.6 + k * 2) * 0.04, 0.02, i % 2 == 0 ? 0xf5f5f5 : 0xd43a2f) }
        p.dot(0.5 + sin(t * 0.9) * 0.36, 0.5 + sin(t * 1.7) * 0.3, 0.011, 0xffffff)
    case "snow":
        p.sky([0xc9dcea, 0xf4f8fb], to: 0.3); p.hills(0.55, 0.22, 0xdfe9f1, seed: 0.9, sharp: 0.7); p.hills(0.36, 0.08, 0xeff4f8, seed: 3); p.hills(0.2, 0.05, 0xffffff, seed: 1)
        for i in 0..<9 { let x = 0.05 + CGFloat(i) * 0.115; for k in 0..<3 { p.c.setFillColor(rgb(0x4d6f63)); let y = 0.24 + CGFloat(k) * 0.05, r = 0.028 - CGFloat(k) * 0.006
            p.c.move(to: CGPoint(x: p.w * (x - r), y: p.h * y)); p.c.addLine(to: CGPoint(x: p.w * (x + r), y: p.h * y)); p.c.addLine(to: CGPoint(x: p.w * x, y: p.h * (y + 0.09))); p.c.fillPath() } }
        for i in 0..<70 { let k = CGFloat(i), y = 1 - ((k * 0.137 + t * 0.06).truncatingRemainder(dividingBy: 1)); p.dot((k * 0.291 + sin(t + k) * 0.01).truncatingRemainder(dividingBy: 1), y, 0.004, 0xffffff, 0.95) }
    case "kitchen":
        p.sky([0xf2c792, 0xe59a63, 0xb8623c]); p.box(0, 0, 1, 0.28, 0x7a3f28); p.box(0, 0.27, 1, 0.02, 0x9b5637)
        p.dot(0.5, 0.42, 0.17, 0x2f3338); p.box(0.4, 0.42, 0.2, 0.17, 0x2f3338); p.box(0.385, 0.58, 0.23, 0.025, 0x4a5057)
        for i in 0..<7 { let k = CGFloat(i), up = (t * 0.12 + k * 0.14).truncatingRemainder(dividingBy: 1); p.dot(0.44 + k * 0.02 + sin(t + k) * 0.012, 0.62 + up * 0.35, 0.025 + up * 0.04, 0xffffff, 0.35 * (1 - up)) }
        for i in 0..<5 { p.dot(0.1 + CGFloat(i) * 0.05, 0.33, 0.035, i % 2 == 0 ? 0xd8432e : 0x6f9d3c); p.dot(0.72 + CGFloat(i) * 0.05, 0.33, 0.03, 0xf2b93b) }
    default:
        p.sky([0x2a0f45, 0x7a1f6d, 0xe0457a]); p.glow(0.5, 0.86, 0.06, 0xffffff, 0xfdf3ff)
        for i in 0..<5 { let k = CGFloat(i); p.c.setFillColor(rgb([0x4ad7ff, 0xffd130, 0xff6ad5, 0x7dff9a, 0xff9d4a][i], 0.22)); let a = sin(t * 0.8 + k * 1.3) * 0.5
            p.c.move(to: CGPoint(x: p.w * (0.1 + k * 0.2), y: p.h)); p.c.addLine(to: CGPoint(x: p.w * (0.1 + k * 0.2 + a - 0.14), y: 0)); p.c.addLine(to: CGPoint(x: p.w * (0.1 + k * 0.2 + a + 0.14), y: 0)); p.c.fillPath() }
        let jump = abs(sin(t * 3)) * 0.04
        p.dot(0.5, 0.5 + jump, 0.045, 0x1c0a2e); p.box(0.42, 0.24 + jump, 0.16, 0.2, 0x1c0a2e); p.box(0.43, 0.08 + jump, 0.045, 0.18, 0x1c0a2e); p.box(0.525, 0.08 + jump, 0.045, 0.18, 0x1c0a2e); p.box(0, 0, 1, 0.08, 0x1c0a2e)
    }
}

/// Quiet wind, with a cheer now and then so there are loud moments to find.
func sound(_ seconds: Int, _ cheers: [Int]) -> [Int16] {
    var low = 0.0, state: UInt64 = 7
    return (0..<seconds * 24000).map { i in
        state = state &* 6364136223846793005 &+ 1442695040888963407
        let noise = Double(Int64(bitPattern: state) >> 40) / 8388608, t = Double(i) / 24000
        low += (noise - low) * 0.06
        let loud = cheers.reduce(0.0) { max($0, max(0, 1 - abs(t - Double($1) - 1) / 1.4)) }
        return Int16(max(-1, min(1, low * 0.25 + noise * 0.3 * loud)) * 26000)
    }
}

func make(_ file: String, _ name: String, seconds: Int, size: (Int, Int) = (1280, 720), bits: Int = 100_000, cheers: [Int] = []) async throws {
    let only = CommandLine.arguments.dropFirst(2)
    guard only.isEmpty || only.contains(name) else { return }
    let url = out.appendingPathComponent(file + ".mp4"), fps: Int32 = 24
    try? FileManager.default.removeItem(at: url)
    let writer = try AVAssetWriter(outputURL: url, fileType: .mp4)
    writer.shouldOptimizeForNetworkUse = true
    let v = AVAssetWriterInput(mediaType: .video, outputSettings: [AVVideoCodecKey: AVVideoCodecType.h264, AVVideoWidthKey: size.0, AVVideoHeightKey: size.1,
        AVVideoCompressionPropertiesKey: [AVVideoAverageBitRateKey: bits, AVVideoMaxKeyFrameIntervalKey: 96, AVVideoProfileLevelKey: AVVideoProfileLevelH264HighAutoLevel] as [String: Any]])
    let a = AVAssetWriterInput(mediaType: .audio, outputSettings: [AVFormatIDKey: kAudioFormatMPEG4AAC, AVSampleRateKey: 24000, AVNumberOfChannelsKey: 1, AVEncoderBitRateKey: 24000])
    v.expectsMediaDataInRealTime = false; a.expectsMediaDataInRealTime = false
    let pixels = AVAssetWriterInputPixelBufferAdaptor(assetWriterInput: v, sourcePixelBufferAttributes: [kCVPixelBufferPixelFormatTypeKey as String: kCVPixelFormatType_32BGRA,
        kCVPixelBufferWidthKey as String: size.0, kCVPixelBufferHeightKey as String: size.1])
    writer.add(v); writer.add(a); writer.startWriting(); writer.startSession(atSourceTime: .zero)
    let pictures = Task {
        for n in 0..<seconds * Int(fps) {
            while !v.isReadyForMoreMediaData { try await Task.sleep(for: .milliseconds(1)) }
            var buffer: CVPixelBuffer?; CVPixelBufferPoolCreatePixelBuffer(nil, pixels.pixelBufferPool!, &buffer)
            CVPixelBufferLockBaseAddress(buffer!, [])
            let c = CGContext(data: CVPixelBufferGetBaseAddress(buffer!), width: size.0, height: size.1, bitsPerComponent: 8, bytesPerRow: CVPixelBufferGetBytesPerRow(buffer!),
                              space: space, bitmapInfo: CGImageAlphaInfo.noneSkipFirst.rawValue | CGBitmapInfo.byteOrder32Little.rawValue)!
            scene(name, Pen(c: c, w: CGFloat(size.0), h: CGFloat(size.1), t: CGFloat(n) / CGFloat(fps)))
            CVPixelBufferUnlockBaseAddress(buffer!, [])
            pixels.append(buffer!, withPresentationTime: CMTime(value: CMTimeValue(n), timescale: fps))
        }
        v.markAsFinished()
    }
    var format: CMAudioFormatDescription?
    var kind = AudioStreamBasicDescription(mSampleRate: 24000, mFormatID: kAudioFormatLinearPCM, mFormatFlags: kAudioFormatFlagIsSignedInteger | kAudioFormatFlagIsPacked, mBytesPerPacket: 2, mFramesPerPacket: 1, mBytesPerFrame: 2, mChannelsPerFrame: 1, mBitsPerChannel: 16, mReserved: 0)
    CMAudioFormatDescriptionCreate(allocator: nil, asbd: &kind, layoutSize: 0, layout: nil, magicCookieSize: 0, magicCookie: nil, extensions: nil, formatDescriptionOut: &format)
    let samples = sound(seconds, cheers)
    for at in stride(from: 0, to: samples.count, by: 4800) {
        while !a.isReadyForMoreMediaData { try await Task.sleep(for: .milliseconds(1)) }
        let n = min(4800, samples.count - at)
        var block: CMBlockBuffer?; CMBlockBufferCreateWithMemoryBlock(allocator: nil, memoryBlock: nil, blockLength: n * 2, blockAllocator: nil, customBlockSource: nil, offsetToData: 0, dataLength: n * 2, flags: 0, blockBufferOut: &block)
        samples.withUnsafeBytes { _ = CMBlockBufferReplaceDataBytes(with: $0.baseAddress! + at * 2, blockBuffer: block!, offsetIntoDestination: 0, dataLength: n * 2) }
        var sample: CMSampleBuffer?; CMAudioSampleBufferCreateReadyWithPacketDescriptions(allocator: nil, dataBuffer: block!, formatDescription: format!, sampleCount: n, presentationTimeStamp: CMTime(value: CMTimeValue(at), timescale: 24000), packetDescriptions: nil, sampleBufferOut: &sample)
        a.append(sample!)
    }
    a.markAsFinished(); try await pictures.value; await writer.finishWriting()
    guard writer.status == .completed else { throw writer.error! }
    print(file, (try FileManager.default.attributesOfItem(atPath: url.path)[.size] as! Int) / 1000, "KB")
}

// The newest comes first in the library, so they are listed here from the oldest. Those that end up in the highlights
// have the same size, so they can be exported as they are.
try await make("Cooking with grandma, the soup everyone keeps asking about and never writes down", "kitchen", seconds: 12)
try await make("First snow", "snow", seconds: 14)
try await make("Dancing in the hall", "dance", seconds: 14, size: (720, 1280))
try await make("Beach day", "beach", seconds: 18, size: (1920, 1080), bits: 180_000)
try await make("City at night", "city", seconds: 16, size: (1920, 1080), bits: 200_000)
try await make("Final, second half [Ab3dEf6hIj_] 1080p [clip 39m37s-39m59s]", "pitch", seconds: 22, size: (1920, 1080), bits: 200_000, cheers: [6, 17])
try await make("Riding over the pass", "ride", seconds: 24, size: (1920, 1080), bits: 260_000)
try await make("Sunset on the lake", "lake", seconds: 95, size: (1920, 1080), bits: 160_000, cheers: [18, 47, 80])
