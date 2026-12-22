import AVFoundation
import SwiftUI

#if os(macOS)
/// Observe the entire picture, even when a SwiftUI control owns the hit.
struct ScrollCatcher: NSViewRepresentable {
    let action: (NSEvent) -> Bool
    final class Area: NSView {
        var action: ((NSEvent) -> Bool)?
        private var monitor: Any?
        override func viewDidMoveToWindow() {
            super.viewDidMoveToWindow()
            if let monitor { NSEvent.removeMonitor(monitor) }
            monitor = nil
            guard window != nil else { return }
            monitor = NSEvent.addLocalMonitorForEvents(
                matching: [.scrollWheel, .magnify, .keyDown, .leftMouseDown, .rightMouseDown, .leftMouseUp]
            ) { [weak self] event in
                guard let self, event.window === self.window,
                      self.window?.attachedSheet == nil, NSApp.modalWindow == nil,
                      event.type == .keyDown || event.type == .leftMouseUp ||
                        self.bounds.contains(self.convert(event.locationInWindow, from: nil)) else { return event }
                return self.action?(event) == true ? nil : event
            }
        }
    }
    func makeNSView(context: Context) -> Area { Area() }
    func updateNSView(_ view: Area, context: Context) { view.action = action }
}

#endif

/// Mouse movement updates a deadline, not view state or a new timer per event.
@MainActor private final class Chrome: ObservableObject {
    @Published private(set) var idle = false
    private var deadline = ContinuousClock.now
    private var timer: Task<Void, Never>?
    private var over = Set<String>()
    private var keyboard = false
    private var pointer: CGPoint?

    // Fading the controls makes AppKit report a resting pointer again.
    // Only real movement should bring them back.
    func pointer(_ point: CGPoint) {
        if let pointer, abs(pointer.x - point.x) < 1, abs(pointer.y - point.y) < 1 { return }
        pointer = point
        reveal()
    }

    func reveal() {
        if idle { idle = false }
        deadline = .now + .seconds(2.6)
        guard timer == nil, over.isEmpty, !keyboard else { return }
        timer = Task { [weak self] in
            while !Task.isCancelled, let until = self?.deadline, until > .now {
                try? await Task.sleep(until: until, clock: .continuous)
            }
            guard let self, !Task.isCancelled else { return }
            self.timer = nil
            guard self.over.isEmpty, !self.keyboard else { return }
            #if os(macOS)
            // A native menu can consume the mouse-up inside its own event loop.
            if NSEvent.pressedMouseButtons != 0 { return self.reveal() }
            #endif
            self.idle = true
        }
    }

    func hover(_ name: String, _ inside: Bool) {
        if inside { over.insert(name) }
        else if over.remove(name) == nil { return }
        reveal()
    }

    /// A tap on the picture shows the controls, or puts them away.
    func toggle() {
        if idle { reveal() } else { timer?.cancel(); timer = nil; idle = true }
    }

    #if os(macOS)
    func event(_ event: NSEvent) {
        switch event.type {
        case .keyDown:
            if event.keyCode == 48 { keyboard = true }
        case .leftMouseDown: keyboard = false
        default: break
        }
        reveal()
    }
    #endif
}

private extension View {
    func keepVisible(_ chrome: Chrome, _ name: String) -> some View {
        onHover { chrome.hover(name, $0) }
            .onDisappear { chrome.hover(name, false) }
    }
}

/// How tall the controls at the bottom are, with the space below them.
struct DockHeight: PreferenceKey {
    static let defaultValue: CGFloat = 0
    static func reduce(value: inout CGFloat, nextValue: () -> CGFloat) { value = max(value, nextValue()) }
}

struct Cinema: View {
    @EnvironmentObject private var m: Model
    @Environment(\.accessibilityReduceMotion) private var still
    @Environment(\.accessibilityVoiceOverEnabled) private var voiceOver
    @StateObject private var chrome = Chrome()
    @ViewState private var playing = false
    @Environment(\.compact) private var compact
    @ViewState private var dragged = 0
    @Binding var browsing: Bool

    private var trimming: Bool { m.selection != nil || m.editing != nil }
    private var visible: Bool {
        // On an upright phone the controls sit below the picture, so the one-tap add is always there.
        compact || !playing || trimming || voiceOver || browsing || !chrome.idle || m.duration == 0
    }

    var body: some View {
        ZStack {
            Color.black.ignoresSafeArea()
            Hosted { PlayerSurface.showing(m.player) }
                .ignoresSafeArea(edges: compact ? [] : .all).accessibilityHidden(true)
            #if os(macOS)
            Color.clear.contentShape(Rectangle())
                .onTapGesture { m.togglePlay() }
                .contextMenu { pictureMenu }
                .accessibilityHidden(true)
            #else
            GeometryReader { area in
                Color.clear.contentShape(Rectangle())
                    .gesture(SpatialTapGesture(count: 2).onEnded { tap in
                        m.skip(tap.location.x < area.size.width / 2 ? -5 : 5)
                        chrome.reveal()
                    }.exclusively(before: TapGesture().onEnded {
                        if compact { m.togglePlay() } else if playing { chrome.toggle() } else { chrome.reveal() }
                    }))
                    // Dragging across the picture moves frame by frame.
                    .simultaneousGesture(DragGesture(minimumDistance: 12)
                        .onChanged { drag in
                            let frames = Int(drag.translation.width / 8)
                            if frames != dragged { m.step(frames - dragged); dragged = frames }
                        }
                        .onEnded { _ in dragged = 0 })
            }
            .accessibilityHidden(true)
            #endif
            if m.duration == 0 {
                ProgressView().controlSize(.large).environment(\.colorScheme, .dark)
                    .accessibilityLabel(m.showing == .reel ? "Preparing highlights" : "Opening video")
            }
            if visible {
                controls.transition(.opacity)
            }
            #if os(iOS)
            // Along the top edge an iPad passes touches on to buttons only, so the picture never gets that tap.
            if !visible {
                Button { chrome.reveal() } label: { Color.clear.frame(height: 72).contentShape(Rectangle()) }
                    .buttonStyle(.plain).accessibilityHidden(true)
                    .frame(maxHeight: .infinity, alignment: .top)
            }
            // With no keyboard shortcut to press, adding must stay one tap away while the rest is hidden.
            if !visible, m.isVideo {
                CaptureButton().padding(26)
                    .frame(maxWidth: .infinity, maxHeight: .infinity, alignment: .bottomTrailing)
                    .transition(.opacity)
            }
            #endif
        }
        .animation(still ? nil : .easeOut(duration: 0.23), value: visible)
        .onContinuousHover { phase in
            if case .active(let point) = phase { chrome.pointer(point) }
        }
        .onReceive(m.head.$playing) { value in
            guard value != playing else { return }
            playing = value
            chrome.reveal()
        }
        .onChange(of: trimming) { chrome.reveal() }
        .onChange(of: browsing) { chrome.reveal() }
        #if os(macOS)
        .background {
            ScrollCatcher { event in
                chrome.event(event)
                guard !browsing else { return false }
                switch event.type {
                case .magnify: m.pinch(event)
                case .scrollWheel: m.scroll(event)
                default: return false
                }
                return true
            }
        }
        #endif
    }

    private var controls: some View {
        ZStack {
            VStack(spacing: 0) {
                HStack(spacing: compact ? 6 : 16) {
                    ReturnButton().keepVisible(chrome, "back")
                    Spacer(minLength: 0)
                    Group {
                        if trimming { TrimCommands() }
                        else { CollectionControls(browsing: $browsing) }
                    }
                    .keepVisible(chrome, "menu")
                }
                #if os(macOS)
                .padding(.top, 32)
                #else
                .padding(.top, 8)
                #endif
                Spacer()
                if m.duration > 0 {
                    Group {
                        if compact { PhoneDock(playing: playing) } else { Dock(playing: playing).frame(maxWidth: 1020) }
                    }
                    .keepVisible(chrome, "dock")
                    #if os(macOS)
                    .padding(.bottom, 28)
                    #else
                    .padding(.bottom, 8)
                    #endif
                    .background { GeometryReader { Color.clear.preference(key: DockHeight.self, value: $0.size.height) } }
                }
            }
            if m.duration > 0, !compact {
                HStack {
                    StepButton(direction: -1).keepVisible(chrome, "backward")
                    Spacer()
                    StepButton(direction: 1).keepVisible(chrome, "forward")
                }
            }
        }
        .padding(.horizontal, compact ? 12 : 26)
    }

    @ViewBuilder private var pictureMenu: some View {
        Button("Play or pause") { m.togglePlay() }
        Divider()
        Button("Back one frame") { m.step(-1) }
        Button("Forward one frame") { m.step(1) }
        if m.showing != .reel {
            Divider()
            Button("Start here") { m.markStart() }
            Button("End here") { m.markEnd() }
            if m.selection != nil { Button("Preview selection") { m.playSelection() } }
        }
    }
}

private struct ReturnButton: View {
    @EnvironmentObject private var m: Model
    @Environment(\.compact) private var compact
    private var choosing: Bool { m.isVideo && m.selection != nil }
    private var title: String {
        switch m.showing {
        case .video(let url): return choosing ? "Cancel" : ClipName(url).title
        case .shot(let id): return "Trim clip \((m.shots.firstIndex { $0.id == id } ?? 0) + 1)"
        case .reel: return "Highlights  ·  \((m.playingShot ?? 0) + 1) of \(m.shots.count)"
        case .nothing: return "Videos"
        }
    }
    private var label: String { choosing ? "Cancel selection" : m.isVideo ? "All videos" : "Go back" }
    var body: some View {
        Button {
            if choosing { m.selection = nil }
            else if m.isVideo { m.goHome() }
            else { m.close() }
        } label: {
            Label(title, systemImage: choosing ? "xmark" : "chevron.backward")
                .font(.system(size: 15, weight: .semibold)).lineLimit(1).minimumScaleFactor(0.85)
                .padding(.horizontal, compact ? 14 : 18).frame(height: 46).contentShape(Rectangle())
        }
        .buttonStyle(.plain).floating()
        .accessibilityLabel("\(label), \(title)").help(label)
    }
}

private struct StepButton: View {
    @EnvironmentObject private var m: Model
    let direction: Double
    private var label: String { "\(direction < 0 ? "Back" : "Forward") \(m.jump.formatted()) seconds" }
    var body: some View {
        Button { m.nudge(direction) } label: {
            Image(systemName: direction < 0 ? "chevron.left" : "chevron.right")
                .font(.system(size: 22, weight: .semibold))
                .frame(width: 54, height: 54).contentShape(Circle())
        }
        .buttonStyle(.plain).buttonRepeatBehavior(.enabled).floating(27)
        .accessibilityLabel(label).accessibilityHint("Press and hold to keep moving")
        .help("\(label). Hold to repeat.")
    }
}

private struct Dock: View {
    @EnvironmentObject private var m: Model
    @Environment(\.accessibilityReduceMotion) private var still
    @Environment(\.narrow) private var narrow
    let playing: Bool

    private var trimming: Bool { m.selection != nil }

    var body: some View {
        VStack(spacing: 4) {
            if narrow { if trimming { Filmstrip() } else { PositionBar() } }
            HStack(spacing: 16) {
                playButton
                if narrow { Spacer(minLength: 0) } else if trimming { Filmstrip() } else { PositionBar() }
                if trimming { trimButtons } else { watchButtons }
            }
        }
        .font(.system(size: 14, weight: .semibold)).buttonStyle(.plain)
        .padding(.leading, 14).padding(.trailing, 12).padding(.vertical, 11)
        .floating(trimming || narrow ? 26 : 33)
        .animation(still ? nil : .snappy(duration: 0.24), value: trimming)
    }

    private var playButton: some View {
        Button { m.togglePlay() } label: {
            Image(systemName: playing ? "pause.fill" : "play.fill")
                .font(.system(size: 21, weight: .semibold))
                .contentTransition(.symbolEffect(.replace))
                .frame(width: 44, height: 44).contentShape(Rectangle())
        }
        .accessibilityLabel(playing ? "Pause" : "Play").help(playing ? "Pause (Space)" : "Play (Space)")
    }

    @ViewBuilder private var trimButtons: some View {
        PreviewButton()
        if m.isVideo, !m.moments.isEmpty { MomentButton() }
        Button(m.editing == nil ? "Add clip" : "Done") {
            if m.editing == nil { m.addSelection() } else { m.close() }
        }
        .buttonStyle(ActionStyle())
        .help(m.editing == nil ? "Add to highlights (Return)" : "Finish editing (Esc)")
    }

    @ViewBuilder private var watchButtons: some View {
        Menu { SpeedChoices() } label: {
            Text(m.rate.formatted() + "×").font(.system(size: 15, weight: .semibold)).frame(minWidth: 36, minHeight: 44)
        }
        .menuStyle(.borderlessButton).menuIndicator(.hidden).fixedSize()
        .accessibilityLabel("Playback speed").accessibilityValue(m.rate.formatted() + " times")
        .help("Playback speed ([ or ])")
        if m.showing == .reel {
            Button { m.startExport() } label: { Label("Export…", systemImage: "square.and.arrow.up") }
                .buttonStyle(ActionStyle()).help("Save your highlights (⌘E)")
        } else {
            MomentButton()
            Button { m.markStart() } label: { Text("Start here").frame(height: 44).contentShape(Rectangle()) }
                .fixedSize().help("Start a clip here (I)")
            CaptureButton()
        }
    }
}

/// Everything within reach of a thumb: position on top, moving in the middle, the main action below.
private struct PhoneDock: View {
    @EnvironmentObject private var m: Model
    @Environment(\.accessibilityReduceMotion) private var still
    let playing: Bool

    var body: some View {
        VStack(spacing: 10) {
            if m.selection != nil { Filmstrip() } else { PositionBar() }
            HStack {
                if m.selection != nil { PreviewButton() }
                else {
                    Menu { SpeedChoices() } label: {
                        Text(m.rate.formatted() + "×").frame(width: 52, height: 44)
                    }
                    .accessibilityLabel("Playback speed").accessibilityValue(m.rate.formatted() + " times")
                }
                Spacer()
                round("chevron.left", "Back \(m.jump.formatted()) seconds") { m.nudge(-1) }.buttonRepeatBehavior(.enabled)
                Button { m.togglePlay() } label: {
                    Image(systemName: playing ? "pause.fill" : "play.fill").font(.system(size: 30))
                        .contentTransition(.symbolEffect(.replace))
                        .frame(width: 64, height: 52).contentShape(Rectangle())
                }
                .accessibilityLabel(playing ? "Pause" : "Play")
                round("chevron.right", "Forward \(m.jump.formatted()) seconds") { m.nudge(1) }.buttonRepeatBehavior(.enabled)
                Spacer()
                if m.isVideo { MomentButton(short: true) } else { Color.clear.frame(width: 52, height: 44) }
            }
            if m.selection != nil {
                Button(m.editing == nil ? "Add clip" : "Done") {
                    if m.editing == nil { m.addSelection() } else { m.close() }
                }
                .buttonStyle(ActionStyle(wide: true))
            } else if m.showing == .reel {
                Button { m.startExport() } label: { Label("Export", systemImage: "square.and.arrow.up") }
                    .buttonStyle(ActionStyle(wide: true))
            } else {
                HStack(spacing: 10) {
                    Button { m.markStart() } label: {
                        Text("Start here").padding(.horizontal, 16).frame(height: 52)
                            .background(.white.opacity(0.14), in: Capsule()).contentShape(Capsule())
                    }
                    CaptureButton(wide: true)
                }
            }
        }
        .font(.system(size: 15, weight: .semibold)).buttonStyle(.plain)
        .padding(14).floating(30)
        .animation(still ? nil : .snappy(duration: 0.26), value: m.selection != nil)
    }

    private func round(_ symbol: String, _ label: String, _ action: @escaping () -> Void) -> some View {
        Button(action: action) {
            Image(systemName: symbol).font(.system(size: 21, weight: .semibold))
                .frame(width: 48, height: 52).contentShape(Rectangle())
        }
        .accessibilityLabel(label)
    }
}

/// Listens to the video for cheers and other loud moments, then steps through them.
private struct MomentButton: View {
    @EnvironmentObject private var m: Model
    var short = false
    var body: some View {
        Button { m.moment(1) } label: {
            Group {
                if m.findingMoments { ProgressView().controlSize(.small) }
                else if short { Image(systemName: "waveform.badge.magnifyingglass").font(.system(size: 20)) }
                else { Label(m.moments.isEmpty ? "Find moments" : "Next", systemImage: "waveform.badge.magnifyingglass") }
            }
            .frame(width: short ? 52 : nil, height: 44).contentShape(Rectangle())
        }
        .fixedSize().disabled(m.findingMoments)
        .accessibilityLabel(m.findingMoments ? "Listening for loud moments" : "Next loud moment")
        .help("Go to the next loud moment, such as a cheer (N)")
    }
}

private struct CaptureButton: View {
    @EnvironmentObject private var m: Model
    var wide = false
    @ViewState private var seconds = 0
    private var title: String {
        seconds == 1 ? "Add last second" : "Add last \(seconds == 0 ? Int(m.quick) : seconds) seconds"
    }
    var body: some View {
        Button { m.grab() } label: {
            Label(title, systemImage: "plus").monospacedDigit()
        }
        .buttonStyle(ActionStyle(wide: wide)).disabled(seconds == 0)
        .accessibilityHint("Adds to the end of highlights without pausing")
        .help("Add the last few seconds and keep watching (G)")
        .onReceive(m.head.$time.combineLatest(m.$quick).map { Int(min($1, $0)) }.removeDuplicates()) { seconds = $0 }
    }
}

private struct TrimCommands: View {
    @EnvironmentObject private var m: Model
    var body: some View {
        HStack(spacing: 18) {
            Boundary(start: true)
            Boundary(start: false)
            if m.canUndo {
                Button { m.undo() } label: {
                    Image(systemName: "arrow.uturn.backward").frame(width: 30, height: 44).contentShape(Rectangle())
                }
                    .accessibilityLabel("Undo").help("Undo (⌘Z)")
            }
            MoreMenu()
        }
        .font(.system(size: 14, weight: .semibold)).buttonStyle(.plain)
        .padding(.leading, 20).padding(.trailing, 10).frame(height: 46).floating()
        .disabled(m.duration == 0)
    }
}

private struct Boundary: View {
    @EnvironmentObject private var m: Model
    @Environment(\.compact) private var compact
    let start: Bool
    var body: some View {
        Button { if start { m.markStart() } else { m.markEnd() } } label: {
            Text((start ? "Start" : "End") + (compact ? "" : " here"))
                .fixedSize().frame(height: 44).contentShape(Rectangle())
        }
        .accessibilityLabel(start ? "Start here" : "End here")
        .help(start ? "Move the start here (I)" : "Move the end here (O)")
        .accessibilityValue(clock((start ? m.selection?.lowerBound : m.selection?.upperBound) ?? 0, tenths: true))
        .accessibilityHint("Activate to use this position or adjust to move this edge")
        .accessibilityAdjustableAction { change in
            guard let s = m.selection else { return }
            m.player.pause()
            let delta = change == .increment ? m.jump : -m.jump
            if start { m.setSelection(min(s.lowerBound + delta, s.upperBound - 0.1), s.upperBound) }
            else { m.setSelection(s.lowerBound, max(s.upperBound + delta, s.lowerBound + 0.1)) }
            if let updated = m.selection { m.scrub(to: start ? updated.lowerBound : updated.upperBound, slack: 0) }
        }
    }
}

private struct PreviewButton: View {
    @EnvironmentObject private var m: Model
    @ViewState private var seconds = 0.0
    var body: some View {
        Button { m.playSelection() } label: {
            VStack(spacing: 3) {
                Label("Preview", systemImage: "play.fill")
                Text(String(format: "%.1f s", seconds / (m.editing?.pace ?? 1))).monospacedDigit().foregroundStyle(trimYellow)
            }
            .frame(minWidth: 78)
        }
        .help("Play just this clip (P)")
        .onReceive(m.trim.compactMap { $0 }.map { (($0.upperBound - $0.lowerBound) * 40).rounded() / 40 }
            .removeDuplicates()) { seconds = $0 }
    }
}
