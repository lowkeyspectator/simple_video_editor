import AVFoundation
import SwiftUI

private struct PlayerSurface: NSViewRepresentable {
    let player: AVPlayer
    final class Surface: NSView {
        override func makeBackingLayer() -> CALayer { AVPlayerLayer() }
    }
    func makeNSView(context: Context) -> Surface {
        let view = Surface()
        view.wantsLayer = true
        let layer = view.layer as? AVPlayerLayer
        layer?.videoGravity = .resizeAspect
        layer?.player = player
        return view
    }
    func updateNSView(_ view: Surface, context: Context) {}
}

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
            while let until = self?.deadline, until > .now {
                try? await Task.sleep(until: until, clock: .continuous)
            }
            guard let self else { return }
            self.timer = nil
            guard self.over.isEmpty, !self.keyboard else { return }
            // A native menu can consume the mouse-up inside its own event loop.
            if NSEvent.pressedMouseButtons != 0 { self.reveal() }
            else { self.idle = true }
        }
    }

    func hover(_ name: String, _ inside: Bool) {
        if inside { over.insert(name) }
        else if over.remove(name) == nil { return }
        reveal()
    }

    func event(_ event: NSEvent) {
        switch event.type {
        case .keyDown:
            if event.keyCode == 48 { keyboard = true }
        case .leftMouseDown: keyboard = false
        default: break
        }
        reveal()
    }
}

private extension View {
    func keepVisible(_ chrome: Chrome, _ name: String) -> some View {
        onHover { chrome.hover(name, $0) }
            .onDisappear { chrome.hover(name, false) }
    }
}

struct Cinema: View {
    @EnvironmentObject private var m: Model
    @Environment(\.accessibilityReduceMotion) private var still
    @Environment(\.accessibilityVoiceOverEnabled) private var voiceOver
    @StateObject private var chrome = Chrome()
    @ViewState private var playing = false
    @Binding var browsing: Bool

    private var trimming: Bool { m.selection != nil || m.editing != nil }
    private var visible: Bool {
        !playing || trimming || voiceOver || browsing || !chrome.idle || m.duration == 0
    }

    var body: some View {
        ZStack {
            Color.black
            PlayerSurface(player: m.player).accessibilityHidden(true)
            Color.clear.contentShape(Rectangle())
                .onTapGesture { m.togglePlay() }
                .contextMenu { pictureMenu }
                .accessibilityHidden(true)
            if m.duration == 0 {
                ProgressView().controlSize(.large).environment(\.colorScheme, .dark)
                    .accessibilityLabel(m.showing == .reel ? "Preparing highlights" : "Opening video")
            }
            if visible {
                controls.transition(.opacity)
            }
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
    }

    private var controls: some View {
        ZStack {
            VStack(spacing: 0) {
                HStack(spacing: 16) {
                    ReturnButton().keepVisible(chrome, "back")
                    Spacer(minLength: 8)
                    Group {
                        if trimming { TrimCommands() }
                        else { CollectionControls(browsing: $browsing) }
                    }
                    .keepVisible(chrome, "menu")
                }
                .padding(.top, 32)
                Spacer()
                if m.duration > 0 {
                    Dock(playing: playing)
                        .frame(maxWidth: 1020)
                        .keepVisible(chrome, "dock")
                        .padding(.bottom, 28)
                }
            }
            if m.duration > 0 {
                HStack {
                    StepButton(direction: -1).keepVisible(chrome, "backward")
                    Spacer()
                    StepButton(direction: 1).keepVisible(chrome, "forward")
                }
            }
        }
        .padding(.horizontal, 26)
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
                .font(.system(size: 15, weight: .semibold)).lineLimit(1)
                .padding(.horizontal, 18).frame(height: 46).contentShape(Rectangle())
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
    let playing: Bool
    var body: some View {
        HStack(spacing: 14) {
            Button { m.togglePlay() } label: {
                Image(systemName: playing ? "pause.fill" : "play.fill")
                    .font(.system(size: 21, weight: .semibold))
                    .frame(width: 38, height: 42).contentShape(Rectangle())
            }
            .accessibilityLabel(playing ? "Pause" : "Play").help(playing ? "Pause (Space)" : "Play (Space)")
            if m.selection != nil {
                Filmstrip()
                PreviewButton()
                Button(m.editing == nil ? "Add clip" : "Done") {
                    if m.editing == nil { m.addSelection() } else { m.close() }
                }
                .buttonStyle(ActionStyle())
                .help(m.editing == nil ? "Add to highlights (Return)" : "Finish editing (Esc)")
            } else {
                PositionBar()
                Menu { SpeedChoices() } label: {
                    Text(m.rate.formatted() + "×").font(.system(size: 15, weight: .semibold)).frame(height: 36)
                }
                .menuStyle(.borderlessButton).menuIndicator(.hidden).fixedSize()
                .accessibilityLabel("Playback speed").accessibilityValue(m.rate.formatted() + " times")
                .help("Playback speed ([ or ])")
                if m.showing == .reel {
                    Button { m.export() } label: { Label("Export…", systemImage: "square.and.arrow.up") }
                        .buttonStyle(ActionStyle()).help("Save your highlights (⌘E)")
                } else {
                    Button("Start here") { m.markStart() }.fixedSize().help("Start a clip here (I)")
                    CaptureButton()
                }
            }
        }
        .font(.system(size: 14, weight: .semibold)).buttonStyle(.plain)
        .padding(.leading, 14).padding(.trailing, 12).padding(.vertical, 11)
        .floating(m.selection == nil ? 32 : 25)
        .animation(still ? nil : .snappy(duration: 0.24), value: m.selection != nil)
    }
}

private struct CaptureButton: View {
    @EnvironmentObject private var m: Model
    @ViewState private var seconds = 0
    private var title: String {
        seconds == 1 ? "Add last second" : "Add last \(seconds == 0 ? Int(m.quick) : seconds) seconds"
    }
    var body: some View {
        Button { m.grab() } label: {
            Label(title, systemImage: "plus").monospacedDigit()
        }
        .buttonStyle(ActionStyle()).disabled(seconds == 0)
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
                Button { m.undo() } label: { Image(systemName: "arrow.uturn.backward") }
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
    let start: Bool
    var body: some View {
        Button(start ? "Start here" : "End here") {
            if start { m.markStart() } else { m.markEnd() }
        }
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
    @ViewState private var length = ""
    var body: some View {
        Button { m.playSelection() } label: {
            VStack(spacing: 3) {
                Label("Preview", systemImage: "play.fill")
                Text(length).monospacedDigit().foregroundStyle(trimYellow)
            }
            .frame(minWidth: 78)
        }
        .help("Play just this clip (P)")
        .onReceive(m.trim.compactMap { $0 }.map { Int((($0.upperBound - $0.lowerBound) * 10).rounded()) }
            .removeDuplicates()) { ticks in
                length = String(format: "%.1f s", Double(ticks) / 10)
            }
    }
}
