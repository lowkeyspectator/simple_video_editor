import SwiftUI
import UniformTypeIdentifiers

/// Music and fades for all of the highlights, side by side under the list of clips.
struct FinishControls: View {
    @EnvironmentObject private var m: Model
    #if os(iOS)
    @ViewState private var files = false
    #endif

    var body: some View {
        HStack(spacing: 8) {
            music
            fades
        }
        .font(.system(size: 14, weight: .semibold)).buttonStyle(.plain)
        #if os(iOS)
        .fileImporter(isPresented: $files, allowedContentTypes: [.audio]) { result in
            switch result {
            case .success(let url): m.addMusic(url)
            case .failure(let problem): m.error = problem.localizedDescription
            }
        }
        #endif
    }

    @ViewBuilder private var music: some View {
        if m.addingMusic {
            HStack(spacing: 8) { ProgressView().controlSize(.small); Text("Adding…") }
                .modifier(Chip(on: false))
                .accessibilityElement(children: .ignore).accessibilityLabel("Adding music")
        } else if let music = m.finish.music {
            Menu {
                Picker("Music volume", selection: Binding(get: { music.loudness }, set: { m.setMusicLevel($0) })) {
                    ForEach(levels(music), id: \.self) { Text($0 == 0 ? "Muted" : $0.formatted(.percent)).tag($0) }
                }
                .pickerStyle(.menu)
                Button("Replace music…") { choose() }
                Divider()
                Button("Remove music", role: .destructive) { m.removeMusic() }
            } label: {
                Label(music.title, systemImage: music.loudness == 0 ? "speaker.slash.fill" : "music.note").modifier(Chip(on: true))
            }
            .menuStyle(.button).menuIndicator(.hidden)
            .help("\(music.title)\nPlays under all of your clips, repeats if it is shorter, and fades out at the end.")
            .accessibilityLabel("Music").accessibilityValue("\(music.title), volume \(music.loudness.formatted(.percent))")
        } else {
            Button { choose() } label: { Label("Add music", systemImage: "music.note").modifier(Chip(on: false)) }
                .help("Play a song under all of your clips")
                .accessibilityLabel("Add music")
        }
    }

    private var fades: some View {
        Menu {
            Picker("Between clips", selection: Binding(get: { m.finish.fade }, set: { m.setFade($0) })) {
                ForEach(Fade.allCases) { Text($0.name).tag($0) }
            }
            .pickerStyle(.inline)
        } label: {
            Label(short, systemImage: "square.on.square").modifier(Chip(on: m.finish.fade != .none))
        }
        .menuStyle(.button).menuIndicator(.hidden)
        .help("What happens between clips. A crossfade overlaps them, so the highlights get slightly shorter.")
        .accessibilityLabel("Fades between clips").accessibilityValue(m.finish.fade.name)
    }

    /// Short enough for half the width of a small phone.
    private var short: String {
        switch m.finish.fade {
        case .none: return "No fades"
        case .black: return "Fade to black"
        case .crossfade: return "Crossfade"
        }
    }

    /// Also a level set by another version, so the menu always has something ticked.
    private func levels(_ music: Music) -> [Double] {
        let usual = [0, 0.1, 0.25, 0.5, 0.75, 1]
        return usual.contains(music.loudness) ? usual : (usual + [music.loudness]).sorted()
    }

    private func choose() {
        #if os(macOS)
        let p = NSOpenPanel()
        p.allowedContentTypes = [.audio]
        p.directoryURL = FileManager.default.urls(for: .musicDirectory, in: .userDomainMask)[0]
        p.prompt = "Use music"
        if p.runModal() == .OK, let url = p.url { m.addMusic(url) }
        #else
        files = true
        #endif
    }
}

private struct Chip: ViewModifier {
    let on: Bool
    func body(content: Content) -> some View {
        content.lineLimit(1).truncationMode(.tail)
            .padding(.horizontal, 10).frame(maxWidth: .infinity, minHeight: 44)
            .foregroundStyle(on ? Color.black : .primary)
            .background(on ? trimYellow : Color.primary.opacity(0.07), in: RoundedRectangle(cornerRadius: 12, style: .continuous))
            .contentShape(Rectangle())
    }
}
