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
    @EnvironmentObject private var m: Model
    @ViewState private var featured: Video?

    var body: some View {
        GeometryReader { geometry in
            if m.scanning {
                ProgressView().frame(maxWidth: .infinity, maxHeight: .infinity)
            } else if m.videos.isEmpty {
                Welcome()
            } else if let featured {
                ScrollView {
                    Poster(video: featured, hero: true)
                        .frame(height: max(418, geometry.size.height * 0.62))
                    if m.videos.count > 1 {
                        VStack(alignment: .leading, spacing: 18) {
                            Text("More videos")
                                .font(.system(size: 26, weight: .bold))
                                .accessibilityAddTraits(.isHeader)
                            LazyVGrid(columns: [GridItem(.adaptive(minimum: 254), spacing: 18)], spacing: 18) {
                                ForEach(m.videos.filter { $0.id != featured.id }) { video in
                                    Poster(video: video, hero: false)
                                        .aspectRatio(16 / 9, contentMode: .fit)
                                        .clipShape(RoundedRectangle(cornerRadius: 16, style: .continuous))
                                }
                            }
                        }
                        .padding(.horizontal, 34).padding(.top, 20).padding(.bottom, 40)
                    }
                }
            } else {
                ProgressView().frame(maxWidth: .infinity, maxHeight: .infinity)
            }
        }
        .task(id: m.videos) {
            let next = await Catalogue.shared.featured(m.videos)
            if !Task.isCancelled { featured = next }
        }
    }
}

private struct Poster: View {
    @EnvironmentObject private var m: Model
    @Environment(\.accessibilityReduceMotion) private var still
    @Environment(\.accessibilityReduceTransparency) private var solid
    let video: Video
    let hero: Bool
    @ViewState private var duration: Double?
    @ViewState private var hovering = false

    private var short: Bool { (duration ?? 61) <= 60 }
    private var action: String { short ? "Trim video" : "Watch video" }

    private var metadata: String {
        var parts: [String] = []
        if let label = video.name.clipLabel { parts.append(label) }
        else if video.modified != .distantPast {
            parts.append(video.modified.formatted(date: .abbreviated, time: .omitted))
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
                        .padding(hero ? 40 : 16)
                        .background(solid ? Color.black : .clear)
                }
                .contentShape(Rectangle())
        }
        .buttonStyle(.plain)
        .onHover { hovering = $0 }
        .help(video.name.title)
        .accessibilityLabel("\(action), \(video.name.title), \(metadata)")
        .contextMenu {
            Button(action, action: open)
            Button("Add whole video to highlights") { m.addWhole([video.url]) }
            Divider()
            Button("Show in Finder") { NSWorkspace.shared.activateFileViewerSelecting([video.url]) }
        }
        .task(id: video.modified) {
            let value = await Catalogue.shared.length(video)
            if !Task.isCancelled { duration = value }
        }
    }

    private var caption: some View {
        VStack(alignment: .leading, spacing: hero ? 12 : 5) {
            Text(video.name.title)
                .font(.system(size: hero ? 44 : 17, weight: hero ? .bold : .semibold))
                .lineLimit(2).multilineTextAlignment(.leading)
                .frame(maxWidth: hero ? 760 : .infinity, alignment: .leading)
            Text(metadata)
                .font(.system(size: hero ? 16 : 13, weight: .medium))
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
        }
        .frame(maxWidth: .infinity, maxHeight: .infinity)
    }
}
