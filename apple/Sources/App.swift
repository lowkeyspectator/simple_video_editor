import SwiftUI
#if os(macOS)
import AppKit

extension Model {
    func pickExisting() {
        let p = NSOpenPanel()
        p.allowedContentTypes = [.mpeg4Movie, .quickTimeMovie]
        p.allowsMultipleSelection = true
        p.directoryURL = FileManager.default.urls(for: .moviesDirectory, in: .userDomainMask)[0]
        p.prompt = "Add"
        if p.runModal() == .OK { addWhole(p.urls) }
    }

    /// Returns true when the key was one of ours.
    func key(_ e: NSEvent) -> Bool {
        // The menu takes ⇧⌘Z for ⌘Z and undoes once more, so redo is caught first.
        if e.modifierFlags.intersection([.command, .control, .option, .shift]) == [.command, .shift],
           e.charactersIgnoringModifiers?.lowercased() == "z" { redo(); return true }
        guard e.modifierFlags.intersection([.command, .control, .option]).isEmpty else { return false }
        switch e.keyCode {
        case 49: togglePlay()
        case 123: if e.modifierFlags.contains(.shift) { step(-1) } else { nudge(-1) }
        case 124: if e.modifierFlags.contains(.shift) { step(1) } else { nudge(1) }
        case 36, 76: addSelection()
        case 51, 117: if let s = editing { remove(s.id) } else { return false }
        case 53:
            if editing != nil || showing == .reel { close() } else if selection != nil { selection = nil } else { return false }
        default:
            switch e.charactersIgnoringModifiers?.lowercased() {
            case "i": markStart()
            case "o": markEnd()
            case "g": grab()
            case "p": playSelection()
            case "e": playEnding()
            case "j": skip(-5)
            case "l": skip(5)
            case ",", "<": step(-1)
            case ".", ">": step(1)
            case "[": changeRate(-1)
            case "]": changeRate(1)
            case "-": zoomOut()
            case "=", "+": zoomIn()
            case "n": moment(1)
            case "b": moment(-1)
            case "s": if editing != nil { split() } else { return false }
            default: return false
            }
        }
        return true
    }
}

final class Delegate: NSObject, NSApplicationDelegate {
    weak var model: Model?
    func applicationShouldTerminateAfterLastWindowClosed(_ a: NSApplication) -> Bool { true }
    func applicationShouldTerminate(_ a: NSApplication) -> NSApplication.TerminateReply {
        guard let model else { return .terminateNow }
        if model.exportProgress == nil {
            if !model.hasPendingCopies { return .terminateNow }
            Task {
                while !(await model.finishSecuring()) {
                    let q = NSAlert()
                    q.messageText = "Still copying the footage for your clips"
                    q.informativeText = "If you quit now, keep the original videos until you have opened simple_video_editor again."
                    q.addButton(withTitle: "Keep waiting"); q.addButton(withTitle: "Quit anyway")
                    if q.runModal() == .alertSecondButtonReturn { break }
                }
                a.reply(toApplicationShouldTerminate: true)
            }
            return .terminateLater
        }
        let q = NSAlert()
        q.messageText = "An export is still running"
        q.informativeText = "If you quit now, the video won't be saved."
        q.addButton(withTitle: "Keep exporting"); q.addButton(withTitle: "Quit anyway")
        return q.runModal() == .alertFirstButtonReturn ? .terminateCancel : .terminateNow
    }
}

#endif

@main struct SimpleVideoEditorApp: App {
    #if os(macOS)
    @NSApplicationDelegateAdaptor(Delegate.self) var delegate
    #endif
    @StateObject private var model = Model()

    #if os(macOS)
    init() {
        // Version 1 had another identifier, and macOS files settings under it. Bring them along once.
        let now = "io.github.lowkeyspectator.simplevideoeditor", before = "local.simplevideoeditor"
        let d = UserDefaults.standard
        guard Bundle.main.bundleIdentifier == now, !d.bool(forKey: "movedSettings") else { return }
        for (key, value) in d.persistentDomain(forName: before) ?? [:] where d.persistentDomain(forName: now)?[key] == nil {
            d.set(value, forKey: key)
        }
        d.set(true, forKey: "movedSettings")
    }
    #endif

    var body: some Scene {
        #if os(macOS)
        Window("simple_video_editor", id: "main") {
            ContentView().environmentObject(model)
                .frame(minWidth: 900, minHeight: 680)
                .onAppear(perform: listen)
        }
        .defaultSize(width: 1280, height: 860)
        .windowStyle(.hiddenTitleBar)
        .commands { EditorCommands(model: model) }
        #else
        WindowGroup { ContentView().environmentObject(model) }
            .commands { EditorCommands(model: model) }
        #endif
    }

    #if os(macOS)
    private func listen() {
        delegate.model = model
        // Back and forward buttons on the side of a mouse.
        NSEvent.addLocalMonitorForEvents(matching: .otherMouseDown) { e in
            let handled = MainActor.assumeIsolated {
                guard e.buttonNumber == 3 || e.buttonNumber == 4, NSApp.modalWindow == nil, model.export == nil else { return false }
                model.nudge(e.buttonNumber == 3 ? -1 : 1)
                return true
            }
            return handled ? nil : e
        }
        #if DRIVE
        drive(model)
        #endif
        NSEvent.addLocalMonitorForEvents(matching: .keyDown) { e in
            let handled = MainActor.assumeIsolated {
                guard NSApp.modalWindow == nil, let w = e.window, w.attachedSheet == nil, !w.isSheet, !(w is NSPanel),
                      !(w.firstResponder is NSText) else { return false }
                return model.key(e)
            }
            return handled ? nil : e
        }
    }
    #endif
}

/// Also what an iPad shows while ⌘ is held on a keyboard.
struct EditorCommands: Commands {
    @ObservedObject var model: Model

    var body: some Commands {
        // Lists every shortcut. On a Mac the single keys are handled in Model.key, before the menu sees them.
        CommandMenu("Clip") {
            Button("Add Last \(Int(model.quick)) Seconds") { model.grab() }.keyboardShortcut("g", modifiers: [])
            Button("Start Here") { model.markStart() }.keyboardShortcut("i", modifiers: [])
            Button("End Here") { model.markEnd() }.keyboardShortcut("o", modifiers: [])
            Button("Preview") { model.playSelection() }.keyboardShortcut("p", modifiers: [])
            Button("Add to Highlights") { model.addSelection() }.keyboardShortcut(.return, modifiers: [])
            Divider()
            Button("Next Loud Moment") { model.moment(1) }.keyboardShortcut("n", modifiers: [])
            Button("Previous Loud Moment") { model.moment(-1) }.keyboardShortcut("b", modifiers: [])
            Divider()
            Button("Split Here") { if model.editing != nil { model.split() } }.keyboardShortcut("s", modifiers: [])
        }
        CommandMenu("Playback") {
            Button("Play or Pause") { model.togglePlay() }.keyboardShortcut(.space, modifiers: [])
            Button("Back One Step") { model.nudge(-1) }.keyboardShortcut(.leftArrow, modifiers: [])
            Button("Forward One Step") { model.nudge(1) }.keyboardShortcut(.rightArrow, modifiers: [])
            Button("Back One Frame") { model.step(-1) }.keyboardShortcut(",", modifiers: [])
            Button("Forward One Frame") { model.step(1) }.keyboardShortcut(".", modifiers: [])
            Button("Back 5 Seconds") { model.skip(-5) }.keyboardShortcut("j", modifiers: [])
            Button("Forward 5 Seconds") { model.skip(5) }.keyboardShortcut("l", modifiers: [])
            Button("Slower") { model.changeRate(-1) }.keyboardShortcut("[", modifiers: [])
            Button("Faster") { model.changeRate(1) }.keyboardShortcut("]", modifiers: [])
            Divider()
            Button("Zoom In") { model.zoomIn() }.keyboardShortcut("=", modifiers: [])
            Button("Zoom Out") { model.zoomOut() }.keyboardShortcut("-", modifiers: [])
            Divider()
            Button("Play Highlights") { if !model.shots.isEmpty { model.show(.reel, play: true) } }
            Button("Play the Ending") { model.playEnding() }.keyboardShortcut("e", modifiers: [])
        }
        CommandGroup(replacing: .undoRedo) {
            // Never greyed out: the menu can lag behind, and would then swallow a quick ⌘Z.
            Button("Undo") { model.undo() }.keyboardShortcut("z")
            Button("Redo") { model.redo() }.keyboardShortcut("z", modifiers: [.command, .shift])
        }
        CommandGroup(replacing: .newItem) {
            #if os(macOS)
            Button("Choose Video Folder…") { chooseFolder(model) }
            Button("Add videos to highlights…") { model.pickExisting() }.keyboardShortcut("o")
            #endif
            Button("Export…") { model.startExport() }.keyboardShortcut("e")
        }
    }
}
