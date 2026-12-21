import AppKit
import SwiftUI
import UniformTypeIdentifiers

// Use the property wrapper, not the SDK 27 compiler plug-in, in Swift 5 builds.
typealias ViewState<Value> = SwiftUI.State<Value>

let trimYellow = Color(red: 1, green: 0.82, blue: 0.19)

@MainActor func chooseFolder(_ m: Model) {
    let panel = NSOpenPanel()
    panel.canChooseDirectories = true
    panel.canChooseFiles = false
    panel.directoryURL = m.folder
    panel.prompt = "Use folder"
    if panel.runModal() == .OK, let url = panel.url {
        m.folder = url
        m.goHome()
    }
}

@MainActor func droppedFiles(_ items: [NSItemProvider], _ done: @escaping @MainActor ([URL]) -> Void) -> Bool {
    Task {
        var urls: [URL] = []
        for item in items {
            let url: URL? = await withCheckedContinuation { continuation in
                _ = item.loadObject(ofClass: URL.self) { url, _ in continuation.resume(returning: url) }
            }
            if let url { urls.append(url) }
        }
        done(urls)
    }
    return true
}

// A single warm action colour, shared with the part of the film that will be kept.
struct ActionStyle: ButtonStyle {
    @Environment(\.isEnabled) private var enabled
    @Environment(\.accessibilityReduceMotion) private var still
    func makeBody(configuration: Configuration) -> some View {
        configuration.label
            .font(.system(size: 15, weight: .semibold))
            .lineLimit(1)
            .fixedSize()
            .foregroundStyle(.black)
            .padding(.horizontal, 19)
            .frame(height: 42)
            .background(trimYellow, in: Capsule())
            .opacity(enabled ? configuration.isPressed ? 0.78 : 1 : 0.48)
            .scaleEffect(configuration.isPressed && !still ? 0.97 : 1)
            .animation(still ? nil : .easeOut(duration: 0.12), value: configuration.isPressed)
    }
}

struct FloatingSurface: ViewModifier {
    @Environment(\.accessibilityReduceTransparency) private var solid
    var radius: CGFloat
    func body(content: Content) -> some View {
        content
            .foregroundStyle(.white)
            .background {
                RoundedRectangle(cornerRadius: radius, style: .continuous)
                    .fill(Color(white: 0.075).opacity(solid ? 1 : 0.89))
                    .shadow(color: .black.opacity(0.2), radius: 10, y: 4)
            }
            .environment(\.colorScheme, .dark)
    }
}

extension View {
    func floating(_ radius: CGFloat = 24) -> some View { modifier(FloatingSurface(radius: radius)) }
}

struct ContentView: View {
    @EnvironmentObject private var m: Model
    @Environment(\.accessibilityReduceMotion) private var still
    @ViewState private var receiving = false
    @ViewState private var browsing = false

    var body: some View {
        ZStack {
            if m.showing == .nothing {
                Library()
                    .overlay(alignment: .topTrailing) {
                        CollectionControls(browsing: $browsing)
                            .padding(.trailing, 26).padding(.top, 32)
                    }
            } else {
                Cinema(browsing: $browsing)
            }
        }
        .frame(maxWidth: .infinity, maxHeight: .infinity)
        .background(Color(nsColor: .windowBackgroundColor))
        .animation(still ? nil : .easeInOut(duration: 0.22), value: m.showing == .nothing)
        .overlay {
            if browsing && !m.shots.isEmpty {
                Color.clear.contentShape(Rectangle()).onTapGesture { browsing = false }
                    .accessibilityHidden(true)
                Storyboard(close: { browsing = false })
                    .frame(width: 310)
                    .padding(.top, 90).padding(.bottom, 24).padding(.trailing, 24)
                    .frame(maxWidth: .infinity, alignment: .trailing)
                    .transition(still ? .identity : .move(edge: .trailing).combined(with: .opacity))
            }
        }
        .animation(still ? nil : .snappy(duration: 0.26), value: browsing)
        .onChange(of: m.showing) { browsing = false }
        .onChange(of: m.shots.isEmpty) { if m.shots.isEmpty { browsing = false } }
        .onDrop(of: [.fileURL], isTargeted: $receiving) { items in
            droppedFiles(items) { m.addWhole($0) }
        }
        .overlay {
            if receiving {
                RoundedRectangle(cornerRadius: 20).strokeBorder(trimYellow, lineWidth: 4)
                    .overlay {
                        Label("Add videos to highlights", systemImage: "plus")
                            .font(.title3.bold()).padding(20).floating()
                    }
                    .padding(8).allowsHitTesting(false)
            }
        }
        .overlay(alignment: .top) {
            if let message = m.toast {
                HStack(spacing: 16) {
                    Text(message).lineLimit(2)
                    if let id = m.justAdded, m.shots.contains(where: { $0.id == id }) {
                        Button("Trim") { m.show(.shot(id)) }
                        Button("Undo") { m.undo() }
                    }
                }
                .font(.system(size: 14, weight: .semibold)).buttonStyle(.plain)
                .padding(.horizontal, 20).frame(minHeight: 44).floating()
                .frame(maxWidth: 500).padding(.top, 94)
                .onAppear { AccessibilityNotification.Announcement(message).post() }
                .transition(.opacity)
            }
        }
        .animation(still ? nil : .easeOut(duration: 0.18), value: m.toast)
        .ignoresSafeArea()
        .alert("Something went wrong", isPresented: Binding(
            get: { m.error != nil }, set: { if !$0 { m.error = nil } }
        )) {
            Button("OK") {
                if m.duration == 0 && m.showing != .nothing {
                    if m.isVideo { m.goHome() } else { m.close() }
                }
            }
        } message: { Text(m.error ?? "") }
        .sheet(isPresented: Binding(get: { m.exportProgress != nil }, set: { _ in })) {
            VStack(alignment: .leading, spacing: 18) {
                Text("Exporting highlights").font(.title2.bold())
                ProgressView(value: m.exportProgress ?? 0).accessibilityLabel("Export progress")
                HStack {
                    Text((m.exportProgress ?? 0).formatted(.percent.precision(.fractionLength(0))))
                    Spacer()
                    Button("Cancel") { m.cancelExport() }.keyboardShortcut(.cancelAction)
                }
            }
            .padding(28).frame(width: 390).interactiveDismissDisabled()
        }
    }
}
