// Plays one video three times: plainly, with Apple's own picture composition, and with a composition of one plain
// instruction. In the iOS 27 simulator the last two fail (-11800, -19230), so black pictures there don't come from us.
// swiftc -swift-version 5 -parse-as-library -sdk "$(xcrun --sdk iphonesimulator --show-sdk-path)" -target arm64-apple-ios18.0-simulator CompTest.swift -o CompTest
// Put it into a folder CompTest.app with an Info.plist, install it, and launch it with the path of a video.
import SwiftUI
import AVFoundation

final class PlayerUIView: UIView {
    override class var layerClass: AnyClass { AVPlayerLayer.self }
    var playerLayer: AVPlayerLayer { layer as! AVPlayerLayer }
}
struct PlayerView: UIViewRepresentable {
    let player: AVPlayer
    func makeUIView(context: Context) -> PlayerUIView { let v = PlayerUIView(); v.playerLayer.player = player; return v }
    func updateUIView(_ v: PlayerUIView, context: Context) {}
}
struct Pane: Identifiable { let id: String; let player: AVPlayer }

@MainActor final class Tests: ObservableObject {
    @Published var panes: [Pane] = []
    @Published var notes: [String: String] = [:]

    func run(_ path: String) async {
        let asset = AVURLAsset(url: URL(fileURLWithPath: path))
        guard let track = try? await asset.loadTracks(withMediaType: .video).first else { notes["load"] = "can't read"; return }
        // A: no compositor
        add("A no compositor", AVPlayerItem(asset: asset))
        // B: Apple's own default compositor setup for this very file
        if let vc = try? await AVMutableVideoComposition.videoComposition(withPropertiesOf: asset) {
            let i = AVPlayerItem(asset: asset); i.videoComposition = vc; add("B Apple default compositor", i)
        }
        // C: one plain instruction, no colour settings
        let c = AVMutableVideoComposition()
        c.renderSize = CGSize(width: 1920, height: 1080); c.frameDuration = CMTime(value: 1, timescale: 30)
        let ins = AVMutableVideoCompositionInstruction()
        ins.timeRange = CMTimeRange(start: .zero, duration: try! await asset.load(.duration))
        let layer = AVMutableVideoCompositionLayerInstruction(assetTrack: track)
        layer.setTransform(.identity, at: .zero)
        ins.layerInstructions = [layer]; c.instructions = [ins]
        let i = AVPlayerItem(asset: asset); i.videoComposition = c; add("C plain instruction", i)
        while true {
            try? await Task.sleep(for: .milliseconds(500))
            for p in panes {
                guard let item = p.player.currentItem else { continue }
                var s = "\(String(format: "%.1f", p.player.currentTime().seconds)) s, rate \(p.player.rate)"
                if let e = item.error as NSError? {
                    let u = e.userInfo[NSUnderlyingErrorKey] as? NSError
                    s += ", ERROR \(e.code) / \(u?.code ?? 0)"
                }
                notes[p.id] = s
            }
        }
    }
    private func add(_ name: String, _ item: AVPlayerItem) {
        NotificationCenter.default.addObserver(forName: AVPlayerItem.failedToPlayToEndTimeNotification, object: item, queue: .main) { n in
            let e = n.userInfo?[AVPlayerItemFailedToPlayToEndTimeErrorKey] as? NSError
            print("FAILED", name, e?.code ?? 0, (e?.userInfo[NSUnderlyingErrorKey] as? NSError)?.code ?? 0)
        }
        let p = AVPlayer(playerItem: item); p.isMuted = true; panes.append(Pane(id: name, player: p)); p.play()
    }
}
struct Content: View {
    @StateObject var tests = Tests()
    var body: some View {
        VStack(spacing: 6) {
            ForEach(tests.panes) { p in
                Text(p.id + "\n" + (tests.notes[p.id] ?? "")).font(.footnote).multilineTextAlignment(.center)
                PlayerView(player: p.player).background(Color.gray).aspectRatio(16/9, contentMode: .fit)
            }
        }
        .padding(.top, 60)
        .task { await tests.run(CommandLine.arguments.dropFirst().first ?? "") }
    }
}
@main struct CompTestApp: App { var body: some Scene { WindowGroup { Content() } } }
