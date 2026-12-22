import AVFoundation
import AppKit
// Puts pictures from a video on one sheet, each with its second. Usage: sheet VIDEO START STEP COUNT COLUMNS WIDTH OUT.png
let a = CommandLine.arguments
let asset = AVURLAsset(url: URL(fileURLWithPath: a[1]))
let start = Double(a[2])!, step = Double(a[3])!, n = Int(a[4])!, cols = Int(a[5])!, w = CGFloat(Double(a[6])!)
let sem = DispatchSemaphore(value: 0)
Task {
    let d = try await asset.load(.duration).seconds
    let t = try await asset.loadTracks(withMediaType: .video)[0]
    let (size, tr, fps) = try await t.load(.naturalSize, .preferredTransform, .nominalFrameRate)
    let s = size.applying(tr)
    let ratio = abs(s.height) / abs(s.width)
    print("duration", d, "size", abs(s.width), abs(s.height), "fps", fps)
    let g = AVAssetImageGenerator(asset: asset)
    g.appliesPreferredTrackTransform = true
    g.maximumSize = CGSize(width: w * 2, height: w * 2 * ratio)
    g.requestedTimeToleranceBefore = .zero; g.requestedTimeToleranceAfter = .zero
    let h = (w * ratio).rounded()
    let rows = (n + cols - 1) / cols
    let W = Int(w) * cols, H = Int(h) * rows
    let ctx = CGContext(data: nil, width: W, height: H, bitsPerComponent: 8, bytesPerRow: 0, space: CGColorSpace(name: CGColorSpace.sRGB)!, bitmapInfo: CGImageAlphaInfo.noneSkipLast.rawValue)!
    NSGraphicsContext.current = NSGraphicsContext(cgContext: ctx, flipped: false)
    for i in 0..<n {
        let tt = start + Double(i) * step
        guard let img = try? await g.image(at: CMTime(seconds: tt, preferredTimescale: 6000)).image else { continue }
        let x = CGFloat(i % cols) * w, y = CGFloat(H) - CGFloat(i / cols + 1) * h
        ctx.draw(img, in: CGRect(x: x, y: y, width: w, height: h))
        let str = NSAttributedString(string: String(format: "%.2f", tt), attributes: [.font: NSFont.boldSystemFont(ofSize: 15), .foregroundColor: NSColor.yellow, .backgroundColor: NSColor.black])
        str.draw(at: CGPoint(x: x + 3, y: y + 3))
    }
    let rep = NSBitmapImageRep(cgImage: ctx.makeImage()!)
    try rep.representation(using: .png, properties: [:])!.write(to: URL(fileURLWithPath: a[7]))
    sem.signal()
}
sem.wait()
