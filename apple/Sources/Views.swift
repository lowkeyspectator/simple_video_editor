import SwiftUI
import UniformTypeIdentifiers

// Use the property wrapper, not the SDK 27 compiler plug-in, in Swift 5 builds.
typealias ViewState<Value> = SwiftUI.State<Value>

let trimYellow = Color(red: 1, green: 0.82, blue: 0.19)

extension EnvironmentValues {
    /// A phone held upright, or a narrow window on iPad.
    @Entry var compact = false
    /// Too narrow for the position bar to share a row with the buttons.
    @Entry var narrow = false
    /// Too short for the big poster and a full clip list, as on an iPhone on its side.
    @Entry var short = false
}

#if os(macOS)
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
#endif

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
    var wide = false
    func makeBody(configuration: Configuration) -> some View {
        configuration.label
            .font(.system(size: 15, weight: .semibold))
            .lineLimit(1)
            .fixedSize(horizontal: !wide, vertical: true)
            .foregroundStyle(.black)
            .padding(.horizontal, 19)
            .frame(maxWidth: wide ? .infinity : nil)
            .frame(height: wide ? 52 : 44)
            .background(trimYellow, in: Capsule())
            .opacity(enabled ? configuration.isPressed ? 0.78 : 1 : 0.48)
            .scaleEffect(configuration.isPressed && !still ? 0.97 : 1)
            .animation(still ? nil : .easeOut(duration: 0.12), value: configuration.isPressed)
    }
}

struct FloatingSurface: ViewModifier {
    @Environment(\.accessibilityReduceTransparency) private var solid
    @Environment(\.colorScheme) private var scheme
    var radius: CGFloat
    /// On iPhone and iPad a menu takes its colours from the surface around its button.
    /// White menu text would be hard to read where the page behind is light.
    var lightMenus: Bool
    private var inside: ColorScheme {
        #if os(iOS)
        lightMenus ? scheme : .dark
        #else
        .dark
        #endif
    }
    func body(content: Content) -> some View {
        let shape = RoundedRectangle(cornerRadius: radius, style: .continuous)
        if #available(macOS 26, iOS 26, *), !solid {
            // Tinted, so white text stays readable over snow or a bright sky.
            content.foregroundStyle(.white)
                .glassEffect(.regular.tint(Color(white: 0.06).opacity(0.62)), in: shape)
                .environment(\.colorScheme, inside)
        } else {
            content.foregroundStyle(.white)
                .background {
                    shape.fill(Color(white: 0.075).opacity(solid ? 1 : 0.89))
                        .shadow(color: .black.opacity(0.2), radius: 10, y: 4)
                }
                .environment(\.colorScheme, inside)
        }
    }
}

extension View {
    func floating(_ radius: CGFloat = 24, lightMenus: Bool = false) -> some View {
        modifier(FloatingSurface(radius: radius, lightMenus: lightMenus))
    }
}

struct ContentView: View {
    @EnvironmentObject private var m: Model
    @Environment(\.accessibilityReduceMotion) private var still
    #if os(iOS)
    @Environment(\.verticalSizeClass) private var vertical
    #endif
    @ViewState private var receiving = false
    @ViewState private var browsing = false
    @ViewState private var dock: CGFloat = 0      // how much of the bottom the player's controls take

    /// Size class, not the window height: the keyboard shrinks a geometry reader's height.
    private var short: Bool {
        #if os(iOS)
        vertical == .compact
        #else
        false
        #endif
    }

    var body: some View {
        GeometryReader { window in
            screen(compact: window.size.width < 640, sides: window.safeAreaInsets)
                .environment(\.compact, window.size.width < 640)
                .environment(\.narrow, window.size.width < 1080)
                .environment(\.short, short)
        }
    }

    private func screen(compact: Bool, sides: EdgeInsets) -> some View {
        ZStack {
            if m.showing == .nothing {
                ZStack(alignment: .topTrailing) {
                    Library(browsing: browsing, sides: sides)
                    CollectionControls(browsing: $browsing)
                        .padding(.trailing, compact ? 16 : 26).padding(.top, topGap).zIndex(1)
                }
                    .transition(still ? .opacity : .opacity.combined(with: .scale(scale: 1.04)))
            } else {
                Cinema(browsing: $browsing).onPreferenceChange(DockHeight.self) { dock = $0 }
                    .transition(still ? .opacity : .opacity.combined(with: .scale(scale: 0.96)))
            }
        }
        .frame(maxWidth: .infinity, maxHeight: .infinity)
        .accessibilityHidden(browsing && !compact && !m.shots.isEmpty)
        .background(Color.window.ignoresSafeArea())
        .animation(still ? nil : .smooth(duration: 0.3), value: m.showing == .nothing)
        .overlay {
            if browsing && !m.shots.isEmpty && !compact {
                Color.clear.contentShape(Rectangle()).onTapGesture { browsing = false }
                    .accessibilityHidden(true)
                GeometryReader { area in
                    // On a short window the list covers the top buttons; it has its own close button.
                    let top: CGFloat = short ? 8 : 90
                    // Above the player's controls, unless that leaves too little room for the list.
                    let above = m.showing != .nothing && area.size.height - top - dock > 440
                    Storyboard(close: { browsing = false })
                        .frame(width: 350)
                        .background {
                            RoundedRectangle(cornerRadius: 24, style: .continuous).fill(Color.window)
                                .shadow(color: .black.opacity(0.28), radius: 20, y: 6)
                        }
                        .padding(.top, top).padding(.bottom, above ? dock + 12 : (short ? 8 : 24)).padding(.trailing, 24)
                        .frame(maxWidth: .infinity, alignment: .trailing)
                }
                    .transition(still ? .identity : .move(edge: .trailing).combined(with: .opacity))
            }
        }
        .animation(still ? nil : .snappy(duration: 0.26), value: browsing)
        .sheet(isPresented: Binding(get: { browsing && compact && !m.shots.isEmpty }, set: { browsing = $0 })) {
            Storyboard(compact: true, close: { browsing = false })
                .presentationDetents([.medium, .large])
                .presentationDragIndicator(.visible)
                .presentationBackground(Color.window)
                .modifier(ErrorAlert(active: true))
        }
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
            // Over the open clip list on a phone, the list shows this itself: nothing behind a sheet can be tapped.
            if let message = m.toast, !(browsing && compact) {
                ToastBar(message: message).padding(.horizontal, 16).padding(.top, topGap + 62)
                    .transition(still ? .opacity : .move(edge: .top).combined(with: .opacity))
            }
        }
        .animation(still ? nil : .snappy(duration: 0.28), value: m.toast)
        .sensoryFeedback(.success, trigger: m.justAdded) { _, new in new != nil }
        #if os(macOS)
        .ignoresSafeArea()
        #endif
        .modifier(ErrorAlert(active: !(browsing && compact)))
        .sheet(isPresented: Binding(get: { m.export != nil }, set: { if !$0, m.exportProgress == nil { m.export = nil } }), onDismiss: {
            if m.exportFromClips { m.exportFromClips = false; browsing = true }
        }) {
            if let stage = m.export { ExportSheet(stage: stage).environmentObject(m) }
        }
    }

    // A Mac window has no title bar to stay clear of, only its three buttons.
    private var topGap: CGFloat {
        #if os(macOS)
        32
        #else
        8
        #endif
    }
}

/// The open clip list on a phone shows this itself, because nothing can appear from behind a sheet.
private struct ErrorAlert: ViewModifier {
    @EnvironmentObject private var m: Model
    let active: Bool

    func body(content: Content) -> some View {
        content.alert("Something went wrong", isPresented: Binding(
            get: { active && m.error != nil }, set: { if !$0, active { m.error = nil } }
        )) {
            Button("OK") {
                if m.duration == 0 && m.showing != .nothing {
                    if m.isVideo { m.goHome() } else { m.close() }
                }
            }
        } message: { Text(m.error ?? "") }
    }
}

/// Says what just happened, with a way to take it back.
struct ToastBar: View {
    @EnvironmentObject private var m: Model
    let message: String

    var body: some View {
        HStack(spacing: 10) {
            Text(message).lineLimit(2)
            if let id = m.justAdded, m.shots.contains(where: { $0.id == id }) {
                Button { m.show(.shot(id)) } label: { Text("Trim").frame(minWidth: 44, minHeight: 44).contentShape(Rectangle()) }
                undo
            } else if m.toastUndoes, m.canUndo { undo }
        }
        .font(.system(size: 14, weight: .semibold)).buttonStyle(.plain)
        .padding(.horizontal, 20).frame(minHeight: 44).floating()
        .frame(maxWidth: 500)
        .onAppear { AccessibilityNotification.Announcement(message).post() }
    }

    private var undo: some View {
        Button { m.undo() } label: { Text("Undo").frame(minWidth: 44, minHeight: 44).contentShape(Rectangle()) }
    }
}
