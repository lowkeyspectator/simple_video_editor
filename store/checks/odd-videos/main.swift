import AVFoundation
import CoreGraphics
import ImageIO
import UniformTypeIdentifiers
// For each video: does "Original" take it, and is the 1080p export right? Compares pictures at five moments.
// find.swift lists unusual videos that come with macOS: see-through ones, and ones with an odd width or height.
// Build in apple/ on the branch native-apps, then run it with an empty folder and the videos:
// swiftc -O -swift-version 5 -enable-bare-slash-regex -target arm64-apple-macos15.0 Sources/Engine.swift Sources/Soundtrack.swift Sources/Joiner.swift …/odd-videos/main.swift -o odd-videos
let out = URL(filePath: CommandLine.arguments[1])
func gray(_ i: CGImage, _ w: Int, _ h: Int) -> [Double] {
    var px = [UInt8](repeating: 0, count: w * h)
    let c = CGContext(data: &px, width: w, height: h, bitsPerComponent: 8, bytesPerRow: w, space: CGColorSpaceCreateDeviceGray(), bitmapInfo: 0)!
    c.setFillColor(gray: 0, alpha: 1); c.fill(CGRect(x: 0, y: 0, width: w, height: h))
    c.interpolationQuality = .high; c.draw(i, in: CGRect(x: 0, y: 0, width: w, height: h)); return px.map(Double.init)
}
func pictures(_ u: URL, _ at: [Double]) async throws -> [CGImage] {
    let g = AVAssetImageGenerator(asset: AVURLAsset(url: u)); g.requestedTimeToleranceBefore = .zero; g.requestedTimeToleranceAfter = .zero; g.appliesPreferredTrackTransform = true
    var r: [CGImage] = []; for t in at { r.append(try await g.image(at: CMTime(seconds: t, preferredTimescale: 6000)).image) }; return r
}
func save(_ i: CGImage, _ name: String) {
    let d = CGImageDestinationCreateWithURL(out.appendingPathComponent(name) as CFURL, UTType.png.identifier as CFString, 1, nil)!; CGImageDestinationAddImage(d, i, nil); CGImageDestinationFinalize(d)
}
for (n, path) in CommandLine.arguments.dropFirst(2).enumerated() {
    let u = URL(filePath: path), a = AVURLAsset(url: u)
    do {
        let v = try await a.loadTracks(withMediaType: .video)[0], (size, rate) = try await v.load(.naturalSize, .nominalFrameRate)
        let whole = try await a.load(.duration).seconds, end = min(whole, 6)
        let s = Shot(path: path, title: u.lastPathComponent, start: 0, end: end, sourceDuration: whole, sourceSize: fileSize(path)!)
        let o = out.appendingPathComponent("\(n)-original.mp4"), k = out.appendingPathComponent("\(n)-1080.mp4")
        for f in [o, k] { try? FileManager.default.removeItem(at: f) }
        var original = "works"
        do { try await Engine.export([s], copies: out, to: o, settings: .original) { _ in } } catch { original = "refused: \(error.localizedDescription)" }
        try await Engine.export([s], copies: out, to: k, settings: .init(height: 1080)) { _ in }
        let e = AVURLAsset(url: k), ev = try await e.loadTracks(withMediaType: .video)[0], es = try await ev.load(.naturalSize), ed = try await e.load(.duration).seconds
        let at = [0.1, 0.3, 0.5, 0.7, 0.9].map { $0 * end }
        let (x, y) = (try await pictures(u, at), try await pictures(k, at))
        // The picture sits in the middle of the new one, as large as it fits.
        let fit = min(Double(y[0].width) / Double(x[0].width), Double(y[0].height) / Double(x[0].height)), w = Double(x[0].width) * fit, h = Double(x[0].height) * fit
        let box = CGRect(x: (Double(y[0].width) - w) / 2, y: (Double(y[0].height) - h) / 2, width: w, height: h).integral
        let diff = zip(x, y).map { p, q -> Double in let (g1, g2) = (gray(p, 96, 96), gray(q.cropping(to: box) ?? q, 96, 96)); return zip(g1, g2).map { abs($0 - $1) }.reduce(0, +) / Double(g1.count) }
        let bright = x.map { let g = gray($0, 96, 96); return g.reduce(0, +) / Double(g.count) }
        print("\(u.lastPathComponent)  \(Int(size.width))x\(Int(size.height)) \(Int(rate)) fps \(String(format: "%.1f", end)) s\n   Original \(original)\n   1080p: \(Int(es.width))x\(Int(es.height)), \(String(format: "%.1f", ed)) s, difference of 255: \(diff.map { String(format: "%.1f", $0) }.joined(separator: " ")), brightness \(bright.map { String(format: "%.0f", $0) }.joined(separator: " "))")
        save(x[2], "\(n)-a.png"); save(y[2], "\(n)-b.png")
    } catch { print("\(u.lastPathComponent)  FAILED: \(error.localizedDescription)") }
}
