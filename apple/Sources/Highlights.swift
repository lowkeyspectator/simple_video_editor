import SwiftUI

struct CollectionControls: View {
    @EnvironmentObject private var m: Model
    @Environment(\.compact) private var compact
    @Binding var browsing: Bool

    var body: some View {
        HStack(spacing: 8) {
            #if os(iOS)
            if m.showing == .nothing, !m.videos.isEmpty {
                if m.importing > 0 { ProgressView().padding(.horizontal, 6).accessibilityLabel("Adding videos") }
                AddVideosMenu { Image(systemName: "plus").frame(width: 32, height: 36).contentShape(Rectangle()) }
                    .accessibilityLabel("Add videos")
            }
            #endif
            if !m.shots.isEmpty {
                if m.showing != .reel {
                    Button { m.show(.reel, play: true) } label: {
                        Group {
                            if compact { Image(systemName: "play.fill") }
                            else { Label("Highlights", systemImage: "play.fill") }
                        }
                            .padding(.horizontal, 6).frame(height: 36)
                            .contentShape(Rectangle())
                    }
                    .help("Play highlights (\(clock(m.total)))")
                    .accessibilityLabel("Play highlights, \(clock(m.total))")
                    .contextMenu {
                        Button("Play from beginning") { m.show(.reel, play: true) }
                        Button("Play the ending") { m.playEnding() }
                    }
                }
                Button { browsing.toggle() } label: {
                    HStack(spacing: 6) {
                        Image(systemName: "rectangle.stack.fill")
                            .symbolEffect(.bounce, value: m.justAdded)
                        Text("\(m.shots.count)").monospacedDigit().contentTransition(.numericText())
                    }
                    .frame(height: 36).padding(.horizontal, 6).contentShape(Rectangle())
                }
                .help("View, trim or reorder clips")
                .accessibilityLabel(m.shots.count == 1 ? "Show your clip" : "Show all \(m.shots.count) clips")
            }
            MoreMenu()
        }
        .font(.system(size: 14, weight: .semibold))
        .buttonStyle(.plain).padding(.horizontal, 10).padding(.vertical, 5).floating(lightMenus: true)
    }
}

/// Slow motion and sound for one clip.
struct ClipChoices: View {
    @EnvironmentObject private var m: Model
    let shot: Shot
    var body: some View {
        Picker("Clip speed", selection: Binding(get: { shot.pace }, set: { m.setPace(shot.id, $0) })) {
            ForEach(Model.paces, id: \.self) { Text($0 == 1 ? "Normal" : $0.formatted() + "×").tag($0) }
        }
        .pickerStyle(.menu)
        Picker("Clip volume", selection: Binding(get: { shot.loudness }, set: { m.setLevel(shot.id, $0) })) {
            ForEach(Model.levels, id: \.self) {
                Text($0 == 0 ? "Muted" : $0.formatted(.percent)).tag($0)
            }
        }
        .pickerStyle(.menu)
    }
}

struct SpeedChoices: View {
    @EnvironmentObject private var m: Model
    var body: some View {
        Picker("Playback speed", selection: Binding(get: { m.rate }, set: { m.setRate($0) })) {
            ForEach(Model.rates, id: \.self) { speed in Text(speed.formatted() + "×").tag(speed) }
        }
        .pickerStyle(.inline)
    }
}

struct MoreMenu: View {
    @EnvironmentObject private var m: Model

    var body: some View {
        Menu {
            if let shot = m.editing {
                ClipChoices(shot: shot)
                Button("Split here") { m.split() }
                Button("Remove clip", role: .destructive) { m.remove(shot.id) }
                Divider()
            }
            if m.showing != .nothing {
                Menu("Playback") { playback }
                Divider()
            }
            if m.canUndo { Button("Undo") { m.undo() } }
            if m.canRedo { Button("Redo") { m.redo() } }
            if !m.shots.isEmpty {
                Button("Play highlights") { m.show(.reel, play: true) }
                Button("Play the ending") { m.playEnding() }
                Button("Export highlights…") { m.startExport() }
                Divider()
            }
            #if os(macOS)
            if m.shots.isEmpty, let url = m.suggested {
                Button("Use \(url.lastPathComponent)") { m.addWhole([url]) }
            }
            Button(m.shots.isEmpty ? "Use existing highlights…" : "Add whole videos…") { m.pickExisting() }
            Button("Choose video folder…") { chooseFolder(m) }
            #endif
            Divider()
            Link("Privacy policy", destination: URL(string: "https://github.com/lowkeyspectator/simple_video_editor/blob/main/PRIVACY.md")!)
            #if os(iOS)
            // On a Mac this is in the About window.
            Text("Simple Video Highlights \(Bundle.main.object(forInfoDictionaryKey: "CFBundleShortVersionString") as? String ?? "")")
            #endif
        } label: {
            Image(systemName: "ellipsis").font(.system(size: 17, weight: .bold))
                .frame(width: 32, height: 36).contentShape(Rectangle())
        }
        .menuStyle(.borderlessButton).menuIndicator(.hidden).fixedSize()
        .accessibilityLabel("More options").help("More options")
    }

    @ViewBuilder private var playback: some View {
        Menu("Playback speed") { SpeedChoices() }
        Picker("Jump by", selection: $m.jump) {
            ForEach(Model.jumps, id: \.self) { value in Text(value.formatted() + " s").tag(value) }
        }
        .pickerStyle(.menu)
        Picker("Quick add length", selection: $m.quick) {
            ForEach(Model.quickLengths, id: \.self) { value in Text("\(Int(value)) seconds").tag(value) }
        }
        .pickerStyle(.menu)
        if m.selection != nil {
            Button("Zoom in") { m.zoomIn() }
            Button("Zoom out") { m.zoomOut() }
        }
        if m.isVideo {
            Button("Next loud moment") { m.moment(1) }
            Button("Previous loud moment") { m.moment(-1) }
        }
    }
}

struct Storyboard: View {
    @EnvironmentObject private var m: Model
    @Environment(\.accessibilityReduceMotion) private var still
    @Environment(\.short) private var short
    /// In a sheet over the player, as on a phone.
    var compact = false
    let close: () -> Void
    @ViewState private var target: UUID?
    @ViewState private var lifted: UUID?
    @ViewState private var shift: CGFloat = 0
    private let pitch: CGFloat = 80

    var body: some View {
        VStack(spacing: short ? 8 : 14) {
            HStack {
                VStack(alignment: .leading, spacing: 2) {
                    Text("Highlights").font(.system(size: 23, weight: .bold)).accessibilityAddTraits(.isHeader)
                    Text("\(m.shots.count) \(m.shots.count == 1 ? "clip" : "clips")  ·  \(clock(m.total))")
                        .monospacedDigit()
                }
                Spacer()
                if !m.securing.isEmpty {
                    Image(systemName: "arrow.down.doc")
                        .help("Saving a copy. Keep the original until this finishes.")
                        .accessibilityLabel("Saving footage")
                }
                Button(action: close) { Image(systemName: "xmark").frame(width: 40, height: 40).contentShape(Rectangle()) }
                    .buttonStyle(.plain).accessibilityLabel("Close clips")
            }
            list
                .overlay(alignment: .bottom) {
                    if compact, let message = m.toast {
                        ToastBar(message: message).padding(.bottom, 4)
                            .transition(still ? .opacity : .move(edge: .bottom).combined(with: .opacity))
                    }
                }
                .animation(still ? nil : .snappy(duration: 0.28), value: m.toast)
            // Closer together on a short window, so two clips still fit. Each control stays at least 44 points tall.
            VStack(spacing: short ? 4 : 14) {
                FinishControls()
                HStack {
                    Button {
                        close()
                        m.show(.reel, play: true)
                    } label: { Label("Play all", systemImage: "play.fill").frame(minHeight: 44).contentShape(Rectangle()) }
                    Spacer()
                    Button {
                        close()     // on a phone the clips are a sheet too, and only one can be open
                        m.startExport(fromClips: true)
                    } label: { Label("Export…", systemImage: "square.and.arrow.up") }
                        .buttonStyle(ActionStyle())
                }
                .font(.headline).buttonStyle(.plain)
            }
        }
        .padding(.horizontal, 18)
        .padding(.vertical, short ? 8 : 18)
        .modifier(FindingVideos())
        .onDrop(of: [.fileURL], isTargeted: nil) { items in droppedFiles(items) { m.addWhole($0) } }
    }

    private var list: some View {
        ScrollViewReader { scroll in
            ScrollView {
                LazyVStack(spacing: 8) {
                    ForEach(Array(m.shots.enumerated()), id: \.element.id) { i, shot in
                        ShotRow(shot: shot, index: i, reorder: AnyGesture(drag(shot.id).map { _ in () }))
                            .id(shot.id)
                            .overlay(alignment: .top) {
                                if target == shot.id { Rectangle().fill(Color.accentColor).frame(height: 3) }
                            }
                            .offset(y: displacement(i, shot.id))
                            .zIndex(lifted == shot.id ? 1 : 0)
                            .animation(still || lifted == shot.id ? nil : .easeOut(duration: 0.15), value: landing)
                            #if os(macOS)
                            .highPriorityGesture(drag(shot.id))
                            #endif
                            .onDrop(of: [.fileURL], isTargeted: Binding(
                                get: { target == shot.id },
                                set: { flag in
                                    if flag { target = shot.id } else if target == shot.id { target = nil }
                                })
                            ) { items in
                                target = nil
                                return droppedFiles(items) { m.addWhole($0, at: i) }
                            }
                    }
                    #if os(macOS)
                    Button { m.pickExisting() } label: {
                        Label("Add video…", systemImage: "plus").frame(height: 34)
                    }
                    .buttonStyle(.link)
                    #endif
                }
            }
            .onAppear {
                if let i = m.playingShot, m.shots.indices.contains(i) {
                    scroll.scrollTo(m.shots[i].id, anchor: .center)
                } else if let last = m.shots.last { scroll.scrollTo(last.id, anchor: .bottom) }
            }
            .onChange(of: m.playingShot) { _, i in
                guard lifted == nil, let i, m.shots.indices.contains(i) else { return }
                withAnimation(still ? nil : .easeOut(duration: 0.2)) { scroll.scrollTo(m.shots[i].id) }
            }
        }
    }

    private var landing: Int? {
        guard let lifted, let i = m.shots.firstIndex(where: { $0.id == lifted }) else { return nil }
        return min(m.shots.count - 1, max(0, i + Int((shift / pitch).rounded())))
    }

    private func displacement(_ index: Int, _ id: UUID) -> CGFloat {
        if id == lifted { return shift }
        guard let to = landing, let from = m.shots.firstIndex(where: { $0.id == lifted }) else { return 0 }
        if index > from && index <= to { return -pitch }
        if index < from && index >= to { return pitch }
        return 0
    }

    private func drag(_ id: UUID) -> some Gesture {
        DragGesture(minimumDistance: 5, coordinateSpace: .global)
            .onChanged { event in
                lifted = id
                shift = event.translation.height
            }
            .onEnded { _ in
                if let landing { m.move(id, to: landing) }
                lifted = nil
                shift = 0
            }
    }
}

private struct ShotRow: View {
    @EnvironmentObject private var m: Model
    let shot: Shot
    let index: Int
    let reorder: AnyGesture<Void>
    @ViewState private var hover = false

    private var active: Bool { m.showing == .reel && m.playingShot == index }
    private func play() {
        m.show(.reel, at: m.begins(index), play: true)
    }
    private var missing: Bool { m.missing.contains(shot.id) }
    private func edit() { if missing { find() } else { m.show(.shot(shot.id)) } }
    private func find() { m.findVideo(for: shot.id) }
    private func move(_ to: Int) { m.move(shot.id, to: to) }
    private func earlier() { move(index - 1) }
    private func later() { move(index + 1) }
    private var last: Bool { index + 1 == m.shots.count }

    private var detail: String {
        guard !missing else { return "Missing" }
        var parts = [String(format: "%.1f s", shot.duration)]
        if shot.pace != 1 { parts.append(shot.pace.formatted() + "×") }
        if shot.loudness == 0 { parts.append("Muted") } else if shot.loudness < 1 { parts.append(shot.loudness.formatted(.percent)) }
        return parts.joined(separator: " · ")
    }

    @ViewBuilder private var artwork: some View {
        if let source = m.located[shot.id] {
            let moment = max(0, shot.start - source.offset + min(4, shot.length / 2))
            Thumbnail(request: FrameRequest(url: source.url, time: moment, tolerance: min(1, shot.length / 3)))
        } else {
            Color(white: 0.14).overlay {
                if missing {
                    Image(systemName: "exclamationmark.triangle.fill").font(.system(size: 20))
                        .foregroundStyle(trimYellow).accessibilityLabel("Missing")
                }
            }
        }
    }

    private var row: some View {
        HStack(spacing: 12) {
            artwork.frame(width: 106, height: 60).clipShape(RoundedRectangle(cornerRadius: 9))
            VStack(alignment: .leading, spacing: 4) {
                Text(missing ? "Clip \(index + 1)  ·  Missing" : "Clip \(index + 1)").font(.headline)
                if missing {
                    // The name tells which video to look for. The whole row is the button.
                    Text(shot.title).font(.system(size: 11)).lineLimit(1).truncationMode(.middle)
                    if m.search.checking == shot.id {
                        ProgressView().controlSize(.small).accessibilityLabel("Checking the video")
                    } else {
                        Text("Find video…").font(.system(size: 12, weight: .semibold)).foregroundStyle(.black)
                            .padding(.horizontal, 10).padding(.vertical, 2).background(trimYellow, in: Capsule())
                    }
                } else { Text(detail).monospacedDigit() }
            }
            Spacer(minLength: 0)
            Image(systemName: active ? "speaker.wave.2.fill" : "line.3.horizontal")
                #if os(iOS)
                // Dragging the row itself scrolls the list, so only the handle reorders.
                .frame(width: 44, height: 60).contentShape(Rectangle())
                .highPriorityGesture(reorder)
                #else
                .padding(.trailing, 6)
                #endif
        }
        .padding(6)
        .background(active ? trimYellow : Color.primary.opacity(hover ? 0.09 : 0),
                    in: RoundedRectangle(cornerRadius: 14))
        .foregroundStyle(active ? Color.black : Color.primary)
        .contentShape(Rectangle())
    }

    private var description: String {
        "Clip \(index + 1) of \(m.shots.count), \(shot.title), \(detail)"
    }
    private var status: String {
        if missing { return "Missing footage" }
        return active ? "Current clip" : ""
    }
    private var accessibleRow: some View {
        Button(action: edit) { row }
        .buttonStyle(.plain).onHover { hover = $0 }
        .accessibilityLabel(Text(description))
        .accessibilityValue(Text(status))
        .accessibilityHint(missing ? "Choose where the video is now" : "Open to trim, or use actions to reorder")
    }
    var body: some View {
        accessibleRow
        .accessibilityAction(named: Text("Move earlier")) { earlier() }
        .accessibilityAction(named: Text("Move later")) { later() }
        .accessibilityAction(named: Text("Play from here")) { play() }
        .accessibilityAction(named: Text("Remove")) { m.remove(shot.id) }
        .accessibilityAction(named: Text("Duplicate")) { m.duplicate(shot.id) }
        .help("\(shot.title)\n\(missing ? "Click to find the video." : "Click to trim.") Drag to reorder.")
        .contextMenu { actions }
    }

    @ViewBuilder private var actions: some View {
        if missing { Button("Find video…", action: find) } else { Button("Edit clip", action: edit) }
        Button("Play all from here", action: play)
        Button("Duplicate") { m.duplicate(shot.id) }
        Divider()
        ClipChoices(shot: shot)
        Divider()
        Button("Move to start") { move(0) }.disabled(index == 0)
        Button("Move earlier", action: earlier).disabled(index == 0)
        Button("Move later", action: later).disabled(last)
        Button("Move to end") { move(m.shots.count) }.disabled(last)
        Divider()
        Button("Remove", role: .destructive) { m.remove(shot.id) }
    }
}
