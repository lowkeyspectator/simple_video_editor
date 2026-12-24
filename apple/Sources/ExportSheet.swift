import Photos
import SwiftUI

enum ExportStage { case options(ExportChoice), running, done(URL) }

final class ExportChoice: ObservableObject {
    @Published var height: Int      // 0 is the original
    @Published var fps = 0          // 0 is the footage's own
    @Published var shape = Shape.automatic
    @Published var fill = false
    @Published var compatible = false
    let mismatched: [String]        // clips that can't be joined untouched, so the original isn't offered
    let adjusted: [String]          // clips with their own speed or volume, likewise
    let extras: String?             // music or fades, likewise
    let hdr: Bool                   // some clips are HDR, which only the original keeps
    let tallest: Int                // the footage's picture height and frame rate
    let usual: Int
    let bytes: Int64
    let seconds: Double

    init(mismatched: [String] = [], adjusted: [String] = [], extras: String? = nil, hdr: Bool = false, tallest: Int = 1080, usual: Int = 30, bytes: Int64 = 0, seconds: Double = 0) {
        self.mismatched = mismatched
        self.adjusted = adjusted
        self.extras = extras
        self.hdr = hdr
        self.tallest = tallest
        self.usual = usual
        self.bytes = bytes
        self.seconds = seconds
        height = mismatched.isEmpty && adjusted.isEmpty && extras == nil ? 0 : 1080
    }
    convenience init(_ reel: Reel) {
        self.init(mismatched: reel.needsConversion, adjusted: reel.adjusted, extras: reel.extras, hdr: reel.hdr, tallest: reel.shortSide,
                  usual: Int(reel.video.frameDuration.timescale), bytes: reel.bytes, seconds: reel.duration)
    }

    var allowsOriginal: Bool { mismatched.isEmpty && adjusted.isEmpty && extras == nil }
    var heights: [Int] { ExportSettings.heights.filter { $0 <= max(1080, tallest) } }
    var settings: ExportSettings {
        height == 0 ? .original : ExportSettings(height: height, fps: fps == 0 ? nil : fps, shape: shape,
                                                 fill: fill && shape != .automatic, compatible: compatible)
    }
    /// Only where it can be told in advance.
    var size: String? {
        let n: Int64
        if height == 0 { n = bytes }
        else if let limit = settings.limit(at: Double(fps == 0 ? usual : fps)) { n = Int64(seconds * limit * 1_000_000 / 8) }
        else { return nil }
        return (height == 0 ? "About " : "Up to ") + n.formatted(.byteCount(style: .file))
    }
}

#if os(iOS)
/// Scrolls only where the screen is too short, as on an iPhone on its side.
/// Nothing here is typed, and the space of a keyboard used just before would push the title off the top.
private struct Scrolling: ViewModifier {
    func body(content: Content) -> some View {
        ScrollView { content }
            .scrollBounceBehavior(.basedOnSize)
            .ignoresSafeArea(.keyboard)
    }
}
#endif

struct ExportSheet: View {
    @EnvironmentObject private var m: Model
    let stage: ExportStage

    var body: some View {
        Group {
            switch stage {
            case .options(let choice): ExportOptions(choice: choice)
            case .running: ExportRunning(keeper: m.keeper)
            case .done(let url): ExportDone(url: url)
            }
        }
        .padding(24)
        #if os(macOS)
        .frame(width: 470)
        #else
        .frame(maxWidth: .infinity)
        .modifier(Scrolling())
        .presentationDetents([.large])
        #endif
    }
}

private struct ExportRunning: View {
    @EnvironmentObject private var m: Model
    @ObservedObject var keeper: KeepGoing
    @ViewState private var usage: Usage?
    @ViewState private var left = TimeLeft()
    @ViewState private var chip: Bool?
    @Environment(\.scenePhase) private var phase

    private var percent: String { (m.exportProgress ?? 0).formatted(.percent.precision(.fractionLength(0))) }

    var body: some View {
        VStack(spacing: 20) {
            ZStack {
                Circle().stroke(Color.primary.opacity(0.12), lineWidth: 10)
                Circle().trim(from: 0, to: max(0.01, m.exportProgress ?? 0))
                    .stroke(trimYellow, style: StrokeStyle(lineWidth: 10, lineCap: .round))
                    .rotationEffect(.degrees(-90))
                    .animation(.linear(duration: 0.25), value: m.exportProgress)
                Text(percent).font(.system(size: 30, weight: .bold)).monospacedDigit()
            }
            .frame(width: 140, height: 140).padding(.top, 12)
            .accessibilityElement().accessibilityLabel("Export progress").accessibilityValue(percent)
            VStack(spacing: 5) {
                Text("Exporting highlights").font(.title2.bold())
                Text((m.exportProgress ?? 0) > 0.99 ? "Almost done" : left.words ?? "Working out the time left…").foregroundStyle(Color.quiet).monospacedDigit()
            }
            advice
            HStack(spacing: 8) {
                reading("Memory", usage.map { $0.memory.formatted(.byteCount(style: .memory)) })
                reading("Processor", usage.map { $0.processor.formatted(.percent.precision(.fractionLength(0))) })
                if let graphics = usage?.graphics { reading("Graphics", graphics.formatted(.percent.precision(.fractionLength(0)))) }
                reading("Video chip", chip.map { $0 ? "In use" : "None" })
                reading("Network", "Not used")      // the app never goes online
            }
            #if os(macOS)
            if usage?.graphics != nil { Text("Graphics is for the whole Mac, the rest is this app.").font(.caption).foregroundStyle(Color.quiet) }
            #endif
            Button("Cancel") { m.cancelExport() }.keyboardShortcut(.cancelAction)
        }
        .frame(maxWidth: .infinity)
        .interactiveDismissDisabled()
        .task {
            let settings = m.exportSettings
            chip = await Task.detached { UsageMeter.hasVideoChip(h264: settings.compatible, height: settings.height ?? 1080) }.value
        }
        .task(id: phase == .background) {
            guard phase != .background else { return }      // nobody sees it
            var meter = UsageMeter()
            left = TimeLeft()       // the clock below starts again too
            let start = ContinuousClock.now
            while !Task.isCancelled {
                try? await Task.sleep(for: .seconds(1))
                usage = meter.read()
                left.add(m.exportProgress ?? 0, at: (ContinuousClock.now - start) / .seconds(1))
            }
        }
    }

    /// Whether the app can be left alone, and what happens then.
    private var advice: some View {
        VStack(spacing: 5) {
            #if os(macOS)
            Label("You can minimize the app", systemImage: "checkmark.circle.fill").font(.headline)
            Text(m.exportRestarted ? "The export was stopped while your Mac was asleep, so it started again."
                                   : "Your Mac stays awake until this finishes. Keep a MacBook's lid open.")
               .foregroundStyle(Color.quiet)
            #else
            Label(keeper.canLeave ? "You can leave the app" : "Keep the app open",
                  systemImage: keeper.canLeave ? "checkmark.circle.fill" : "exclamationmark.triangle.fill").font(.headline)
            Text(m.exportRestarted ? "The export was stopped while you were away, so it started again."
                 : keeper.canLeave ? "The export goes on in the background. If iOS stops it, it starts again when you come back."
                                   : "If you leave, the export may stop. It then starts again when you come back.")
                .foregroundStyle(Color.quiet)
            #endif
        }
        .multilineTextAlignment(.center).fixedSize(horizontal: false, vertical: true)
        .accessibilityElement(children: .combine)
    }

    private func reading(_ name: String, _ value: String?) -> some View {
        VStack(spacing: 3) {
            Text(value ?? "–").font(.headline).monospacedDigit().lineLimit(1).minimumScaleFactor(0.7)
            Text(name).font(.caption).foregroundStyle(Color.quiet).lineLimit(1).minimumScaleFactor(0.7)
        }
        .frame(maxWidth: .infinity).padding(.vertical, 10).padding(.horizontal, 4)
        .background(Color.primary.opacity(0.07), in: RoundedRectangle(cornerRadius: 14, style: .continuous))
        .accessibilityElement(children: .combine)
    }
}

private struct ExportOptions: View {
    @EnvironmentObject private var m: Model
    @ObservedObject var choice: ExportChoice

    var body: some View {
        VStack(alignment: .leading, spacing: 20) {
            VStack(alignment: .leading, spacing: 3) {
                Text("Export highlights").font(.title2.bold())
                Text(summary).foregroundStyle(Color.quiet).monospacedDigit()
            }
            LazyVGrid(columns: [GridItem(.adaptive(minimum: 124), spacing: 10)], spacing: 10) {
                if choice.allowsOriginal { tile(0, "Original", "Best quality") }
                ForEach(choice.heights, id: \.self) { tile($0, name($0), detail($0)) }
            }
            if choice.height != 0 {
                VStack(alignment: .leading, spacing: 14) {
                    HStack(spacing: 8) {
                        ForEach(Shape.allCases) { shape in
                            ShapeButton(shape: shape, on: choice.shape == shape) { choice.shape = shape }
                        }
                    }
                    if choice.shape != .automatic {
                        Toggle("Crop to fill the picture", isOn: $choice.fill)
                    }
                    LabeledContent("Frame rate") {
                        Picker("Frame rate", selection: $choice.fps) {
                            Text("Same as footage (\(choice.usual))").tag(0)
                            ForEach(ExportSettings.rates, id: \.self) { Text("\($0) fps").tag($0) }
                        }
                        .labelsHidden().fixedSize()
                    }
                    Toggle("Play on older devices", isOn: $choice.compatible)
                }
                .transition(.opacity)
            }
            Text(note).font(.callout).foregroundStyle(Color.quiet).fixedSize(horizontal: false, vertical: true)
            HStack {
                Button("Cancel") { m.export = nil }.keyboardShortcut(.cancelAction)
                Spacer()
                Button { m.export(choice) } label: { Label("Export", systemImage: "square.and.arrow.up") }
                    .buttonStyle(ActionStyle()).keyboardShortcut(.defaultAction)
            }
        }
        .animation(.snappy(duration: 0.22), value: choice.height == 0)
    }

    private var summary: String {
        [clock(choice.seconds), choice.size].compactMap { $0 }.joined(separator: "  ·  ")
    }

    private func tile(_ height: Int, _ title: String, _ detail: String) -> some View {
        let on = choice.height == height
        return Button { choice.height = height } label: {
            VStack(alignment: .leading, spacing: 3) {
                Text(title).font(.headline)
                Text(detail).font(.caption).foregroundStyle(on ? Color.black.opacity(0.75) : .quiet)
            }
            .frame(maxWidth: .infinity, alignment: .leading).padding(12)
            .foregroundStyle(on ? Color.black : .primary)
            .background(on ? trimYellow : Color.primary.opacity(0.07), in: RoundedRectangle(cornerRadius: 14, style: .continuous))
            .contentShape(Rectangle())
        }
        .buttonStyle(.plain)
        .accessibilityAddTraits(on ? .isSelected : [])
    }

    private func name(_ h: Int) -> String { h == 2160 ? "4K" : "\(h)p" }
    private func detail(_ h: Int) -> String {
        switch h {
        case 2160: return "Sharpest"
        case 1440: return "Very sharp"
        case 1080: return "Best for sharing"
        case 720: return "Smaller file"
        default: return "Smallest file"
        }
    }

    private var note: String {
        var lines: [String] = []
        if let first = choice.mismatched.first {
            lines.append("Original isn't available because \(named(first, choice.mismatched.count)) a different shape or rotation.")
        } else if let first = choice.adjusted.first {
            lines.append("Original isn't available because \(named(first, choice.adjusted.count)) a changed speed or volume.")
        }
        if let extras = choice.extras {
            lines.append(lines.isEmpty ? "Original isn't available because it can't hold \(extras)."
                                       : "Original can't hold \(extras) either.")
        }
        if choice.height == 0 {
            lines.append("Fastest. Copies your footage as it is, and encodes only the few pictures next to each cut. Some phones and apps may not play it.")
        } else if choice.fps > choice.usual {
            lines.append("Your footage is \(choice.usual) fps, so \(choice.fps) fps repeats frames and won't look smoother.")
        }
        if choice.height != 0, choice.hdr { lines.append("HDR footage gets normal colours, so it looks right on every screen.") }
        if choice.height != 0, choice.compatible { lines.append("Uses H.264, which plays almost anywhere but makes a bigger file.") }
        return lines.joined(separator: " ")
    }
    private func named(_ first: String, _ count: Int) -> String {
        count == 1 ? "“\(first)” has" : "“\(first)” and \(count - 1) more have"
    }
}

private struct ShapeButton: View {
    let shape: Shape
    let on: Bool
    let action: () -> Void
    var body: some View {
        Button(action: action) {
            VStack(spacing: 6) {
                let r = shape.ratio ?? 1.4
                RoundedRectangle(cornerRadius: 4)
                    .strokeBorder(style: StrokeStyle(lineWidth: 2, dash: shape == .automatic ? [3, 2] : []))
                    .frame(width: r >= 1 ? 28 : 28 * r, height: r >= 1 ? 28 / r : 28)
                    .frame(height: 28)
                Text(shape == .automatic ? "Auto" : shape.name).font(.caption.weight(.medium)).monospacedDigit()
            }
            .frame(maxWidth: .infinity).padding(.vertical, 8)
            .foregroundStyle(on ? Color.black : .primary)
            .background(on ? trimYellow : Color.primary.opacity(0.07), in: RoundedRectangle(cornerRadius: 12, style: .continuous))
            .contentShape(Rectangle())
        }
        .buttonStyle(.plain)
        .accessibilityLabel("Shape \(shape == .automatic ? "automatic" : shape.name)")
        .accessibilityAddTraits(on ? .isSelected : [])
    }
}

private struct ExportDone: View {
    @EnvironmentObject private var m: Model
    let url: URL
    @ViewState private var arrived = false
    @ViewState private var saved = false

    var body: some View {
        VStack(spacing: 18) {
            Image(systemName: "checkmark.circle.fill")
                .font(.system(size: 72)).foregroundStyle(.black, trimYellow)
                .symbolEffect(.bounce, value: arrived).padding(.top, 12)
                .accessibilityHidden(true)
            Text("Your highlights are ready").font(.title2.bold())
            Text("\(url.lastPathComponent)  ·  \((fileSize(url.path) ?? 0).formatted(.byteCount(style: .file)))")
                .foregroundStyle(Color.quiet).multilineTextAlignment(.center)
            #if os(iOS)
            Button { save() } label: {
                Label(saved ? "Saved to Photos" : "Save to Photos", systemImage: saved ? "checkmark" : "photo.badge.plus")
            }
            .buttonStyle(ActionStyle()).disabled(saved)
            #endif
            HStack(spacing: 14) {
                ShareLink(item: url) { Label("Share…", systemImage: "square.and.arrow.up") }
                #if os(macOS)
                Button("Show in Finder") { NSWorkspace.shared.activateFileViewerSelecting([url]) }
                #endif
                Button("Done") { m.export = nil }.keyboardShortcut(.defaultAction)
            }
            .controlSize(.large)
        }
        .frame(maxWidth: .infinity)
        .onAppear { arrived = true }
        .sensoryFeedback(.success, trigger: arrived)
    }

    #if os(iOS)
    private func save() {
        Task {
            guard await PHPhotoLibrary.requestAuthorization(for: .addOnly) == .authorized else {
                m.export = nil
                m.error = "To save to Photos, allow access in Settings, then export again. You can also use Share."
                return
            }
            do {
                try await PHPhotoLibrary.shared().performChanges {
                    PHAssetChangeRequest.creationRequestForAssetFromVideo(atFileURL: url)
                }
                saved = true
            } catch { m.export = nil; m.error = "Couldn't save to Photos. \(error.localizedDescription)" }
        }
    }
    #endif
}
