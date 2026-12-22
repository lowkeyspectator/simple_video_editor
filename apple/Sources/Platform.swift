import AVFoundation
import SwiftUI

// The few places where Mac and iPhone/iPad differ, so everything else can be shared.
#if os(macOS)
import AppKit
typealias PlatformView = NSView
typealias PlatformColor = NSColor
typealias PlatformFont = NSFont
#else
import UIKit
typealias PlatformView = UIView
typealias PlatformColor = UIColor
typealias PlatformFont = UIFont
#endif

extension Color {
    /// For less important words. The system's own grey is too faint for small text on a light background.
    static let quiet = Color.primary.opacity(0.68)

    static var window: Color {
        #if os(macOS)
        Color(nsColor: .windowBackgroundColor)
        #else
        Color(uiColor: .systemBackground)
        #endif
    }
}

extension PlatformView {
    /// The view's own layer, which UIKit always has and AppKit has once asked.
    var root: CALayer {
        #if os(macOS)
        wantsLayer = true
        return layer!
        #else
        return layer
        #endif
    }
}

/// Shows an AppKit or UIKit view without writing the wrapper twice.
struct Hosted<Content: PlatformView> {
    let make: @MainActor () -> Content
    var update: @MainActor (Content) -> Void = { _ in }
}
#if os(macOS)
extension Hosted: NSViewRepresentable {
    func makeNSView(context: Context) -> Content { make() }
    func updateNSView(_ view: Content, context: Context) { update(view) }
}
#else
extension Hosted: UIViewRepresentable {
    func makeUIView(context: Context) -> Content { make() }
    func updateUIView(_ view: Content, context: Context) { update(view) }
}
#endif

final class PlayerSurface: PlatformView {
    #if os(macOS)
    override func makeBackingLayer() -> CALayer { AVPlayerLayer() }
    #else
    override class var layerClass: AnyClass { AVPlayerLayer.self }
    #endif
    static func showing(_ player: AVPlayer) -> PlayerSurface {
        let view = PlayerSurface()
        let layer = view.root as? AVPlayerLayer
        layer?.videoGravity = .resizeAspect
        layer?.player = player
        return view
    }
}
