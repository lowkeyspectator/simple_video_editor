import AVFoundation
import Combine
import SwiftUI

struct PositionBar: View {
    @EnvironmentObject private var m: Model
    @Environment(\.accessibilityVoiceOverEnabled) private var voiceOver
    @ViewState private var spokenTime = ""
    #if os(macOS)
    private let height: CGFloat = 26
    #else
    private let height: CGFloat = 44     // room for a finger
    #endif

    var body: some View {
        HStack(spacing: 12) {
            Elapsed(head: m.head).frame(width: m.duration >= 3600 ? 90 : 67, height: 16)
            Rail(model: m, origin: 0, span: m.duration, trimming: false)
                .frame(minWidth: 90, maxWidth: .infinity).frame(height: height)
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
private struct Elapsed: View {
    let head: Playhead
    final class Readout: PlatformView {
        let text = CATextLayer()
        var subscription: AnyCancellable?

        init(_ head: Playhead) {
            super.init(frame: .zero)
            root.addSublayer(text)
            text.contentsScale = 3
            text.foregroundColor = CGColor(gray: 1, alpha: 1)
            text.font = PlatformFont.monospacedDigitSystemFont(ofSize: 13, weight: .medium)
            text.fontSize = 13
            text.alignmentMode = .center
            subscription = head.$time.combineLatest(head.$playing)
                .map { time, playing in playing ? -Int(time) - 1 : Int((time * 100).rounded()) }
                .removeDuplicates()
                .sink { [weak self] number in
                    CATransaction.begin()
                    CATransaction.setDisableActions(true)
                    self?.text.string = number < 0 ? clock(Double(-number - 1)) :
                        clock(Double(number / 100)) + String(format: ".%02d", number % 100)
                    CATransaction.commit()
                }
        }
        required init?(coder: NSCoder) { fatalError() }

        private func place() {
            CATransaction.begin()
            CATransaction.setDisableActions(true)
            text.frame = bounds
            CATransaction.commit()
        }
        #if os(macOS)
        override func layout() { super.layout(); place() }
        #else
        override func layoutSubviews() { super.layoutSubviews(); place() }
        #endif
    }
    var body: some View { Hosted { Readout(head) } }
}

struct Filmstrip: View {
    @EnvironmentObject private var m: Model
    @Environment(\.compact) private var compact
    @ViewState private var focus: Double?
    @ViewState private var pinching: Double?
    private var samples: Int { compact ? 7 : 10 }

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
                .frame(height: compact ? 60 : 54)
                .clipShape(RoundedRectangle(cornerRadius: 9))
                #if os(iOS)
                .simultaneousGesture(MagnifyGesture()
                    .onChanged { value in
                        let from = pinching ?? min(m.stripSpan, m.duration)
                        pinching = from
                        m.zoom(to: from / max(0.05, value.magnification))
                    }
                    .onEnded { _ in pinching = nil })
                #endif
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

private struct Rail: View {
    let model: Model
    let origin: Double
    let span: Double
    let trimming: Bool
    var focusEdge: ((Double) -> Void)?
    var body: some View {
        Hosted(make: { RailView(model, trimming: trimming) }, update: { view in
            view.focusEdge = focusEdge
            view.configure(origin: origin, span: span)
        })
    }
}

/// Static paths are built on geometry/project changes only. Time samples move
/// two layers; handle samples update only the shade, outline and grips.
@MainActor private final class RailView: PlatformView {
    #if os(macOS)
    static let grip: CGFloat = 16
    private let reach: CGFloat = 13
    #else
    static let grip: CGFloat = 20
    private let reach: CGFloat = 26
    #endif
    private let model: Model
    private let trimming: Bool
    private var subscriptions = Set<AnyCancellable>()
    private var origin = 0.0
    private var span = 1.0
    private let track = CALayer(), progress = CALayer(), cursor = CALayer()
    private let marks = CAShapeLayer(), noise = CAShapeLayer(), selection = CALayer()
    private let wave = Waveform()
    private let left = CALayer(), right = CALayer()
    private let start = CALayer(), end = CALayer()
    private let yellow = CGColor(srgbRed: 1, green: 0.82, blue: 0.19, alpha: 1)
    private var inset: CGFloat { trimming ? Self.grip : 0 }
    private var width: CGFloat { max(1, bounds.width - 2 * inset) }
    private enum Drag { case start, end, cursor }
    private var dragging: Drag = .cursor
    private var down: CGFloat = 0
    private var initial: ClosedRange<Double>?
    private var lastSeek = 0.0
    var focusEdge: ((Double) -> Void)?

    init(_ model: Model, trimming: Bool) {
        self.model = model
        self.trimming = trimming
        super.init(frame: .zero)
        let white = CGColor(gray: 1, alpha: 1), shaded = CGColor(gray: 0, alpha: 0.65)
        cursor.backgroundColor = white
        #if os(iOS)
        backgroundColor = .clear
        #endif
        if trimming {
            root.addSublayer(wave.layer)        // under the shades, so it dims with the pictures
            for shade in [left, right] {
                shade.backgroundColor = shaded
                root.addSublayer(shade)
            }
            selection.borderWidth = 3
            selection.borderColor = yellow
            root.addSublayer(selection)
            for handle in [start, end] {
                handle.backgroundColor = yellow
                handle.cornerRadius = 4
                let bar = CALayer()
                bar.backgroundColor = shaded
                bar.cornerRadius = 1.5
                handle.addSublayer(bar)
                root.addSublayer(handle)
            }
        } else {
            track.backgroundColor = CGColor(gray: 1, alpha: 0.3)
            progress.backgroundColor = white
            selection.backgroundColor = yellow
            for item in [track, progress, marks, noise, selection] {
                item.cornerRadius = 2
                root.addSublayer(item)
            }
            cursor.cornerRadius = 6
        }
        root.addSublayer(cursor)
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
        #if os(macOS)
        needsLayout = true
        #else
        setNeedsLayout()
        #endif
    }

    #if os(macOS)
    override func layout() { super.layout(); arrange() }
    #else
    override func layoutSubviews() { super.layoutSubviews(); arrange() }
    #endif

    private func arrange() {
        withoutAnimation {
            if !trimming {
                track.frame = CGRect(x: 0, y: bounds.midY - 2, width: width, height: 4)
                let path = CGMutablePath()
                if case .video(let url) = model.showing {
                    let name = url.path
                    for shot in model.shots where shot.path == name {
                        path.addRect(CGRect(x: x(shot.start), y: bounds.midY - 3,
                                            width: max(3, shot.length / span * width), height: 6))
                    }
                    marks.fillColor = PlatformColor.systemGreen.cgColor
                } else {
                    for time in model.reelStarts.dropFirst() {
                        path.addRect(CGRect(x: x(time), y: bounds.midY - 5, width: 1, height: 10))
                    }
                    marks.fillColor = CGColor(gray: 1, alpha: 1)
                }
                marks.frame = bounds
                marks.path = path
                let dots = CGMutablePath()
                for time in model.moments {
                    dots.addEllipse(in: CGRect(x: x(time) - 2.5, y: bounds.midY - 11, width: 5, height: 5))
                }
                noise.frame = bounds
                noise.fillColor = yellow
                noise.path = dots
            } else {
                #if os(macOS)
                let bottom: CGFloat = 0
                #else
                let bottom = bounds.height - Waveform.height
                #endif
                wave.show(model.currentURL, origin: origin, span: span,
                          in: CGRect(x: inset, y: bottom, width: width, height: Waveform.height))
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

    #if os(macOS)
    override func mouseDown(with event: NSEvent) { begin(convert(event.locationInWindow, from: nil).x) }
    override func mouseDragged(with event: NSEvent) { update(convert(event.locationInWindow, from: nil).x, final: false) }
    override func mouseUp(with event: NSEvent) { finish(convert(event.locationInWindow, from: nil).x) }
    #else
    override func touchesBegan(_ touches: Set<UITouch>, with event: UIEvent?) {
        if let t = touches.first { begin(t.location(in: self).x) }
    }
    override func touchesMoved(_ touches: Set<UITouch>, with event: UIEvent?) {
        if let t = touches.first { update(t.location(in: self).x, final: false) }
    }
    override func touchesEnded(_ touches: Set<UITouch>, with event: UIEvent?) {
        if let t = touches.first { finish(t.location(in: self).x) }
    }
    /// A pinch or a system gesture took over: put the edges back.
    override func touchesCancelled(_ touches: Set<UITouch>, with event: UIEvent?) {
        if dragging != .cursor, let initial { model.previewSelection(initial.lowerBound, initial.upperBound) }
        initial = nil
        dragging = .cursor
    }
    #endif

    private func begin(_ point: CGFloat) {
        down = point
        initial = model.selection
        dragging = .cursor
        lastSeek = 0
        if trimming {
            model.player.pause()
            let da = abs(down - start.frame.midX), db = abs(down - end.frame.midX)
            if min(da, db) <= reach, let initial {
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

    private func finish(_ point: CGFloat) {
        update(point, final: true)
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
