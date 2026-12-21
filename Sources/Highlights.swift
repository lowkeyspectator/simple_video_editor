import SwiftUI

struct CollectionControls: View {
    @EnvironmentObject private var m: Model
    @Binding var browsing: Bool

    var body: some View {
        HStack(spacing: 8) {
            if !m.shots.isEmpty {
                if m.showing != .reel {
                    Button { m.show(.reel, play: true) } label: {
                        Label("Highlights", systemImage: "play.fill")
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
                        Text("\(m.shots.count)").monospacedDigit()
                    }
                    .frame(height: 36).padding(.horizontal, 6).contentShape(Rectangle())
                }
                .help("View, trim or reorder clips")
                .accessibilityLabel("Show all \(m.shots.count) clips")
            }
            MoreMenu()
        }
        .font(.system(size: 14, weight: .semibold))
        .buttonStyle(.plain).padding(.horizontal, 10).padding(.vertical, 5).floating()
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
            if m.showing != .nothing {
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
                if let shot = m.editing {
                    Button("Split here") { m.split() }
                    Button("Remove clip", role: .destructive) { m.remove(shot.id) }
                }
                Divider()
            }
            if m.canUndo { Button("Undo") { m.undo() } }
            if !m.shots.isEmpty {
                Button("Play highlights") { m.show(.reel, play: true) }
                Button("Play the ending") { m.playEnding() }
                Button("Export highlights…") { m.export() }
                Divider()
            }
            if m.shots.isEmpty, let url = m.suggested {
                Button("Use \(url.lastPathComponent)") { m.addWhole([url]) }
            }
            Button(m.shots.isEmpty ? "Use existing highlights…" : "Add whole videos…") { m.pickExisting() }
            Button("Choose video folder…") { chooseFolder(m) }
        } label: {
            Image(systemName: "ellipsis").font(.system(size: 17, weight: .bold))
                .frame(width: 32, height: 36).contentShape(Rectangle())
        }
        .menuStyle(.borderlessButton).menuIndicator(.hidden).fixedSize()
        .accessibilityLabel("More options").help("More options")
    }
}

struct Storyboard: View {
    @EnvironmentObject private var m: Model
    @Environment(\.accessibilityReduceMotion) private var still
    let close: () -> Void
    @ViewState private var target: UUID?
    @ViewState private var lifted: UUID?
    @ViewState private var shift: CGFloat = 0
    private let pitch: CGFloat = 80

    var body: some View {
        VStack(spacing: 14) {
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
                Button(action: close) { Image(systemName: "xmark").frame(width: 30, height: 30) }
                    .buttonStyle(.plain).accessibilityLabel("Close clips")
            }
            list
            HStack {
                Button {
                    close()
                    m.show(.reel, play: true)
                } label: { Label("Play all", systemImage: "play.fill") }
                Spacer()
                Button { m.export() } label: { Label("Export…", systemImage: "square.and.arrow.up") }
                    .buttonStyle(ActionStyle())
            }
            .font(.headline).buttonStyle(.plain)
        }
        .padding(18)
        .background(Color(nsColor: .windowBackgroundColor), in: RoundedRectangle(cornerRadius: 24))
        .shadow(color: .black.opacity(0.28), radius: 20, y: 6)
        .onDrop(of: [.fileURL], isTargeted: nil) { items in droppedFiles(items) { m.addWhole($0) } }
    }

    private var list: some View {
        ScrollViewReader { scroll in
            ScrollView {
                LazyVStack(spacing: 8) {
                    ForEach(Array(m.shots.enumerated()), id: \.element.id) { i, shot in
                        ShotRow(shot: shot, index: i)
                            .id(shot.id)
                            .overlay(alignment: .top) {
                                if target == shot.id { Rectangle().fill(Color.accentColor).frame(height: 3) }
                            }
                            .offset(y: displacement(i, shot.id))
                            .zIndex(lifted == shot.id ? 1 : 0)
                            .animation(still || lifted == shot.id ? nil : .easeOut(duration: 0.15), value: landing)
                            .highPriorityGesture(drag(shot.id))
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
                    Button { m.pickExisting() } label: {
                        Label("Add video…", systemImage: "plus").frame(height: 34)
                    }
                    .buttonStyle(.link)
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
    @ViewState private var hover = false

    private var active: Bool { m.showing == .reel && m.playingShot == index }
    private func play() {
        m.show(.reel, at: m.shots.prefix(index).reduce(0) { $0 + $1.duration }, play: true)
    }
    private func edit() { m.show(.shot(shot.id)) }
    private func move(_ to: Int) { m.move(shot.id, to: to) }
    private func earlier() { move(index - 1) }
    private func later() { move(index + 1) }
    private var last: Bool { index + 1 == m.shots.count }

    private var detail: String {
        guard m.located[shot.id] != nil else { return "Missing" }
        return String(format: "%.1f s", shot.duration)
    }

    @ViewBuilder private var artwork: some View {
        if let source = m.located[shot.id] {
            let moment = max(0, shot.start - source.offset + min(4, shot.duration / 2))
            Thumbnail(request: FrameRequest(url: source.url, time: moment, tolerance: min(1, shot.duration / 3)))
        } else {
            Image(systemName: "exclamationmark.triangle").accessibilityLabel("Missing")
        }
    }

    private var row: some View {
        HStack(spacing: 12) {
            artwork.frame(width: 106, height: 60).clipShape(RoundedRectangle(cornerRadius: 9))
            VStack(alignment: .leading, spacing: 4) {
                Text("Clip \(index + 1)").font(.headline)
                Text(detail).monospacedDigit()
            }
            Spacer()
            Image(systemName: active ? "speaker.wave.2.fill" : "line.3.horizontal").padding(.trailing, 6)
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
        if m.located[shot.id] == nil { return "Missing footage" }
        return active ? "Current clip" : ""
    }
    private var accessibleRow: some View {
        Button(action: edit) { row }
        .buttonStyle(.plain).onHover { hover = $0 }
        .accessibilityLabel(Text(description))
        .accessibilityValue(Text(status))
        .accessibilityHint("Open to trim, or use actions to reorder")
    }
    var body: some View {
        accessibleRow
        .accessibilityAction(named: Text("Move earlier")) { earlier() }
        .accessibilityAction(named: Text("Move later")) { later() }
        .accessibilityAction(named: Text("Play from here")) { play() }
        .accessibilityAction(named: Text("Remove")) { m.remove(shot.id) }
        .help("\(shot.title)\nClick to trim. Drag to reorder.")
        .contextMenu { actions }
    }

    @ViewBuilder private var actions: some View {
        Button("Edit clip", action: edit)
        Button("Play all from here", action: play)
        Divider()
        Button("Move to start") { move(0) }.disabled(index == 0)
        Button("Move earlier", action: earlier).disabled(index == 0)
        Button("Move later", action: later).disabled(last)
        Button("Move to end") { move(m.shots.count) }.disabled(last)
        Divider()
        Button("Remove", role: .destructive) { m.remove(shot.id) }
    }
}
