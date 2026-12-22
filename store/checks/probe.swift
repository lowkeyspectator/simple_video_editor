// Prints the length, tracks and formats of a video, and reads every track to the end. Usage: probe VIDEO
import AVFoundation
let a = AVURLAsset(url: URL(fileURLWithPath: CommandLine.arguments[1]))
let done = DispatchSemaphore(value: 0)
Task {
    let d = try await a.load(.duration).seconds, ok = try await a.load(.isPlayable)
    print("length \(String(format: "%.2f", d)) s, playable \(ok)")
    for t in try await a.load(.tracks) {
        let f = try await t.load(.formatDescriptions).first!, s = try await t.load(.naturalSize), r = try await t.load(.nominalFrameRate), b = try await t.load(.estimatedDataRate), range = try await t.load(.timeRange)
        let c = CMFormatDescriptionGetMediaSubType(f); let n = String(bytes: [UInt8(c>>24 & 255),UInt8(c>>16 & 255),UInt8(c>>8 & 255),UInt8(c & 255)], encoding: .ascii)!
        print(t.mediaType.rawValue, n, "\(Int(s.width))x\(Int(s.height))", String(format: "%.1f fps %.1f Mbit/s %.2f s", r, b/1e6, range.duration.seconds))
        let reader = try AVAssetReader(asset: a)
        let o = AVAssetReaderTrackOutput(track: t, outputSettings: t.mediaType == .video ? [kCVPixelBufferPixelFormatTypeKey as String: kCVPixelFormatType_420YpCbCr8BiPlanarVideoRange] : [AVFormatIDKey: kAudioFormatLinearPCM])
        reader.add(o); reader.startReading(); var k = 0
        while let _ = o.copyNextSampleBuffer() { k += 1 }
        print("  read to the end:", reader.status == .completed, "pieces:", k)
    }
    done.signal()
}
done.wait()
