// Checks the trim strip's sound levels, and the rules for finding missing footage again.
// Usage: trim <folder with "Short moment 1.mp4" (10 s) and "Short moment 2.mp4"> <empty output folder>
// Compile with Sources/Engine.swift, Sources/Waveform.swift and Sources/Relink.swift.
import AVFoundation
import QuartzCore
setvbuf(stdout, nil, _IONBF, 0)
let clips = URL(fileURLWithPath: CommandLine.arguments[1]), out = URL(fileURLWithPath: CommandLine.arguments[2])
let source = clips.appendingPathComponent("Short moment 1.mp4"), fm = FileManager.default
var passed = 0, failed = 0
func ok(_ name: String, _ pass: Bool, _ detail: Any = "") {
    if pass { passed += 1 } else { failed += 1 }
    print(pass ? "PASS" : "FAIL", name, detail)
}
func fresh(_ name: String) -> URL { let u = out.appendingPathComponent(name); try? fm.removeItem(at: u); return u }
func export(_ asset: AVAsset, _ name: String, _ type: AVFileType) async throws -> URL {
    let u = fresh(name)
    try await AVAssetExportSession(asset: asset, presetName: AVAssetExportPresetPassthrough)!.export(to: u, as: type)
    return u
}

// MARK: Sound levels
// A minute with beeps that start at 2.5 s and every 10 s after that, half a second each, at 0.8, 0.4, 0.2 of full level in turn.
func height(_ beep: Int) -> Float { [0.8, 0.4, 0.2][beep % 3] }
func beeps(_ name: String, minutes: Int, rate: Double, channels: UInt32) throws -> URL {
    let u = fresh(name), format = AVAudioFormat(standardFormatWithSampleRate: rate, channels: channels)!
    let file = try AVAudioFile(forWriting: u, settings: [AVFormatIDKey: kAudioFormatMPEG4AAC, AVSampleRateKey: rate, AVNumberOfChannelsKey: channels])
    let buffer = AVAudioPCMBuffer(pcmFormat: format, frameCapacity: AVAudioFrameCount(60 * rate))!
    buffer.frameLength = buffer.frameCapacity
    for i in 0..<Int(buffer.frameLength) {
        let t = Double(i) / rate, beep = Int(t / 10), inside = t - Double(beep) * 10
        let v = inside >= 2.5 && inside < 3 ? height(beep) * Float(sin(2 * .pi * 1000 * t)) : 0
        for c in 0..<Int(channels) { buffer.floatChannelData![c][i] = v }
    }
    for _ in 0..<minutes { try file.write(from: buffer) }
    return u
}
let minute = try beeps("beeps.m4a", minutes: 1, rate: 44100, channels: 2)
/// The levels between two times, put together from the blocks.
func levels(_ from: SoundLevels, _ url: URL, _ a: Double, _ b: Double) async throws -> [Float]? {
    guard let blocks = try await from.levels(url, SoundLevels.blocks(from: a, to: b)) else { return nil }
    return (Int(a * 400)..<Int(b * 400)).map { blocks[$0 / SoundLevels.count]![$0 % SoundLevels.count] }
}
func edges(_ list: [Float], from: Double, above: Float) -> (Double, Double)? {
    guard let a = list.firstIndex(where: { $0 > above }), let b = list.lastIndex(where: { $0 > above }) else { return nil }
    return (from + Double(a) / 400, from + Double(b + 1) / 400)
}
do {
    let reader = SoundLevels()
    for beep in 0..<6 {
        let at = Double(beep) * 10, list = try await levels(reader, minute, at, at + 10)!
        let e = edges(list, from: at, above: height(beep) / 2), top = Array(list[1040..<1160]).max()!
        ok("beep \(beep + 1) is at the right time", e.map { abs($0.0 - at - 2.5) < 0.02 && abs($0.1 - at - 3) < 0.02 } ?? false, e as Any)
        ok("beep \(beep + 1) has the right height", abs(top - height(beep)) < 0.05, top)
        ok("silence around beep \(beep + 1) is flat", list[0..<960].max()! < 0.01 && list[1240...].max()! < 0.01)
    }
    let one = await reader.reads
    _ = try await levels(reader, minute, 0, 50); let two = await reader.reads
    ok("known sound isn't read again", one == two, two)
    // Entering in the middle gives what reading from the start gives.
    let middle = try await levels(SoundLevels(), minute, 32, 34)!, whole = try await levels(reader, minute, 32, 34)!
    ok("a read that begins in the middle agrees", zip(middle, whole).allSatisfy { abs($0 - $1) < 0.02 }, zip(middle, whole).map { abs($0 - $1) }.max()!)
    let past = try await levels(reader, minute, 56, 90)!
    ok("after the end there is silence", past.count == 34 * 400 && past[1700...].max()! < 0.01)

    let small = SoundLevels(limit: 4)
    for i in 0..<6 { _ = try await small.levels(minute, i...i) }
    let kept = await small.cached; ok("the cache stays within its limit", kept <= 4, kept)
}
// No sound at all, and sound that starts late.
do {
    let film = AVURLAsset(url: source), picture = try await film.loadTracks(withMediaType: .video)[0]
    let c = AVMutableComposition(), v = c.addMutableTrack(withMediaType: .video, preferredTrackID: 1)!
    try v.insertTimeRange(CMTimeRange(start: .zero, duration: cm(9)), of: picture, at: .zero)
    let silent = try await export(c, "silent.mov", .mov)
    let none = try await SoundLevels().levels(silent, 0...1)
    ok("a video without sound has no levels", none == nil)
    let a = c.addMutableTrack(withMediaType: .audio, preferredTrackID: 2)!
    try a.insertTimeRange(CMTimeRange(start: .zero, duration: cm(5)), of: try await AVURLAsset(url: minute).loadTracks(withMediaType: .audio)[0], at: cm(3))
    let late = try await export(c, "late.mov", .mov)
    let list = try await levels(SoundLevels(), late, 0, 9)!, e = edges(list, from: 0, above: 0.4)
    ok("sound that starts late keeps its place", e.map { abs($0.0 - 5.5) < 0.03 && abs($0.1 - 6) < 0.03 } ?? false, e as Any)
    let gone = try? await SoundLevels().levels(out.appendingPathComponent("nothing.mp4"), 0...1)
    ok("a file that is gone gives nothing", gone == nil)
}
// Three hours: the strip must not depend on how long the video is.
do {
    let long = try beeps("three hours.m4a", minutes: 180, rate: 22050, channels: 1), length = try await AVURLAsset(url: long).load(.duration).seconds
    let reader = SoundLevels(), begin = Date()
    let list = try await levels(reader, long, 6000, 6030)!, took = Date().timeIntervalSince(begin)
    let e = edges(Array(list[0..<4000]), from: 6000, above: 0.4)
    ok("30 s in the middle of three hours is quick", length > 10790 && took < 1.5, String(format: "%.0f ms", took * 1000))
    ok("and at the right time", e.map { abs($0.0 - 6002.5) < 0.05 } ?? false, e as Any)
    let wide = Date(); _ = try await levels(reader, long, 5000, 5240); print("     four minutes took", String(format: "%.0f ms", Date().timeIntervalSince(wide) * 1000))

    let film = clips.appendingPathComponent("Long match.mp4")
    if fm.fileExists(atPath: film.path) {
        let first = Date(); _ = try await SoundLevels().levels(film, SoundLevels.blocks(from: 800, to: 830))
        print("     30 s in the middle of Long match took", String(format: "%.0f ms", Date().timeIntervalSince(first) * 1000))
    }

    let stopped = SoundLevels(limit: 2000), task = Task { try await stopped.levels(long, 0...1300) }
    try await Task.sleep(for: .milliseconds(50)); task.cancel(); let asked = Date()
    let result = await task.result, wait = Date().timeIntervalSince(asked)
    var cancelled = false; if case .failure(let e) = result { cancelled = e is CancellationError }
    ok("a read that is no longer needed stops at once", cancelled && wait < 0.5, String(format: "%.0f ms", wait * 1000))
}
// The drawing: every bar where the strip shows that time, at any zoom.
do {
    let blocks = try await SoundLevels().levels(minute, 0...7)!, size = CGSize(width: 900, height: 26)
    func bars(_ origin: Double, _ span: Double, down: Bool = false) -> [CGRect] {
        var r: [CGRect] = [], p: [CGPoint] = []
        Waveform.path(blocks, origin: origin, span: span, size: size, down: down).applyWithBlock { e in
            switch e.pointee.type {
            case .moveToPoint: p = [e.pointee.points[0]]
            case .addLineToPoint: p.append(e.pointee.points[0])
            case .closeSubpath: r.append(CGRect(x: p[0].x, y: p[0].y, width: p[2].x - p[0].x, height: p[2].y - p[0].y))
            default: break
            }
        }
        return r
    }
    for (origin, span) in [(0.0, 60.0), (1.3, 30.0), (0.7, 10.0), (2.1, 1.0)] {
        let all = bars(origin, span), loud = all.filter { $0.height > 10 }.first!, pitch = all[1].minX - all[0].minX
        let x = (2.5 - origin) / span * 900
        ok("at \(span) s the first beep is drawn at its time", loud.minX <= x + 1 && loud.maxX >= x - pitch && pitch >= 3 && pitch < 6.01, "\(loud.minX) for \(x), a bar every \(pitch)")
    }
    let a = bars(10, 20), b = bars(10.05, 20), moved = a[8].minX - b.first { abs($0.minX - (a[8].minX - 2.25)) < 0.01 }.map(\.minX)!
    ok("scrolling moves the bars and doesn't reshape them", abs(moved - 2.25) < 0.01, moved)
    let up = bars(0, 60), down = bars(0, 60, down: true)
    ok("on iPhone the bars stand on the same edge", zip(up, down).allSatisfy { abs($0.minY - (26 - $1.maxY)) < 0.01 && $0.maxY <= 26 && $1.minY >= 0 })
    let begin = Date(); for i in 0..<100 { _ = Waveform.path(blocks, origin: Double(i) * 0.01, span: 60, size: size, down: false) }
    print("     one drawing takes", String(format: "%.2f ms", Date().timeIntervalSince(begin) * 10))
}

// MARK: Finding missing footage
let size = fileSize(source.path)!, found = try await Footage.read(source)
func lost(_ path: String = "/gone/match.mp4", _ a: Double = 1, _ b: Double = 4, length: Double = found.duration, size: Int64 = size) -> Shot {
    Shot(path: path, title: "match", start: a, end: b, sourceDuration: length, sourceSize: size)
}
func isUnsure(_ f: Relink.Fit) -> Bool { if case .unsure = f { return true }; return false }
func isDifferent(_ f: Relink.Fit) -> Bool { if case .different = f { return true }; return false }
do {
    var other = found
    ok("the same size and length is the same video", Relink.fit(found, for: [lost()], picture: nil) == .same, found)
    other.size += 1
    ok("another size, but the same length and picture, fits", Relink.fit(other, for: [lost()], picture: found.picture) == .same)
    ok("without a known picture it asks", isUnsure(Relink.fit(other, for: [lost()], picture: nil)))
    let odd = Relink.fit(other, for: [lost()], picture: CGSize(width: 640, height: 360))
    ok("another picture size asks", isUnsure(odd), odd)
    other.duration += 0.5; ok("a slightly different length asks", isUnsure(Relink.fit(other, for: [lost()], picture: found.picture)))
    other.duration += 60; let no = Relink.fit(other, for: [lost()], picture: found.picture); ok("another length is refused", isDifferent(no), no)
    other = found; other.duration += 60; ok("the size alone isn't enough", isDifferent(Relink.fit(other, for: [lost()], picture: nil)))
    other = found; other.duration -= 0.9; ok("a video that ends before a clip begins is refused", isDifferent(Relink.fit(other, for: [lost("/gone/match.mp4", 9.5, 9.9, length: found.duration)], picture: nil)), other.duration)
    do { _ = try await Footage.read(minute); ok("sound without a picture can't be used", false) } catch { ok("sound without a picture can't be used", true) }

    let a = lost(), b = lost("/gone/match.mp4", 6, 9), c = lost("/gone/other.mp4"), d = lost("/gone/match.mp4", size: 5), e = lost()
    let family = Relink.family(of: a, in: [a, b, c, d, e], missing: [a.id, b.id, c.id, d.id])
    ok("only missing clips of the same original go together", family.map(\.id) == [a.id, b.id])
    var short = found; short.duration = 8.9
    let new = Relink.apply(short, to: [a.id, b.id], in: [a, b, c])
    ok("their times are kept, inside the new video", new[0].start == 1 && new[0].end == 4 && new[1].start == 6 && new[1].end == 8.9 && new[2] == c)
    ok("they point at the new video", new[0].path == source.path && new[0].sourceSize == size && new[0].sourceDuration == 8.9)
    let json = try JSONSerialization.jsonObject(with: JSONEncoder().encode(new[0])) as! [String: Any]
    ok("nothing new is written to the list", Set(json.keys) == ["id", "path", "title", "start", "end", "sourceDuration", "sourceSize"], json.keys.sorted())
}
// Moved for real, with copies made as the app does.
do {
    let place = fresh("moved"), copies = fresh("copies"); try fm.createDirectory(at: place, withIntermediateDirectories: true)
    let same = place.appendingPathComponent("match.mp4"), renamed = place.appendingPathComponent("renamed.mp4")
    try fm.copyItem(at: source, to: same); try fm.copyItem(at: source, to: renamed)
    let list = [lost(), lost("/gone/match.mp4", 5, 8), lost("/gone/unknown.mp4")], ids = Set(list.map(\.id))
    let fixed = await Relink.automatic(list, missing: ids, videos: [renamed, same])
    ok("the same name and size in the folder is found by itself", fixed?.map(\.path) == [same.path, same.path, "/gone/unknown.mp4"] && fixed?.map(\.id) == list.map(\.id), fixed?.map(\.path) as Any)
    let nothing = await Relink.automatic(list, missing: ids, videos: [renamed]); ok("another name isn't guessed", nothing == nil)
    let other = place.appendingPathComponent("unknown.mp4"); try fm.copyItem(at: clips.appendingPathComponent("Short moment 2.mp4"), to: other)
    let wrong = await Relink.automatic(list, missing: ids, videos: [other]); ok("the same name with another size isn't used", wrong == nil)

    let linked = Relink.apply(try await Footage.read(renamed), to: ids, in: list)
    let before = Engine.locations(list, copies: copies, checkBackups: true), after = Engine.locations(linked, copies: copies, checkBackups: true)
    ok("the clips are found again", before.found.isEmpty && after.found.count == 3 && after.safe.isEmpty)
    var safe = linked[0]; safe.copy = try await Engine.makeCopy(safe, copies: copies)
    ok("and can be secured again", safe.copy?.covers(safe) == true && Engine.locations([safe], copies: copies, checkBackups: true).safe == [safe.id])
    let known = await Relink.picture(of: safe, in: [linked[1], safe], copies: copies)
    ok("a safe copy tells the picture size", known == found.picture, known as Any)
    do { _ = try await Engine.makeReel(list, copies: copies); ok("a reel with missing clips is refused", false) } catch {
        ok("a reel with missing clips says what to do", error.localizedDescription.contains("match") && error.localizedDescription.contains("Find video"), error.localizedDescription) }
}
print("\(passed) passed, \(failed) failed")
exit(failed == 0 ? 0 : 1)
