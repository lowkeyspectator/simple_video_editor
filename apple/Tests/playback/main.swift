// Plays six 4K clips with each kind of fade through a real player layer, and checks that they reach the end.
import AVFoundation
import AppKit
let dir = URL(fileURLWithPath: CommandLine.arguments[1])
func make(_ u: URL, _ seed: Int) async throws {
    try? FileManager.default.removeItem(at: u)
    let w = try AVAssetWriter(outputURL: u, fileType: .mp4)
    let i = AVAssetWriterInput(mediaType: .video, outputSettings: [AVVideoCodecKey: AVVideoCodecType.hevc, AVVideoWidthKey: 3840, AVVideoHeightKey: 2160])
    let a = AVAssetWriterInputPixelBufferAdaptor(assetWriterInput: i, sourcePixelBufferAttributes: [kCVPixelBufferPixelFormatTypeKey as String: kCVPixelFormatType_32BGRA, kCVPixelBufferWidthKey as String: 3840, kCVPixelBufferHeightKey as String: 2160])
    w.add(i); w.startWriting(); w.startSession(atSourceTime: .zero)
    for n in 0..<120 {
        while !i.isReadyForMoreMediaData { try await Task.sleep(for: .milliseconds(4)) }
        var p: CVPixelBuffer?; CVPixelBufferPoolCreatePixelBuffer(nil, a.pixelBufferPool!, &p); CVPixelBufferLockBaseAddress(p!, [])
        let b = CVPixelBufferGetBaseAddress(p!)!, row = CVPixelBufferGetBytesPerRow(p!)
        for y in 0..<2160 { memset(b + y * row, Int32((y / 9 + n * 2 + seed * 40) & 255), row) }
        CVPixelBufferUnlockBaseAddress(p!, []); a.append(p!, withPresentationTime: CMTime(value: Int64(n), timescale: 30))
    }
    i.markAsFinished(); await w.finishWriting(); if let e = w.error { throw e }
}
NSApplication.shared.setActivationPolicy(.accessory)
let window = NSWindow(contentRect: NSRect(x: 0, y: 0, width: 960, height: 540), styleMask: .borderless, backing: .buffered, defer: false)
window.contentView!.wantsLayer = true; window.alphaValue = 0.01; window.ignoresMouseEvents = true; window.level = .init(rawValue: -1000); window.orderBack(nil)
Task { @MainActor in
    do {
        var shots: [Shot] = []
        for k in 0..<6 { let u = dir.appendingPathComponent("k\(k).mp4"); try await make(u, k); shots.append(Shot(path: u.path, title: "k\(k)", start: 0.5, end: 3.5, sourceDuration: 4, sourceSize: fileSize(u.path)!)) }
        for fade in [Fade.black, .crossfade] {
            let reel = try await Engine.makeReel(shots, copies: dir, finish: Finish(fade: fade))
            let item = AVPlayerItem(asset: reel.composition); if !reel.directPlayback { item.videoComposition = reel.video }; item.audioMix = reel.audio
            let p = AVPlayer(playerItem: item), layer = AVPlayerLayer(player: p); layer.frame = window.contentView!.bounds; window.contentView!.layer!.sublayers = [layer]
            var failed = "no", ended = false
            NotificationCenter.default.addObserver(forName: AVPlayerItem.failedToPlayToEndTimeNotification, object: item, queue: .main) { n in failed = "\(n.userInfo ?? [:])" }
            NotificationCenter.default.addObserver(forName: AVPlayerItem.didPlayToEndTimeNotification, object: item, queue: .main) { _ in ended = true }
            p.play(); let t = Date.now
            while !ended, failed == "no", Date.now.timeIntervalSince(t) < 40 { try await Task.sleep(for: .milliseconds(50)) }
            let took = Date.now.timeIntervalSince(t), fine = ended && failed == "no" && layer.isReadyForDisplay
            print(fine ? "PASS" : "FAIL", "six 4K clips play with \(fade)", String(format: "%.1f s in %.1f s", reel.duration, took), fine ? "" : String(failed.prefix(400)))
        }
    } catch { print("FAIL \(error)") }
    exit(0)
}
NSApplication.shared.run()
