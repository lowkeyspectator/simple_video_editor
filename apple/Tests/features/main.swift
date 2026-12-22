// Checks speed, volume, picture shape, H.264 and loud-moment finding on real exports.
// Usage: features <folder with "Short moment 1.mp4" (10 s, landscape)> <empty output folder>
import Accelerate
import AVFoundation
let clips = URL(fileURLWithPath: CommandLine.arguments[1]), out = URL(fileURLWithPath: CommandLine.arguments[2])
let source = clips.appendingPathComponent("Short moment 1.mp4")
func ok(_ name: String, _ pass: Bool, _ detail: Any = "") { print(pass ? "PASS" : "FAIL", name, detail) }
func shot(_ url: URL, _ a: Double, _ b: Double, speed: Double? = nil, volume: Double? = nil) -> Shot {
    var s = Shot(path: url.path, title: url.lastPathComponent, start: a, end: b, sourceDuration: 10, sourceSize: fileSize(url.path)!)
    s.speed = speed; s.volume = volume; return s
}
func loudness(_ url: URL, _ from: Double, _ to: Double) async throws -> Float {
    let a = AVURLAsset(url: url), r = try AVAssetReader(asset: a); r.timeRange = CMTimeRange(start: cm(from), end: cm(to))
    let o = AVAssetReaderTrackOutput(track: try await a.loadTracks(withMediaType: .audio)[0], outputSettings: [AVFormatIDKey: kAudioFormatLinearPCM, AVLinearPCMBitDepthKey: 32, AVLinearPCMIsFloatKey: true, AVLinearPCMIsNonInterleaved: false, AVLinearPCMIsBigEndianKey: false])
    r.add(o); r.startReading(); var all: [Float] = []
    while let b = o.copyNextSampleBuffer() { try b.withAudioBufferList { l, _ in for x in l { all += UnsafeBufferPointer<Float>(x) } } }
    return vDSP.rootMeanSquare(all)
}
func export(_ shots: [Shot], _ k: ExportSettings, _ name: String) async throws -> (URL, CGSize, Double, String) {
    let u = out.appendingPathComponent(name + ".mp4"); try? FileManager.default.removeItem(at: u)
    try await Engine.export(shots, copies: out, to: u, settings: k) { _ in }
    let v = try await AVURLAsset(url: u).loadTracks(withMediaType: .video)[0]
    let (n, f, r) = try await v.load(.naturalSize, .formatDescriptions, .timeRange)
    return (u, n, r.duration.seconds, f[0].mediaSubType.description)
}
// An upright phone video.
let up = out.appendingPathComponent("upright.mov"); try? FileManager.default.removeItem(at: up)
do {
    let c = AVMutableComposition(), t = c.addMutableTrack(withMediaType: .video, preferredTrackID: 1)!
    try t.insertTimeRange(CMTimeRange(start: .zero, duration: cm(10)), of: try await AVURLAsset(url: source).loadTracks(withMediaType: .video)[0], at: .zero)
    t.preferredTransform = CGAffineTransform(rotationAngle: .pi / 2)
    try await AVAssetExportSession(asset: c, presetName: AVAssetExportPresetPassthrough)!.export(to: up, as: .mov)
}
do {
    let mixed = [shot(source, 1, 3, speed: 0.5), shot(source, 3, 5, volume: 0), shot(source, 5, 7, speed: 2)]
    let (u, size, d, codec) = try await export(mixed, .init(height: 1080), "speed")
    ok("speed changes the length: 4 + 2 + 1 s", abs(d - 7) < 0.1, d)
    ok("wide stays 1920x1080", size == CGSize(width: 1920, height: 1080), size)
    ok("HEVC by default", codec.contains("hvc1"), codec)
    let (loud, quiet, after) = (try await loudness(u, 1, 3.5), try await loudness(u, 4.3, 5.7), try await loudness(u, 6.3, 6.9))
    ok("only the muted clip is silent", loud > 0.02 && after > 0.02 && quiet < 0.001, (loud, quiet, after))
    do { _ = try await export(mixed, .original, "refused"); ok("original refuses changed clips", false) } catch { ok("original refuses changed clips", true) }
    let old = try JSONDecoder().decode(Shot.self, from: JSONEncoder().encode(shot(source, 0, 4)))
    ok("a clip saved without speed or volume still opens", old.duration == 4 && !old.adjusted)
}
let upright = [shot(up, 0, 2)]
for (shape, w, h) in [(Shape.automatic, 1080, 1920), (.wide, 1920, 1080), (.square, 1080, 1080), (.portrait, 1080, 1350), (.tall, 1080, 1920)] {
    let (_, s, d, codec) = try await export(upright, .init(height: 1080, shape: shape, fill: true, compatible: true), "shape-\(shape)")
    ok("upright video as \(shape) is \(w)x\(h), H.264", Int(s.width) == w && Int(s.height) == h && abs(d - 2) < 0.1 && codec.contains("avc1"), "\(s) \(codec)")
}
// Cheers at 60, 150 and 290 s in five minutes of steady sound.
var levels = (0..<1200).map { Float(-40 + sin(Double($0)) * 1.5) }
for t in [60, 150, 290] { for i in 0..<8 { levels[t * 4 + i] = -15 } }
let found = Engine.peaks(levels, step: 0.25)
ok("finds the three cheers and nothing else", found.count == 3 && zip(found, [60.0, 150, 290]).allSatisfy { abs($0 - $1) <= 2 }, found)
ok("steady sound has no moments", Engine.peaks([Float](repeating: -30, count: 2000), step: 0.25).isEmpty)
