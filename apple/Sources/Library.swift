import SwiftUI

private actor Catalogue {
    static let shared = Catalogue()
    private var lengths: [URL: (Date, Double)] = [:]

    func length(_ video: Video) async -> Double? {
        if let (date, seconds) = lengths[video.url], date == video.modified { return seconds }
        guard !Task.isCancelled, let seconds = try? await Engine.videoDuration(video.url) else { return nil }
        lengths[video.url] = (video.modified, seconds)
        return seconds
    }

    func featured(_ videos: [Video]) async -> Video? {
        // Prefer a full-length video to a recent short clip. Don't inspect a whole
        // folder of clips just to populate the first screen.
        for video in videos.prefix(12) {
            guard !Task.isCancelled else { return nil }
            if let duration = await length(video), duration > 60 { return video }
        }
        return videos.first
    }
}

struct Library: View {
    /// The clip list is open over this.
    let browsing: Bool
    /// The margins at the sides, measured outside, because in here they are already ignored.
    let sides: EdgeInsets
    @EnvironmentObject private var m: Model
    @Environment(\.compact) private var compact
    @Environment(\.short) private var short
    @Environment(\.accessibilityReduceMotion) private var still
    @ViewState private var featured: Video?
    @ViewState private var search = ""
    @FocusState private var searching: Bool
    @ViewState private var order = Order.newest
    enum Order: String, CaseIterable { case newest = "Newest", oldest = "Oldest", name = "Name" }

    private func listed(besides featured: Video) -> [Video] {
        let words = search.trimmingCharacters(in: .whitespaces)
        let list = words.isEmpty ? m.videos.filter { $0.id != featured.id }
            : m.videos.filter { $0.name.title.localizedStandardContains(words) }
        switch order {
        case .newest: return list       // the order they come in
        case .oldest: return list.reversed()
        case .name: return list.sorted { $0.name.title.localizedStandardCompare($1.name.title) == .orderedAscending }
        }
    }

    private var searchField: some View {
        #if os(macOS)
        TextField("Search", text: $search).textFieldStyle(.roundedBorder).frame(maxWidth: 220)
        #else
        // The system's own field is hard to read here: a pale word on a pale or black background.
        HStack(spacing: 6) {
            Image(systemName: "magnifyingglass").foregroundStyle(Color.quiet).accessibilityHidden(true)
            TextField("Search", text: $search, prompt: Text("Search").foregroundStyle(Color.quiet))
                .focused($searching).submitLabel(.search).autocorrectionDisabled()
        }
        .padding(.horizontal, 10).frame(minHeight: 40).frame(maxWidth: 240)
        .background(Color.primary.opacity(0.1), in: RoundedRectangle(cornerRadius: 11, style: .continuous))
        .contentShape(Rectangle()).onTapGesture { searching = true }
        #endif
    }

    var body: some View {
        GeometryReader { geometry in
            // On a phone on its side the picture reaches the screen's edges, and only the rest keeps clear of them.
            let lead: CGFloat = short ? sides.leading : 0
            let trail: CGFloat = short ? sides.trailing : 0
            // The field stays in the tree; hiding the poster must not drop focus or rebuild it.
            let hideHero = short && (searching || !search.isEmpty)
            if m.scanning {
                ProgressView().frame(maxWidth: .infinity, maxHeight: .infinity)
            } else if m.videos.isEmpty {
                Welcome()
            } else if let featured {
                ScrollViewReader { scroll in ScrollView {
                    Poster(video: featured, hero: true, bleed: EdgeInsets(top: 0, leading: lead, bottom: 0, trailing: trail))
                        .frame(height: hideHero ? 0 : max(compact ? 380 : 418, geometry.size.height * (compact ? 0.56 : 0.62)))
                        .opacity(hideHero ? 0 : 1)
                        .accessibilityHidden(hideHero)
                        .allowsHitTesting(!hideHero)
                        .id("top")
                    if m.videos.count > 1 {
                        VStack(alignment: .leading, spacing: 18) {
                            HStack(spacing: 14) {
                                Text(search.isEmpty ? "More videos" : "Results")
                                    .font(.system(size: compact ? 22 : 26, weight: .bold))
                                    .accessibilityAddTraits(.isHeader)
                                Spacer(minLength: 8)
                                if m.videos.count > 4 {
                                    searchField
                                    Menu {
                                        Picker("Sort by", selection: $order) {
                                            ForEach(Order.allCases, id: \.self) { Text($0.rawValue).tag($0) }
                                        }
                                        .pickerStyle(.inline)
                                    } label: { Image(systemName: "arrow.up.arrow.down") }
                                    .menuIndicator(.hidden).fixedSize().accessibilityLabel("Sort videos")
                                }
                            }
                            .padding(.trailing, hideHero ? 264 : 0)     // beside the buttons at the top
                            .id("results")
                            let list = listed(besides: featured)
                            if list.isEmpty {
                                ContentUnavailableView.search(text: search).frame(maxWidth: .infinity)
                            }
                            LazyVGrid(columns: [GridItem(.adaptive(minimum: compact ? 158 : 254), spacing: compact ? 12 : 18)],
                                      spacing: compact ? 12 : 18) {
                                ForEach(list) { video in
                                    Poster(video: video, hero: false)
                                        .aspectRatio(16 / 9, contentMode: .fit)
                                        .clipShape(RoundedRectangle(cornerRadius: 16, style: .continuous))
                                }
                            }
                        }
                        .padding(.leading, (compact ? 16 : 34) + lead)
                        .padding(.trailing, (compact ? 16 : 34) + trail)
                        .padding(.top, hideHero ? 10 : 20).padding(.bottom, 40)
                    }
                }
                .ignoresSafeArea(edges: .top)
                #if os(iOS)
                // The keyboard takes half the screen, so the results move up to just below the buttons at the top.
                .task(id: searching ? search : nil) {
                    guard searching else { return }
                    try? await Task.sleep(for: .milliseconds(350))      // until the keyboard is there
                    guard !Task.isCancelled else { return }
                    withAnimation(still ? nil : .easeOut(duration: 0.25)) {
                        if short { scroll.scrollTo("top", anchor: .top) }
                        else { scroll.scrollTo("results", anchor: UnitPoint(x: 0, y: min(0.5, 110 / max(1, geometry.size.height)))) }
                    }
                }
                #endif
                }
            } else {
                ProgressView().frame(maxWidth: .infinity, maxHeight: .infinity)
            }
        }
        #if os(iOS)
        .ignoresSafeArea(edges: short ? .horizontal : [])
        // A sheet or the clip list gives this focus back when it closes, and the keyboard returns.
        .onChange(of: browsing) { if browsing { searching = false } }
        .onChange(of: m.export != nil) { if m.export != nil { searching = false } }
        #endif
        .task(id: m.videos) {
            let next = await Catalogue.shared.featured(m.videos)
            if !Task.isCancelled { featured = next }
        }
    }
}

/// VoiceOver finds things by their frames, so the big picture must leave the toolbar's corner alone.
private struct BelowToolbar: SwiftUI.Shape {
    let top: CGFloat
    func path(in rect: CGRect) -> Path {
        Path(CGRect(x: rect.minX, y: rect.minY + top, width: rect.width, height: max(0, rect.height - top)))
    }
}

private struct Poster: View {
    @EnvironmentObject private var m: Model
    @Environment(\.accessibilityReduceMotion) private var still
    @Environment(\.accessibilityReduceTransparency) private var solid
    let video: Video
    let hero: Bool
    /// Extra inset so the words stay in the safe area when the picture runs to the screen edges.
    var bleed = EdgeInsets()
    @Environment(\.compact) private var compact
    @ViewState private var deleting = false
    @ViewState private var duration: Double?
    @ViewState private var hovering = false

    private var short: Bool { (duration ?? 61) <= 60 }
    private var action: String { short ? "Trim video" : "Watch video" }
    private var pad: CGFloat { hero ? (compact ? 20 : 40) : (compact ? 10 : 16) }

    private var metadata: String {
        var parts: [String] = []
        if let label = video.name.clipLabel { parts.append(label) }
        else if video.modified != .distantPast {
            parts.append(compact && !hero ? video.modified.formatted(.dateTime.month().day())
                         : video.modified.formatted(date: .abbreviated, time: .omitted))
        }
        if let duration { parts.append(clock(duration)) }
        let used = m.usedCount(video.url)
        if used > 0 { parts.append("\(used) added") }
        return parts.joined(separator: "  ·  ")
    }

    private func open() { m.show(.video(video.url), play: !short) }

    var body: some View {
        Button(action: open) {
            Thumbnail(request: FrameRequest(url: video.url, width: hero ? 2400 : 680,
                                            tolerance: 3, modified: video.modified))
                .scaleEffect(!hero && hovering && !still ? 1.035 : 1)
                .animation(still ? nil : .easeOut(duration: 0.22), value: hovering)
                .overlay {
                    if !solid {
                        LinearGradient(colors: [.clear, .black.opacity(0.18), .black.opacity(0.88)],
                                       startPoint: .top, endPoint: .bottom)
                    }
                }
                .overlay(alignment: .bottomLeading) {
                    caption
                        .padding(.vertical, pad)
                        .padding(.leading, pad + bleed.leading)
                        .padding(.trailing, pad + bleed.trailing)
                        .background(solid ? Color.black : .clear)
                }
                .contentShape(Rectangle())
        }
        .buttonStyle(.plain)
        .contentShape(.accessibility, BelowToolbar(top: hero ? 130 : 0))
        .onHover { hovering = $0 }
        .help(video.name.title)
        .accessibilityLabel("\(action), \(video.name.title), \(metadata)")
        .contextMenu {
            Button(action, action: open)
            Button("Add whole video to highlights") { m.addWhole([video.url]) }
            Divider()
            #if os(macOS)
            Button("Show in Finder") { NSWorkspace.shared.activateFileViewerSelecting([video.url]) }
            #else
            ShareLink(item: video.url)
            Button("Delete video…", systemImage: "trash", role: .destructive) { deleting = true }
            #endif
        }
        #if os(iOS)
        .confirmationDialog("Delete “\(video.name.title)”?", isPresented: $deleting, titleVisibility: .visible) {
            Button("Delete video", role: .destructive) { m.deleteVideo(video.url) }
        } message: { Text("This removes the app's copy and can't be undone. Clips already in your highlights stay.") }
        #endif
        .task(id: video.modified) {
            let value = await Catalogue.shared.length(video)
            if !Task.isCancelled { duration = value }
        }
    }

    private var caption: some View {
        VStack(alignment: .leading, spacing: hero ? 12 : 5) {
            Text(video.name.title)
                .font(.system(size: hero ? (compact ? 30 : 44) : (compact ? 14 : 17), weight: hero ? .bold : .semibold))
                .lineLimit(2).multilineTextAlignment(.leading)
                .frame(maxWidth: hero ? 760 : .infinity, alignment: .leading)
            Text(metadata)
                .font(.system(size: hero ? 16 : (compact ? 11 : 13), weight: .medium))
                .monospacedDigit().lineLimit(1)
            if hero {
                Label(action, systemImage: short ? "scissors" : "play.fill")
                    .font(.system(size: 17, weight: .semibold))
                    .foregroundStyle(.black)
                    .padding(.horizontal, 26).frame(height: 50)
                    .background(hovering ? Color.white : trimYellow, in: Capsule())
                    .padding(.top, 12)
            }
        }
        .foregroundStyle(.white)
    }
}

private struct Welcome: View {
    @EnvironmentObject private var m: Model
    var body: some View {
        VStack(spacing: 20) {
            ZStack {
                Ellipse().fill(trimYellow.opacity(0.13))
                Ellipse().strokeBorder(trimYellow.opacity(0.4), lineWidth: 2).padding(14)
                Image(systemName: "film.stack")
                    .font(.system(size: 74, weight: .medium)).foregroundStyle(trimYellow)
            }
            .frame(width: 186, height: 146).accessibilityHidden(true)
            #if os(iOS)
            Text("Add your videos").font(.system(size: 36, weight: .bold))
            Text("Pick long videos from Photos or Files, then keep the best moments with one tap.")
                .font(.system(size: 16)).multilineTextAlignment(.center).frame(maxWidth: 420)
            if m.importing > 0 {
                ProgressView("Adding \(m.importing) \(m.importing == 1 ? "video" : "videos")…").padding(.top, 8)
            } else {
                AddVideosMenu { Label("Add videos", systemImage: "plus") }
                    .buttonStyle(ActionStyle()).padding(.top, 8)
            }
            #else
            Text("Choose your videos").font(.system(size: 40, weight: .bold))
            Text("No videos in “\(m.folder.lastPathComponent)”. Choose the folder where you keep your videos.")
                .font(.system(size: 16)).multilineTextAlignment(.center).frame(maxWidth: 420)
            Button { chooseFolder(m) } label: {
                Label("Choose folder…", systemImage: "folder")
            }
            .buttonStyle(ActionStyle()).padding(.top, 8)
            if m.shots.isEmpty {
                Button("Use existing highlights…") { m.pickExisting() }.buttonStyle(.link)
            }
            #endif
        }
        .padding(.horizontal, 24)
        .frame(maxWidth: .infinity, maxHeight: .infinity)
    }
}
