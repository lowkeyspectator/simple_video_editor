import AVFoundation
import CoreVideo
import Metal
// film <folder> <scene> <unique seconds> <total seconds> <Mbit/s> <width> <height> <start time> <out.mp4>
let a = CommandLine.arguments, dir = a[1], scene = Int32(a[2])!, secs = Double(a[3])!, total = Double(a[4])!, rate = Double(a[5])!, W = Int(a[6])!, H = Int(a[7])!, t0 = Double(a[8])!, out = URL(fileURLWithPath: a[9])
let fps = 30, frames = Int(secs * Double(fps)), part = out.deletingPathExtension().appendingPathExtension("part.mp4")
try? FileManager.default.removeItem(at: part); try? FileManager.default.removeItem(at: out)
let dev = MTLCreateSystemDefaultDevice()!, queue = dev.makeCommandQueue()!
let lib = try dev.makeLibrary(source: String(contentsOfFile: dir + "/scenes.metal", encoding: .utf8), options: nil)
let pipe = try dev.makeComputePipelineState(function: lib.makeFunction(name: "draw")!)
struct Args { var size: SIMD2<Float>; var t: Float; var scene: Int32 }
var cache: CVMetalTextureCache?; CVMetalTextureCacheCreate(nil, nil, dev, nil, &cache)
let writer = try AVAssetWriter(outputURL: part, fileType: .mp4)
let video = AVAssetWriterInput(mediaType: .video, outputSettings: [AVVideoCodecKey: AVVideoCodecType.h264, AVVideoWidthKey: W, AVVideoHeightKey: H,
    AVVideoColorPropertiesKey: [AVVideoColorPrimariesKey: AVVideoColorPrimaries_ITU_R_709_2, AVVideoTransferFunctionKey: AVVideoTransferFunction_ITU_R_709_2, AVVideoYCbCrMatrixKey: AVVideoYCbCrMatrix_ITU_R_709_2],
    AVVideoCompressionPropertiesKey: [AVVideoAverageBitRateKey: Int(rate * 1_000_000), AVVideoProfileLevelKey: AVVideoProfileLevelH264HighAutoLevel, AVVideoMaxKeyFrameIntervalKey: 30, AVVideoExpectedSourceFrameRateKey: 30]])
let feed = AVAssetWriterInputPixelBufferAdaptor(assetWriterInput: video, sourcePixelBufferAttributes: [kCVPixelBufferPixelFormatTypeKey as String: kCVPixelFormatType_32BGRA, kCVPixelBufferWidthKey as String: W, kCVPixelBufferHeightKey as String: H, kCVPixelBufferMetalCompatibilityKey as String: true])
let sound = AVAssetWriterInput(mediaType: .audio, outputSettings: [AVFormatIDKey: kAudioFormatMPEG4AAC, AVSampleRateKey: 48000, AVNumberOfChannelsKey: 2, AVEncoderBitRateKey: 128000])
writer.add(video); writer.add(sound); writer.startWriting(); writer.startSession(atSourceTime: .zero)

// Sound: soft background noise, with bangs (fireworks) or cheers (everything else).
let sr = 48000, count = Int(secs) * sr; var pcm = [Float](repeating: 0, count: count * 2); var g = SystemRandomNumberGenerator(); var lp: Float = 0, lp2: Float = 0
for i in 0..<count { let n = Float.random(in: -1...1, using: &g); lp += 0.02 * (n - lp); lp2 += 0.15 * (n - lp2); let v = lp * 0.10 + lp2 * 0.008 * (1 + sin(Float(i) / 9000)); pcm[i * 2] = v; pcm[i * 2 + 1] = v }
func add(_ at: Double, _ len: Double, _ f: (Double, Float) -> Float) { let s = Int(at * Double(sr)); for i in 0..<Int(len * Double(sr)) { let k = s + i; guard k >= 0, k < count else { continue }; let v = f(Double(i) / Double(sr), Float.random(in: -1...1, using: &g)); pcm[k * 2] += v; pcm[k * 2 + 1] += v * 0.94 } }
if scene == 1 {
    for k in 0..<6 { let T = 3.4 + 0.37 * Double(k); var n = floor((t0 + Double(k) * 1.13) / T); while true { let at = n * T + 0.75 - Double(k) * 1.13 - t0; if at > secs { break }; if k == 0 && Int(n) % 3 == 0 || k == 3 && Int(n) % 4 == 1 { add(at, 1.4) { t, r in Float(exp(-t * 7)) * (r * 0.42 + 0.5 * Float(sin(2 * .pi * 58 * t * (1 - 0.2 * t)))) } } else { add(at, 0.7) { t, r in Float(exp(-t * 9)) * r * 0.035 } }; n += 1 } }
} else { for at in [secs * 0.21, secs * 0.52, secs * 0.83] { var s: Float = 0; add(at, 2.4) { t, r in s += 0.30 * (r - s); let e = Float(min(1, t * 4) * min(1, (2.4 - t) * 0.9)); return s * e * 0.5 * (1 + 0.35 * Float(sin(2 * .pi * 5.5 * t))) } } }
var format: CMAudioFormatDescription?; var desc = AudioStreamBasicDescription(mSampleRate: 48000, mFormatID: kAudioFormatLinearPCM, mFormatFlags: kAudioFormatFlagIsFloat | kAudioFormatFlagIsPacked, mBytesPerPacket: 8, mFramesPerPacket: 1, mBytesPerFrame: 8, mChannelsPerFrame: 2, mBitsPerChannel: 32, mReserved: 0)
CMAudioFormatDescriptionCreate(allocator: nil, asbd: &desc, layoutSize: 0, layout: nil, magicCookieSize: 0, magicCookie: nil, extensions: nil, formatDescriptionOut: &format)
func block(_ from: Int, _ n: Int) -> CMSampleBuffer { var b: CMBlockBuffer?; CMBlockBufferCreateWithMemoryBlock(allocator: nil, memoryBlock: nil, blockLength: n * 8, blockAllocator: nil, customBlockSource: nil, offsetToData: 0, dataLength: n * 8, flags: kCMBlockBufferAssureMemoryNowFlag, blockBufferOut: &b)
    pcm.withUnsafeBufferPointer { _ = CMBlockBufferReplaceDataBytes(with: $0.baseAddress! + from * 2, blockBuffer: b!, offsetIntoDestination: 0, dataLength: n * 8) }
    var s: CMSampleBuffer?; CMAudioSampleBufferCreateReadyWithPacketDescriptions(allocator: nil, dataBuffer: b!, formatDescription: format!, sampleCount: n, presentationTimeStamp: CMTime(value: Int64(from), timescale: 48000), packetDescriptions: nil, sampleBufferOut: &s); return s! }

var heard = 0, inFlight = [(MTLCommandBuffer, CVPixelBuffer, CVMetalTexture, Int)](); let begin = Date()
var soundDone = false
func listen(_ upTo: Int) { defer { if heard >= count, !soundDone { soundDone = true; sound.markAsFinished() } }; while heard < min(count, upTo), sound.isReadyForMoreMediaData { let n = min(4800, count - heard); sound.append(block(heard, n)); heard += n } }
func finishOne() { let (b, px, _, i) = inFlight.removeFirst(); b.waitUntilCompleted(); listen((i + 30) * sr / fps)
    var waited = 0; while !video.isReadyForMoreMediaData { listen(count); usleep(500); waited += 1; if waited > 20000 { print("stuck at frame", i, "sound at", Double(heard) / 48000); exit(2) } }
    feed.append(px, withPresentationTime: CMTime(value: Int64(i), timescale: Int32(fps))) }
for i in 0..<frames { autoreleasepool {
    var px: CVPixelBuffer?; while CVPixelBufferPoolCreatePixelBuffer(nil, feed.pixelBufferPool!, &px) != kCVReturnSuccess { usleep(500) }
    var ct: CVMetalTexture?; CVMetalTextureCacheCreateTextureFromImage(nil, cache!, px!, [kCVMetalTextureUsage: MTLTextureUsage.shaderWrite.rawValue] as CFDictionary, .bgra8Unorm, W, H, 0, &ct)
    let b = queue.makeCommandBuffer()!, e = b.makeComputeCommandEncoder()!; var g = Args(size: .init(Float(W), Float(H)), t: Float(t0 + Double(i) / Double(fps)), scene: scene); var n: Int32 = 2
    e.setComputePipelineState(pipe); e.setTexture(CVMetalTextureGetTexture(ct!)!, index: 0); e.setBytes(&g, length: MemoryLayout<Args>.stride, index: 0); e.setBytes(&n, length: 4, index: 1)
    e.dispatchThreads(MTLSize(width: W, height: H, depth: 1), threadsPerThreadgroup: MTLSize(width: 16, height: 16, depth: 1)); e.endEncoding(); b.commit(); inFlight.append((b, px!, ct!, i)); if inFlight.count > 2 { finishOne() } } }
while !inFlight.isEmpty { finishOne() }
video.markAsFinished(); var idle = 0; while heard < count { listen(count); usleep(500); idle += 1; if idle > 20000 { print("sound stuck"); exit(2) } }; await writer.finishWriting(); guard writer.status == .completed else { print("failed", writer.error as Any); exit(1) }
let made = Date().timeIntervalSince(begin)
// Make it long by repeating the finished part without compressing it again.
let asset = AVURLAsset(url: part), film = AVMutableComposition(); let tracks = try await asset.load(.tracks); let one = CMTime(value: Int64(secs), timescale: 1)
for t in tracks { let c = film.addMutableTrack(withMediaType: t.mediaType, preferredTrackID: kCMPersistentTrackID_Invalid)!; var at = CMTime.zero; while at.seconds < total { let len = CMTimeMinimum(one, CMTime(seconds: total, preferredTimescale: 600) - at); try c.insertTimeRange(CMTimeRange(start: .zero, duration: len), of: t, at: at); at = at + len } }
let ex = AVAssetExportSession(asset: film, presetName: AVAssetExportPresetPassthrough)!; try await ex.export(to: out, as: .mp4); try? FileManager.default.removeItem(at: part)
let d = try await AVURLAsset(url: out).load(.duration).seconds; print(out.lastPathComponent, "drawn in \(Int(made)) s,", "\(Int(d) / 60):\(String(Int(d) % 60 + 100).dropFirst())", "\((try! FileManager.default.attributesOfItem(atPath: out.path)[.size] as! NSNumber).intValue / 1_000_000) MB")
