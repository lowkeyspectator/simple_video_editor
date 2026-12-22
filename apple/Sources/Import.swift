#if os(iOS)
import AVFoundation
import PhotosUI
import SwiftUI
import UniformTypeIdentifiers

/// A video handed over by Photos. The system deletes its file when the transfer ends, so it is moved out first.
struct PickedMovie: Transferable {
    let url: URL
    static var transferRepresentation: some TransferRepresentation {
        FileRepresentation(importedContentType: .movie) { received in
            let place = URL.temporaryDirectory.appendingPathComponent(UUID().uuidString)
            try FileManager.default.createDirectory(at: place, withIntermediateDirectories: true)
            let url = place.appendingPathComponent(received.file.lastPathComponent)
            try FileManager.default.copyItem(at: received.file, to: url)
            return PickedMovie(url: url)
        }
    }
}

extension Model {
    func bringIn(_ items: [PhotosPickerItem]) {
        guard !items.isEmpty else { return }
        importing += items.count
        Task {
            var failed = 0
            for item in items {
                if let movie = try? await item.loadTransferable(type: PickedMovie.self) {
                    if await keep(movie.url, moving: true) == nil { failed += 1 }
                    try? FileManager.default.removeItem(at: movie.url.deletingLastPathComponent())
                } else { failed += 1 }
                importing -= 1
                refresh()
            }
            report(failed)
        }
    }

    func bringIn(_ urls: [URL]) {
        guard !urls.isEmpty else { return }
        importing += urls.count
        Task {
            var failed = 0
            for url in urls {
                let scoped = url.startAccessingSecurityScopedResource()
                if await keep(url, moving: false) == nil { failed += 1 }
                if scoped { url.stopAccessingSecurityScopedResource() }
                importing -= 1
                refresh()
            }
            report(failed)
        }
    }

    private func report(_ failed: Int) {
        if failed > 0 { error = failed == 1 ? "One video couldn't be added." : "\(failed) videos couldn't be added." }
    }

    /// Where the video is kept, or nil when it couldn't be.
    func keep(_ url: URL, moving: Bool) async -> URL? {
        let folder = folder
        return await Task.detached(priority: .userInitiated) {
            let fm = FileManager.default
            let ext = Model.types.contains(url.pathExtension.lowercased()) ? url.pathExtension : "mov"
            let base = url.deletingPathExtension().lastPathComponent
            var dest = folder.appendingPathComponent("\(base).\(ext)"), n = 2
            while fm.fileExists(atPath: dest.path) {
                if fileSize(dest.path) == fileSize(url.path) { return dest }     // already here
                dest = folder.appendingPathComponent("\(base) \(n).\(ext)"); n += 1
            }
            do {
                if moving { try fm.moveItem(at: url, to: dest) } else { try fm.copyItem(at: url, to: dest) }
                return dest
            } catch { return nil }
        }.value
    }

    /// Clips already added keep their own copy of the footage they use.
    func deleteVideo(_ url: URL) {
        guard !hasPendingCopies else { return say("Still saving footage for your clips. Try again in a moment") }
        do { try FileManager.default.removeItem(at: url); refresh() } catch { self.error = error.localizedDescription }
    }
}

/// Photos and Files behind one button.
struct AddVideosMenu<Label: View>: View {
    @EnvironmentObject private var m: Model
    @ViewBuilder let label: () -> Label
    @ViewState private var photos = false
    @ViewState private var files = false
    @ViewState private var picked: [PhotosPickerItem] = []

    var body: some View {
        Menu {
            Button("Photo library", systemImage: "photo.on.rectangle") { photos = true }
            Button("Files", systemImage: "folder") { files = true }
        } label: { label() }
        .photosPicker(isPresented: $photos, selection: $picked, matching: .videos, preferredItemEncoding: .current)
        .onChange(of: picked) {
            let items = picked
            picked = []
            m.bringIn(items)
        }
        .fileImporter(isPresented: $files, allowedContentTypes: [.movie], allowsMultipleSelection: true) { result in
            if case .success(let urls) = result { m.bringIn(urls) }
        }
    }
}
#endif
