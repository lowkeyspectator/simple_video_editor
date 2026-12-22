import AVFoundation
import CoreMedia
// Lists videos that come with macOS: HEVC with a see-through background, and odd widths or heights. Reads only.
let roots = ["/System/Library", "/Library", "/Applications"]
var alpha: [String] = [], odd: [String] = []
let sem = DispatchSemaphore(value: 0)
Task {
    var n = 0
    for r in roots {
        guard let e = FileManager.default.enumerator(at: URL(filePath: r), includingPropertiesForKeys: nil, options: [.skipsHiddenFiles], errorHandler: { _, _ in true }) else { continue }
        while let u = e.nextObject() as? URL {
            guard ["mov", "mp4", "m4v"].contains(u.pathExtension.lowercased()) else { continue }
            n += 1
            guard let t = try? await AVURLAsset(url: u).loadTracks(withMediaType: .video).first, let f = try? await t.load(.formatDescriptions).first else { continue }
            let d = CMVideoFormatDescriptionGetDimensions(f), ext = CMFormatDescriptionGetExtensions(f) as? [String: Any] ?? [:]
            let atoms = (ext["SampleDescriptionExtensionAtoms"] as? [String: Any])?.keys.sorted() ?? []
            let c = f.mediaSubType.description
            let see = ext["ContainsAlphaChannel"] != nil || atoms.contains("lhvC")
            if see { alpha.append("\(u.path)\t\(d.width)x\(d.height)\t\(c)") }
            if d.width % 2 != 0 || d.height % 2 != 0 { odd.append("\(u.path)\t\(d.width)x\(d.height)\t\(c)") }
        }
    }
    print(n, "videos;", alpha.count, "see-through;", odd.count, "odd")
    for l in alpha.prefix(6) { print("ALPHA\t" + l) }
    for l in odd { print("ODD\t" + l) }
    sem.signal()
}
sem.wait()
