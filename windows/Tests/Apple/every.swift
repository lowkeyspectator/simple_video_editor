// Runs on a Mac: can Apple's players show every single picture of a video that the app has made? They can fail to jump to
// some pictures of a file that plays well from beginning to end.
//
//   swiftc -O windows/Tests/Apple/every.swift -o every
//   ./every [fresh] <video of numbered pictures> ...
//
// It makes a still of each picture, in mixed order, and compares its number with the one that is read in order. With
// "fresh" the file is opened again for each of them, so that nothing helps that was decoded before.
import AVFoundation

/// The number that is written into a picture: 16 cells along the top, white for a one.
struct Number: CustomStringConvertible {
    var value = 0
    /// The cells that are neither black nor white, after strong compression.
    var unclear = 0

    init(width: Int, height: Int, brightness: (_ x: Int, _ y: Int) -> UInt8) {
        for cell in 0..<16 {
            let light = brightness(Int((Double(cell) + 0.5) / 16 * Double(width)), Int(0.12 * Double(height)))
            value = value << 1 | (light > 126 ? 1 : 0)
            unclear = unclear << 1 | (light > 90 && light < 165 ? 1 : 0)
        }
    }

    func fits(_ other: Number) -> Bool { (value ^ other.value) & ~(unclear | other.unclear) == 0 }
    var description: String { "#\(value)" }
}

func number(_ still: CGImage) -> Number {
    let (w, h) = (still.width, still.height)
    var grey = [UInt8](repeating: 0, count: w * h)
    CGContext(data: &grey, width: w, height: h, bitsPerComponent: 8, bytesPerRow: w, space: CGColorSpaceCreateDeviceGray(), bitmapInfo: 0)!
        .draw(still, in: CGRect(x: 0, y: 0, width: w, height: h))
    return Number(width: w, height: h) { x, y in grey[y * w + x] }
}

func number(_ picture: CVPixelBuffer) -> Number {
    CVPixelBufferLockBaseAddress(picture, .readOnly)
    defer { CVPixelBufferUnlockBaseAddress(picture, .readOnly) }
    let row = CVPixelBufferGetBytesPerRowOfPlane(picture, 0)
    let bytes = CVPixelBufferGetBaseAddressOfPlane(picture, 0)!.assumingMemoryBound(to: UInt8.self)
    return Number(width: CVPixelBufferGetWidth(picture), height: CVPixelBufferGetHeight(picture)) { x, y in bytes[y * row + x] }
}

func open(_ path: String) -> AVURLAsset {
    AVURLAsset(url: URL(fileURLWithPath: path), options: [AVURLAssetPreferPreciseDurationAndTimingKey: true])
}

/// Every picture that a player shows, in order.
func inOrder(_ asset: AVURLAsset, _ track: AVAssetTrack) async throws -> [(time: CMTime, number: Number)] {
    let end = try await track.load(.timeRange).end
    let reader = try AVAssetReader(asset: asset)
    let output = AVAssetReaderTrackOutput(track: track, outputSettings: [kCVPixelBufferPixelFormatTypeKey as String: kCVPixelFormatType_420YpCbCr8BiPlanarVideoRange])
    reader.add(output)
    reader.startReading()
    var all: [(time: CMTime, number: Number)] = []
    while let sample = output.copyNextSampleBuffer() {
        if let picture = CMSampleBufferGetImageBuffer(sample) { all.append((sample.presentationTimeStamp, number(picture))) }
    }
    all.sort { $0.time < $1.time }
    // Pictures that joining has hidden last a millionth of a second, or begin where the video ends. No still can show them.
    return all.indices.filter { ($0 + 1 == all.count ? end : all[$0 + 1].time).seconds - all[$0].time.seconds > 0.0005 }.map { all[$0] }
}

var files = Array(CommandLine.arguments.dropFirst())
let fresh = files.first == "fresh"
if fresh { files.removeFirst() }
var failed = false
for path in files {
    let asset = open(path)
    let track = try await asset.loadTracks(withMediaType: .video)[0]
    guard try await track.load(.preferredTransform).isIdentity else {
        print("\((path as NSString).lastPathComponent): left out, because it is stored turned, and its number isn't along the top")
        continue
    }
    let all = try await inOrder(asset, track)
    var stills = AVAssetImageGenerator(asset: asset)
    var wrong: [Int: String] = [:]
    let step = all.count % 89 == 0 ? 97 : 89        // far apart, and every picture once
    for k in all.indices {
        let i = (k * step + 13) % all.count
        if fresh { stills = AVAssetImageGenerator(asset: open(path)) }
        stills.requestedTimeToleranceBefore = .zero
        stills.requestedTimeToleranceAfter = .zero
        let time = all[i].time + CMTime(value: 1, timescale: 200)
        let place = String(format: "%.3f s", time.seconds)
        do {
            let found = number(try await stills.image(at: time).image)
            if !found.fits(all[i].number) { wrong[i] = "\(found) instead of \(all[i].number) at \(place)" }
        } catch { wrong[i] = "\(all[i].number) at \(place): \(error.localizedDescription)" }
    }
    failed = failed || all.isEmpty || !wrong.isEmpty
    print("\((path as NSString).lastPathComponent): \(all.count - wrong.count) of \(all.count) stills are right\(wrong.isEmpty ? "" : ", except " + wrong.sorted { $0.key < $1.key }.prefix(24).map(\.value).joined(separator: "; "))")
}
exit(failed ? 1 : 0)
