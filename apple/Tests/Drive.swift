// Test build only: sends real key, pinch and mouse events through the app and checks what happened.
import AppKit
import AVFoundation
import SwiftUI

/// The app's own window, also while it is hidden or minimized.
@MainActor func mainWindow() -> NSWindow? { NSApp.windows.first { $0.styleMask.contains(.titled) && $0.styleMask.contains(.miniaturizable) && !($0 is NSPanel) } }

@MainActor func drive(_ m: Model) {
    guard let log = ProcessInfo.processInfo.environment["DRIVE_LOG"] else { return }
    var lines: [String] = []
    func ok(_ name: String, _ pass: Bool, _ detail: Any = "") {
        lines.append("\(pass ? "PASS" : "FAIL")  \(name)  \(detail)")
        try? lines.joined(separator: "\n").write(toFile: log, atomically: true, encoding: .utf8)
    }
    func wait(_ s: Double = 0.25) async { try? await Task.sleep(for: .seconds(s)) }
    /// Waits for something that takes longer on a busy Mac, up to ten seconds.
    func until(_ done: () -> Bool) async { for _ in 0..<100 where !done() { await wait(0.1) } }
    func key(_ c: String, _ code: UInt16 = 0, _ f: NSEvent.ModifierFlags = [], pause: Double = 0.25) async {
        guard let w = mainWindow() else { return ok("The app has a window for \(c)", false) }
        for t in [NSEvent.EventType.keyDown, .keyUp] {
            NSApp.postEvent(NSEvent.keyEvent(with: t, location: .zero, modifierFlags: f, timestamp: ProcessInfo.processInfo.systemUptime,
                windowNumber: w.windowNumber, context: nil, characters: c, charactersIgnoringModifiers: c, isARepeat: false, keyCode: code)!, atStart: false)
        }
        await wait(pause)
    }
    func near(_ a: Double, _ b: Double, _ e: Double = 0.011) -> Bool { abs(a - b) < e }
    Task {
        for _ in 0..<40 where m.videos.isEmpty { await wait() }
        guard !m.videos.isEmpty else { ok("Match videos are listed", false); lines.append("DONE"); ok("stopped", false); return }
        await wait(1)
        await until { mainWindow() != nil }
        guard let w = mainWindow() else { ok("The app has a window", false); lines.append("DONE"); ok("stopped", false); return }
        let long = m.videos.first { $0.url.path.contains("Long") }!.url
        m.show(.video(long)); await wait(1.5)
        m.seek(360); await wait()
        var t = m.head.time
        ok("default step is 0.25 s", m.jump == 0.25, m.jump)
        await key("\u{F703}", 124); ok("Right arrow +0.25", near(m.head.time, t + 0.25), m.head.time)
        await key("\u{F702}", 123); ok("Left arrow -0.25", near(m.head.time, t), m.head.time)
        m.jump = 2; await key("\u{F703}", 124); ok("Right arrow after changing step to 2 s", near(m.head.time, t + 2), m.head.time); m.jump = 0.25
        t = m.head.time
        await key("\u{F703}", 124, .shift); ok("Shift-Right one frame", near(m.head.time, t + 0.02, 0.005), m.head.time - t)
        await key("\u{F702}", 123, .shift); ok("Shift-Left one frame", near(m.head.time, t, 0.005), m.head.time - t)
        await key("."); ok(". one frame", near(m.head.time, t + 0.02, 0.005), m.head.time - t)
        await key(","); ok(", one frame back", near(m.head.time, t, 0.005), m.head.time - t)
        await key("l"); ok("L +5", near(m.head.time, t + 5), m.head.time - t)
        await key("j"); ok("J -5", near(m.head.time, t), m.head.time - t)
        await key(" ", 49, pause: 1); ok("Space plays", m.head.playing && m.head.time > t + 0.3, m.head.time - t)
        await key(" ", 49); ok("Space pauses", !m.head.playing)
        await key("["); ok("[ slower", m.rate == 0.75, m.rate)
        await key("]"); await key("]"); ok("] faster", m.rate == 1.25, m.rate); await key("[")
        // The speeds take a quarter of the time and need nothing else, so they run in a copy of their own.
        let speeds = ProcessInfo.processInfo.environment["DRIVE_PART"] == "speeds"
        for r in speeds ? Model.rates : [] {
            m.setRate(r); m.seek(400); await wait(); let a = m.head.time
            await key(" ", 49, pause: 0.6); let b = m.head.time, c = Date(); await wait(1.2)
            let got = (m.head.time - b) / Date().timeIntervalSince(c); await key(" ", 49)
            ok("plays at \(r)x", a == 400 || near(a, 400) ? abs(got - Double(r)) < 0.12 * Double(r) + 0.03 : false, String(format: "measured %.2fx", got))
        }
        if speeds { lines.append("DONE"); ok("speeds finished", true); return }
        m.setRate(1); m.seek(360); await wait()
        m.togglePlay(); await wait(0.5); let g0 = m.head.time; await key("g")
        ok("G adds the last 8 s, still playing", m.head.playing && (m.shots.last.map { near($0.end, g0, 0.1) && near($0.duration, 8, 0.03) } ?? false), m.shots.last?.duration as Any)
        await key(" ", 49); await key("z", 6, .command); ok("Undo takes a grabbed shot back", m.shots.isEmpty)
        m.seek(0.5); await wait(); await key("g"); ok("G waits until there is something to add", m.shots.isEmpty)
        m.seek(3); await wait(); await key("g"); ok("G never adds footage not yet watched", m.shots.last.map { $0.start == 0 && near($0.end, 3) } ?? false, m.shots.last as Any)
        m.seek(354); await wait(); m.setSelection(354, 362)
        m.show(.reel); await wait(0.5); m.show(.shot(m.shots[0].id)); await wait(0.5); m.close(); await wait(0.8); ok("An unfinished selection survives a look elsewhere", m.selection.map { near($0.lowerBound, 354) && near($0.upperBound, 362) } ?? false, m.selection as Any)
        m.undo(); ok("No error was shown on the way", m.error == nil && m.shots.isEmpty, m.error as Any)
        m.seek(356); await wait(); await key("i"); ok("I sets start", m.selection.map { near($0.lowerBound, 356) } ?? false, m.selection as Any)
        m.seek(358); await wait(); await key("o"); ok("O sets end", m.selection.map { near($0.upperBound, 358) } ?? false, m.selection as Any)
        await key("p", pause: 1); let mid = m.head.playing; await wait(2); ok("P previews and stops at the end", mid && !m.head.playing && near(m.head.time, 358, 0.03), m.head.time)
        let s0 = m.stripSpan
        await key("="); ok("+ zooms in", m.stripSpan == s0 / 2, m.stripSpan)
        await key("-"); ok("- zooms out", m.stripSpan == s0, m.stripSpan)
        // Pinch over the trim strip.
        let at = NSPoint(x: 271 + (w.contentView!.bounds.width - 271) / 2, y: 247)
        func pinch(_ steps: [(Double, Int64)]) async {
            for (v, phase) in steps {
                let c = CGEvent(source: nil)!
                c.type = CGEventType(rawValue: 29)!
                c.setIntegerValueField(CGEventField(rawValue: 110)!, value: 8)
                c.setDoubleValueField(CGEventField(rawValue: 113)!, value: v)
                c.setIntegerValueField(CGEventField(rawValue: 132)!, value: phase)
                let g = w.convertPoint(toScreen: at)
                c.location = CGPoint(x: g.x, y: NSScreen.screens[0].frame.height - g.y)
                c.setIntegerValueField(CGEventField(rawValue: 51)!, value: Int64(w.windowNumber))
                c.setIntegerValueField(CGEventField(rawValue: 91)!, value: Int64(w.windowNumber))
                c.setIntegerValueField(CGEventField(rawValue: 92)!, value: Int64(w.windowNumber))
                if let f = dlsym(UnsafeMutableRawPointer(bitPattern: -2), "CGEventSetWindowLocation") {
                    unsafeBitCast(f, to: (@convention(c) (CGEvent, CGPoint) -> Void).self)(c, at)
                }
                let e = NSEvent(cgEvent: c)!
                if phase == 1 { lines.append("      pinch event type \(e.type.rawValue) window \(e.window != nil) loc \(e.locationInWindow) target \(at)") }
                NSApp.postEvent(e, atStart: false); await wait(0.05)
            }
            await wait()
        }
        let z = m.stripSpan
        await pinch([(0, 1), (0.25, 2), (0.25, 2), (0.25, 2), (0.25, 2), (0, 4)]); ok("Pinch out zooms in", m.stripSpan < z * 0.7, "\(z) to \(m.stripSpan) s")
        let z2 = m.stripSpan
        await pinch([(0, 1), (-0.2, 2), (-0.2, 2), (0, 4)]); ok("Pinch in zooms out", m.stripSpan > z2 * 1.3, "\(z2) to \(m.stripSpan) s")
        // Mouse side buttons.
        t = m.head.time
        for (b, want) in [(4, 0.25), (3, 0.0)] {
            let c = CGEvent(mouseEventSource: nil, mouseType: .otherMouseDown, mouseCursorPosition: .zero, mouseButton: CGMouseButton(rawValue: UInt32(b))!)!
            c.setIntegerValueField(.mouseEventButtonNumber, value: Int64(b))
            NSApp.postEvent(NSEvent(cgEvent: c)!, atStart: false); await wait()
            ok("Mouse side button \(b)", near(m.head.time, t + want), m.head.time - t)
        }
        await key("\r", 36); ok("Return adds", m.shots.count == 1, m.shots.count)
        await key("z", 6, .command); ok("Cmd-Z undoes", m.shots.isEmpty, m.shots.count)
        m.seek(500); await wait(); await key("g"); await until { m.shots.first?.copy != nil && m.securing.isEmpty }; ok("Footage is secured", m.securing.isEmpty && m.shots[0].copy?.covers(m.shots[0]) == true)
        m.show(.shot(m.shots[0].id)); await until { m.duration > 0 }; await wait(0.3)
        m.seek(496); await wait(); await key("s"); ok("S splits", m.shots.count == 2, m.shots.count)
        await key("\u{7F}", 51); ok("Delete removes the open shot", m.shots.count == 1 && m.showing == .video(long), m.shots.count)
        guard !m.shots.isEmpty else { ok("A clip is left to go on with", false); lines.append("DONE"); ok("stopped", false); return }
        m.show(.shot(m.shots[0].id)); await until { m.duration > 0 }; await wait(0.3); await key("\u{1B}", 53); await wait(0.6); ok("Esc returns to the same place in the match", m.showing == .video(long) && near(m.head.time, 500, 0.1), m.head.time)
        do {
            var opened = false
            let timer = Timer(timeInterval: 1.2, repeats: false) { _ in MainActor.assumeIsolated {
                opened = NSApp.modalWindow != nil; if opened { (NSApp.modalWindow as? NSSavePanel)?.cancel(nil) } } }
            RunLoop.main.add(timer, forMode: .common)
            await key("o", 31, .command, pause: 2.5); ok("Cmd-O opens its window", opened)
        }
        await key("e", 14, .command, pause: 1.5)
        if case .options(let c)? = m.export { ok("Cmd-E opens the export options", c.allowsOriginal && w.attachedSheet != nil, c.heights) } else { ok("Cmd-E opens the export options", false) }
        m.export = nil; await wait(0.8)
        // Clip speed and volume, and redo.
        let id = m.shots[0].id, was = m.shots[0].duration
        m.setPace(id, 0.5); ok("Half speed doubles the clip", near(m.shots[0].duration, was * 2) && near(m.total, was * 2), m.shots[0].duration)
        m.show(.shot(id)); await until { m.duration > 0 && m.selection != nil }; m.seek(m.selection!.lowerBound); await wait(0.5); m.togglePlay()
        let from = m.head.time; await until { m.head.time > from + 0.1 }
        let p0 = m.head.time, d0 = Date(); await wait(1.2); let slow = (m.head.time - p0) / Date().timeIntervalSince(d0); m.togglePlay()
        ok("The clip plays at half speed while trimming", abs(slow - 0.5) < 0.1, String(format: "measured %.2fx", slow))
        m.setLevel(id, 0); ok("Muting the clip mutes the preview", m.player.volume == 0 && m.shots[0].loudness == 0)
        await key("z", 6, .command); await until { m.shots[0].loudness == 1 }; ok("Undo brings the sound back", m.shots[0].loudness == 1 && m.player.volume == 1)
        await key("Z", 6, [.command, .shift]); await until { m.shots[0].loudness == 0 }; ok("Redo mutes it again", m.shots[0].loudness == 0 && !m.canRedo)
        m.show(.nothing); await wait(); m.startExport(); await wait(1.2)
        if case .options(let c)? = m.export { ok("A changed clip can't be exported untouched", !c.allowsOriginal && c.settings.height == 1080) } else { ok("A changed clip can't be exported untouched", false) }
        m.export = nil; await wait(0.8); m.undo(); m.undo(); ok("Undo restores the clip", near(m.shots[0].duration, was) && !m.shots[0].adjusted)
        // Loud moments: the sample video is louder for one second in every ten.
        m.show(.video(long)); await wait(1.2); let listen = Date(); await key("n", 45)
        for _ in 0..<80 where m.findingMoments { await wait() }
        ok("N finds loud moments", !m.moments.isEmpty && m.selection != nil && m.head.playing, "\(m.moments.count) in \(String(format: "%.1f", Date().timeIntervalSince(listen))) s")
        let first = m.selection?.lowerBound ?? 0; await key("n", 45); ok("N again moves on", (m.selection?.lowerBound ?? 0) > first + 5, m.selection as Any)
        await key("b", 11); ok("B goes back", near(m.selection?.lowerBound ?? 0, first, 0.05), m.selection as Any)
        m.selection = nil; m.show(.nothing)
        m.show(.video(long)); await wait(1.2); m.seek(700); await wait(); m.grab(); m.seek(800); await wait(0.1); m.grab(); await wait(2)
        m.undo(); let a = m.shots.last!; ok("Undo keeps footage that was already secured", a.copy?.covers(a) == true && near(a.start, 692), a.copy as Any)
        m.undo(); m.show(.nothing)
        let clips = m.videos.map(\.url).filter { $0.path.contains("Short") }.prefix(3)
        let had = m.shots.count; m.addWhole(Array(clips)); await until { m.shots.count == had + 3 }; await wait(1)
        await key("e", pause: 1.2); ok("E plays the ending", m.showing == .reel && m.head.playing && m.head.time >= m.total - m.shots.last!.duration - 3.1, "\(m.head.time) of \(m.total)")
        let i0 = m.playingShot; m.seek(m.total - 0.5); await until { m.playingShot == m.shots.count - 1 }; ok("Playing shot is highlighted", i0 != nil && m.playingShot == m.shots.count - 1, m.playingShot as Any)
        m.show(.shot(m.shots[1].id)); await wait(0.8); let u = m.shots
        for i in 1...20 { m.previewSelection(Double(i) * 0.05, 9) }
        ok("Dragging a handle doesn't save yet", m.shots == u); m.setSelection(1, 9); ok("Letting go saves once", near(m.shots[1].start, 1, 0.001) && near(m.shots[1].end, 9, 0.001)); m.undo(); ok("One undo restores the trim", m.shots == u); m.show(.nothing)
        m.show(.video(long)); await wait(1); m.seek(400); await wait(); m.markStart(); m.seek(490); await wait(); m.markEnd()
        ok("Both edges of a 90 s selection fit", m.selection.map { near($0.upperBound - $0.lowerBound, 90, 0.05) && m.stripSpan > 90 } ?? false, m.stripSpan)
        m.selection = nil; m.show(.nothing)
        await driveFinding(m, long, ok, until)
        // Music and fades for the whole reel.
        let plainTotal = m.total, clipsNow = m.shots
        let saved = { (try? String(contentsOf: m.home.appendingPathComponent("highlights.json"), encoding: .utf8)) ?? "" }
        ok("Nothing about music or fades is saved until they are used", !saved().contains("\"music\"") && !saved().contains("\"fade\""))
        m.show(.reel); await until { m.duration > 0 }; await wait(0.3); m.seek(5); await wait()
        m.setFade(.crossfade); await until { m.duration > 0 }; await wait(0.3)
        ok("A crossfade shortens the total, and the reel stays open where it was", m.total < plainTotal && near(m.duration, m.total, 0.05) && m.showing == .reel && near(m.head.time, 5, 0.05), "\(m.duration) of \(plainTotal)")
        ok("Clips begin where the player says", m.reelStarts.count == m.shots.count && m.reelStarts.indices.allSatisfy { near(m.reelStarts[$0], m.begins($0), 0.03) }, m.reelStarts)
        m.setFade(.black); ok("Fading through black keeps the total", near(m.total, plainTotal)); m.undo(); ok("Undo goes back to the crossfade", m.finish.fade == .crossfade)
        let tune = FileManager.default.temporaryDirectory.appendingPathComponent("Drive tune \(UUID().uuidString.prefix(4)).wav")
        do {
            let format = AVAudioFormat(standardFormatWithSampleRate: 44100, channels: 1)!, sound = AVAudioPCMBuffer(pcmFormat: format, frameCapacity: 88200)!
            sound.frameLength = 88200; for i in 0..<88200 { sound.floatChannelData![0][i] = 0.1 * sin(Float(i) / 16) }
            try AVAudioFile(forWriting: tune, settings: format.settings).write(from: sound)
        } catch { ok("A test tune is made", false, error) }
        m.addMusic(tune); await until { !m.addingMusic }; try? FileManager.default.removeItem(at: tune)
        await until { m.duration > 0 }; await wait(0.3)
        ok("Music is added and heard in the player", m.finish.music != nil && m.player.currentItem?.audioMix != nil && m.error == nil, m.finish.music as Any)
        m.setMusicLevel(0.25); ok("The music has its own volume", m.finish.music?.loudness == 0.25 && saved().contains("\"music\""))
        m.removeMusic(); ok("Music can be removed", m.finish.music == nil); m.undo(); ok("Undo brings the music back", m.finish.music?.loudness == 0.25); m.redo(); ok("Redo removes it again", m.finish.music == nil); m.undo()
        await until { m.duration > 0 }; await wait(0.3); ok("Several quick changes keep the place in the reel", near(m.head.time, 5, 0.05), m.head.time)
        m.show(.nothing); await wait(); m.startExport(); await until { m.export != nil }
        if case .options(let c)? = m.export { ok("Music and fades can't be exported untouched", !c.allowsOriginal && c.extras == "music and fades" && c.settings.height == 1080) } else { ok("Music and fades can't be exported untouched", false) }
        m.export = nil; await wait(0.8)
        m.removeMusic(); m.setFade(.none); await wait()
        ok("Without them the list is as before", near(m.total, plainTotal) && m.shots.map(\.id) == clipsNow.map(\.id) && !saved().contains("\"music\"") && !saved().contains("\"fade\""))
        await driveReel(m, long, ok, until)
        await driveExport(m, long, w, ok, until)
        ok("Export starts at Original", ExportChoice().settings == .original)
        ok("Export starts at 1080p when clips don't match", ExportChoice(mismatched: ["x"]).settings == ExportSettings(height: 1080))
        lines.append("DONE"); ok("ready for drag test", m.shots.count == 4, m.shots.count)
    }
}

/// Loses the footage of two clips, then finds it again. Needs no window, only the model.
@MainActor func driveFinding(_ m: Model, _ long: URL, _ ok: (String, Bool, Any) -> Void, _ until: (() -> Bool) async -> Void) async {
    let fm = FileManager.default, had = m.shots.count
    let place = m.home.appendingPathComponent("Elsewhere"), away = m.home.appendingPathComponent("Moved")
    for u in [place, away] { try? fm.createDirectory(at: u, withIntermediateDirectories: true) }
    let source = m.videos.first { $0.url.path.contains("Short") }!.url
    let original = place.appendingPathComponent("lost film.mp4"), moved = away.appendingPathComponent("renamed film.mp4")
    try? fm.copyItem(at: source, to: original)
    m.addWhole([original]); await until { m.shots.count == had + 1 && m.shots[had].copy != nil && !m.hasPendingCopies }
    m.duplicate(m.shots[had].id); await until { !m.hasPendingCopies }
    func lost() -> [Shot] { m.shots.filter { m.missing.contains($0.id) } }
    func loseCopies() { for s in m.shots { if s.path == original.path || s.path == moved.path, let c = s.copy { try? fm.removeItem(at: m.copies.appendingPathComponent(c.file)) } } }
    ok("Nothing is missing at first", m.missing.isEmpty && m.shots.count == had + 2, m.missing.count)

    try? fm.moveItem(at: original, to: moved); loseCopies()
    m.setLevel(m.shots[had].id, 0.5); await until { m.missing.count == 2 }
    ok("Clips without original or copy are marked missing", m.missing == Set(m.shots[had...].map(\.id)), m.missing.count)
    m.show(.reel); await until { m.error != nil }
    ok("Playing says which footage is missing", m.showing != .reel && m.error?.contains("lost film") == true, m.error as Any); m.error = nil
    m.show(.nothing); m.startExport(); await until { m.error != nil }
    ok("Exporting says so too, and makes nothing", m.export == nil && m.error?.contains("lost film") == true, m.error as Any); m.error = nil

    let before = m.shots
    guard before.count == had + 2, m.missing.count == 2 else { return }
    m.check(long, for: before[had].id); await until { m.search.question != nil }
    ok("A different video is refused", m.search.question?.found == nil && m.search.question != nil && m.shots == before, m.search.question?.text as Any)
    m.search.question = nil; await until { m.search.checking == nil }
    m.check(moved, for: before[had].id); await until { m.missing.isEmpty && !m.hasPendingCopies && m.shots.last?.copy != nil }
    let after = m.shots
    ok("Choosing the moved video finds both clips", after[had...].allSatisfy { $0.path == moved.path } && Array(after.prefix(had)) == Array(before.prefix(had)), m.search.question?.text as Any)
    ok("Their trim and volume are kept", zip(before, after).allSatisfy { $0.start == $1.start && $0.end == $1.end && $0.loudness == $1.loudness }, "")
    ok("The footage is secured again", after[had...].allSatisfy { s in s.copy?.covers(s) == true && s.copy.map { fm.fileExists(atPath: m.copies.appendingPathComponent($0.file).path) } == true }, "")
    m.undo(); await until { m.missing.count == 2 }
    ok("Undo goes back to the missing video", m.shots.map(\.path) == before.map(\.path) && m.missing.count == 2, m.missing.count)
    m.redo(); await until { m.missing.isEmpty && !m.hasPendingCopies }
    ok("Redo finds it again", m.shots.map(\.path) == after.map(\.path) && m.missing.isEmpty, m.missing.count)
    m.undo(); await until { m.missing.count == 2 }

    // The same name and size in the video folder needs no question.
    let home = m.folder.appendingPathComponent("lost film.mp4"), steps = m.canRedo
    try? fm.copyItem(at: moved, to: home); m.refresh(); await until { m.missing.isEmpty && !m.hasPendingCopies && m.shots[had].path == home.path }
    ok("The same video in the folder is used by itself", m.missing.isEmpty && m.shots[had...].allSatisfy { $0.path == home.path } && m.canRedo == steps, m.missing.count)
    m.remove(m.shots[had].id); m.remove(m.shots[had].id); m.toast = nil
    try? fm.removeItem(at: home); m.refresh(); await until { !m.videos.contains { $0.url.lastPathComponent == "lost film.mp4" } }
    ok("The list is as it was", m.shots.count == had && m.error == nil, m.error as Any)
}

/// Changing clips while everything plays, and finding the way back afterwards.
@MainActor func driveReel(_ m: Model, _ long: URL, _ ok: (String, Bool, Any) -> Void, _ until: (() -> Bool) async -> Void) async {
    func wait(_ s: Double = 0.4) async { try? await Task.sleep(for: .seconds(s)) }
    func ready() async { await until { m.duration > 0 }; await wait() }
    func near(_ a: Double, _ b: Double) -> Bool { abs(a - b) < 0.06 }
    func start(_ time: Double) async { m.show(.reel, at: time); await ready() }
    let before = m.shots
    guard before.count >= 3 else { return ok("There are clips to change while they play", false, before.count) }
    let one = before[0], two = before[1], place = m.begins(1) + 2

    await start(place); m.setPace(two.id, 0.5); await ready()
    ok("Changing a clip's speed keeps the highlights open at the same moment", m.showing == .reel && near(m.head.time, m.begins(1) + 4) && near(m.duration, m.total) && !m.head.playing, "\(m.head.time)")
    m.undo(); await ready(); ok("So does Undo", m.showing == .reel && near(m.head.time, place), m.head.time)
    m.setPace(one.id, 2); await ready(); ok("An earlier clip's speed doesn't move the moment", m.showing == .reel && near(m.head.time, m.begins(1) + 2) && m.begins(1) < place - 2, m.head.time)
    m.undo(); m.move(two.id, to: 0); await ready(); ok("A moved clip stays on screen, even after two quick changes", m.showing == .reel && near(m.head.time, 2) && m.playingShot == 0, m.head.time)
    m.undo(); await ready(); m.remove(two.id); await ready()
    ok("Removing the clip on screen goes on with the next", m.showing == .reel && near(m.head.time, m.begins(1)) && m.shots.count == before.count - 1, m.head.time)
    m.undo(); await ready(); m.togglePlay(); await wait(0.6); m.setLevel(two.id, 0.5); await until { m.duration > 0 && m.head.playing }
    ok("They carry on playing if they were", m.showing == .reel && m.head.playing, m.head.time)
    m.undo(); m.goHome(); ok("The clips are as before", m.shots.map(\.id) == before.map(\.id) && m.shots.map(\.duration) == before.map(\.duration), "")

    m.show(.video(long)); await ready(); m.show(.nothing); m.show(.shot(one.id)); await ready(); m.close()
    ok("Done leads back to the list of videos, not to an earlier video", m.showing == .nothing, m.showing)
    m.show(.video(long), at: 30); await ready(); m.show(.shot(one.id)); await ready(); m.close(); await ready()
    ok("And to the video if that was open", m.showing == .video(long) && near(m.head.time, 30), m.showing)
    m.goHome()

    await start(0); NotificationCenter.default.post(name: AVPlayerItem.failedToPlayToEndTimeNotification, object: m.player.currentItem); await until { m.error != nil }
    ok("Highlights that stop playing say so and stay open", m.showing == .reel && m.error?.contains("can't be played") == true, m.error as Any); m.error = nil; await wait()
    m.gaveUp(m.player.currentItem!, useless: true)
    ok("Highlights that can't be opened say so and close", m.showing == .nothing && m.error?.contains("can't be played") == true, m.error as Any); m.error = nil
    await wait()
}

/// Real exports: what shows while one runs, with the window minimized, and after it finishes or is cancelled.
@MainActor func driveExport(_ m: Model, _ long: URL, _ w: NSWindow, _ ok: (String, Bool, Any) -> Void, _ until: (() -> Bool) async -> Void) async {
    func wait(_ s: Double = 0.25) async { try? await Task.sleep(for: .seconds(s)) }
    var badge: String? { NSApp.dockTile.badgeLabel }
    func idle() -> Bool { !m.keeper.isActive && badge == nil }
    func file() -> URL? { if case .done(let url)? = m.export { return url }; return nil }
    var restarted = false
    // Opens the options and presses Export, then says yes in the save panel as Cmd-O above says no.
    func begin() async -> Bool {
        m.startExport(); await until { m.export != nil }; await wait(0.8)
        guard case .options(let choice)? = m.export else { return false }
        choice.height = 1080    // re-encoded, so that it takes a while
        var panel: NSSavePanel?, tries = 0
        let answer = Timer(timeInterval: 1.2, repeats: true) { _ in MainActor.assumeIsolated {
            guard let p = NSApp.modalWindow as? NSSavePanel else { return }
            panel = p; tries += 1
            // Never into the real Movies folder: the panel starts beside the test's own home.
            let safe = p.directoryURL.map { !$0.path.hasPrefix(NSHomeDirectory() + "/Movies") } ?? false
            if safe && tries < 3 { NSApp.stopModal(withCode: .OK) } else { p.cancel(nil) }
        } }
        RunLoop.main.add(answer, forMode: .common)
        // From a timer, not from this task: the panel must not run inside a job of the main queue.
        RunLoop.main.add(Timer(timeInterval: 0.1, repeats: false) { _ in MainActor.assumeIsolated { m.export(choice) } }, forMode: .common)
        await until { m.keeper.isActive }
        answer.invalidate(); panel?.orderOut(nil)
        return m.keeper.isActive
    }
    /// An export can take far longer than anything else here.
    func ended() async { for _ in 0..<900 where m.keeper.isActive { restarted = restarted || m.exportRestarted; await wait(0.1) } }

    let had = m.shots
    ok("Before an export nothing is kept going and the Dock has no badge", idle() && !m.exportRestarted, badge as Any)
    m.show(.video(long)); await until { m.duration > 0 }; await wait(0.5)
    m.selection = 60...180; m.addSelection(); await until { !m.hasPendingCopies }
    m.show(.nothing); m.toast = nil; await wait()
    guard m.shots.count == had.count + 1 else { return ok("There is a longer reel to export", false, m.shots.count) }

    // What happens when the Mac sleeps in the middle, without sending it to sleep.
    func trouble(asleep: Bool) async -> (Int, Bool) {
        var goes = 0
        m.keeper.begin(); defer { m.keeper.end(finished: false); m.exportProgress = nil }
        do {
            try await m.persist {
                goes += 1
                if goes > 1 { return }
                if asleep { NSWorkspace.shared.notificationCenter.post(name: NSWorkspace.willSleepNotification, object: nil) }
                throw CocoaError(.fileWriteUnknown)
            }
            return (goes, true)
        } catch { return (goes, false) }
    }
    let slept = await trouble(asleep: true), awake = await trouble(asleep: false)
    ok("An export stopped by sleep starts again", slept == (2, true), slept)
    ok("Any other failure is reported at once", awake == (1, false), awake)

    let started = await begin()
    ok("An export starts from the save panel", started, m.error as Any)
    if started {
        await until { badge?.hasSuffix("%") == true }
        ok("While it runs it is kept going and the Dock shows the progress", m.keeper.isActive && badge?.hasSuffix("%") == true, badge as Any)
        await wait(0.8)
        let sheet = w.attachedSheet != nil, before = m.exportProgress ?? 1
        w.performMiniaturize(nil); await until { w.isMiniaturized }
        ok("The window minimizes with the export sheet open", sheet && w.isMiniaturized && m.keeper.isActive, "sheet \(sheet), minimized \(w.isMiniaturized), at \(before)")
        await until { !m.keeper.isActive || (m.exportProgress ?? 0) > before }
        ok("It goes on while minimized", w.isMiniaturized && (!m.keeper.isActive || (m.exportProgress ?? 0) > before), badge as Any)
        await ended()
        let made = file()
        // macOS opens the window again by itself when something brings the app to the front meanwhile.
        ok("It finishes while minimized and the file is there", (w.isMiniaturized || NSApp.isActive) && made.map { FileManager.default.fileExists(atPath: $0.path) } == true, "minimized \(w.isMiniaturized), \(m.error ?? made?.path ?? "no file")")
        ok("Afterwards nothing is kept going and the badge is gone", idle() && m.exportProgress == nil, badge as Any)
        if let made { try? FileManager.default.removeItem(at: made) }
    }
    w.deminiaturize(nil); await until { !w.isMiniaturized }; w.makeKeyAndOrderFront(nil)
    ok("The window is restored", !w.isMiniaturized && w.isVisible, "")
    if m.keeper.isActive { m.cancelExport(); await until { !m.keeper.isActive } }
    m.export = nil; await wait(0.8)

    if await begin() {
        await until { badge?.hasSuffix("%") == true }
        let was = m.keeper.isActive && badge?.hasSuffix("%") == true
        m.cancelExport(); await ended(); await wait()
        ok("Cancelling stops keeping it going and removes the badge", was && idle() && m.export == nil && m.exportProgress == nil && m.error == nil, m.error ?? badge ?? "")
    } else { ok("A second export starts, to be cancelled", false, m.error as Any) }
    ok("No export says it was started again", !restarted && !m.exportRestarted, "")

    m.export = nil; m.error = nil; await wait(0.8)
    m.undo(); m.toast = nil; await wait()
    ok("The clips are as before the exports", m.shots == had, m.shots.count)
}
