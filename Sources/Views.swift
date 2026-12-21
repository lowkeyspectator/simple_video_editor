import AppKit
import AVFoundation
import SwiftUI
import UniformTypeIdentifiers

let trimYellow = Color(red: 1, green: 0.8, blue: 0.2)

// MARK: - Existing media infrastructure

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
    @State private var shown: URL?
    @State private var failed = false
    var body: some View {
        Color(white: 0.24).overlay {
            if let image, shown == url { Image(nsImage: image).resizable().scaledToFill() }
            else if failed { Image(systemName: "video.slash").foregroundStyle(.secondary) }
        }
            .clipped()
            .task(id: "\(url?.path ?? "")|\(Int(time * 50))|\(exact)") {
                guard let url else { return }
                let i = await Thumbs.shared.image(url, at: time, exact: exact)
                guard !Task.isCancelled else { return }
                image = i; shown = url; failed = i == nil
            }
            .accessibilityHidden(true)
    }
}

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

@MainActor private func chooseFolder(_ m: Model) {
    let p = NSOpenPanel()
    p.canChooseDirectories = true; p.canChooseFiles = false; p.directoryURL = m.folder
    p.message = "Choose the folder your match videos are saved in"; p.prompt = "Use folder"
    if p.runModal() == .OK, let u = p.url { m.folder = u }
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

// MARK: - Design

private enum Layout {
    static let inset: CGFloat = 20
    static let shelf: CGFloat = 104
    static let actions: CGFloat = 58
    static let workspace = shelf + actions
    static let transport: CGFloat = 46
    static let cardWidth: CGFloat = 136
    static let cardHeight: CGFloat = 76
    static let cardGap: CGFloat = 10
}

private func shotLength(_ seconds: Double) -> String {
    if seconds >= 60 { return clock(seconds) }
    return seconds.formatted(.number.precision(.fractionLength(1))) + " s"
}

private func shotCount(_ count: Int) -> String {
    "\(count) " + (count == 1 ? "shot" : "shots")
}

private extension View {
    @ViewBuilder
    func primaryWhen(_ prominent: Bool) -> some View {
        if prominent {
            buttonStyle(.borderedProminent)
        } else {
            buttonStyle(.bordered)
        }
    }

    func playerGlass() -> some View {
        modifier(PlayerGlass())
    }
}

private struct PlayerGlass: ViewModifier {
    @Environment(\.accessibilityReduceTransparency) private var solid

    @ViewBuilder
    func body(content: Content) -> some View {
        if solid {
            content
                .background(Color(white: 0.16), in: Capsule())
                .overlay {
                    Capsule().strokeBorder(.white.opacity(0.25))
                }
        } else if #available(macOS 26, *) {
            content.glassEffect(.regular.interactive(), in: Capsule())
        } else {
            content.background(.regularMaterial, in: Capsule())
        }
    }
}

private struct Hint: View {
    let text: String

    init(_ text: String) {
        self.text = text
    }

    var body: some View {
        Text(text)
            .font(.callout)
            .foregroundStyle(.secondary)
            .lineLimit(2)
            .fixedSize(horizontal: false, vertical: true)
            .frame(maxWidth: .infinity, alignment: .leading)
            .accessibilityLabel(text)
    }
}

struct Badge: View {
    let text: String
    @Environment(\.accessibilityReduceTransparency) private var solid

    init(_ text: String) {
        self.text = text
    }

    var body: some View {
        Text(text)
            .font(.caption.weight(.semibold))
            .monospacedDigit()
            .foregroundStyle(.white)
            .padding(.horizontal, 6)
            .padding(.vertical, 3)
            .background(
                Color.black.opacity(solid ? 1 : 0.76),
                in: RoundedRectangle(cornerRadius: 5)
            )
            .padding(6)
    }
}

struct CardOutline: ViewModifier {
    var active = false
    var added = false
    let radius: CGFloat

    @State private var hovering = false

    func body(content: Content) -> some View {
        content
            .overlay {
                RoundedRectangle(cornerRadius: radius, style: .continuous)
                    .strokeBorder(
                        active ? Color.accentColor :
                            added ? Color.green :
                            Color.primary.opacity(hovering ? 0.38 : 0.10),
                        lineWidth: active || added ? 3 : hovering ? 2 : 1
                    )
                    .allowsHitTesting(false)
            }
            .onHover { hovering = $0 }
    }
}

// MARK: - Window

struct ContentView: View {
    @EnvironmentObject var m: Model
    @Environment(\.accessibilityReduceMotion) private var still

    @State private var receivingFiles = false
    @State private var library: [LibraryMovie] = []

    private var title: String {
        switch m.showing {
        case .nothing:
            return "Matches"
        case .video(let url):
            return ClipName(url).title
        case .shot(let id):
            let index = m.shots.firstIndex { $0.id == id } ?? 0
            return "Edit shot \(index + 1)"
        case .reel:
            return "My highlights"
        }
    }

    private var subtitle: String {
        switch m.showing {
        case .nothing:
            let n = m.videos.count
            if n == 0 { return m.folder.lastPathComponent }
            return "\(m.folder.lastPathComponent) · \(n) \(n == 1 ? "video" : "videos")"

        case .video(let url):
            return ClipName(url).clipLabel ?? ""

        case .shot:
            return m.editing?.title ?? ""

        case .reel:
            return "\(shotCount(m.shots.count)) · \(clock(m.total))"
        }
    }

    private var trimming: Bool {
        m.selection != nil || m.editing != nil
    }

    var body: some View {
        VStack(spacing: 0) {
            if m.showing == .nothing {
                Home(movies: library)
            } else {
                VStack(spacing: 0) {
                    Stage()
                    Transport(head: m.head)

                    if trimming {
                        TrimWorkspace(head: m.head)
                            .frame(height: Layout.workspace)
                    } else {
                        ActionBar(head: m.head)
                            .frame(height: Layout.actions)
                    }
                }
                .background {
                    ScrollCatcher { event in
                        if event.type == .magnify {
                            m.pinch(event)
                        } else {
                            m.scroll(event)
                        }
                    }
                }
            }

            if !trimming {
                VStack(spacing: 0) {
                    Divider()
                    ReelStrip()
                }
                .frame(height: Layout.shelf)
            }
        }
        .frame(maxWidth: .infinity, maxHeight: .infinity)
        .background(Color(nsColor: .windowBackgroundColor))
        .navigationTitle(title)
        .navigationSubtitle(subtitle)
        .toolbar {
            if m.showing != .nothing {
                ToolbarItem(placement: .navigation) {
                    Button {
                        if m.isVideo {
                            m.goHome()
                        } else {
                            m.close()
                        }
                    } label: {
                        Label(
                            m.isVideo ? "Matches" : "Back",
                            systemImage: "chevron.backward"
                        )
                    }
                    .help(m.isVideo ? "All matches" : "Go back")
                }
            }

            if m.showing == .nothing && !m.videos.isEmpty {
                ToolbarItem(placement: .primaryAction) {
                    Button {
                        chooseFolder(m)
                    } label: {
                        Label("Choose folder", systemImage: "folder")
                    }
                    .help("Choose a match folder. Currently \(m.folder.path)")
                }
            }

            if m.canUndo || !m.shots.isEmpty {
                ToolbarItem(placement: .primaryAction) {
                    Button {
                        m.undo()
                    } label: {
                        Label("Undo", systemImage: "arrow.uturn.backward")
                    }
                    .disabled(!m.canUndo)
                    .help("Undo the last change to your highlights (⌘Z)")
                }
            }

            if #available(macOS 26, *), !m.shots.isEmpty, m.showing != .reel {
                ToolbarSpacer(.fixed, placement: .primaryAction)
            }

            if !m.shots.isEmpty && m.showing != .reel {
                ToolbarItem(placement: .primaryAction) {
                    Button {
                        m.export()
                    } label: {
                        Label("Export", systemImage: "square.and.arrow.up")
                            .labelStyle(.titleAndIcon)
                    }
                    .help("Save your highlights as a video (⌘E)")
                }
            }
        }
        .task(id: m.videos) {
            await readLibrary(m.videos)
        }
        .onDrop(of: [.fileURL], isTargeted: $receivingFiles) { items in
            droppedFiles(items) { m.addWhole($0) }
        }
        .overlay {
            if receivingFiles {
                DropOverlay()
                    .allowsHitTesting(false)
            }
        }
        .overlay(alignment: .top) {
            if let message = m.toast {
                StatusMessage(message: message)
                    .padding(.top, 16)
                    .allowsHitTesting(false)
                    .transition(.opacity)
            }
        }
        .animation(still ? nil : .easeOut(duration: 0.16), value: m.toast)
        .alert(
            "Something went wrong",
            isPresented: Binding(
                get: { m.error != nil },
                set: { if !$0 { m.error = nil } }
            )
        ) {
            Button("OK") {
                if m.duration == 0 && m.showing != .nothing {
                    if m.isVideo {
                        m.goHome()
                    } else {
                        m.close()
                    }
                }
            }
        } message: {
            Text(m.error ?? "")
        }
        .sheet(isPresented: Binding(
            get: { m.exportProgress != nil },
            set: { _ in }
        )) {
            ExportProgress()
        }
    }

    // Keep the catalogue between visits to the library. Read durations
    // asynchronously, reusing results for files that haven't changed.
    private func readLibrary(_ videos: [Video]) async {
        guard !videos.isEmpty else {
            library = []
            return
        }

        let known = Dictionary(
            uniqueKeysWithValues: library.map { ($0.id, $0) }
        )

        var result: [LibraryMovie] = []

        for video in videos {
            guard !Task.isCancelled else { return }

            if let old = known[video.id], old.video == video {
                result.append(old)
            } else {
                let duration = try? await Engine.videoDuration(video.url)
                guard !Task.isCancelled else { return }

                result.append(
                    LibraryMovie(video: video, duration: duration)
                )
            }

            if result.count == 12 || result.count.isMultiple(of: 48) {
                library = result
            }
        }

        guard !Task.isCancelled else { return }
        library = result
    }
}

// MARK: - Window feedback

private struct StatusMessage: View {
    let message: String

    var body: some View {
        Text(message)
            .font(.callout.weight(.medium))
            .foregroundStyle(.primary)
            .multilineTextAlignment(.center)
            .lineLimit(3)
            .padding(.horizontal, 18)
            .padding(.vertical, 11)
            .background(
                Color(nsColor: .controlBackgroundColor),
                in: RoundedRectangle(cornerRadius: 14, style: .continuous)
            )
            .overlay {
                RoundedRectangle(cornerRadius: 14, style: .continuous)
                    .strokeBorder(.primary.opacity(0.10))
            }
            .shadow(color: .black.opacity(0.16), radius: 12, y: 4)
            .frame(maxWidth: 560)
            .accessibilityLabel(message)
    }
}

private struct DropOverlay: View {
    @Environment(\.accessibilityReduceTransparency) private var solid

    var body: some View {
        ZStack {
            RoundedRectangle(cornerRadius: 22, style: .continuous)
                .fill(Color.accentColor.opacity(solid ? 0 : 0.12))

            RoundedRectangle(cornerRadius: 22, style: .continuous)
                .strokeBorder(
                    Color.accentColor,
                    style: StrokeStyle(lineWidth: 3, dash: [9, 6])
                )

            Label("Add whole videos to highlights", systemImage: "plus.circle.fill")
                .font(.title3.weight(.semibold))
                .padding(.horizontal, 24)
                .padding(.vertical, 16)
                .background(
                    Color(nsColor: .windowBackgroundColor),
                    in: RoundedRectangle(cornerRadius: 16)
                )
        }
        .padding(10)
    }
}

private struct ExportProgress: View {
    @EnvironmentObject var m: Model

    var body: some View {
        VStack(alignment: .leading, spacing: 18) {
            Label("Exporting highlights", systemImage: "square.and.arrow.up")
                .font(.title3.weight(.semibold))

            VStack(alignment: .leading, spacing: 8) {
                ProgressView(value: m.exportProgress ?? 0)
                    .accessibilityLabel("Export progress")

                Text("Your video will appear in Finder when it’s ready.")
                    .font(.callout)
                    .foregroundStyle(.secondary)
            }

            HStack {
                Text("\(Int((m.exportProgress ?? 0) * 100))%")
                    .monospacedDigit()
                    .foregroundStyle(.secondary)

                Spacer()

                Button("Cancel") { m.cancelExport() }
                    .keyboardShortcut(.cancelAction)
            }
        }
        .padding(24)
        .frame(width: 390)
        .interactiveDismissDisabled()
    }
}

// MARK: - Match library

private struct LibraryMovie: Identifiable {
    let video: Video
    let duration: Double?

    var id: String { video.id }

    var short: Bool {
        guard let duration else { return false }
        return duration <= 60
    }

    var thumbnailTime: Double {
        min(3, (duration ?? 6) / 2)
    }

    var metadata: String {
        var parts: [String] = []

        if let label = video.name.clipLabel {
            parts.append(label)
        }

        if video.modified != .distantPast {
            parts.append(
                video.modified.formatted(date: .abbreviated, time: .omitted)
            )
        }

        return parts.joined(separator: " · ")
    }
}

private struct Home: View {
    @EnvironmentObject var m: Model

    let movies: [LibraryMovie]

    private var matches: [LibraryMovie] {
        movies.filter { !$0.short }
    }

    private var clips: [LibraryMovie] {
        movies.filter(\.short)
    }

    var body: some View {
        Group {
            if m.videos.isEmpty {
                EmptyLibrary()
            } else if movies.isEmpty || movies.first?.video != m.videos.first {
                ProgressView("Opening your matches…")
                    .controlSize(.large)
            } else {
                ScrollView {
                    VStack(alignment: .leading, spacing: 26) {
                        if let featured = matches.first ?? clips.first {
                            FeaturedMatch(movie: featured)

                            if matches.count > 1 {
                                MovieGrid(
                                    title: "More matches",
                                    movies: Array(matches.dropFirst())
                                )
                            }

                            let remainingClips = clips.filter {
                                $0.id != featured.id
                            }

                            if !remainingClips.isEmpty {
                                MovieGrid(
                                    title: "Short clips",
                                    movies: remainingClips
                                )
                            }
                        }
                    }
                    .frame(maxWidth: 1500, alignment: .leading)
                    .padding(.horizontal, 28)
                    .padding(.top, 24)
                    .padding(.bottom, 30)
                    .frame(maxWidth: .infinity)
                }
            }
        }
        .frame(maxWidth: .infinity, maxHeight: .infinity)
    }
}

private struct EmptyLibrary: View {
    @EnvironmentObject var m: Model

    var body: some View {
        VStack(spacing: 22) {
            Image(systemName: "folder.badge.plus")
                .font(.system(size: 62, weight: .light))
                .foregroundStyle(Color.accentColor)
                .accessibilityHidden(true)

            VStack(spacing: 9) {
                Text("Find your matches")
                    .font(.largeTitle.weight(.bold))

                Text("Choose the folder where you keep your match videos.")
                    .font(.body)
                    .foregroundStyle(.secondary)
                    .multilineTextAlignment(.center)

                Text("No videos found in “\(m.folder.lastPathComponent)”.")
                    .font(.callout)
                    .foregroundStyle(.secondary)
                    .lineLimit(2)
                    .multilineTextAlignment(.center)
            }

            Button {
                chooseFolder(m)
            } label: {
                Label("Choose match folder…", systemImage: "folder")
                    .padding(.horizontal, 8)
            }
            .buttonStyle(.borderedProminent)
            .controlSize(.large)
        }
        .frame(maxWidth: 480)
        .padding(36)
    }
}

private struct FeaturedMatch: View {
    @EnvironmentObject var m: Model

    let movie: LibraryMovie

    private var action: String {
        movie.short ? "Trim clip" : "Watch match"
    }

    private func open() {
        m.show(.video(movie.video.url), play: !movie.short)
    }

    var body: some View {
        HStack(spacing: 24) {
            Button {
                open()
            } label: {
                MovieArtwork(movie: movie, radius: 16)
                    .frame(width: 300)
                    .overlay {
                        Image(systemName: "play.fill")
                            .font(.system(size: 19, weight: .semibold))
                            .foregroundStyle(.white)
                            .frame(width: 50, height: 50)
                            .background(.black.opacity(0.62), in: Circle())
                            .accessibilityHidden(true)
                    }
            }
            .buttonStyle(.plain)
            .accessibilityHidden(true)

            VStack(alignment: .leading, spacing: 9) {
                Text(movie.short ? "Latest clip" : "Latest match")
                    .font(.subheadline.weight(.medium))
                    .foregroundStyle(.secondary)

                Text(movie.video.name.title)
                    .font(.title2.weight(.semibold))
                    .lineLimit(2)
                    .fixedSize(horizontal: false, vertical: true)

                if !movie.metadata.isEmpty {
                    Text(movie.metadata)
                        .font(.callout)
                        .foregroundStyle(.secondary)
                        .monospacedDigit()
                        .lineLimit(1)
                }

                HStack(spacing: 14) {
                    Button {
                        open()
                    } label: {
                        Label(
                            action,
                            systemImage: movie.short ? "scissors" : "play.fill"
                        )
                        .padding(.horizontal, 4)
                    }
                    .buttonStyle(.borderedProminent)
                    .controlSize(.large)
                    .accessibilityLabel("\(action), \(movie.video.name.title)")

                    Hint(
                        movie.short
                            ? "Trim the clip before adding it."
                            : "Watch a match and save your best shots."
                    )
                }
                .padding(.top, 5)
            }
            .frame(maxWidth: .infinity, alignment: .leading)
        }
        .contextMenu {
            MovieMenu(movie: movie)
        }
    }
}

private struct MovieGrid: View {
    let title: String
    let movies: [LibraryMovie]

    private let columns = [
        GridItem(
            .adaptive(minimum: 192, maximum: 300),
            spacing: 18,
            alignment: .top
        )
    ]

    var body: some View {
        VStack(alignment: .leading, spacing: 14) {
            Text(title)
                .font(.title2.weight(.semibold))
                .accessibilityAddTraits(.isHeader)

            LazyVGrid(
                columns: columns,
                alignment: .leading,
                spacing: 20
            ) {
                ForEach(movies) { movie in
                    MatchCard(movie: movie)
                }
            }
        }
    }
}

private struct MatchCard: View {
    @EnvironmentObject var m: Model
    @State private var hovering = false

    let movie: LibraryMovie

    private var description: String {
        let used = m.usedCount(movie.video.url)

        var parts = [movie.video.name.title]

        if let duration = movie.duration {
            parts.append(clock(duration))
        }

        if !movie.metadata.isEmpty {
            parts.append(movie.metadata)
        }

        if used > 0 {
            parts.append("\(shotCount(used)) added")
        }

        return parts.joined(separator: ", ")
    }

    var body: some View {
        Button {
            m.show(.video(movie.video.url), play: !movie.short)
        } label: {
            VStack(alignment: .leading, spacing: 6) {
                MovieArtwork(movie: movie, radius: 11)
                    .overlay {
                        if hovering {
                            Image(systemName: movie.short ? "scissors" : "play.fill")
                                .font(.title3.weight(.medium))
                                .foregroundStyle(.white)
                                .frame(width: 38, height: 38)
                                .background(.black.opacity(0.68), in: Circle())
                                .allowsHitTesting(false)
                        }
                    }

                Text(movie.video.name.title)
                    .font(.body.weight(.medium))
                    .lineLimit(2)
                    .multilineTextAlignment(.leading)
                    .frame(maxWidth: .infinity, alignment: .leading)

                if !movie.metadata.isEmpty {
                    Text(movie.metadata)
                        .font(.caption)
                        .monospacedDigit()
                        .foregroundStyle(.secondary)
                        .lineLimit(1)
                }
            }
            .contentShape(Rectangle())
        }
        .buttonStyle(.plain)
        .onHover { hovering = $0 }
        .help(movie.video.name.title)
        .accessibilityLabel(description)
        .accessibilityHint(movie.short ? "Open to trim" : "Play this match")
        .contextMenu {
            MovieMenu(movie: movie)
        }
    }
}

private struct MovieArtwork: View {
    @EnvironmentObject var m: Model
    @Environment(\.accessibilityReduceTransparency) private var solid

    let movie: LibraryMovie
    let radius: CGFloat

    var body: some View {
        let used = m.usedCount(movie.video.url)

        Thumb(url: movie.video.url, time: movie.thumbnailTime)
            .aspectRatio(16.0 / 9.0, contentMode: .fit)
            .overlay(alignment: .bottomTrailing) {
                if let duration = movie.duration {
                    Badge(clock(duration))
                }
            }
            .overlay(alignment: .topLeading) {
                if used > 0 {
                    HStack(spacing: 4) {
                        Image(systemName: "checkmark.circle.fill")
                            .foregroundStyle(.green)

                        Text("\(used) added")
                            .foregroundStyle(.white)
                    }
                    .font(.caption.weight(.semibold))
                    .padding(.horizontal, 8)
                    .padding(.vertical, 5)
                    .background(
                        Color.black.opacity(solid ? 1 : 0.78),
                        in: Capsule()
                    )
                    .padding(7)
                }
            }
            .clipShape(
                RoundedRectangle(cornerRadius: radius, style: .continuous)
            )
            .modifier(CardOutline(radius: radius))
    }
}

private struct MovieMenu: View {
    @EnvironmentObject var m: Model

    let movie: LibraryMovie

    var body: some View {
        Button(movie.short ? "Open clip" : "Watch match") {
            m.show(.video(movie.video.url), play: !movie.short)
        }

        Button("Add whole video to highlights") {
            m.addWhole([movie.video.url])
        }

        Divider()

        Button("Show in Finder") {
            NSWorkspace.shared.activateFileViewerSelecting([movie.video.url])
        }
    }
}

// MARK: - Cinema

private struct Stage: View {
    @EnvironmentObject var m: Model

    var body: some View {
        ZStack {
            Color.black

            PlayerSurface(player: m.player)
                .accessibilityHidden(true)

            Color.clear
                .contentShape(Rectangle())
                .onTapGesture { m.togglePlay() }
                .accessibilityHidden(true)

            if m.duration > 0 {
                HStack {
                    StepButton(direction: -1)
                    Spacer()
                    StepButton(direction: 1)
                }
                .padding(.horizontal, 16)
            } else {
                VStack(spacing: 12) {
                    ProgressView()
                        .controlSize(.large)

                    Text(m.showing == .reel ? "Preparing highlights…" : "Opening video…")
                        .font(.callout)
                        .foregroundStyle(.secondary)
                }
            }
        }
        .environment(\.colorScheme, .dark)
        .frame(
            minWidth: 0,
            maxWidth: .infinity,
            minHeight: 180,
            maxHeight: .infinity
        )
        .clipped()
        .contextMenu {
            Button("Play or pause") { m.togglePlay() }

            Divider()

            Button("Back one frame") { m.step(-1) }
            Button("Forward one frame") { m.step(1) }

            if m.showing != .reel {
                Divider()

                Button("Start here") { m.markStart() }
                Button("End here") { m.markEnd() }

                if m.selection != nil {
                    Button("Preview selection") { m.playSelection() }
                }
            }
        }
    }
}

private struct StepButton: View {
    @EnvironmentObject var m: Model

    let direction: Double

    private var name: String {
        direction < 0 ? "Back" : "Forward"
    }

    private var amount: String {
        m.jump.formatted()
    }

    var body: some View {
        Button {
            m.nudge(direction)
        } label: {
            VStack(spacing: 6) {
                Image(systemName: direction < 0 ? "chevron.left" : "chevron.right")
                    .font(.system(size: 21, weight: .semibold))

                Text("\(amount) s")
                    .font(.caption.weight(.medium))
                    .monospacedDigit()
            }
            .foregroundStyle(.white)
            .frame(width: 52, height: 78)
            .contentShape(Capsule())
        }
        .buttonStyle(.plain)
        .playerGlass()
        .buttonRepeatBehavior(.enabled)
        .accessibilityLabel("\(name) \(amount) seconds")
        .accessibilityHint("Press and hold to keep moving")
        .help(
            "\(name) \(amount) seconds (\(direction < 0 ? "←" : "→")). Hold to repeat."
        )
    }
}

// MARK: - Playback transport

private struct Transport: View {
    @EnvironmentObject var m: Model
    let head: Playhead

    var body: some View {
        HStack(spacing: 14) {
            PlayButton(head: head)

            TimeNow(head: head)
                .font(.callout.weight(.medium))
                .monospacedDigit()
                .frame(minWidth: 62, alignment: .trailing)
                .accessibilityLabel("Current time")

            Overview(head: head)
                .frame(minWidth: 140, maxWidth: .infinity)
                .frame(height: 28)

            Text(clock(m.duration))
                .font(.callout)
                .monospacedDigit()
                .foregroundStyle(.secondary)
                .accessibilityLabel("Duration \(clock(m.duration))")

            Divider()
                .frame(height: 19)

            Picker(
                "Speed",
                selection: Binding(
                    get: { m.rate },
                    set: { m.setRate($0) }
                )
            ) {
                ForEach(Model.rates, id: \.self) { speed in
                    Text(speed.formatted() + "×").tag(speed)
                }
            }
            .pickerStyle(.menu)
            .fixedSize()
            .accessibilityLabel("Playback speed")
            .help("Playback speed. Press [ to slow down or ] to speed up.")

            Picker("Jump", selection: $m.jump) {
                ForEach(Model.jumps, id: \.self) { amount in
                    Text(amount.formatted() + " s").tag(amount)
                }
            }
            .pickerStyle(.menu)
            .fixedSize()
            .accessibilityLabel("Jump distance in seconds")
            .help("How far the side buttons and arrow keys move")
        }
        .controlSize(.regular)
        .padding(.horizontal, Layout.inset)
        .frame(height: Layout.transport)
        .background(Color(white: 0.075))
        .environment(\.colorScheme, .dark)
        .disabled(m.duration <= 0)
    }
}

struct TimeNow: View {
    @ObservedObject var head: Playhead
    var body: some View { Text(precise(head.time)) }

    private func precise(_ t: Double) -> String {
        clock(t.rounded(.down)) + String(format: ".%02d", Int(((t - t.rounded(.down)) * 100).rounded(.down)))
    }
}

struct PlayButton: View {
    @EnvironmentObject var m: Model
    @ObservedObject var head: Playhead

    var body: some View {
        Button {
            m.togglePlay()
        } label: {
            Image(systemName: head.playing ? "pause.fill" : "play.fill")
                .font(.system(size: 17, weight: .semibold))
                .foregroundStyle(.white)
                .frame(width: 32, height: 32)
                .contentShape(Rectangle())
        }
        .buttonStyle(.plain)
        .accessibilityLabel(head.playing ? "Pause" : "Play")
        .help(head.playing ? "Pause (Space)" : "Play (Space)")
    }
}

/// The full timeline stays available during close-up trimming.
/// Scrubbing uses the original approximate-while-dragging behaviour.
struct Overview: View {
    @EnvironmentObject var m: Model
    @ObservedObject var head: Playhead

    private var used: [Shot] {
        guard case .video(let url) = m.showing else { return [] }
        return m.shots.filter { $0.path == url.path }
    }

    var body: some View {
        GeometryReader { geometry in
            let w = max(1, geometry.size.width)
            let d = max(0.01, m.duration)
            let progress = min(max(head.time / d, 0), 1)

            ZStack(alignment: .leading) {
                Capsule()
                    .fill(Color.white.opacity(0.22))
                    .frame(height: 5)

                Capsule()
                    .fill(Color.white.opacity(0.74))
                    .frame(width: progress * w, height: 5)

                ForEach(used) { shot in
                    Capsule()
                        .fill(Color.green)
                        .frame(width: max(4, shot.duration / d * w), height: 7)
                        .offset(x: shot.start / d * w)
                }

                if let selection = m.selection {
                    let length = selection.upperBound - selection.lowerBound

                    Capsule()
                        .fill(trimYellow)
                        .frame(width: max(4, length / d * w), height: 7)
                        .offset(x: selection.lowerBound / d * w)
                }

                ForEach(
                    Array(m.reelStarts.dropFirst().enumerated()),
                    id: \.offset
                ) { _, time in
                    Rectangle()
                        .fill(Color.white.opacity(0.65))
                        .frame(width: 1, height: 11)
                        .offset(x: time / d * w)
                }

                Circle()
                    .fill(.white)
                    .frame(width: 13, height: 13)
                    .shadow(color: .black.opacity(0.35), radius: 2)
                    .offset(x: progress * w - 6.5)
            }
            .frame(height: geometry.size.height)
            .contentShape(Rectangle())
            .gesture(
                DragGesture(minimumDistance: 0)
                    .onChanged { value in
                        m.scrub(
                            to: value.location.x / w * d,
                            slack: min(2, d / w * 2)
                        )
                    }
                    .onEnded { value in
                        m.scrub(to: value.location.x / w * d, slack: 0)
                    }
            )
        }
        .accessibilityElement()
        .accessibilityLabel("Position in video")
        .accessibilityValue("\(clock(head.time)) of \(clock(m.duration))")
        .accessibilityAdjustableAction { direction in
            m.skip(direction == .increment ? 5 : -5)
        }
        .help("Click or drag to move through the video")
    }
}

// MARK: - Watching and reviewing

private struct ActionBar: View {
    @EnvironmentObject var m: Model
    let head: Playhead

    var body: some View {
        HStack(spacing: 12) {
            if m.showing == .reel {
                Hint("Click a shot below to trim it, or drag it to change the order.")

                Button("Play from start") {
                    m.scrub(to: 0, slack: 0)
                    if !m.head.playing { m.togglePlay() }
                }
                .disabled(m.duration <= 0)

                Button("Done") { m.close() }
                    .help("Go back (Esc)")

                Button {
                    m.export()
                } label: {
                    Label("Export highlights…", systemImage: "square.and.arrow.up")
                }
                .buttonStyle(.borderedProminent)
                .help("Save your highlights as a video (⌘E)")
            } else {
                Hint("Watch until just after your shot, then add the last few seconds.")

                CaptureActions(head: head)
                    .disabled(m.duration <= 0)
            }
        }
        .controlSize(.large)
        .padding(.horizontal, Layout.inset)
        .frame(maxWidth: .infinity, maxHeight: .infinity)
    }
}

private struct CaptureActions: View {
    @EnvironmentObject var m: Model
    @ObservedObject var head: Playhead

    private var seconds: Int {
        if head.time < 1 { return Int(Model.usual) }
        return min(Int(Model.usual), Int(head.time))
    }

    private var grabTitle: String {
        seconds == 1 ? "Add last second" : "Add last \(seconds) seconds"
    }

    var body: some View {
        HStack(spacing: 9) {
            Button("Start here") {
                m.markStart()
            }
            .primaryWhen(!m.canGrab)
            .help("Start a shot at this moment (I)")

            Button {
                m.grab()
            } label: {
                Label(grabTitle, systemImage: "plus")
                    .frame(minWidth: 148)
            }
            .primaryWhen(m.canGrab)
            .disabled(!m.canGrab)
            .accessibilityLabel(grabTitle)
            .accessibilityHint("Adds the shot to the end of your highlights")
            .help("Add the last few seconds and keep watching (G)")
        }
        .fixedSize()
    }
}

// MARK: - Trimming

private struct TrimWorkspace: View {
    @EnvironmentObject var m: Model
    let head: Playhead

    private var editing: Bool {
        m.editing != nil
    }

    private var hint: String {
        editing
            ? "Drag the yellow ends to trim. Changes are saved automatically."
            : "Drag the yellow ends to keep just your shot, then add it."
    }

    var body: some View {
        VStack(spacing: 8) {
            if let selection = m.selection {
                HStack(spacing: 12) {
                    Hint(hint)

                    Label(
                        shotLength(selection.upperBound - selection.lowerBound),
                        systemImage: "timer"
                    )
                    .font(.callout.weight(.semibold))
                    .monospacedDigit()
                    .fixedSize()
                    .accessibilityLabel(
                        "Selection length \(shotLength(selection.upperBound - selection.lowerBound))"
                    )

                    Divider()
                        .frame(height: 16)

                    ZoomControls()
                }
                .frame(height: 26)

                TrimStrip(head: head)
                    .frame(height: 54)
                    .accessibilityHint(
                        "Use Start here and End here to adjust the selected range."
                    )
                    .accessibilityAction(named: Text("Preview")) {
                        m.playSelection()
                    }
                    .accessibilityAction(named: Text("Set start here")) {
                        m.markStart()
                    }
                    .accessibilityAction(named: Text("Set end here")) {
                        m.markEnd()
                    }

                HStack(spacing: 9) {
                    BoundaryButton(start: true, selection: selection)
                    BoundaryButton(start: false, selection: selection)

                    Button {
                        m.playSelection()
                    } label: {
                        Label("Preview", systemImage: "play.fill")
                    }
                    .help("Play only the selected part (P)")

                    Spacer(minLength: 12)

                    if let shot = m.editing {
                        Button {
                            m.split()
                        } label: {
                            Label("Split", systemImage: "scissors")
                        }
                        .help("Split this shot at the current position (S)")

                        Button(role: .destructive) {
                            m.remove(shot.id)
                        } label: {
                            Label("Remove", systemImage: "trash")
                        }
                        .help("Remove this shot from highlights (Delete)")

                        Button("Done") {
                            m.close()
                        }
                        .buttonStyle(.borderedProminent)
                        .help("Finish editing (Esc)")
                    } else {
                        Button("Cancel") {
                            m.selection = nil
                        }
                        .help("Discard this selection (Esc)")

                        Button {
                            m.addSelection()
                        } label: {
                            Label("Add to highlights", systemImage: "plus")
                        }
                        .buttonStyle(.borderedProminent)
                        .help("Add this shot to the end of your highlights (Return)")
                    }
                }
                .controlSize(.large)
                .lineLimit(1)
                .frame(height: 36)
            } else {
                ProgressView("Opening shot…")
            }
        }
        .padding(.horizontal, Layout.inset)
        .padding(.vertical, 12)
        .frame(maxWidth: .infinity, maxHeight: .infinity)
    }
}

private struct ZoomControls: View {
    @EnvironmentObject var m: Model

    private var span: Double {
        min(m.duration, m.stripSpan)
    }

    var body: some View {
        HStack(spacing: 7) {
            Button {
                m.zoomOut()
            } label: {
                Image(systemName: "minus.magnifyingglass")
                    .frame(width: 24, height: 22)
                    .contentShape(Rectangle())
            }
            .disabled(span >= min(120, m.duration) - 0.01)
            .accessibilityLabel("Zoom out of trim strip")
            .help("Show more time (−)")

            Button {
                m.zoomIn()
            } label: {
                Image(systemName: "plus.magnifyingglass")
                    .frame(width: 24, height: 22)
                    .contentShape(Rectangle())
            }
            .disabled(span <= 1)
            .accessibilityLabel("Zoom in on trim strip")
            .help("Show more detail (+)")
        }
        .buttonStyle(.plain)
        .font(.body.weight(.medium))
    }
}

/// The visible mark buttons also provide independently adjustable
/// selection boundaries for VoiceOver.
private struct BoundaryButton: View {
    @EnvironmentObject var m: Model

    let start: Bool
    let selection: ClosedRange<Double>

    private var time: Double {
        start ? selection.lowerBound : selection.upperBound
    }

    var body: some View {
        Button(start ? "Start here" : "End here") {
            if start {
                m.markStart()
            } else {
                m.markEnd()
            }
        }
        .help(
            start
                ? "Move the start to this moment (I)"
                : "Move the end to this moment (O)"
        )
        .accessibilityLabel(start ? "Start here" : "End here")
        .accessibilityValue(clock(time, tenths: true))
        .accessibilityHint(
            "Activate to use the current position, or adjust to move this edge."
        )
        .accessibilityAdjustableAction { direction in
            let delta = direction == .increment ? m.jump : -m.jump

            m.player.pause()

            if start {
                let newStart = max(
                    0,
                    min(selection.lowerBound + delta, selection.upperBound - 0.1)
                )
                m.setSelection(newStart, selection.upperBound)
            } else {
                let newEnd = min(
                    m.duration,
                    max(selection.upperBound + delta, selection.lowerBound + 0.1)
                )
                m.setSelection(selection.lowerBound, newEnd)
            }

            if let updated = m.selection {
                m.scrub(
                    to: start ? updated.lowerBound : updated.upperBound,
                    slack: 0
                )
            }
        }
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

// MARK: - Highlights shelf

struct ReelStrip: View {
    @EnvironmentObject var m: Model
    @Environment(\.accessibilityReduceMotion) private var still
    @Environment(\.accessibilityReduceTransparency) private var solid

    @State private var target: Int?
    @State private var lifted: UUID?
    @State private var shift: CGFloat = 0

    private let spacing = Layout.cardWidth + Layout.cardGap

    var body: some View {
        HStack(spacing: 16) {
            if m.shots.isEmpty {
                EmptyReel()
                    .padding(.horizontal, Layout.inset)
            } else {
                ReelSummary()
                    .frame(width: 164, alignment: .leading)
                    .padding(.leading, Layout.inset)

                Divider()
                    .padding(.vertical, 14)

                storyboard
            }
        }
        .frame(maxWidth: .infinity, maxHeight: .infinity)
        .background(Color(nsColor: .controlBackgroundColor))
        .onDrop(of: [.fileURL], isTargeted: nil) {
            drop($0, at: nil)
        }
    }

    private var storyboard: some View {
        ScrollViewReader { proxy in
            ScrollView(.horizontal) {
                LazyHStack(spacing: Layout.cardGap) {
                    ForEach(Array(m.shots.enumerated()), id: \.element.id) { i, shot in
                        card(i, shot)
                            .id(shot.id)
                            .offset(x: slide(i, shot))
                            .zIndex(lifted == shot.id ? 1 : 0)
                            .scaleEffect(
                                lifted == shot.id && !still ? 1.045 : 1
                            )
                            .shadow(
                                color: .black.opacity(0.25),
                                radius: lifted == shot.id ? 8 : 0,
                                y: lifted == shot.id ? 3 : 0
                            )
                            .animation(
                                lifted == shot.id || still
                                    ? nil
                                    : .easeOut(duration: 0.15),
                                value: landing
                            )
                            .highPriorityGesture(
                                DragGesture(
                                    minimumDistance: 6,
                                    coordinateSpace: .global
                                )
                                .onChanged { value in
                                    lifted = shot.id
                                    shift = value.translation.width
                                }
                                .onEnded { value in
                                    shift = value.translation.width
                                    let destination = landing
                                    lifted = nil
                                    shift = 0

                                    if let destination {
                                        m.move(shot.id, to: destination)
                                    }
                                }
                            )
                            .onDrop(
                                of: [.fileURL],
                                isTargeted: Binding(
                                    get: { target == i },
                                    set: {
                                        target = $0 ? i : target == i ? nil : target
                                    }
                                )
                            ) {
                                drop($0, at: i)
                            }
                    }

                    AddVideoTile()
                }
                .padding(.leading, 6)
                .padding(.trailing, Layout.inset)
                .padding(.vertical, 10)
                .frame(maxHeight: .infinity)
            }
            .scrollIndicators(.automatic)
            .onAppear {
                if m.showing == .reel {
                    let i = m.playingShot ?? 0
                    if m.shots.indices.contains(i) {
                        proxy.scrollTo(m.shots[i].id)
                    }
                } else if let last = m.shots.last {
                    proxy.scrollTo(last.id, anchor: .trailing)
                }
            }
            .onChange(of: m.shots.count) { before, after in
                guard after > before, let last = m.shots.last else { return }

                withAnimation(still ? nil : .easeOut(duration: 0.22)) {
                    proxy.scrollTo(last.id, anchor: .trailing)
                }
            }
            .onChange(of: m.playingShot) { _, index in
                guard m.showing == .reel,
                      let index,
                      m.shots.indices.contains(index)
                else { return }

                withAnimation(still ? nil : .easeOut(duration: 0.18)) {
                    proxy.scrollTo(m.shots[index].id)
                }
            }
            .onChange(of: m.showing) { _, showing in
                if showing == .reel, let first = m.shots.first {
                    proxy.scrollTo(first.id, anchor: .leading)
                }
            }
        }
        .frame(maxWidth: .infinity, alignment: .leading)
    }

    private var landing: Int? {
        guard let from = m.shots.firstIndex(where: { $0.id == lifted }) else {
            return nil
        }

        return min(
            max(0, from + Int((shift / spacing).rounded())),
            m.shots.count - 1
        )
    }

    private func slide(_ i: Int, _ shot: Shot) -> CGFloat {
        if shot.id == lifted { return shift }

        guard let to = landing,
              let from = m.shots.firstIndex(where: { $0.id == lifted })
        else { return 0 }

        return i > from && i <= to ? -spacing :
            i < from && i >= to ? spacing : 0
    }

    private func active(_ i: Int, _ shot: Shot) -> Bool {
        if m.showing == .shot(shot.id) { return true }
        return m.showing == .reel && m.playingShot == i
    }

    private func card(_ i: Int, _ shot: Shot) -> some View {
        let missing = m.located[shot.id] == nil
        let playing = active(i, shot)

        return Button {
            m.show(.shot(shot.id))
        } label: {
            artwork(i, shot, playing: playing)
        }
        .buttonStyle(.plain)
        .help("\(shot.title)\nClick to trim. Drag to reorder.")
        .accessibilityLabel(
            "Shot \(i + 1) of \(m.shots.count), \(shot.title), \(shotLength(shot.duration))"
        )
        .accessibilityValue(
            missing ? "Missing footage" : playing ? "Current shot" : ""
        )
        .accessibilityHint("Open to trim, or use actions to reorder")
        .accessibilityAction(named: Text("Move earlier")) {
            if i > 0 { m.move(shot.id, to: i - 1) }
        }
        .accessibilityAction(named: Text("Move later")) {
            if i < m.shots.count - 1 { m.move(shot.id, to: i + 1) }
        }
        .accessibilityAction(named: Text("Play from here")) {
            playFrom(i)
        }
        .accessibilityAction(named: Text("Remove")) {
            m.remove(shot.id)
        }
        .contextMenu { menu(i, shot) }
    }

    private func artwork(_ i: Int, _ shot: Shot, playing: Bool) -> some View {
        let added = m.justAdded == shot.id

        return picture(i, shot, playing: playing, added: added)
            .clipShape(RoundedRectangle(cornerRadius: 10, style: .continuous))
            .modifier(CardOutline(active: playing, added: added, radius: 10))
            .overlay(alignment: .leading) {
                if target == i {
                    Capsule()
                        .fill(Color.accentColor)
                        .frame(width: 3)
                        .offset(x: -6)
                }
            }
            .contentShape(Rectangle())
    }

    private func picture(_ i: Int, _ shot: Shot, playing: Bool, added: Bool) -> some View {
        let resolved = m.located[shot.id]
        let missing = resolved == nil
        let moment: Double = max(0, shot.start - (resolved?.offset ?? 0) + min(shot.duration / 2, 4))

        return Thumb(
                url: resolved?.url,
                time: moment
            )
            .frame(width: Layout.cardWidth, height: Layout.cardHeight)
            .overlay(alignment: .topLeading) {
                if playing {
                    HStack(spacing: 4) {
                        Image(systemName: "play.fill")
                        Text("\(i + 1)")
                    }
                    .font(.caption.weight(.bold))
                    .foregroundStyle(.white)
                    .padding(.horizontal, 7)
                    .padding(.vertical, 4)
                    .background(Color.accentColor, in: Capsule())
                    .padding(6)
                } else {
                    Badge("\(i + 1)")
                }
            }
            .overlay(alignment: .topTrailing) {
                if added && !missing {
                    Image(systemName: "checkmark.circle.fill")
                        .font(.body.weight(.semibold))
                        .symbolRenderingMode(.palette)
                        .foregroundStyle(.white, .green)
                        .padding(6)
                }
            }
            .overlay(alignment: .bottomTrailing) {
                Badge(shotLength(shot.duration))
            }
            .overlay {
                if missing {
                    Label("Missing", systemImage: "exclamationmark.triangle.fill")
                        .font(.caption.weight(.semibold))
                        .foregroundStyle(.yellow)
                        .padding(.horizontal, 7)
                        .padding(.vertical, 5)
                        .background(
                            Color.black.opacity(solid ? 1 : 0.85),
                            in: Capsule()
                        )
                }
            }
    }

    @ViewBuilder private func menu(_ i: Int, _ shot: Shot) -> some View {
            Button("Edit shot") {
                m.show(.shot(shot.id))
            }

            Button("Play all from here") {
                playFrom(i)
            }

            Divider()

            Button("Move to start") {
                m.move(shot.id, to: 0)
            }
            .disabled(i == 0)

            Button("Move earlier") {
                m.move(shot.id, to: i - 1)
            }
            .disabled(i == 0)

            Button("Move later") {
                m.move(shot.id, to: i + 1)
            }
            .disabled(i == m.shots.count - 1)

            Button("Move to end") {
                m.move(shot.id, to: m.shots.count)
            }
            .disabled(i == m.shots.count - 1)

            Divider()

            Button("Remove", role: .destructive) {
                m.remove(shot.id)
            }
    }

    private func playFrom(_ index: Int) {
        let time = m.shots.prefix(index).reduce(0.0) {
            $0 + $1.duration
        }
        m.show(.reel, at: time, play: true)
    }

    private func drop(_ items: [NSItemProvider], at index: Int?) -> Bool {
        target = nil
        return droppedFiles(items) {
            m.addWhole($0, at: index)
        }
    }
}

// MARK: - Shelf details

private struct ReelSummary: View {
    @EnvironmentObject var m: Model

    private var reviewing: Bool {
        m.showing == .reel
    }

    private var heading: String {
        if reviewing, let index = m.playingShot {
            return "Shot \(index + 1) of \(m.shots.count)"
        }
        return "My highlights"
    }

    var body: some View {
        VStack(alignment: .leading, spacing: 6) {
            Text(heading)
                .font(.headline)
                .lineLimit(1)
                .accessibilityAddTraits(.isHeader)

            HStack(spacing: 6) {
                Text("\(shotCount(m.shots.count)) · \(clock(m.total))")
                    .font(.callout)
                    .monospacedDigit()
                    .foregroundStyle(.secondary)
                    .lineLimit(1)

                if !m.securing.isEmpty {
                    Image(systemName: "arrow.down.doc")
                        .font(.caption)
                        .foregroundStyle(.secondary)
                        .help("Saving a copy. Keep the original video until this finishes.")
                        .accessibilityLabel("Saving copies of your shots")
                }
            }

            if reviewing {
                Button {
                    m.playEnding()
                } label: {
                    Label("Play ending", systemImage: "forward.end.fill")
                }
                .help("Check how the newest shot joins the reel (E)")
            } else {
                Button {
                    m.show(.reel, play: true)
                } label: {
                    Label("Play highlights", systemImage: "play.fill")
                }
                .help("Watch your highlights from the beginning")
                .contextMenu {
                    Button("Play from beginning") {
                        m.show(.reel, play: true)
                    }

                    Button("Play the ending") {
                        m.playEnding()
                    }
                }
            }
        }
        .controlSize(.regular)
    }
}

private struct EmptyReel: View {
    @EnvironmentObject var m: Model

    var body: some View {
        HStack(spacing: 18) {
            VStack(alignment: .leading, spacing: 5) {
                Text("My highlights")
                    .font(.headline)

                Text("No shots yet")
                    .font(.callout)
                    .foregroundStyle(.secondary)
            }
            .frame(width: 148, alignment: .leading)

            Divider()
                .padding(.vertical, 16)

            Button {
                m.pickExisting()
            } label: {
                HStack(spacing: 10) {
                    Image(systemName: "film.stack")
                        .font(.title2)
                        .foregroundStyle(.secondary)

                    Text("Drop whole videos here")
                        .font(.callout)
                        .foregroundStyle(.secondary)
                        .lineLimit(1)
                }
                .frame(maxWidth: .infinity)
                .frame(height: 66)
                .contentShape(Rectangle())
                .overlay {
                    RoundedRectangle(cornerRadius: 12, style: .continuous)
                        .strokeBorder(
                            Color.secondary.opacity(0.35),
                            style: StrokeStyle(lineWidth: 1, dash: [5, 4])
                        )
                }
            }
            .buttonStyle(.plain)
            .accessibilityLabel("Add whole videos to highlights")
            .help("Drop videos here or click to choose them")

            VStack(alignment: .trailing, spacing: 6) {
                Button("Use existing highlights…") {
                    m.pickExisting()
                }

                if let suggested = m.suggested {
                    Button {
                        m.addWhole([suggested])
                    } label: {
                        Text("Use \(suggested.lastPathComponent)")
                            .lineLimit(1)
                            .truncationMode(.middle)
                            .frame(maxWidth: 220, alignment: .trailing)
                    }
                    .buttonStyle(.link)
                    .font(.callout)
                    .help("Start your highlights with \(suggested.lastPathComponent)")
                }
            }
        }
        .frame(maxWidth: .infinity, maxHeight: .infinity)
    }
}

private struct AddVideoTile: View {
    @EnvironmentObject var m: Model
    @State private var hovering = false

    var body: some View {
        Button {
            m.pickExisting()
        } label: {
            VStack(spacing: 5) {
                Image(systemName: "plus")
                    .font(.title3.weight(.medium))

                Text("Add video")
                    .font(.caption)
            }
            .foregroundStyle(hovering ? Color.accentColor : Color.secondary)
            .frame(width: 88, height: Layout.cardHeight)
            .contentShape(Rectangle())
            .overlay {
                RoundedRectangle(cornerRadius: 10, style: .continuous)
                    .strokeBorder(
                        hovering ? Color.accentColor : Color.secondary.opacity(0.35),
                        style: StrokeStyle(lineWidth: 1, dash: [5, 4])
                    )
            }
        }
        .buttonStyle(.plain)
        .onHover { hovering = $0 }
        .accessibilityLabel("Add a whole video to highlights")
        .help("Choose videos to add to the end of your highlights")
    }
}
