import AppKit
import AVFoundation
import Combine
import SwiftUI

struct PositionBar: View {
    @EnvironmentObject private var m: Model
    @Environment(\.accessibilityVoiceOverEnabled) private var voiceOver
    @ViewState private var spokenTime = ""

    var body: some View {
        HStack(spacing: 12) {
            Elapsed(head: m.head).frame(width: m.duration >= 3600 ? 90 : 67, height: 20)
            Rail(model: m, origin: 0, span: m.duration, trimming: false)
                .frame(minWidth: 90, maxWidth: .infinity).frame(height: 26)
            Text(clock(m.duration)).fixedSize()
        }
        .font(.system(size: 13, weight: .medium)).monospacedDigit()
        .accessibilityElement().accessibilityLabel("Position in video")
        .accessibilityValue("\(spokenTime) of \(clock(m.duration))")
        .accessibilityAdjustableAction { m.skip($0 == .increment ? 5 : -5) }
        .onReceive(m.head.$time.filter { _ in voiceOver }.map { Int($0) }.removeDuplicates()) {
            spokenTime = clock(Double($0))
        }
        .help("Click or drag to move through the video")
    }
}

/// Fixed bounds: neither the changing number nor the moving cursor participates
/// in SwiftUI layout. Show hundredths for precise moves, whole seconds in play.
private struct Elapsed: NSViewRepresentable {
    let head: Playhead
    final class Readout: NSView {
        let text = CATextLayer()
        var subscription: AnyCancellable?
        override func viewDidChangeBackingProperties() {
            super.viewDidChangeBackingProperties()
            text.contentsScale = window?.backingScaleFactor ?? 2
        }
        override func layout() {
            super.layout()
            text.frame = bounds
        }
    }
    func makeNSView(context: Context) -> Readout {
        let view = Readout()
        view.wantsLayer = true
        view.layer?.addSublayer(view.text)
        view.text.contentsScale = 2
        view.text.foregroundColor = NSColor.white.cgColor
        view.text.font = NSFont.monospacedDigitSystemFont(ofSize: 13, weight: .medium)
        view.text.fontSize = 13
        view.text.alignmentMode = .center
        view.subscription = head.$time.combineLatest(head.$playing)
            .map { time, playing in playing ? -Int(time) - 1 : Int((time * 100).rounded()) }
            .removeDuplicates()
            .sink { [weak view] number in
                CATransaction.begin()
                CATransaction.setDisableActions(true)
                view?.text.string = number < 0 ? clock(Double(-number - 1)) :
                    clock(Double(number / 100)) + String(format: ".%02d", number % 100)
                CATransaction.commit()
            }
        return view
    }
    func updateNSView(_ view: Readout, context: Context) {}
}

struct Filmstrip: View {
    @EnvironmentObject private var m: Model
    @ViewState private var focus: Double?
    private let samples = 10

    var body: some View {
        VStack(spacing: 2) {
            if let s = m.selection, let url = m.currentURL {
                let span = max(0.001, min(m.duration, m.stripSpan))
                let center = focus ?? (s.lowerBound + s.upperBound) / 2
                let origin = window(center, span, s)
                HStack(spacing: 0) {
                    ForEach(0..<samples, id: \.self) { i in
                        let interval = span / Double(samples)
                        Thumbnail(request: FrameRequest(
                            url: url, time: origin + (Double(i) + 0.5) * interval,
                            width: 208, tolerance: span < 12 ? 0 : min(interval * 0.35, 1)
                        ), settle: true)
                    }
                }
                .padding(.horizontal, RailView.grip)
                .overlay {
                    Rail(model: m, origin: origin, span: span, trimming: true, focusEdge: { focus = $0 })
                        .accessibilityElement().accessibilityLabel("Trim strip")
                        .accessibilityHint("Use Start here or End here to adjust the selection")
                        .accessibilityAction(named: "Preview") { m.playSelection() }
                        .accessibilityAction(named: "Set start here") { m.markStart() }
                        .accessibilityAction(named: "Set end here") { m.markEnd() }
                }
                .frame(height: 54)
                .clipShape(RoundedRectangle(cornerRadius: 9))
                .onAppear { focus = (s.lowerBound + s.upperBound) / 2 }
                .onChange(of: m.stripSpan) { focus = m.head.time }
                .onChange(of: m.showing) { focus = nil }
            }
            PositionBar()
        }
    }

    private func window(_ center: Double, _ span: Double, _ range: ClosedRange<Double>) -> Double {
        var start = center - span / 2
        if range.upperBound - range.lowerBound <= span {
            start = min(range.lowerBound, max(start, range.upperBound - span))
        } else {
            start = min(range.upperBound - span, max(start, range.lowerBound))
        }
        return min(max(0, start), max(0, m.duration - span))
    }
}

private struct Rail: NSViewRepresentable {
    let model: Model
    let origin: Double
    let span: Double
    let trimming: Bool
    var focusEdge: ((Double) -> Void)?
    func makeNSView(context: Context) -> RailView { RailView(model, trimming: trimming) }
    func updateNSView(_ view: RailView, context: Context) {
        view.focusEdge = focusEdge
        view.configure(origin: origin, span: span)
    }
}

/// Static paths are built on geometry/project changes only. Time samples move
/// two layers; handle samples update only the shade, outline and grips.
@MainActor private final class RailView: NSView {
    static let grip: CGFloat = 16
    private let model: Model
    private let trimming: Bool
    private var subscriptions = Set<AnyCancellable>()
    private var origin = 0.0
    private var span = 1.0
    private let track = CALayer(), progress = CALayer(), cursor = CALayer()
    private let marks = CAShapeLayer(), selection = CALayer()
    private let left = CALayer(), right = CALayer()
    private let start = CALayer(), end = CALayer()
    private let yellow = NSColor(srgbRed: 1, green: 0.82, blue: 0.19, alpha: 1).cgColor
    private var inset: CGFloat { trimming ? Self.grip : 0 }
    private var width: CGFloat { max(1, bounds.width - 2 * inset) }
    private enum Drag { case start, end, cursor }
    private var dragging: Drag = .cursor
    private var down = 0.0
    private var initial: ClosedRange<Double>?
    private var lastSeek = 0.0
    var focusEdge: ((Double) -> Void)?

    init(_ model: Model, trimming: Bool) {
        self.model = model
        self.trimming = trimming
        super.init(frame: .zero)
        wantsLayer = true
        cursor.backgroundColor = .white
        if trimming {
            for shade in [left, right] {
                shade.backgroundColor = NSColor.black.withAlphaComponent(0.65).cgColor
                layer?.addSublayer(shade)
            }
            selection.borderWidth = 3
            selection.borderColor = yellow
            layer?.addSublayer(selection)
            for handle in [start, end] {
                handle.backgroundColor = yellow
                handle.cornerRadius = 4
                let bar = CALayer()
                bar.backgroundColor = NSColor.black.withAlphaComponent(0.65).cgColor
                bar.cornerRadius = 1.5
                handle.addSublayer(bar)
                layer?.addSublayer(handle)
            }
        } else {
            track.backgroundColor = NSColor.white.withAlphaComponent(0.3).cgColor
            progress.backgroundColor = .white
            selection.backgroundColor = yellow
            for item in [track, progress, marks, selection] {
                item.cornerRadius = 2
                layer?.addSublayer(item)
            }
            cursor.cornerRadius = 6
        }
        layer?.addSublayer(cursor)
        model.head.$time.sink { [weak self] time in
            self?.withoutAnimation { self?.position(time) }
        }.store(in: &subscriptions)
        model.trim.sink { [weak self] range in
            self?.withoutAnimation { self?.highlight(range) }
        }.store(in: &subscriptions)
    }
    required init?(coder: NSCoder) { fatalError() }

    func configure(origin: Double, span: Double) {
        self.origin = origin
        self.span = max(span, 0.001)
        needsLayout = true
    }

    override func layout() {
        super.layout()
        withoutAnimation {
            if !trimming {
                track.frame = CGRect(x: 0, y: bounds.midY - 2, width: width, height: 4)
                let path = CGMutablePath()
                if case .video(let url) = model.showing {
                    let name = url.path
                    for shot in model.shots where shot.path == name {
                        path.addRect(CGRect(x: x(shot.start), y: bounds.midY - 3,
                                            width: max(3, shot.duration / span * width), height: 6))
                    }
                    marks.fillColor = NSColor.systemGreen.cgColor
                } else {
                    for time in model.reelStarts.dropFirst() {
                        path.addRect(CGRect(x: x(time), y: bounds.midY - 5, width: 1, height: 10))
                    }
                    marks.fillColor = NSColor.white.cgColor
                }
                marks.frame = bounds
                marks.path = path
            }
            highlight(model.selection)
            position(model.head.time)
        }
    }

    private func withoutAnimation(_ update: () -> Void) {
        CATransaction.begin()
        CATransaction.setDisableActions(true)
        update()
        CATransaction.commit()
    }

    private func x(_ time: Double) -> CGFloat {
        inset + min(1, max(0, (time - origin) / span)) * width
    }

    private func position(_ time: Double) {
        if trimming {
            cursor.isHidden = time < origin || time > origin + span
            cursor.frame = CGRect(x: x(time) - 1, y: 0, width: 2, height: bounds.height)
        } else {
            progress.frame = CGRect(x: 0, y: bounds.midY - 2, width: x(time), height: 4)
            cursor.frame = CGRect(x: x(time) - 6, y: bounds.midY - 6, width: 12, height: 12)
        }
    }

    private func highlight(_ range: ClosedRange<Double>?) {
        selection.isHidden = range == nil
        guard let range else { return }
        let a = x(range.lowerBound), b = x(range.upperBound)
        if !trimming {
            selection.frame = CGRect(x: a, y: bounds.midY - 3, width: max(3, b - a), height: 6)
            return
        }
        let h = bounds.height
        selection.frame = CGRect(x: a, y: 0, width: b - a, height: h)
        left.frame = CGRect(x: 0, y: 0, width: a, height: h)
        right.frame = CGRect(x: b, y: 0, width: max(0, bounds.width - b), height: h)
        // Keep handles outside the range, even for a single tiny selection.
        start.frame = CGRect(x: a - inset, y: 0, width: inset, height: h)
        end.frame = CGRect(x: b, y: 0, width: inset, height: h)
        for handle in [start, end] {
            handle.sublayers?.first?.frame = CGRect(x: inset / 2 - 1.5, y: h / 2 - 10, width: 3, height: 20)
        }
    }

    override func mouseDown(with event: NSEvent) {
        down = convert(event.locationInWindow, from: nil).x
        initial = model.selection
        dragging = .cursor
        lastSeek = 0
        if trimming {
            model.player.pause()
            let da = abs(down - start.frame.midX), db = abs(down - end.frame.midX)
            if min(da, db) <= 13, let initial {
                dragging = da <= db ? .start : .end
                // If zoom pinned the far edge, bring its frames under the
                // handle first. Use relative motion so the cut never jumps.
                if dragging == .start && initial.lowerBound < origin {
                    focusEdge?(initial.lowerBound)
                } else if dragging == .end && initial.upperBound > origin + span {
                    focusEdge?(initial.upperBound)
                }
            }
        }
        update(down, final: false)
    }

    override func mouseDragged(with event: NSEvent) {
        update(convert(event.locationInWindow, from: nil).x, final: false)
    }

    override func mouseUp(with event: NSEvent) {
        update(convert(event.locationInWindow, from: nil).x, final: true)
        if dragging != .cursor, let s = model.selection {
            model.setSelection(s.lowerBound, s.upperBound)
        }
        initial = nil
    }

    private func update(_ point: CGFloat, final: Bool) {
        var time = origin + min(max(0, (point - inset) / width), 1) * span
        if let s = initial, dragging != .cursor {
            let delta = (point - down) / width * span
            if dragging == .start {
                model.previewSelection(min(s.lowerBound + delta, s.upperBound - 0.1), s.upperBound)
                time = model.selection?.lowerBound ?? time
            } else {
                model.previewSelection(s.lowerBound, max(s.upperBound + delta, s.lowerBound + 0.1))
                time = model.selection?.upperBound ?? time
            }
        }
        // Mouse events can arrive faster than the decoder. Never relax trim
        // accuracy, and always issue the final exact request on mouse-up.
        let now = CACurrentMediaTime()
        if final || now - lastSeek >= 1.0 / 30 {
            lastSeek = now
            model.scrub(to: time, slack: final || trimming ? 0 : min(2, span / width * 2))
        }
    }
}
