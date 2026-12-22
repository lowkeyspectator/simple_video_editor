// Makes a drawn test video with sound, so the checks need nobody's own footage.
import AVFoundation
// args: out.mp4 seconds width height fps hue
let a = CommandLine.arguments, out = URL(fileURLWithPath: a[1]), secs = Double(a[2])!, w = Int(a[3])!, h = Int(a[4])!, fps = Int32(a[5])!, hue = Double(a[6])!
try? FileManager.default.removeItem(at: out)
let wr = try AVAssetWriter(outputURL: out, fileType: .mp4)
let v = AVAssetWriterInput(mediaType: .video, outputSettings: [AVVideoCodecKey: AVVideoCodecType.h264, AVVideoWidthKey: w, AVVideoHeightKey: h,
  AVVideoCompressionPropertiesKey: [AVVideoMaxKeyFrameIntervalKey: Int(fps) * 2, AVVideoAverageBitRateKey: w * h * 2]])
let ad = AVAssetWriterInputPixelBufferAdaptor(assetWriterInput: v, sourcePixelBufferAttributes: [kCVPixelBufferPixelFormatTypeKey as String: kCVPixelFormatType_32BGRA, kCVPixelBufferWidthKey as String: w, kCVPixelBufferHeightKey as String: h])
let au = AVAssetWriterInput(mediaType: .audio, outputSettings: [AVFormatIDKey: kAudioFormatMPEG4AAC, AVSampleRateKey: 44100, AVNumberOfChannelsKey: 1, AVEncoderBitRateKey: 64000])
wr.add(v); wr.add(au); wr.startWriting(); wr.startSession(atSourceTime: .zero)
let n = Int(secs * Double(fps)), cs = CGColorSpaceCreateDeviceRGB()
var asbd = AudioStreamBasicDescription(mSampleRate: 44100, mFormatID: kAudioFormatLinearPCM, mFormatFlags: kAudioFormatFlagIsSignedInteger | kAudioFormatFlagIsPacked, mBytesPerPacket: 2, mFramesPerPacket: 1, mBytesPerFrame: 2, mChannelsPerFrame: 1, mBitsPerChannel: 16, mReserved: 0)
var fd: CMAudioFormatDescription?; CMAudioFormatDescriptionCreate(allocator: nil, asbd: &asbd, layoutSize: 0, layout: nil, magicCookieSize: 0, magicCookie: nil, extensions: nil, formatDescriptionOut: &fd)
let g = DispatchGroup(); g.enter(); g.enter()
var i = 0
v.requestMediaDataWhenReady(on: DispatchQueue(label: "v")) {
  while v.isReadyForMoreMediaData {
    if i >= n { v.markAsFinished(); g.leave(); return }
    autoreleasepool {
      var pb: CVPixelBuffer?; CVPixelBufferPoolCreatePixelBuffer(nil, ad.pixelBufferPool!, &pb); CVPixelBufferLockBaseAddress(pb!, [])
      let c = CGContext(data: CVPixelBufferGetBaseAddress(pb!), width: w, height: h, bitsPerComponent: 8, bytesPerRow: CVPixelBufferGetBytesPerRow(pb!), space: cs, bitmapInfo: CGImageAlphaInfo.premultipliedFirst.rawValue | CGBitmapInfo.byteOrder32Little.rawValue)!
      let t = Double(i) / Double(fps)
      c.setFillColor(CGColor(red: 0.15 + 0.3 * hue, green: 0.35, blue: 0.75 - 0.5 * hue, alpha: 1)); c.fill(CGRect(x: 0, y: 0, width: w, height: h))
      c.setFillColor(CGColor(red: 0.2, green: 0.55, blue: 0.3, alpha: 1)); c.fill(CGRect(x: 0, y: 0, width: w, height: h / 3))
      let x = (t * 0.2).truncatingRemainder(dividingBy: 1) * Double(w), y = Double(h) * (0.4 + 0.3 * abs(sin(t * 2)))
      c.setFillColor(CGColor(red: 1, green: 0.85, blue: 0.3, alpha: 1)); c.fillEllipse(in: CGRect(x: x, y: y, width: Double(h) / 8, height: Double(h) / 8))
      CVPixelBufferUnlockBaseAddress(pb!, []); ad.append(pb!, withPresentationTime: CMTime(value: CMTimeValue(i), timescale: fps))
    }
    i += 1
  }
}
let chunk = 4410, total = Int(secs * 44100); var s = 0
au.requestMediaDataWhenReady(on: DispatchQueue(label: "a")) {
  while au.isReadyForMoreMediaData {
    if s >= total { au.markAsFinished(); g.leave(); return }
    var pcm = (0..<chunk).map { k in Int16(4000 * sin(Double(s + k) * (0.02 + 0.03 * hue)) * (Double((s + k) / 44100 % 10) < 1 ? 4 : 1)) }
    var bb: CMBlockBuffer?; CMBlockBufferCreateWithMemoryBlock(allocator: nil, memoryBlock: nil, blockLength: chunk * 2, blockAllocator: nil, customBlockSource: nil, offsetToData: 0, dataLength: chunk * 2, flags: 0, blockBufferOut: &bb)
    CMBlockBufferReplaceDataBytes(with: &pcm, blockBuffer: bb!, offsetIntoDestination: 0, dataLength: chunk * 2)
    var sb: CMSampleBuffer?; CMAudioSampleBufferCreateReadyWithPacketDescriptions(allocator: nil, dataBuffer: bb!, formatDescription: fd!, sampleCount: chunk, presentationTimeStamp: CMTime(value: CMTimeValue(s), timescale: 44100), packetDescriptions: nil, sampleBufferOut: &sb)
    au.append(sb!); s += chunk
  }
}
g.wait(); let sem = DispatchSemaphore(value: 0); wr.finishWriting { sem.signal() }; sem.wait()
print(out.lastPathComponent, wr.status == .completed ? "ok" : "\(wr.error!)")
