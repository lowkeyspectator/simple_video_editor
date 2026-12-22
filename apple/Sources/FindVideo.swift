import SwiftUI
import UniformTypeIdentifiers
#if os(macOS)
import AppKit
#endif

/// Where the search for a moved video has got to.
struct VideoSearch {
    struct Question: Equatable {
        var title: String
        var text: String
        var clip: UUID
        var found: Footage?     // nil when it can't be used, only explained
    }
    var clip: UUID?             // being looked for in Files
    var choosing = false
    var checking: UUID?
    var question: Question?
}

extension Model {
    /// The clip, and every other missing one from the same original.
    private func lost(_ id: UUID) -> [Shot] {
        guard let shot = shots.first(where: { $0.id == id }) else { return [] }
        return Relink.family(of: shot, in: shots, missing: missing)
    }

    func findVideo(for id: UUID) {
        let clips = lost(id)
        guard let first = clips.first, search.checking == nil else { return }
        #if os(macOS)
        let panel = NSOpenPanel()
        panel.allowedContentTypes = [.movie]
        panel.directoryURL = folder
        panel.prompt = "Use video"
        panel.message = "Find “\((first.path as NSString).lastPathComponent)”" + (clips.count > 1 ? ", used by \(clips.count) missing clips" : "")
        if panel.runModal() == .OK, let url = panel.url { check(url, for: id) }
        #else
        search.clip = first.id
        search.choosing = true
        #endif
    }

    /// Uses the chosen video when it is clearly the same one, and otherwise explains or asks.
    func check(_ url: URL, for id: UUID) {
        let clips = lost(id), all = shots, copies = copies
        guard let first = clips.first, search.checking == nil else { return }
        search.checking = id
        Task {
            let scoped = url.startAccessingSecurityScopedResource()
            defer {
                if scoped { url.stopAccessingSecurityScopedResource() }
                search.checking = nil
            }
            guard let found = try? await Footage.read(url) else {
                search.question = .init(title: "This video can't be used", text: EngineError.noVideo("“\(url.lastPathComponent)”").localizedDescription, clip: id)
                return
            }
            switch Relink.fit(found, for: clips, picture: await Relink.picture(of: first, in: all, copies: copies)) {
            case .same: await use(found, for: id)
            case .unsure(let text): search.question = .init(title: "Is this the right video?", text: text, clip: id, found: found)
            case .different(let text): search.question = .init(title: "This is a different video", text: text, clip: id)
            }
        }
    }

    /// The person said yes to a video that may not be the same.
    func useAnyway(_ question: VideoSearch.Question) {
        guard let found = question.found, search.checking == nil else { return }
        search.checking = question.clip
        Task {
            let scoped = found.url.startAccessingSecurityScopedResource()
            await use(found, for: question.clip)
            if scoped { found.url.stopAccessingSecurityScopedResource() }
            search.checking = nil
        }
    }

    private func use(_ found: Footage, for id: UUID) async {
        var found = found
        #if os(iOS)
        // Files only lends the video, so it joins the app's own first, like any added video.
        guard let url = await keep(found.url, moving: false) else {
            search.question = .init(title: "This video can't be used", text: "“\(found.url.lastPathComponent)” couldn't be copied into the app. Check that there is enough free space.", clip: id)
            return
        }
        found.url = url
        refresh()
        #endif
        let ids = Set(lost(id).map(\.id))       // asked again: the list may have changed meanwhile
        guard !ids.isEmpty else { return }
        relink(ids, to: found)
        say(ids.count == 1 ? "Footage found" : "Footage found for \(ids.count) clips", undo: true)
    }
}

/// On a phone the clips are a sheet, and only that sheet can show another window, so this belongs to the list.
struct FindingVideos: ViewModifier {
    @EnvironmentObject private var m: Model
    func body(content: Content) -> some View {
        content
            .alert(m.search.question?.title ?? "", isPresented: Binding(
                get: { m.search.question != nil }, set: { if !$0 { m.search.question = nil } }
            ), presenting: m.search.question) { question in
                if question.found != nil {
                    Button("Use this video") { m.useAnyway(question) }
                    Button("Cancel", role: .cancel) {}
                } else { Button("OK") {} }
            } message: { Text($0.text) }
            #if os(iOS)
            .fileImporter(isPresented: $m.search.choosing, allowedContentTypes: [.movie]) { result in
                if case .success(let url) = result, let id = m.search.clip { m.check(url, for: id) }
            }
            #endif
    }
}
