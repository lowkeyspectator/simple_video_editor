// Checks speed, volume, picture shape, H.264, loud-moment finding, music and fades on real exports.
// Compile with Sources/Engine.swift and Sources/Soundtrack.swift.
// Usage: features <folder with "Short moment 1.mp4" and "Short moment 2.mp4" (10 s, landscape)> <empty output folder>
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

// Music and fades. The tone is loud for two seconds and silent for one, so repeats can be told apart.
let second = clips.appendingPathComponent("Short moment 2.mp4")
let tone = out.appendingPathComponent("Test tone.wav"); try? FileManager.default.removeItem(at: tone)
do {
    let format = AVAudioFormat(standardFormatWithSampleRate: 44100, channels: 1)!
    let buffer = AVAudioPCMBuffer(pcmFormat: format, frameCapacity: 3 * 44100)!
    buffer.frameLength = 3 * 44100
    for i in 0..<Int(buffer.frameLength) { buffer.floatChannelData![0][i] = i < 2 * 44100 ? 0.5 * sin(Float(i % 100) / 100 * 2 * .pi) : 0 }
    try AVAudioFile(forWriting: tone, settings: format.settings).write(from: buffer)
}
/// A small copy of one frame, as red, green and blue from 0 to 255.
func frame(_ url: URL, _ t: Double) async throws -> [Double] {
    let g = AVAssetImageGenerator(asset: AVURLAsset(url: url)); g.appliesPreferredTrackTransform = true
    g.requestedTimeToleranceBefore = .zero; g.requestedTimeToleranceAfter = .zero
    let image = try await g.image(at: CMTime(seconds: t, preferredTimescale: 60000)).image
    var bytes = [UInt8](repeating: 0, count: 64 * 36 * 4)
    CGContext(data: &bytes, width: 64, height: 36, bitsPerComponent: 8, bytesPerRow: 256, space: CGColorSpace(name: CGColorSpace.itur_709)!,
              bitmapInfo: CGImageAlphaInfo.noneSkipLast.rawValue)!.draw(image, in: CGRect(x: 0, y: 0, width: 64, height: 36))
    return bytes.enumerated().filter { $0.offset % 4 != 3 }.map { Double($0.element) }
}
func apart(_ a: [Double], _ b: [Double]) -> Double { zip(a, b).reduce(0) { $0 + abs($1.0 - $1.1) } / Double(a.count) }
func mean(_ a: [Double]) -> Double { a.reduce(0, +) / Double(a.count) }
func finished(_ shots: [Shot], _ finish: Finish, _ name: String, _ k: ExportSettings = .init(height: 720)) async throws -> (URL, Double) {
    let u = out.appendingPathComponent(name + ".mp4"); try? FileManager.default.removeItem(at: u)
    try await Engine.export(shots, copies: out, to: u, settings: k, finish: finish) { _ in }
    return (u, try await AVURLAsset(url: u).loadTracks(withMediaType: .video)[0].load(.timeRange).duration.seconds)
}
let song = try await Engine.keepMusic(tone, copies: out)
do {
    ok("music is copied in, at half volume", song.loudness == 0.5 && song.title == "Test tone" && fileSize(out.appendingPathComponent(song.file).path) == fileSize(tone.path), song)
    let quiet = [shot(source, 0, 5, volume: 0), shot(second, 0, 5, volume: 0)]
    let (u, d) = try await finished(quiet, Finish(music: song), "music")
    let sound = try await AVURLAsset(url: u).loadTracks(withMediaType: .audio), end = try await sound[0].load(.timeRange).end.seconds
    ok("music doesn't change the length, and ends with the video", abs(d - 10) < 0.03 && abs(end - d) < 0.06 && sound.count == 1, (d, end, sound.count))
    let want: Float = 0.5 / Float(2).squareRoot() * 0.5
    let (one, gap, two, three) = (try await loudness(u, 0.3, 1.7), try await loudness(u, 2.2, 2.8), try await loudness(u, 3.3, 4.7), try await loudness(u, 6.3, 7.7))
    ok("music plays at half its level", abs(one - want) < want * 0.05, (one, want))
    ok("music repeats every 3 s", gap < 0.002 && abs(two - want) < want * 0.05 && abs(three - want) < want * 0.05, (gap, two, three))
    // The last repeat is loud from 9 to 10 s, in the second half of the fade.
    let (late, last) = (try await loudness(u, 9.0, 9.2), try await loudness(u, 9.85, 9.98))
    ok("music fades out over the last 2 s", abs(late - want * 0.45) < want * 0.08 && last < want * 0.12, (late, last))
    let (both, _) = try await finished([shot(source, 0, 6)], Finish(music: Music(file: song.file, title: "x", volume: 1)), "music-over-sound")
    let (alone, _) = try await finished([shot(source, 0, 6)], Finish(), "sound-only")
    let (mixed, plain, under) = (try await loudness(both, 0.3, 1.7), try await loudness(alone, 0.3, 1.7), try await loudness(both, 2.2, 2.8))
    ok("the clip's own sound is still there under music", under > 0.02 && mixed > plain, (mixed, plain, under))
    do {
        let (url, why) = (up, "a file with no sound")
        let had = try FileManager.default.contentsOfDirectory(atPath: out.path).count
        do { _ = try await Engine.keepMusic(url, copies: out); ok("\(why) isn't accepted as music", false) }
        catch { ok("\(why) isn't accepted as music, and leaves nothing behind", try FileManager.default.contentsOfDirectory(atPath: out.path).count == had, error.localizedDescription) }
    }
}
do {
    let pair = [shot(source, 0, 4), shot(second, 2, 6)]
    let (u, d) = try await finished(pair, Finish(fade: .black), "fade-black")
    let (dark, before, after) = (mean(try await frame(u, 4.0)), mean(try await frame(u, 3.5)), mean(try await frame(u, 4.5)))
    ok("fade through black keeps the length", abs(d - 8) < 0.03, d)
    ok("the picture is black at the join and whole on both sides", dark < 2 && before > 20 && after > 20, (dark, before, after))
    let half = mean(try await frame(u, 3.86)), full = mean(try await frame(source, 3.86))
    ok("the picture dims gradually", half > full * 0.2 && half < full * 0.8, (half, full))
    let hush = try await loudness(u, 3.98, 4.02), loud = try await loudness(u, 3.0, 3.6)
    ok("the sound dips with the picture", hush < loud * 0.2 && loud > 0.02, (hush, loud))
}
do {
    let pair = [shot(source, 0, 4), shot(second, 2, 6)]
    let (u, d) = try await finished(pair, Finish(fade: .crossfade), "crossfade")
    let reel = try await Engine.makeReel(pair, copies: out, finish: Finish(fade: .crossfade)), plan = Finish(fade: .crossfade).timeline(pair.map(\.duration))
    ok("a crossfade overlaps the clips by half a second", abs(d - 7.5) < 0.03 && abs(reel.duration - 7.5) < 0.001 && plan.end == 7.5, d)
    ok("the list and the player agree on where clips begin", zip(reel.starts, plan.starts).allSatisfy { abs($0 - $1) < 0.001 } && plan.starts == [0, 3.5], reel.starts)
    let (a, b, mix) = (try await frame(source, 3.76), try await frame(second, 2.26), try await frame(u, 3.76))
    let even = zip(a, b).map { ($0 + $1) / 2 }
    ok("mid-way the picture is an even mix of both clips", apart(mix, even) < 8 && apart(mix, a) > 2 * apart(mix, even) && apart(mix, b) > 2 * apart(mix, even), (apart(mix, even), apart(mix, a), apart(mix, b)))
    let (first, last) = (try await frame(u, 3.0), try await frame(u, 4.5))
    let (firstOnly, secondOnly) = (try await frame(source, 3.0), try await frame(second, 3.0))
    ok("only one clip shows outside the fade", apart(first, firstOnly) < 5 && apart(last, secondOnly) < 5, (apart(first, firstOnly), apart(last, secondOnly)))
    let (whole, _) = try await finished(pair.map { var s = $0; s.volume = 0; return s }, Finish(fade: .crossfade), "crossfade-muted")
    let silent = try await loudness(whole, 0, 7)
    ok("a muted clip stays silent through a crossfade", silent < 0.001, silent)
    let joined = try await loudness(u, 3.7, 3.8)
    ok("both clips are heard mid-way", joined > 0.01, joined)
}
do {
    // Speed, volume, an upright clip without sound and a very short one together, with music.
    let busy = [shot(source, 1, 3, speed: 0.5), shot(up, 0, 2), shot(second, 3, 3.3), shot(source, 5, 9, speed: 2, volume: 0), shot(second, 0, 2)]
    for fade in Fade.allCases {
        let finish = Finish(fade: fade, music: song), plan = finish.timeline(busy.map(\.duration))
        let (_, d) = try await finished(busy, finish, "busy-\(fade)", .init(height: 720, shape: .square, fill: fade == .black))
        ok("\(fade): mixed clips come out at the planned length", abs(d - plan.end) < 0.04, (d, plan.end))
    }
    ok("fades are shorter around a very short clip", zip(Fade.crossfade.joins(busy.map(\.duration)), [0.5, 0.1, 0.1, 0.5]).allSatisfy { abs($0 - $1) < 0.001 })
    // An upright clip in a wide frame: the wide one has to fade away at the sides, not vanish at the end.
    let (u, _) = try await finished([shot(source, 0, 4), shot(up, 0, 2)], Finish(fade: .crossfade), "crossfade-shapes", .init(height: 720, shape: .wide))
    func side(_ t: Double) async throws -> Double { let f = try await frame(u, t); return mean((0..<36).flatMap { r in f[(r * 192)..<(r * 192 + 48)] }) }
    let (full, mid, gone) = (try await side(3.4), try await side(3.76), try await side(4.2))
    ok("a wide clip fades away around an upright one", mid > full * 0.3 && mid < full * 0.7 && gone < 2, (full, mid, gone))
}
do {
    for (finish, clips) in [(Finish(music: song), 1), (Finish(fade: .black), 2), (Finish(fade: .crossfade, music: song), 2)] {
        do { _ = try await finished((0..<clips).map { shot(source, Double($0), Double($0) + 1) }, finish, "refused", .original); ok("original refuses \(finish.extras(clips: clips)!)", false) }
        catch { ok("original refuses \(finish.extras(clips: clips)!)", fileSize(out.appendingPathComponent("refused.mp4").path) == nil, error.localizedDescription) }
    }
    ok("one clip has nothing to fade into, so original is allowed", Finish(fade: .black).extras(clips: 1) == nil)
    do { _ = try await finished([shot(source, 0, 1)], Finish(music: Music(file: "gone.m4a", title: "Gone")), "missing"); ok("missing music is reported", false) }
    catch { ok("missing music is reported", error.localizedDescription.contains("Gone"), error.localizedDescription) }
}
do {
    struct Old: Codable { var shots: [Shot] }       // what earlier versions read and write
    let e = JSONEncoder(); e.outputFormatting = [.prettyPrinted, .sortedKeys]
    let list = [shot(source, 0, 4), shot(second, 1, 3, speed: 2)], before = try e.encode(Old(shots: list))
    let opened = try JSONDecoder().decode(Project.self, from: before)
    ok("an old list opens, and is saved again byte for byte", try opened.finish == Finish() && e.encode(Project(shots: opened.shots, finish: opened.finish)) == before)
    let finish = Finish(fade: .crossfade, music: song), data = try e.encode(Project(shots: list, finish: finish))
    let again = try JSONDecoder().decode(Project.self, from: data)
    ok("music and fades are saved", again.finish == finish && again.shots == list)
    ok("earlier versions still open the new list", try JSONDecoder().decode(Old.self, from: data).shots == list)
    let odd = Data(#"{"shots":[],"fade":"sparkle","music":7}"#.utf8)
    ok("unknown music or fades never cost the list", try JSONDecoder().decode(Project.self, from: odd).finish == Finish())
}
do {
    // Each tidy runs in its own folder, with dummy files whose names match the copies the app makes.
    let fm = FileManager.default
    func box(_ name: String) throws -> (URL, URL) {
        let home = out.appendingPathComponent("tidy-\(name)")
        try? fm.removeItem(at: home)
        let copies = home.appendingPathComponent("Shots")
        try fm.createDirectory(at: copies, withIntermediateDirectories: true)
        return (home, copies)
    }
    func put(_ dir: URL, _ name: String) throws { try Data([1]).write(to: dir.appendingPathComponent(name)) }
    func has(_ dir: URL, _ name: String) -> Bool { fm.fileExists(atPath: dir.appendingPathComponent(name).path) }
    func clip(_ file: String) -> Shot {
        var s = Shot(path: "/v.mp4", title: "V", start: 0, end: 1, sourceDuration: 10, sourceSize: 1)
        s.copy = SafeCopy(file: file, offset: 0, duration: 1)
        return s
    }
    func saved(_ shots: [Shot], _ music: Music? = nil) throws -> (Project, Data) {
        let p = Project(shots: shots, finish: Finish(music: music))
        return (p, try JSONEncoder().encode(p))
    }
    let marker = "highlights-empty", backup = "highlights-backup.json"
    let (empty, emptyData) = try saved([])

    let (home1, copies1) = try box("empty")
    let kept = "\(UUID().uuidString)-0-100.mov"
    try put(copies1, kept)
    let (_, previous) = try saved([clip(kept)])
    try previous.write(to: home1.appendingPathComponent(backup))
    Project.tidy(home: home1, copies: copies1, data: emptyData, project: empty)
    ok("first empty start keeps the backup, the copies and the marker",
       has(home1, backup) && has(home1, marker) && has(copies1, kept) && (try? Data(contentsOf: home1.appendingPathComponent(backup))) == previous)
    Project.tidy(home: home1, copies: copies1, data: emptyData, project: empty)
    ok("second empty start removes the backup, the marker and the copies",
       !has(home1, backup) && !has(home1, marker) && !has(copies1, kept))

    let (home2, copies2) = try box("recount")
    let again = "\(UUID().uuidString)-0-100.mov"
    try put(copies2, again)
    let (reel, reelData) = try saved([clip(again)])
    try reelData.write(to: home2.appendingPathComponent(backup))
    Project.tidy(home: home2, copies: copies2, data: emptyData, project: empty)
    Project.tidy(home: home2, copies: copies2, data: reelData, project: reel)
    Project.tidy(home: home2, copies: copies2, data: emptyData, project: empty)
    ok("a non-empty start between two empty ones starts the count again",
       has(home2, marker) && has(copies2, again) && (try? Data(contentsOf: home2.appendingPathComponent(backup))) == reelData)

    let (home3, copies3) = try box("music")
    let tune = "music-\(UUID().uuidString).m4a", onlyBackup = "\(UUID().uuidString)-0-100.mov"
    try put(copies3, tune); try put(copies3, onlyBackup)
    let (_, oldReel) = try saved([clip(onlyBackup)])
    try oldReel.write(to: home3.appendingPathComponent(backup))
    let (quiet, quietData) = try saved([], Music(file: tune, title: "Song", volume: nil))
    Project.tidy(home: home3, copies: copies3, data: quietData, project: quiet)
    Project.tidy(home: home3, copies: copies3, data: quietData, project: quiet)
    ok("music named by an empty list stays", has(copies3, tune) && !has(copies3, onlyBackup))

    let (home4, copies4) = try box("unreadable")
    let broken = "\(UUID().uuidString)-0-100.mov", orphan = "\(UUID().uuidString)-1-100.mov"
    let other = "\(UUID().uuidString)-2-100.mov", foreign = "notes.txt"
    try put(copies4, broken); try put(copies4, orphan); try put(copies4, other); try put(copies4, foreign)
    let (_, brokenData) = try saved([clip(broken)])
    let text = String(decoding: brokenData, as: UTF8.self)
    // Cut off after the copy's name, so the file is not JSON anymore but the name is still there.
    try Data(text[..<text.range(of: broken)!.upperBound].utf8).write(to: home4.appendingPathComponent("highlights-unreadable-1.json"))
    let (one, oneData) = try saved([clip(other)])
    Project.tidy(home: home4, copies: copies4, data: oneData, project: one)
    ok("a copy named only by a broken list stays through a normal start",
       has(copies4, broken) && has(copies4, other) && has(copies4, foreign) && !has(copies4, orphan))
    try put(home4, marker)      // as if an empty start came before the list was damaged
    for _ in 0..<3 { Project.tidy(home: home4, copies: copies4, data: emptyData, project: empty) }
    ok("next to a broken list an empty one never counts: backup and copies stay, the marker goes",
       has(copies4, broken) && has(copies4, foreign) && has(copies4, other) && !has(home4, marker)
       && (try? Data(contentsOf: home4.appendingPathComponent(backup))) == oneData)

    do { _ = try JSONDecoder().decode(Project.self, from: Data(#"{"fade":"black"}"#.utf8)); ok("a list without shots throws", false) }
    catch { ok("a list without shots throws", true) }
}
