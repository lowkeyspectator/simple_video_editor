import AVFoundation
import Combine
import SwiftUI
#if os(macOS)
import AppKit
#else
import UIKit
#endif

struct Video: Identifiable, Equatable {
    var url: URL
    let name: ClipName
    var modified: Date
    var id: String { url.path }
    init(url: URL, modified: Date) {
        self.url = url
        self.name = ClipName(url)
        self.modified = modified
    }
    static func == (a: Video, b: Video) -> Bool { a.url == b.url && a.modified == b.modified }
}

enum Showing: Equatable { case nothing, video(URL), shot(UUID), reel }

/// Changes many times a second, so it lives apart from the rest of the state.
@MainActor final class Playhead: ObservableObject {
    @Published var time = 0.0
    @Published var playing = false
}

@MainActor final class Model: ObservableObject {
    @Published var videos: [Video] = []
    @Published var folder: URL { didSet { UserDefaults.standard.set(folder.path, forKey: "folder"); refresh() } }
    @Published private(set) var shots: [Shot] = [] {
        didSet {
            usage = shots.reduce(into: [:]) { $0[$1.path, default: 0] += 1 }
            locate()
        }
    }
    /// Music and fades, which belong to the highlights as a whole.
    @Published private(set) var finish = Finish()
    @Published private(set) var addingMusic = false
    private var usage: [String: Int] = [:]
    /// Where each shot's footage is; missing shots aren't in here. Looked up once, not on every redraw.
    @Published private(set) var located: [UUID: Resolved] = [:]
    /// Shots looked for and not found. A shot that was only just added is in neither.
    @Published private(set) var missing: Set<UUID> = []
    @Published var search = VideoSearch()
    @Published private(set) var scanning = true
    /// The shot on screen while the whole reel plays.
    @Published private(set) var playingShot: Int?
    /// Shots whose footage hasn't been copied yet.
    @Published private(set) var securing: Set<UUID> = []
    @Published private(set) var showing: Showing = .nothing
    @Published private(set) var duration = 0.0
    // Drag samples belong to the trim overlay, not every view observing Model.
    let trim = CurrentValueSubject<ClosedRange<Double>?, Never>(nil)
    var selection: ClosedRange<Double>? {
        get { trim.value }
        set {
            objectWillChange.send()
            trim.send(newValue)
        }
    }
    private(set) var currentURL: URL?
    @Published var rate: Float = 1
    /// How far the side buttons and arrow keys move, in seconds.
    @Published var jump: Double = Model.jumps.first { $0 == UserDefaults.standard.double(forKey: "jump") } ?? 0.25 {
        didSet { UserDefaults.standard.set(jump, forKey: "jump") }
    }
    nonisolated static let jumps: [Double] = [0.1, 0.25, 0.5, 1, 2, 5, 10]
    @Published var stripSpan = 30.0     // seconds shown in the trim strip
    @Published var reelStarts: [Double] = []
    @Published var exportProgress: Double? { didSet { if let exportProgress { keeper.show(exportProgress) } } }
    /// The system stopped the export while the app was away, so it started again.
    @Published private(set) var exportRestarted = false
    let keeper = KeepGoing()
    /// What the running export was asked to make.
    private(set) var exportSettings = ExportSettings.original
    @Published var error: String?
    @Published var toast: String?
    @Published var justAdded: UUID?     // marked in the strip while its message shows
    @Published var suggested: URL?
    @Published private(set) var canUndo = false
    @Published private(set) var canRedo = false
    @Published var export: ExportStage?
    /// Loud moments in the open video, once they've been looked for.
    @Published private(set) var moments: [Double] = []
    @Published private(set) var findingMoments = false
    /// Videos being copied into the app (iPhone and iPad).
    @Published var importing = 0

    let head = Playhead()
    let player = AVPlayer()
    let home: URL
    var copies: URL { home.appendingPathComponent("Shots") }
    private var file: URL { home.appendingPathComponent("highlights.json") }

    private typealias Saved = (shots: [Shot], finish: Finish)
    private var undoStack: [Saved] = [] { didSet { canUndo = !undoStack.isEmpty } }
    private var redoStack: [Saved] = [] { didSet { canRedo = !redoStack.isEmpty } }
    private var foundMoments: [URL: [Double]] = [:]
    private var momentSearch: Task<Void, Never>?
    private var offset = 0.0
    private var fps = 30.0
    private var scrollLeft = 0.0
    private var loadToken = 0
    private var stopAt: Double? {
        didSet {
            if stopAt != oldValue {
                player.currentItem?.forwardPlaybackEndTime = stopAt.map {
                    CMTime(seconds: $0, preferredTimescale: 60000)
                } ?? .invalid
            }
        }
    }
    private var seekTarget: Double?
    private var seekSlack = 0.0
    private var clockToken: Any?
    private var loading: Task<Void, Never>?
    private var locating: Task<Void, Never>?
    private var checkingCopies = false
    private var refreshing: Task<Void, Never>?
    private var seeking = false
    private var exportTask: Task<Void, Never>?
    private var preparingExport = false
    private var copyTasks: [UUID: Task<Void, Never>] = [:]
    private var copyQueue: Task<Void, Never>?       // one copy at a time
    private var made: [UUID: [SafeCopy]] = [:]      // every copy made so far, so undo can find them again
    private var bag: Set<AnyCancellable> = []

    init() {
        let fm = FileManager.default
        #if os(iOS)
        home = URL.applicationSupportDirectory.appendingPathComponent("simple_video_editor")
        folder = URL.documentsDirectory.appendingPathComponent("Videos")
        try? fm.createDirectory(at: folder, withIntermediateDirectories: true)
        try? fm.createDirectory(at: home, withIntermediateDirectories: true)
        try? AVAudioSession.sharedInstance().setCategory(.playback, mode: .moviePlayback)
        #else
        home = ProcessInfo.processInfo.environment["SIMPLE_VIDEO_EDITOR_HOME"].map { URL(fileURLWithPath: $0) }
            ?? fm.urls(for: .moviesDirectory, in: .userDomainMask)[0].appendingPathComponent("simple_video_editor")
        let downloads = fm.urls(for: .downloadsDirectory, in: .userDomainMask)[0]
        let youtube = downloads.appendingPathComponent("YouTube")
        folder = UserDefaults.standard.string(forKey: "folder").map { URL(fileURLWithPath: $0) }
            ?? (fm.fileExists(atPath: youtube.path) ? youtube : downloads)
        #endif
        loadProject()
        refresh()
        #if os(macOS)
        if shots.isEmpty { findExistingReel() }
        #endif

        observeClock()
        player.publisher(for: \.timeControlStatus).receive(on: RunLoop.main).sink { [weak self] s in
            guard let self, self.head.playing != (s != .paused) else { return }
            self.head.playing = s != .paused
            if s == .paused { self.tick(self.player.currentTime().seconds) }
        }.store(in: &bag)
        #if os(macOS)
        let active = NSApplication.didBecomeActiveNotification
        #else
        let active = UIApplication.didBecomeActiveNotification
        #endif
        NotificationCenter.default.publisher(for: active)
            .sink { [weak self] _ in MainActor.assumeIsolated { self?.refresh() } }.store(in: &bag)
    }

    private func observeClock() {
        if let clockToken { player.removeTimeObserver(clockToken) }
        // AVPlayer specifies this in media time. Keep slow-motion controls responsive.
        let interval = cm(Double(min(1, rate)) / 16)
        clockToken = player.addPeriodicTimeObserver(forInterval: interval, queue: .main) { [weak self] t in
            MainActor.assumeIsolated { self?.tick(t.seconds) }
        }
    }

    // MARK: Saving

    private func loadProject() {
        let fm = FileManager.default
        let marker = home.appendingPathComponent("highlights-empty")
        guard fm.fileExists(atPath: file.path) else {
            try? fm.removeItem(at: marker)     // missing is not an empty list, so the backup stays
            return
        }
        do {
            let data = try Data(contentsOf: file)
            let project = try JSONDecoder().decode(Project.self, from: data)
            finish = project.finish
            shots = project.shots
            #if os(iOS)
            // The app's own folder moves when the app is updated.
            shots = shots.map { s in
                var s = s
                if let r = s.path.range(of: "/Documents/Videos/") {
                    s.path = folder.appendingPathComponent(String(s.path[r.upperBound...])).path
                }
                return s
            }
            #endif
            for s in shots { if let c = s.copy { made[s.id] = [c] } }
            Project.tidy(home: home, copies: copies, data: data, project: project)
        } catch {
            try? fm.removeItem(at: marker)     // set aside, not emptied, so it must not count as an empty open
            let aside = home.appendingPathComponent("highlights-unreadable-\(Int(Date().timeIntervalSince1970)).json")
            try? fm.moveItem(at: file, to: aside)
            self.error = "Your saved highlights list couldn't be read. It was kept as \(aside.lastPathComponent) and a new list was started."
        }
    }

    private func save() {
        do {
            try FileManager.default.createDirectory(at: home, withIntermediateDirectories: true)
            let e = JSONEncoder(); e.outputFormatting = [.prettyPrinted, .sortedKeys]
            try e.encode(Project(shots: shots, finish: finish)).write(to: file, options: .atomic)
        } catch { self.error = "Couldn't save your highlights list: \(error.localizedDescription)" }
    }

    private func locate() {
        locating?.cancel()
        let list = shots, directory = copies, videos = videos.map(\.url)
        checkingCopies = !list.isEmpty
        locating = Task {
            guard !Task.isCancelled else { return }
            let result = await Task.detached(priority: .utility) {
                Engine.locations(list, copies: directory, checkBackups: true)
            }.value
            let lost = Set(list.map(\.id)).subtracting(result.found.keys)
            let mended = lost.isEmpty ? nil : await Relink.automatic(list, missing: lost, videos: videos)
            guard !Task.isCancelled else { return }
            // A repair, not an edit, so there is nothing to undo. Changing the list looks everything up again.
            if let mended { shots = mended; save(); return }
            checkingCopies = false
            if missing != lost { missing = lost }
            if located != result.found { located = result.found }
            for s in list where !result.safe.contains(s.id) && !securing.contains(s.id) && result.found[s.id] != nil {
                protect(s.id)
            }
        }
    }

    /// Waits up to ten seconds for unfinished copies.
    func finishSecuring() async -> Bool {
        for _ in 0..<100 where hasPendingCopies { try? await Task.sleep(for: .milliseconds(100)) }
        return !hasPendingCopies
    }

    var hasPendingCopies: Bool { checkingCopies || !securing.isEmpty }

    /// Keep our own copy of the footage so the download can be deleted later.
    private func protect(_ id: UUID) {
        copyTasks[id]?.cancel()
        securing.insert(id)
        let previous = copyQueue
        let task = Task { [copies] in
            defer { if !Task.isCancelled { securing.remove(id) } }
            try? await Task.sleep(for: .milliseconds(400))
            await previous?.value
            guard !Task.isCancelled, let s = shots.first(where: { $0.id == id }) else { return }
            do {
                let copy = try await Task.detached { () -> SafeCopy? in
                    if let copy = s.copy, copy.covers(s),
                       FileManager.default.fileExists(atPath: copies.appendingPathComponent(copy.file).path) {
                        return copy
                    }
                    return try await Engine.makeCopy(s, copies: copies)
                }.value
                guard !Task.isCancelled, let i = shots.firstIndex(where: { $0.id == id }) else { return }
                guard let copy else { return }
                if copy == s.copy { return }
                made[id, default: []].append(copy)
                shots[i].copy = copy
                save()
            } catch { self.error = "Couldn't keep a safe copy of “\(s.title)”. Don't delete the original video. (\(error.localizedDescription))" }
        }
        copyTasks[id] = task
        copyQueue = task
    }

    private func change(_ new: [Shot], finish added: Finish? = nil) {
        undoStack.append((shots, finish))
        if undoStack.count > 100 { undoStack.removeFirst() }
        redoStack = []
        let old = (shots, finish)
        if let added { finish = added } else { shots = new }
        save()
        if showing == .reel { replay(after: added == nil ? old : nil) }
    }

    /// Anything can be changed while the highlights play: they carry on from the same place. If the clips were
    /// changed, that is the same moment of the same clip, wherever it is now.
    private func replay(after old: Saved? = nil) {
        guard !shots.isEmpty else { return show(.nothing) }
        var place = duration > 0 ? (time: head.time, play: head.playing) : reelPlace    // may still be opening after the last change
        if let old, let i = old.finish.timeline(old.shots.map(\.duration)).starts.lastIndex(where: { $0 <= place.time + 0.01 }) {
            let was = old.shots[i], into = place.time - old.finish.timeline(old.shots.map(\.duration)).starts[i]
            if let j = shots.firstIndex(where: { $0.id == was.id }) {
                let now = shots[j]
                place.time = begins(j) + min(max(0, (was.start + into * was.pace - now.start) / now.pace), max(0, now.duration - 0.1))
            } else { place.time = begins(min(i, shots.count - 1)) }     // it was removed, so on with the next one
        }
        show(.reel, at: place.time, play: place.play)
    }
    private var reelPlace = (time: 0.0, play: false)

    func setFade(_ fade: Fade) { finishing { $0.fade = fade } }
    func setMusicLevel(_ level: Double) { finishing { $0.music?.volume = level == 1 ? nil : level } }
    func removeMusic() {
        finishing { $0.music = nil }
        say("Music removed", undo: true)
    }

    private func finishing(_ edit: (inout Finish) -> Void) {
        var new = finish
        edit(&new)
        if new != finish { change(shots, finish: new) }
    }

    func addMusic(_ url: URL) {
        guard !addingMusic else { return }
        addingMusic = true
        Task { [copies] in
            defer { addingMusic = false }
            let scoped = url.startAccessingSecurityScopedResource()
            defer { if scoped { url.stopAccessingSecurityScopedResource() } }
            do {
                var music = try await Task.detached { try await Engine.keepMusic(url, copies: copies) }.value
                if let now = finish.music { music.volume = now.volume }     // a replacement keeps the chosen level
                finishing { $0.music = music }
            } catch { fail(error) }
        }
    }

    /// Points missing clips at the video the person found.
    func relink(_ ids: Set<UUID>, to found: Footage) {
        let old = shots
        change(Relink.apply(found, to: ids, in: old))
        for (was, now) in zip(old, shots) where was.id != now.id {
            protect(now.id)
            if showing == .shot(was.id) { show(.shot(now.id)) }
        }
    }

    func undo() {
        guard let last = undoStack.popLast() else { return }
        redoStack.append((shots, finish))
        restore(last)
    }

    func redo() {
        guard let next = redoStack.popLast() else { return }
        undoStack.append((shots, finish))
        restore(next)
    }

    private func restore(_ saved: Saved) {
        // Copies made since don't count: the clips are the same ones.
        func plain(_ list: [Shot]) -> [Shot] { list.map { var s = $0; s.copy = nil; return s } }
        let old = plain(saved.shots) == plain(shots) ? nil : (shots, finish)
        finish = saved.finish
        shots = saved.shots.map { s in
            var s = s
            if s.copy?.covers(s) != true, let c = made[s.id]?.last(where: { $0.covers(s) }) { s.copy = c }
            return s
        }
        toast = nil
        save()
        for s in shots where s.copy?.covers(s) != true { protect(s.id) }
        if case .shot(let id) = showing {
            if let s = shots.first(where: { $0.id == id }) {
                selection = (s.start - offset)...(s.end - offset)
                applyClip()
            } else { close() }
        } else if showing == .reel { replay(after: old) }
    }

    // MARK: Videos

    nonisolated static let types: Set<String> = ["mp4", "mov", "m4v"]

    /// Reads the folder in the background: macOS may first ask for permission, and the window shouldn't wait for that.
    func refresh() {
        refreshing?.cancel()
        let folder = folder
        refreshing = Task.detached(priority: .userInitiated) {
            let keys: [URLResourceKey] = [.contentModificationDateKey]
            let found = (try? FileManager.default.contentsOfDirectory(at: folder, includingPropertiesForKeys: keys, options: .skipsHiddenFiles)) ?? []
            let list = found.filter { Self.types.contains($0.pathExtension.lowercased()) }
                .map { Video(url: $0, modified: (try? $0.resourceValues(forKeys: Set(keys)))?.contentModificationDate ?? .distantPast) }
                .sorted { $0.modified > $1.modified }
            await MainActor.run {
                guard !Task.isCancelled, folder == self.folder else { return }
                if self.scanning { self.scanning = false }
                guard list != self.videos else {
                    // Footage outside this folder may be back, such as on a drive that was connected again.
                    if !self.missing.isEmpty { self.locate() }
                    return
                }
                self.videos = list
                if !self.shots.isEmpty { self.locate() }
            }
        }
    }

    private func findExistingReel() {
        let fm = FileManager.default
        let roots = [fm.urls(for: .moviesDirectory, in: .userDomainMask)[0]]
        Task.detached {
            var best: (URL, Date)?
            for r in roots {
                let e = fm.enumerator(at: r, includingPropertiesForKeys: [.contentModificationDateKey], options: [.skipsHiddenFiles, .skipsPackageDescendants])
                while let u = e?.nextObject() as? URL {
                    if e!.level > 4 { e!.skipDescendants(); continue }
                    guard Model.types.contains(u.pathExtension.lowercased()), u.lastPathComponent.lowercased().contains("highlight"),
                          let d = (try? u.resourceValues(forKeys: [.contentModificationDateKey]))?.contentModificationDate else { continue }
                    if best == nil || d > best!.1 { best = (u, d) }
                }
            }
            let url = best?.0
            await MainActor.run { self.suggested = url }
        }
    }

    func usedCount(_ url: URL) -> Int { usage[url.path] ?? 0 }

    // MARK: Showing and playing

    func show(_ what: Showing, at time: Double? = nil, play: Bool = false, returning: Bool = false) {
        loadToken += 1
        loading?.cancel()
        let token = loadToken
        if justAdded != nil { toast = nil; justAdded = nil }    // it points at the strip on the screen being left
        if case .video(let u) = showing, duration > 0 { match = (u, head.time, selection) }
        if what == .nothing { match = nil }     // nothing opened from the list of videos leads back to an earlier one
        player.pause()
        stopAt = nil; seekTarget = nil; seeking = false
        showing = what
        stripSpan = 30; scrollLeft = 0
        selection = nil; duration = 0; offset = 0; reelStarts = []; currentURL = nil
        head.time = 0
        playingShot = nil
        momentSearch?.cancel(); findingMoments = false
        moments = if case .video(let u) = what { foundMoments[u] ?? [] } else { [] }
        player.volume = Float(editing?.loudness ?? 1)
        player.replaceCurrentItem(with: nil)

        switch what {
        case .nothing: return
        case .video(let url):
            loading = Task {
                do {
                    let (asset, d, f) = try await Self.open(url)
                    guard token == loadToken else { return }
                    currentURL = url
                    duration = d; fps = f
                    selection = returning ? match?.selection : d <= 60 ? 0...d : nil
                    fitStrip()
                    start(AVPlayerItem(asset: asset), at: time ?? 0, play: play)
                } catch { if token == loadToken { fail(error) } }
            }
        case .shot(let id):
            guard let s = shots.first(where: { $0.id == id }) else { return }
            loading = Task { [copies] in
                do {
                    guard let r = await Task.detached(operation: { Engine.resolve(s, copies: copies) }).value else {
                        throw EngineError.missing([s.title])
                    }
                    let (asset, d, f) = try await Self.open(r.url)
                    guard token == loadToken else { return }
                    currentURL = r.url
                    offset = r.offset
                    duration = d; fps = f
                    selection = max(0, s.start - offset)...min(d, s.end - offset)
                    fitStrip()
                    start(AVPlayerItem(asset: asset), at: time ?? s.start - offset, play: play)
                } catch { if token == loadToken { fail(error) } }
            }
        case .reel:
            let list = shots, finish = finish
            reelPlace = (time ?? 0, play)
            loading = Task {
                do {
                    let reel = try await Engine.makeReel(list, copies: copies, finish: finish)
                    guard token == loadToken else { return }
                    duration = reel.duration
                    fps = 1 / reel.video.frameDuration.seconds
                    reelStarts = reel.starts
                    let item = AVPlayerItem(asset: reel.composition)
                    if !reel.directPlayback { item.videoComposition = reel.video }
                    item.audioMix = reel.audio
                    start(item, at: time ?? 0, play: play)
                } catch { if token == loadToken { close(); fail(error) } }
            }
        }
    }

    private nonisolated static func open(_ url: URL) async throws -> (AVURLAsset, Double, Double) {
        let asset = AVURLAsset(url: url)
        guard let track = try await asset.loadTracks(withMediaType: .video).first else {
            throw EngineError.noVideo(url.lastPathComponent)
        }
        let (range, rate) = try await track.load(.timeRange, .nominalFrameRate)
        return (asset, range.end.seconds, rate > 0 ? Double(rate) : 30)
    }

    private func fail(_ e: Error) {
        error = e.localizedDescription
        if case EngineError.missing = e { locate() }    // so the clips list shows it too
    }

    private func start(_ item: AVPlayerItem, at t: Double, play: Bool) {
        item.audioTimePitchAlgorithm = .timeDomain
        // Without these, something that can't be played would stay black and say nothing.
        let failed = item.publisher(for: \.status).filter { $0 == .failed }.map { _ in true }
        let stopped = NotificationCenter.default.publisher(for: AVPlayerItem.failedToPlayToEndTimeNotification, object: item)
            .map { _ in false }
        broken = failed.merge(with: stopped).receive(on: RunLoop.main).sink { [weak self, weak item] useless in
            MainActor.assumeIsolated { if let self, let item { self.gaveUp(item, useless: useless) } }
        }
        player.replaceCurrentItem(with: item)
        if t > 0 { seek(t) } else { tick(0) }
        if play { player.playImmediately(atRate: speed) }
    }

    private var broken: AnyCancellable?

    /// A useless item will never play, so its screen closes. One that only stopped stays open: another part of it
    /// may play, or it may work without a fade.
    func gaveUp(_ item: AVPlayerItem, useless: Bool) {
        guard item === player.currentItem else { return }
        let message = switch showing {
        case .reel: "Your highlights can't be played here. You can still try to export them."
        case .shot: "This clip can't be played here."
        default: "This video can't be played here."
        }
        if useless { if isVideo { goHome() } else { close() } }
        error = message
    }

    private func tick(_ t: Double) {
        guard !seeking, duration > 0, t.isFinite else { return }
        let time = min(max(0, t), duration)
        if head.time != time { head.time = time }
        findPlaying(t)
        if let s = stopAt, t >= s - 0.0001 { stopAt = nil; player.pause(); seek(s) }
    }

    private func findPlaying(_ t: Double) {
        guard !reelStarts.isEmpty else { return }
        let i = reelStarts.lastIndex { $0 <= t + 0.01 }
        if i != playingShot { playingShot = i }
    }

    // UI samples run slower than the video. Edits use the presented time,
    // or the requested frame while an exact seek is still in flight.
    private var editTime: Double {
        guard head.playing, !seeking else { return head.time }
        let time = player.currentTime().seconds
        return time.isFinite ? min(duration, max(0, time)) : head.time
    }

    func togglePlay() {
        guard player.currentItem != nil else { return }
        if head.playing { stopAt = nil; player.pause() } else {
            if head.time >= duration - 0.05 { seek(0) }
            player.playImmediately(atRate: speed)
        }
    }

    /// The chosen playback speed, times the open clip's own.
    private var speed: Float { rate * Float(editing?.pace ?? 1) }

    private func applyClip() {
        player.volume = Float(editing?.loudness ?? 1)
        if head.playing { player.rate = speed }
    }

    func setRate(_ r: Float) {
        guard rate != r else { return }
        rate = r
        observeClock()
        if head.playing { player.rate = speed }
    }

    /// Frame-exact; while dragging, only the latest position is chased so it stays smooth.
    func seek(_ t: Double, slack: Double = 0) {
        guard player.currentItem != nil else { return }
        let t = min(max(0, t), max(0, duration - 1 / fps))
        head.time = t
        findPlaying(t)
        seekTarget = t; seekSlack = slack
        chase()
    }

    private func chase() {
        guard !seeking, let t = seekTarget else { return }
        seekTarget = nil; seeking = true
        let token = loadToken
        player.seek(to: CMTime(seconds: t + 0.0005, preferredTimescale: 60000), toleranceBefore: cm(seekSlack), toleranceAfter: cm(seekSlack)) { [weak self] _ in
            Task { @MainActor in
                guard let self, token == self.loadToken else { return }
                self.seeking = false
                self.chase()
            }
        }
    }

    /// Dragging along the whole video: close enough while moving, exact when let go.
    func scrub(to t: Double, slack: Double) { stopAt = nil; seek(t, slack: slack) }

    func skip(_ d: Double) { stopAt = nil; seek(head.time + d) }

    func nudge(_ direction: Double) {
        if jump < 1, head.playing { player.pause() }    // small moves are for finding an exact moment
        skip(direction * jump)
    }

    func step(_ frames: Int) {
        stopAt = nil
        if head.playing { player.pause() }
        seek((((head.time * fps).rounded()) + Double(frames)) / fps)
    }

    #if os(macOS)
    /// Two-finger scroll or mouse wheel: slow movement goes frame by frame, Shift goes ten times faster.
    func scroll(_ e: NSEvent) {
        guard duration > 0, e.momentumPhase.isEmpty else { return }
        if e.phase == .began { scrollLeft = 0 }
        let d = abs(e.scrollingDeltaX) > abs(e.scrollingDeltaY) ? e.scrollingDeltaX : e.scrollingDeltaY
        guard d != 0 else { return }
        // Trackpad: 4 points per frame. Mouse wheel: a notch per frame.
        scrollLeft -= e.hasPreciseScrollingDeltas ? d / 4 : (d > 0 ? 1 : -1)
        let whole = scrollLeft.rounded(.towardZero)
        guard whole != 0 else { return }
        scrollLeft -= whole
        step(Int(whole) * (e.modifierFlags.contains(.shift) ? 10 : 1))
    }
    #endif

    static let rates: [Float] = [0.25, 0.5, 0.75, 1, 1.25, 1.5, 2]
    func changeRate(_ by: Int) {
        let i = (Self.rates.firstIndex(of: rate) ?? 3) + by
        if Self.rates.indices.contains(i) { setRate(Self.rates[i]) }
    }

    #if os(macOS)
    /// Pinch out to zoom the strip in, pinch in to see more.
    func pinch(_ e: NSEvent) {
        guard duration > 0, showing != .reel else { return }
        zoom(to: min(stripSpan, duration) / max(0.2, 1 + e.magnification))
    }
    #endif

    func zoom(to span: Double) { stripSpan = min(max(1, span), max(1, min(120, duration))) }
    func zoomIn() { zoom(to: min(stripSpan, duration) / 2) }
    func zoomOut() { zoom(to: min(stripSpan, duration) * 2) }

    func playSelection() {
        guard let s = selection else { return }
        seek(s.lowerBound)
        stopAt = s.upperBound
        player.playImmediately(atRate: speed)
    }

    // MARK: Choosing the shot

    /// How much one click adds. Changeable, because what counts as a moment depends on the footage.
    @Published var quick: Double = Model.quickLengths.first { $0 == UserDefaults.standard.double(forKey: "quick") } ?? 8 {
        didSet { UserDefaults.standard.set(quick, forKey: "quick") }
    }
    nonisolated static let quickLengths: [Double] = [3, 5, 8, 10, 15, 20, 30, 60]
    private var match: (url: URL, time: Double, selection: ClosedRange<Double>?)?    // where to come back to after looking at a shot
    var isVideo: Bool { if case .video = showing { return true }; return false }

    /// Leaves a shot or the reel and goes back to the same moment in the video, with any unfinished selection.
    func close() {
        if let match { show(.video(match.url), at: match.time, returning: true) } else { show(.nothing) }
    }

    func goHome() { show(.nothing) }

    /// A close-up that leaves some room around the shot.
    private func fitStrip() {
        guard let s = selection else { return }
        let d = s.upperBound - s.lowerBound
        stripSpan = max(10, min(d * 1.8, max(30, d * 1.2)))
    }

    var editing: Shot? { if case .shot(let id) = showing { return shots.first { $0.id == id } }; return nil }
    private var canMark: Bool { duration > 0 && showing != .reel && showing != .nothing }

    /// Not used while dragging, so zooming in on one edge stays possible.
    private func keepEdgesInView() {
        if let s = selection, s.upperBound - s.lowerBound > min(stripSpan, duration) { fitStrip() }
    }

    func markStart() {
        guard canMark else { return }
        let t = editTime
        let end = selection.map { $0.upperBound > t + 0.1 ? $0.upperBound : t + quick } ?? t + quick
        setSelection(t, end)
        keepEdgesInView()
    }

    func markEnd() {
        guard canMark else { return }
        let t = editTime
        let from = selection.map { $0.lowerBound < t - 0.1 ? $0.lowerBound : t - quick } ?? t - quick
        setSelection(from, t)
        keepEdgesInView()
    }

    var canGrab: Bool { canMark && editing == nil && selection == nil && head.time >= 1 }

    /// One click: adds the last few seconds and lets the video carry on.
    func grab() {
        guard canGrab else { return }
        let end = editTime
        selection = clamp(end - quick, end)
        addSelection()
    }

    /// Inside the video, and on whole frames.
    private func clamp(_ a: Double, _ b: Double) -> ClosedRange<Double> {
        func frame(_ t: Double) -> Double { (t * fps).rounded() / fps }
        let lo = min(max(0, frame(a)), max(0, duration - 0.1))
        return lo...max(lo + 0.1, min(frame(b), duration))
    }

    /// While a handle is being dragged: shown at once, saved when it is let go.
    func previewSelection(_ a: Double, _ b: Double) {
        let range = clamp(a, b)
        if selection == nil { selection = range }
        else if selection != range { trim.send(range) }
    }

    func setSelection(_ a: Double, _ b: Double) {
        let r = clamp(a, b), lo = r.lowerBound, hi = r.upperBound
        if let s = editing, let i = shots.firstIndex(where: { $0.id == s.id }) {
            var new = shots
            new[i].start = lo + offset
            new[i].end = min(hi + offset, s.sourceDuration)
            guard new != shots else { selection = r; return }
            change(new)
            protect(s.id)
        }
        let fresh = selection == nil
        selection = lo...hi
        if fresh { fitStrip() }
    }

    // MARK: Moments

    /// Selects the next (or previous) loud moment and plays it. The first use listens to the whole video.
    func moment(_ direction: Int) {
        guard case .video(let url) = showing, duration > 0, !findingMoments else { return }
        if let known = foundMoments[url] { return jumpToMoment(in: known, direction) }
        findingMoments = true
        momentSearch = Task {
            do {
                let found = try await Task.detached(priority: .userInitiated) { try await Engine.moments(url) }.value
                foundMoments[url] = found
                guard !Task.isCancelled, showing == .video(url) else { return }
                findingMoments = false
                moments = found
                jumpToMoment(in: found, direction)
            } catch {
                guard !Task.isCancelled else { return }
                findingMoments = false
                fail(error)
            }
        }
    }

    private func jumpToMoment(in list: [Double], _ direction: Int) {
        guard !list.isEmpty else { return say("No loud moments stand out in this video") }
        // Compare with the moment itself, not the start of its clip, so repeated presses move on.
        let here = selection.map { $0.lowerBound + quick * 0.65 } ?? head.time
        let next = direction > 0 ? list.first { $0 > here + 1 } : list.last { $0 < here - 1 }
        guard let next else { return say(direction > 0 ? "No more loud moments after this" : "No loud moments before this") }
        // Most of the clip leads up to the noise: the cheer comes after the thing worth seeing.
        selection = nil
        setSelection(next - quick * 0.65, next + quick * 0.35)
        playSelection()
    }

    // MARK: Changing the reel

    static let paces: [Double] = [0.25, 0.5, 0.75, 1, 1.5, 2, 4]
    static let levels: [Double] = [0, 0.25, 0.5, 0.75, 1]

    func setPace(_ id: UUID, _ pace: Double) { adjust(id) { $0.speed = pace == 1 ? nil : pace } }
    func setLevel(_ id: UUID, _ level: Double) { adjust(id) { $0.volume = level == 1 ? nil : level } }

    private func adjust(_ id: UUID, _ edit: (inout Shot) -> Void) {
        guard let i = shots.firstIndex(where: { $0.id == id }) else { return }
        var list = shots
        edit(&list[i])
        guard list != shots else { return }
        change(list)
        if showing == .shot(id) { applyClip() }
    }

    func duplicate(_ id: UUID) {
        guard let i = shots.firstIndex(where: { $0.id == id }) else { return }
        var twin = shots[i]
        twin.id = UUID()
        var list = shots
        list.insert(twin, at: i + 1)
        change(list)
        protect(twin.id)
    }

    func addSelection() {
        guard case .video(let url) = showing, let r = selection, let size = fileSize(url.path) else { return }
        let s = Shot(path: url.path, title: ClipName(url).title, start: r.lowerBound, end: r.upperBound, sourceDuration: duration, sourceSize: size)
        change(shots + [s])
        protect(s.id)
        selection = nil
        justAdded = s.id
        say("Clip \(shots.count) added", for: 3)
    }

    func addWhole(_ urls: [URL], at index: Int? = nil) {
        let urls = matchOrder(urls.filter { Self.types.contains($0.pathExtension.lowercased()) })
        guard !urls.isEmpty else { return }
        Task {
            var new: [Shot] = [], bad: [String] = []
            for u in urls {
                if let d = try? await Engine.videoDuration(u), let size = fileSize(u.path) {
                    new.append(Shot(path: u.path, title: ClipName(u).title, start: 0, end: d, sourceDuration: d, sourceSize: size))
                } else { bad.append(u.lastPathComponent) }
            }
            if !new.isEmpty {
                var list = shots
                list.insert(contentsOf: new, at: min(index ?? list.count, list.count))
                change(list)
                new.forEach { protect($0.id) }
                say(new.count == 1 ? "Added “\(new[0].title)”" : "Added \(new.count) clips")
            }
            if !bad.isEmpty { error = "This device can't play: " + bad.joined(separator: ", ") }
        }
    }

    func remove(_ id: UUID) {
        let wasShowing = showing == .shot(id)
        change(shots.filter { $0.id != id })
        if wasShowing { close() }
        say("Clip removed", undo: true)
    }

    func move(_ id: UUID, to index: Int) {
        guard let from = shots.firstIndex(where: { $0.id == id }) else { return }
        var list = shots
        let s = list.remove(at: from)
        list.insert(s, at: max(0, min(index, list.count)))
        if list != shots { change(list) }
    }

    /// Cuts the shot in two at the playhead, e.g. to drop something from the middle of the old reel.
    func split() {
        guard let s = editing, let i = shots.firstIndex(of: s) else { return }
        let t = editTime + offset
        guard t > s.start + 0.1, t < s.end - 0.1 else { return say("Move the playhead inside the clip first") }
        var a = s, b = s
        a.end = t; b.id = UUID(); b.start = t
        var list = shots
        list.replaceSubrange(i...i, with: [a, b])
        change(list)
        protect(a.id); protect(b.id)
        selection = (a.start - offset)...(a.end - offset)
        say("Split in two")
    }

    @Published private(set) var toastUndoes = false
    func say(_ s: String, for seconds: Double = 2.5, undo: Bool = false) {
        toast = s
        toastUndoes = undo
        Task { try? await Task.sleep(for: .seconds(seconds)); if toast == s { toast = nil; justAdded = nil } }
    }

    // MARK: Export

    var total: Double { finish.timeline(shots.map(\.duration)).end }
    /// Where a clip begins in the highlights. With a crossfade that is before the last one has ended.
    func begins(_ index: Int) -> Double { finish.timeline(shots.map(\.duration)).starts[index] }

    /// Opens the export options. What the footage is decides which qualities make sense to offer.
    func startExport(fromClips: Bool = false) {
        guard !shots.isEmpty, export == nil, !preparingExport else { return }
        preparingExport = true
        exportFromClips = fromClips
        Task {
            defer { preparingExport = false }
            do {
                let reel = try await Engine.makeReel(shots, copies: copies, finish: finish)
                player.pause()
                export = .options(ExportChoice(reel))
            } catch { exportFromClips = false; fail(error) }
        }
    }
    /// The export was opened from the list of clips, so cancelling it leads back there.
    var exportFromClips = false

    func export(_ choice: ExportChoice) {
        let name = "Highlights \(Date().formatted(Date.ISO8601FormatStyle(timeZone: .current).year().month().day())).mp4"
        #if os(macOS)
        let panel = NSSavePanel()
        panel.title = "Export highlights"
        panel.nameFieldStringValue = name
        panel.allowedContentTypes = [.mpeg4Movie]
        panel.directoryURL = home.deletingLastPathComponent()   // Movies
        guard panel.runModal() == .OK, let dest = panel.url else { return }
        if shots.contains(where: { $0.path == dest.path }) {
            error = "“\(dest.lastPathComponent)” is part of your highlights, so it can't be replaced. Choose another name."
            return
        }
        #else
        // One finished video is kept at a time, until it is shared or saved.
        let place = URL.temporaryDirectory.appendingPathComponent("Export")
        try? FileManager.default.removeItem(at: place)
        try? FileManager.default.createDirectory(at: place, withIntermediateDirectories: true)
        let dest = place.appendingPathComponent(name)
        UIApplication.shared.isIdleTimerDisabled = true
        #endif
        exportSettings = choice.settings
        export = .running
        keeper.begin()
        exportProgress = 0
        exportRestarted = false
        let list = shots, copies = copies, settings = choice.settings, finish = finish
        exportTask = Task {
            var finished = false
            do {
                try await persist {
                    try await Engine.export(list, copies: copies, to: dest, settings: settings, finish: finish) { p in
                        Task { @MainActor in if self.exportProgress != nil { self.exportProgress = p } }
                    }
                }
                finished = true
                exportFromClips = false
                export = .done(dest)
            } catch {
                if !Task.isCancelled { exportFromClips = false }
                export = nil
                if !Task.isCancelled { self.error = "The export didn't finish. \(error.localizedDescription)" }
            }
            exportProgress = nil
            keeper.end(finished: finished)
            #if os(iOS)
            UIApplication.shared.isIdleTimerDisabled = false
            #endif
        }
    }

    /// iOS can take the video encoder away from an app in the background, which ends the export. That isn't
    /// a real fault, so it starts again once the app is back. The same goes for a Mac that slept meanwhile.
    /// Anything else that goes wrong is reported.
    func persist(_ work: () async throws -> Void) async throws {
        for attempt in 1... {
            keeper.wasAway = false
            do { return try await work() } catch {
                guard keeper.wasAway, attempt < 5, !Task.isCancelled else { throw error }
                await keeper.untilBack()
                try Task.checkCancellation()
                exportProgress = 0
                exportRestarted = true
                keeper.again()
            }
        }
    }

    /// Plays from just before the last shot, to check how the newest one joins on.
    func playEnding() {
        guard let last = shots.last else { return }
        show(.reel, at: max(0, total - last.duration - 3), play: true)
    }

    func cancelExport() { exportTask?.cancel() }
}
