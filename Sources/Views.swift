import AppKit
import AVFoundation
import SwiftUI
import UniformTypeIdentifiers

let trimYellow = Color(red: 1, green: 0.8, blue: 0.2)

// MARK: Thumbnails

actor Thumbs {
    static let shared = Thumbs()
    private let cache = { let c = NSCache<NSString, NSImage>(); c.countLimit = 800; return c }()
    private var makers: [URL: AVAssetImageGenerator] = [:]

    func image(_ url: URL, at t: Double, exact: Bool) async -> NSImage? {
        let key = "\(url.path)|\(Int(t * 50))|\(exact)" as NSString
        if let i = cache.object(forKey: key) { return i }
        if makers.count > 30 { makers.removeAll() }
        let g = makers[url] ?? {
            let g = AVAssetImageGenerator(asset: AVURLAsset(url: url))
            g.appliesPreferredTrackTransform = true
            g.maximumSize = CGSize(width: 320, height: 320)
            makers[url] = g
            return g
        }()
        g.requestedTimeToleranceBefore = cm(exact ? 0.01 : 0.5); g.requestedTimeToleranceAfter = g.requestedTimeToleranceBefore
        guard let r = try? await g.image(at: cm(t)) else { return exact ? await image(url, at: t, exact: false) : nil }
        let i = NSImage(cgImage: r.image, size: .zero)
        cache.setObject(i, forKey: key)
        return i
    }
}

struct Thumb: View {
    var url: URL?
    var exact = false
    var time: Double
    @State private var image: NSImage?
    var body: some View {
        Color(white: 0.24).overlay { if let image { Image(nsImage: image).resizable().scaledToFill() } }
            .clipped()
            .task(id: "\(url?.path ?? "")|\(Int(time * 50))|\(exact)") {
                guard let url else { return }
                let i = await Thumbs.shared.image(url, at: time, exact: exact)
                if !Task.isCancelled, let i { image = i }
            }
            .accessibilityHidden(true)
    }
}

// MARK: Player

struct PlayerSurface: NSViewRepresentable {
    let player: AVPlayer
    final class Surface: NSView {
        let video = AVPlayerLayer()
        override init(frame: NSRect) {
            super.init(frame: frame)
            wantsLayer = true
            layer?.backgroundColor = .black
            layer?.addSublayer(video)
        }
        required init?(coder: NSCoder) { fatalError() }
        override func layout() {
            super.layout()
            CATransaction.begin(); CATransaction.setDisableActions(true)
            video.frame = bounds
            CATransaction.commit()
        }
    }
    func makeNSView(context: Context) -> Surface { let v = Surface(); v.video.player = player; return v }
    func updateNSView(_ v: Surface, context: Context) {}
}

/// Catches scrolling and pinching anywhere over the picture and its controls.
struct ScrollCatcher: NSViewRepresentable {
    let action: (NSEvent) -> Void
    final class Area: NSView {
        var action: ((NSEvent) -> Void)?
        private var monitor: Any?
        override func viewDidMoveToWindow() {
            super.viewDidMoveToWindow()
            if let monitor { NSEvent.removeMonitor(monitor) }
            monitor = nil
            guard window != nil else { return }
            monitor = NSEvent.addLocalMonitorForEvents(matching: [.scrollWheel, .magnify]) { [weak self] e in
                guard let self, e.window === self.window, self.bounds.contains(self.convert(e.locationInWindow, from: nil)) else { return e }
                self.action?(e)
                return nil
            }
        }
    }
    func makeNSView(context: Context) -> Area { let a = Area(); a.action = action; return a }
    func updateNSView(_ a: Area, context: Context) { a.action = action }
}

// MARK: Window

struct ContentView: View {
    @EnvironmentObject var m: Model
    var body: some View {
        VStack(spacing: 0) {
            if m.showing == .nothing {
                Home()
            } else {
                VStack(spacing: 0) {
                    TopBar()
                    Stage()
                    Controls(head: m.head)
                }.background { ScrollCatcher { $0.type == .magnify ? m.pinch($0) : m.scroll($0) } }
            }
            if !m.shots.isEmpty || m.showing != .nothing {
                Divider()
                ReelStrip().frame(height: 170)
            }
        }
        .onDrop(of: [.fileURL], isTargeted: nil) { items in droppedFiles(items) { m.addWhole($0) } }
        .overlay(alignment: .top) {
            if let t = m.toast {
                Text(t).font(.headline).padding(.horizontal, 16).padding(.vertical, 9)
                    .background(.regularMaterial, in: Capsule()).padding(.top, 84)
                    .allowsHitTesting(false)
            }
        }
        .animation(.easeOut(duration: 0.15), value: m.toast)
        .alert("Something went wrong", isPresented: Binding(get: { m.error != nil }, set: { if !$0 { m.error = nil } })) {
            Button("OK") {}
        } message: { Text(m.error ?? "") }
        .sheet(isPresented: Binding(get: { m.exportProgress != nil }, set: { _ in })) {
            VStack(alignment: .leading, spacing: 14) {
                Text("Exporting your highlights").font(.headline)
                ProgressView(value: m.exportProgress ?? 0)
                HStack {
                    Text("\(Int((m.exportProgress ?? 0) * 100))%").monospacedDigit().foregroundStyle(.secondary)
                    Spacer()
                    Button("Cancel") { m.cancelExport() }.keyboardShortcut(.cancelAction)
                }
            }.padding(20).frame(width: 360).interactiveDismissDisabled()
        }
    }
}

// MARK: Choosing a match

struct Home: View {
    @EnvironmentObject var m: Model
    var body: some View {
        VStack(alignment: .leading, spacing: 0) {
            HStack(alignment: .firstTextBaseline) {
                Text("Pick a match").font(.largeTitle.bold())
                Spacer()
                Button { chooseFolder() } label: { Label(m.folder.lastPathComponent, systemImage: "folder") }
                    .help("Choose the folder your match videos are saved in")
            }.padding(.horizontal, 24).padding(.top, 20).padding(.bottom, 14)

            if m.shots.isEmpty {
                HStack(spacing: 12) {
                    Text("Already have a highlights video? Start with it, and new shots go on the end.").foregroundStyle(.secondary)
                    Spacer()
                    if let s = m.suggested { Button("Use \(s.lastPathComponent)") { m.addWhole([s]) } }
                    Button("Choose…") { m.pickExisting() }
                }
                .padding(12).background(.quaternary.opacity(0.5), in: RoundedRectangle(cornerRadius: 10))
                .padding(.horizontal, 24).padding(.bottom, 14)
            }

            if m.videos.isEmpty {
                VStack(spacing: 12) {
                    Text("No videos in “\(m.folder.lastPathComponent)” yet").foregroundStyle(.secondary)
                    Button("Choose match folder…") { chooseFolder() }.buttonStyle(.borderedProminent)
                }.frame(maxWidth: .infinity, maxHeight: .infinity)
            } else {
                ScrollView {
                    LazyVGrid(columns: [GridItem(.adaptive(minimum: 210, maximum: 280), spacing: 18, alignment: .top)], alignment: .leading, spacing: 20) {
                        ForEach(m.videos) { MatchCard(video: $0, used: m.usedCount($0.url)) }
                    }.padding(.horizontal, 24).padding(.bottom, 20)
                }
            }
        }.frame(maxWidth: .infinity, maxHeight: .infinity)
    }

    private func chooseFolder() {
        let p = NSOpenPanel()
        p.canChooseDirectories = true; p.canChooseFiles = false; p.directoryURL = m.folder
        p.message = "Choose the folder your match videos are saved in"; p.prompt = "Use folder"
        if p.runModal() == .OK, let u = p.url { m.folder = u }
    }
}

struct MatchCard: View {
    @EnvironmentObject var m: Model
    let video: Video
    let used: Int
    @State private var length: Double?
    var body: some View {
        Button { m.show(.video(video.url)) } label: {
            VStack(alignment: .leading, spacing: 5) {
                Thumb(url: video.url, time: min(3, (length ?? 6) / 2)).aspectRatio(16 / 9, contentMode: .fit)
                    .overlay(alignment: .bottomTrailing) { if let length { Badge(clock(length)) } }
                    .overlay(alignment: .topLeading) {
                        if used > 0 { Label("\(used) added", systemImage: "checkmark").font(.caption.weight(.semibold)).foregroundStyle(.white)
                            .padding(.horizontal, 7).padding(.vertical, 3).background(.green.opacity(0.85), in: Capsule()).padding(6) }
                    }
                    .clipShape(RoundedRectangle(cornerRadius: 8))
                Text(video.name.title).font(.callout.weight(.medium)).lineLimit(2).multilineTextAlignment(.leading)
                if let c = video.name.clipLabel { Text(c).font(.caption).foregroundStyle(.secondary).monospacedDigit() }
            }.contentShape(Rectangle())
        }
        .buttonStyle(.plain).help(video.name.title)
        .contextMenu {
            Button("Add whole video to highlights") { m.addWhole([video.url]) }
            Button("Show in Finder") { NSWorkspace.shared.activateFileViewerSelecting([video.url]) }
        }
        .task(id: video.modified) { length = try? await Engine.videoDuration(video.url) }
    }
}

struct Badge: View {
    let text: String
    init(_ t: String) { text = t }
    var body: some View {
        Text(text).font(.caption.weight(.semibold)).monospacedDigit().foregroundStyle(.white)
            .padding(.horizontal, 5).padding(.vertical, 2).background(.black.opacity(0.7), in: RoundedRectangle(cornerRadius: 4)).padding(4)
    }
}

// MARK: Top bar

struct TopBar: View {
    @EnvironmentObject var m: Model
    var body: some View {
        ZStack {
            HStack {
                if m.isVideo {
                    Button { m.goHome() } label: { Label("All matches", systemImage: "chevron.left") }
                } else {
                    Button { m.close() } label: { Label("Back", systemImage: "chevron.left") }
                }
                Spacer()
            }
            Text(title).font(.headline).lineLimit(1).padding(.horizontal, 130)
        }.padding(.horizontal, 12).padding(.vertical, 8)
    }
    private var title: String {
        switch m.showing {
        case .video(let u): return ClipName(u).title
        case .shot(let id):
            guard let i = m.shots.firstIndex(where: { $0.id == id }) else { return "" }
            return "Editing shot \(i + 1) of \(m.shots.count)"
        case .reel: return "Your highlights"
        case .nothing: return ""
        }
    }
}

// MARK: Picture

struct Stage: View {
    @EnvironmentObject var m: Model
    var body: some View {
        PlayerSurface(player: m.player)
            .onTapGesture { m.togglePlay() }
            .overlay(alignment: .leading) { side(-1) }
            .overlay(alignment: .trailing) { side(1) }
    }
    private func side(_ d: Double) -> some View {
        Button { m.nudge(d) } label: {
            VStack(spacing: 3) {
                Image(systemName: d < 0 ? "chevron.left" : "chevron.right").font(.title2.bold())
                Text(m.jump.formatted() + " s").font(.caption.weight(.semibold)).monospacedDigit()
            }
            .foregroundStyle(.white).frame(width: 52, height: 76)
            .background(.black.opacity(0.55), in: RoundedRectangle(cornerRadius: 10)).contentShape(Rectangle())
        }
        .buttonStyle(.plain).buttonRepeatBehavior(.enabled).padding(10)
        .help("\(d < 0 ? "Back" : "Forward") \(m.jump.formatted()) seconds (\(d < 0 ? "←" : "→")). Hold to keep moving")
        .accessibilityLabel("\(d < 0 ? "Back" : "Forward") \(m.jump.formatted()) seconds")
    }

}

// MARK: Controls

struct Controls: View {
    @EnvironmentObject var m: Model
    @ObservedObject var head: Playhead

    var body: some View {
        VStack(spacing: 10) {
            if showsWhole {
                HStack(spacing: 12) {
                    Text(precise(head.time)).foregroundStyle(.primary)
                    Overview(head: head).frame(height: 16)
                    Text(clock(m.duration)).foregroundStyle(.secondary)
                }.monospacedDigit().font(.callout)
            }
            if m.selection != nil { TrimStrip(head: head).frame(height: 58) }
            Text(hint).font(.callout).foregroundStyle(.secondary).frame(maxWidth: .infinity)
            HStack(spacing: 10) {
                Button { m.togglePlay() } label: { Label(head.playing ? "Pause" : "Play", systemImage: head.playing ? "pause.fill" : "play.fill").frame(width: 66) }
                    .help("Space")
                Picker("Speed", selection: Binding(get: { m.rate }, set: { m.setRate($0) })) {
                    ForEach(Model.rates, id: \.self) { Text($0.formatted() + "×").tag($0) }
                }.fixedSize().help("[ slower, ] faster")
                Picker("Step", selection: $m.jump) {
                    ForEach(Model.jumps, id: \.self) { Text($0.formatted() + " s").tag($0) }
                }.fixedSize().help("How far the buttons beside the video and the ← → keys move")
                Spacer(minLength: 8)
                actions
            }.controlSize(.large).lineLimit(1)
        }
        .padding(.horizontal, 16).padding(.top, 10).padding(.bottom, 12)
    }

    /// A shot being trimmed needs only its close-up, unless it is as long as a whole reel.
    private var showsWhole: Bool { m.editing.map { $0.duration > 60 } ?? true }

    private var hint: String {
        if m.showing == .reel { return m.playingShot.map { "Shot \($0 + 1) of \(m.shots.count)" } ?? " " }
        if m.editing != nil { return "Drag the yellow edges to trim. Changes are saved as you go." }
        if m.selection != nil { return "Drag the yellow edges to fit your shot, then add it." }
        return "Watch until just after your shot, then click \(grabLabel)."
    }

    @ViewBuilder private var actions: some View {
        if let s = m.editing {
            length
            Button("Preview") { m.playSelection() }.help("P")
            Menu("More") {
                Button("Start here") { m.markStart() }
                Button("End here") { m.markEnd() }
                Button("Split here") { m.split() }
                Divider()
                Button("Remove from highlights", role: .destructive) { m.remove(s.id) }
            }.fixedSize()
            Button("Done") { m.close() }.buttonStyle(.borderedProminent).help("Esc")
        } else if m.isVideo {
            if m.selection != nil {
                length
                Button("Cancel") { m.selection = nil }.help("Esc")
                Button("End here") { m.markEnd() }.help("Ends the shot at this point (O)")
                Button("Preview") { m.playSelection() }.help("P")
                Button("Add to highlights") { m.addSelection() }.buttonStyle(.borderedProminent).help("Return")
            } else {
                Button("Start here") { m.markStart() }.help("Starts a shot at this point, so you can choose its exact length (I)")
                Button(grabLabel) { m.grab() }.buttonStyle(.borderedProminent).disabled(!m.canGrab).help("G")
            }
        }
    }

    /// Near the start of a match there are fewer than eight seconds to add.
    private var grabLabel: String {
        let n = head.time < 1 ? 8 : min(8, Int(head.time))
        return n == 1 ? "Add last second" : "Add last \(n) seconds"
    }

    @ViewBuilder private var length: some View {
        if let s = m.selection {
            Text(String(format: "%.1f s", s.upperBound - s.lowerBound)).monospacedDigit().foregroundStyle(trimYellow)
        }
    }

    private func precise(_ t: Double) -> String {
        clock(t.rounded(.down)) + String(format: ".%02d", Int(((t - t.rounded(.down)) * 100).rounded(.down)))
    }
}

/// The whole video: click anywhere to jump. Green marks shots already used.
struct Overview: View {
    @EnvironmentObject var m: Model
    @ObservedObject var head: Playhead
    var body: some View {
        GeometryReader { g in
            let w = g.size.width, d = max(m.duration, 0.01)
            ZStack(alignment: .leading) {
                Capsule().fill(.quaternary).frame(height: 6)
                ForEach(used, id: \.id) { s in
                    Capsule().fill(.green).frame(width: max(4, s.duration / d * w), height: 6).offset(x: s.start / d * w)
                }
                if let s = m.selection {
                    Capsule().fill(trimYellow).frame(width: max(4, (s.upperBound - s.lowerBound) / d * w), height: 6).offset(x: s.lowerBound / d * w)
                }
                ForEach(Array(m.reelStarts.dropFirst().enumerated()), id: \.offset) { _, t in
                    Rectangle().fill(.secondary).frame(width: 1, height: 12).offset(x: t / d * w)
                }
                Circle().fill(.white).frame(width: 13, height: 13).shadow(radius: 1).offset(x: min(head.time / d, 1) * w - 6.5)
            }
            .frame(height: g.size.height).contentShape(Rectangle())
            .gesture(DragGesture(minimumDistance: 0).onChanged { m.skip($0.location.x / w * d - head.time) })
        }
        .accessibilityElement().accessibilityLabel("Position in video").accessibilityValue(clock(head.time))
        .accessibilityAdjustableAction { m.skip($0 == .increment ? 5 : -5) }
    }
    private var used: [Shot] {
        if case .video(let u) = m.showing { return m.shots.filter { $0.path == u.path } }
        return []
    }
}

/// Close-up filmstrip with yellow handles for exact trimming.
struct TrimStrip: View {
    @EnvironmentObject var m: Model
    @ObservedObject var head: Playhead
    @State private var origin = 0.0
    @State private var drag: Handle?
    @State private var grabbed: ClosedRange<Double>?
    enum Handle { case start, end, playhead }
    private let frames = 10

    private var length: Double { max(0.1, min(m.stripSpan, m.duration)) }

    var body: some View {
        GeometryReader { g in
            let w = g.size.width, h = g.size.height
            let x = { (t: Double) in (t - origin) / length * w }
            ZStack(alignment: .topLeading) {
                HStack(spacing: 0) {
                    ForEach(0..<frames, id: \.self) { i in
                        Thumb(url: url, exact: length < 12, time: origin + (Double(i) + 0.5) / Double(frames) * length).frame(width: w / CGFloat(frames), height: h)
                    }
                }
                if let s = m.selection {
                    let a = min(max(x(s.lowerBound), 0), w), b = min(max(x(s.upperBound), 0), w)
                    Rectangle().fill(.black.opacity(0.6)).frame(width: a, height: h)
                    Rectangle().fill(.black.opacity(0.6)).frame(width: w - b, height: h).offset(x: b)
                    if b > a { Rectangle().strokeBorder(trimYellow, lineWidth: 3).frame(width: b - a, height: h).offset(x: a) }
                    if x(s.lowerBound) >= -1, x(s.lowerBound) <= w { grip.offset(x: min(a, w - 12)) }
                    if x(s.upperBound) >= 0, x(s.upperBound) <= w + 1 { grip.offset(x: max(b - 12, 0)) }
                } else { Rectangle().fill(.black.opacity(0.35)) }
                if x(head.time) >= 0, x(head.time) <= w {
                    Rectangle().fill(.white).frame(width: 2, height: h).shadow(radius: 2).offset(x: x(head.time) - 1)
                }
            }
            .clipShape(RoundedRectangle(cornerRadius: 6))
            .contentShape(Rectangle())
            .gesture(DragGesture(minimumDistance: 0).onChanged { v in
                let first = drag == nil
                if first {
                    m.player.pause()
                    grabbed = m.selection
                    let p = v.startLocation.x
                    let da = m.selection.map { abs(x($0.lowerBound) + 6 - p) } ?? .infinity
                    let db = m.selection.map { abs(x($0.upperBound) - 6 - p) } ?? .infinity
                    drag = min(da, db) > 14 ? .playhead : da <= db ? .start : .end
                }
                let t = origin + min(max(v.location.x / w, 0), 1) * length
                switch drag {
                case .start: if let s = grabbed { m.previewSelection(min(t, s.upperBound - 0.1), s.upperBound); m.skip(t - head.time) }
                case .end: if let s = grabbed { m.previewSelection(s.lowerBound, max(t, s.lowerBound + 0.1)); m.skip(t - head.time) }
                default: m.skip(t - head.time)
                }
            }.onEnded { _ in
                if drag != .playhead, let s = m.selection { m.setSelection(s.lowerBound, s.upperBound) }
                drag = nil; grabbed = nil
            })
        }
        .onChange(of: m.stripSpan) { follow(true) }
        .accessibilityElement().accessibilityLabel("Trim strip")
        .onAppear { follow(true) }
        .onChange(of: m.duration) { follow(true) }
        .onChange(of: m.showing) { follow(true) }
        .onChange(of: head.time) { follow(false) }
        .onChange(of: m.selection) { if drag == nil { follow(false) } }
    }

    private var grip: some View {
        Rectangle().fill(trimYellow).frame(width: 12, height: 54)
            .overlay { Capsule().fill(.black.opacity(0.5)).frame(width: 2, height: 18) }
    }

    /// Keep the selection or playhead in view, without moving under the mouse.
    private func follow(_ force: Bool) {
        guard drag == nil else { return }
        guard m.duration > length else { origin = 0; return }
        let span = length
        var t = head.time
        // Show both yellow edges whenever the shot being worked on fits.
        if force, let s = m.selection, s.upperBound - s.lowerBound < span, t > s.lowerBound - 0.1, t < s.upperBound + 0.1 { t = (s.lowerBound + s.upperBound) / 2 }
        if force || t < origin || t > origin + span {
            origin = min(max(0, t - (force ? span / 2 : head.playing ? span / 15 : span / 2)), m.duration - span)
        }
    }

    private var url: URL? {
        switch m.showing {
        case .video(let u): return u
        case .shot: return m.editing.flatMap { m.located[$0.id]?.url }
        default: return nil
        }
    }
}

// MARK: Highlights

struct ReelStrip: View {
    @EnvironmentObject var m: Model
    @State private var target: Int?
    @State private var lifted: UUID?        // the shot being dragged to a new place
    @State private var shift: CGFloat = 0
    private let spacing: CGFloat = 144      // card width plus gap

    var body: some View {
        VStack(spacing: 0) {
            HStack(spacing: 10) {
                Text("My highlights").font(.headline)
                if !m.shots.isEmpty { Text("\(m.shots.count) \(m.shots.count == 1 ? "shot" : "shots") · \(clock(m.total))").foregroundStyle(.secondary).monospacedDigit() }
                if !m.securing.isEmpty {
                    Label("Securing footage…", systemImage: "arrow.down.doc").font(.callout).foregroundStyle(.secondary)
                        .help("Keep the downloaded video until this finishes")
                }
                Spacer()
                Button { m.undo() } label: { Image(systemName: "arrow.uturn.backward") }.disabled(!m.canUndo).help("Undo (⌘Z)")
                    .accessibilityLabel("Undo")
                Button("Play highlights") { m.show(.reel, play: true) }.disabled(m.shots.isEmpty)
                Button("Export…") { m.export() }.disabled(m.shots.isEmpty)
            }.padding(.horizontal, 14).padding(.vertical, 9)

            ScrollViewReader { proxy in
                ScrollView(.horizontal) {
                    LazyHStack(spacing: 8) {
                        ForEach(Array(m.shots.enumerated()), id: \.element.id) { i, s in
                            card(i, s).id(s.id)
                                .offset(x: slide(i, s)).zIndex(lifted == s.id ? 1 : 0)
                                .scaleEffect(lifted == s.id ? 1.05 : 1).shadow(radius: lifted == s.id ? 8 : 0)
                                .animation(lifted == s.id ? nil : .easeOut(duration: 0.15), value: landing)
                                .highPriorityGesture(DragGesture(minimumDistance: 6, coordinateSpace: .global)
                                    .onChanged { lifted = s.id; shift = $0.translation.width }
                                    .onEnded { v in
                                        shift = v.translation.width
                                        let to = landing
                                        lifted = nil; shift = 0
                                        if let to { m.move(s.id, to: to) }
                                    })
                                .onDrop(of: [.fileURL], isTargeted: Binding(get: { target == i }, set: { target = $0 ? i : target == i ? nil : target })) { drop($0, at: i) }
                        }
                        if m.shots.isEmpty {
                            Text("Your shots appear here as you add them.").foregroundStyle(.secondary).padding(.leading, 4)
                        }
                    }.padding(.horizontal, 14).padding(.bottom, 10).frame(maxHeight: .infinity)
                }
                .onChange(of: m.shots.count) { a, b in if b > a, let l = m.shots.last { withAnimation { proxy.scrollTo(l.id, anchor: .trailing) } } }
                .onAppear { if let l = m.shots.last { proxy.scrollTo(l.id, anchor: .trailing) } }
            }
            .frame(maxWidth: .infinity, alignment: .leading)
            .onDrop(of: [.fileURL], isTargeted: nil) { drop($0, at: nil) }
        }
    }

    /// Where the dragged shot would land.
    private var landing: Int? {
        guard let from = m.shots.firstIndex(where: { $0.id == lifted }) else { return nil }
        return min(max(0, from + Int((shift / spacing).rounded())), m.shots.count - 1)
    }

    /// The dragged shot follows the mouse; the others make room for it.
    private func slide(_ i: Int, _ s: Shot) -> CGFloat {
        if s.id == lifted { return shift }
        guard let to = landing, let from = m.shots.firstIndex(where: { $0.id == lifted }) else { return 0 }
        return i > from && i <= to ? -spacing : i < from && i >= to ? spacing : 0
    }

    private func active(_ i: Int, _ s: Shot) -> Bool {
        if m.showing == .shot(s.id) { return true }
        return m.showing == .reel && m.playingShot == i
    }

    private func card(_ i: Int, _ s: Shot) -> some View {
        let r = m.located[s.id]
        return Button { m.show(.shot(s.id)) } label: {
            VStack(alignment: .leading, spacing: 4) {
                Thumb(url: r?.url, time: s.start - (r?.offset ?? 0) + min(s.duration / 2, 4))
                    .frame(width: 136, height: 76)
                    .overlay(alignment: .topLeading) { Badge("\(i + 1)") }
                    .overlay(alignment: .bottomTrailing) { Badge(s.duration < 60 ? String(format: "%.1f s", s.duration) : clock(s.duration)) }
                    .overlay { if r == nil { Label("Missing", systemImage: "exclamationmark.triangle.fill").foregroundStyle(.yellow).font(.callout) } }
                    .clipShape(RoundedRectangle(cornerRadius: 6))
                    .overlay { RoundedRectangle(cornerRadius: 6).strokeBorder(active(i, s) ? trimYellow : m.justAdded == s.id ? .green : .clear, lineWidth: 3) }
                Text(s.title).font(.caption).lineLimit(1).frame(width: 136, alignment: .leading).foregroundStyle(.secondary)
            }
            .overlay(alignment: .leading) { if target == i { Capsule().fill(trimYellow).frame(width: 3).offset(x: -6) } }
        }
        .buttonStyle(.plain).help(s.title)
        .accessibilityLabel("Shot \(i + 1), \(s.title), \(clock(s.duration))")
        .contextMenu {
            Button("Play all from here") { m.show(.reel, at: m.shots.prefix(i).reduce(0) { $0 + $1.duration }, play: true) }
            Button("Move to start") { m.move(s.id, to: 0) }.disabled(i == 0)
            Button("Move earlier") { m.move(s.id, to: i - 1) }.disabled(i == 0)
            Button("Move later") { m.move(s.id, to: i + 1) }.disabled(i == m.shots.count - 1)
            Button("Move to end") { m.move(s.id, to: m.shots.count) }.disabled(i == m.shots.count - 1)
            Divider()
            Button("Remove", role: .destructive) { m.remove(s.id) }
        }
    }

    private func drop(_ items: [NSItemProvider], at index: Int?) -> Bool {
        target = nil
        return droppedFiles(items) { m.addWhole($0, at: index) }
    }
}

@MainActor func droppedFiles(_ items: [NSItemProvider], _ done: @escaping @MainActor ([URL]) -> Void) -> Bool {
        Task { @MainActor in
            var urls: [URL] = []
            for f in items {
                if let u = await withCheckedContinuation({ (c: CheckedContinuation<URL?, Never>) in
                    _ = f.loadObject(ofClass: URL.self) { u, _ in c.resume(returning: u) }
                }) { urls.append(u) }
            }
            done(urls)
        }
        return true
}
