import AppKit
import ImageIO
import Metal
import UniformTypeIdentifiers

// art <source folder> <output folder> [name ...]   Draws the store pictures; no names means all of them.
let args = CommandLine.arguments, source = args[1], output = args[2], wanted = Set(args.dropFirst(3))
let sRGB = CGColorSpace(name: CGColorSpace.sRGB)!
let yellow = CGColor(srgbRed: 1, green: 0.82, blue: 0.19, alpha: 1)      // the app's trimYellow

// MARK: the picture

struct Args { var size, at: SIMD2<Float>; var unit, boat, t, vignette, dusk: Float }
let gpu = MTLCreateSystemDefaultDevice()!, queue = gpu.makeCommandQueue()!
let pipe = try gpu.makeComputePipelineState(function: gpu.makeLibrary(source: String(contentsOfFile: source + "/lake.metal", encoding: .utf8), options: nil).makeFunction(name: "draw")!)

func lake(_ w: Int, _ h: Int, sun: CGPoint, unit: CGFloat, boat: Double, t: Double = 20, vignette: Double = 0, dusk: Double = 0.1) -> CGImage {
    let d = MTLTextureDescriptor.texture2DDescriptor(pixelFormat: .rgba32Float, width: w, height: h, mipmapped: false)
    d.usage = .shaderWrite; d.storageMode = .shared
    let tex = gpu.makeTexture(descriptor: d)!, b = queue.makeCommandBuffer()!, e = b.makeComputeCommandEncoder()!
    var a = Args(size: .init(Float(w), Float(h)), at: .init(Float(sun.x), Float(sun.y)), unit: Float(unit), boat: Float(boat), t: Float(t), vignette: Float(vignette), dusk: Float(dusk))
    e.setComputePipelineState(pipe); e.setTexture(tex, index: 0); e.setBytes(&a, length: MemoryLayout<Args>.stride, index: 0)
    e.dispatchThreads(MTLSize(width: w, height: h, depth: 1), threadsPerThreadgroup: MTLSize(width: 16, height: 16, depth: 1))
    e.endEncoding(); b.commit(); b.waitUntilCompleted()
    precondition(b.error == nil, "the picture was not drawn: \(b.error!)")
    var px = [Float](repeating: 0, count: w * h * 4)
    tex.getBytes(&px, bytesPerRow: w * 16, from: MTLRegionMake2D(0, 0, w, h), mipmapLevel: 0)
    return px.withUnsafeMutableBytes { floats($0.baseAddress!, w, h).makeImage()! }
}

func floats(_ data: UnsafeMutableRawPointer?, _ w: Int, _ h: Int) -> CGContext {
    CGContext(data: data, width: w, height: h, bitsPerComponent: 32, bytesPerRow: w * 16, space: sRGB,
              bitmapInfo: CGImageAlphaInfo.noneSkipLast.rawValue | CGBitmapInfo.floatComponents.rawValue | CGBitmapInfo.byteOrder32Little.rawValue)!
}

// MARK: a canvas with (0,0) at the top left

final class Canvas {
    let w: Int, h: Int, c: CGContext
    init(_ w: Int, _ h: Int) { self.w = w; self.h = h; c = floats(nil, w, h); c.setShouldAntialias(true) }
    func rect(_ x: CGFloat, _ y: CGFloat, _ w: CGFloat, _ h: CGFloat) -> CGRect { CGRect(x: x, y: CGFloat(self.h) - y - h, width: w, height: h) }
    func fill(_ r: CGRect, _ color: CGColor) { c.setFillColor(color); c.fill(r) }
    func round(_ r: CGRect, _ k: CGFloat, _ color: CGColor) { c.setFillColor(color); c.addPath(CGPath(roundedRect: r, cornerWidth: k, cornerHeight: k, transform: nil)); c.fillPath() }
    /// Saves 8 bits per colour. A little noise before rounding keeps the evening sky free of steps.
    func save(_ name: String, noise: Bool = true, alpha: Bool = false) {
        let px = c.data!.assumingMemoryBound(to: Float.self), row = c.bytesPerRow / 4
        var out = [UInt8](repeating: 255, count: w * h * 4), seed: UInt32 = 1
        for y in 0..<h { for x in 0..<w { for k in 0..<3 {
            seed = seed &* 1664525 &+ 1013904223
            out[(y * w + x) * 4 + k] = UInt8(max(0, min(255, floor(px[y * row + x * 4 + k] * 255 + (noise ? 0.001 + 0.998 * Float(seed >> 8) / 16777216 : 0.5)))))
        } } }
        let bits = CGContext(data: &out, width: w, height: h, bitsPerComponent: 8, bytesPerRow: w * 4, space: sRGB, bitmapInfo: (alpha ? CGImageAlphaInfo.premultipliedLast : .noneSkipLast).rawValue)!
        let to = CGImageDestinationCreateWithURL(URL(fileURLWithPath: "\(output)/\(name).png") as CFURL, UTType.png.identifier as CFString, 1, nil)!
        CGImageDestinationAddImage(to, bits.makeImage()!, nil)
        precondition(CGImageDestinationFinalize(to), "could not save \(name)")
        print(name, w, "x", h)
    }
}

// MARK: the film strip

/// Frames of the boat crossing the sun, the best ones inside the app's yellow handles.
func strip(_ v: Canvas, top: CGFloat, frame: CGSize, middle: CGFloat, keep: Int, gap: CGFloat, step: Double, line: CGFloat, grip: CGFloat, band: CGFloat) {
    let W = CGFloat(v.w), pitch = frame.width + gap, wide = CGFloat(keep) * pitch - gap, x0 = middle - wide / 2
    v.fill(v.rect(0, top - band, W, frame.height + 2 * band), CGColor(srgbRed: 0.055, green: 0.035, blue: 0.075, alpha: 0.95))
    let before = Int(ceil(x0 / pitch)), after = Int(ceil((W - x0) / pitch))
    for i in -before..<after {
        let r = v.rect(x0 + CGFloat(i) * pitch, top, frame.width, frame.height), away = Double(i) - Double(keep - 1) / 2
        let k = 2, picture = lake(Int(frame.width) * k, Int(frame.height) * k, sun: CGPoint(x: frame.width * CGFloat(k) / 2, y: frame.height * CGFloat(k) * 0.70), unit: frame.height * CGFloat(k) * 1.42, boat: away * step, t: 20 + away * 9)
        v.c.interpolationQuality = .high; v.c.draw(picture, in: r)
        if i < 0 || i >= keep { v.fill(r, CGColor(gray: 0, alpha: 0.58)) }
    }
    // Two handles joined by a line above and below, like the app's trimming handles.
    let p = CGMutablePath(), over = band + (line * 0.6).rounded()
    for x in [x0 - grip, x0 + wide] { p.addRoundedRect(in: v.rect(x, top - over, grip, frame.height + 2 * over), cornerWidth: grip * 0.3, cornerHeight: grip * 0.3) }
    for y in [top - line, top + frame.height] { p.addRect(v.rect(x0 - grip / 2, y, wide + grip, line)) }
    v.c.saveGState(); v.c.setShadow(offset: .zero, blur: line * 4, color: CGColor(gray: 0, alpha: 0.6))
    v.c.beginTransparencyLayer(auxiliaryInfo: nil); v.c.setFillColor(yellow); v.c.addPath(p); v.c.fillPath(); v.c.endTransparencyLayer(); v.c.restoreGState()
    let bar = CGSize(width: (grip * 0.2).rounded(), height: (frame.height * 0.36).rounded())
    for x in [x0 - grip / 2, x0 + wide + grip / 2] { v.round(v.rect(x - bar.width / 2, top + (frame.height - bar.height) / 2, bar.width, bar.height), bar.width / 2, CGColor(gray: 0, alpha: 0.65)) }
}

// MARK: words

func words(_ v: Canvas, _ s: String, x: CGFloat, baseline: CGFloat, size: CGFloat, color: CGColor) {
    let line = CTLineCreateWithAttributedString(NSAttributedString(string: s, attributes: [.font: NSFont(name: "AvenirNext-Bold", size: size)!, .foregroundColor: NSColor(cgColor: color)!, .kern: size * 0.014]))
    v.c.saveGState(); v.c.setShadow(offset: .zero, blur: size * 0.3, color: CGColor(srgbRed: 0.08, green: 0.03, blue: 0.14, alpha: 0.55))
    v.c.textPosition = CGPoint(x: x, y: CGFloat(v.h) - baseline); CTLineDraw(line, v.c); v.c.restoreGState()
}

func make(_ name: String, _ draw: () -> Void) { if wanted.isEmpty || wanted.contains(name) { autoreleasepool(invoking: draw) } }

// MARK: the icon

/// The drawing of apple/Resources/AppIcon.icon as a full square, without the shine that Apple's systems add. Measured in
/// 1024ths. `zoom` makes the frame bigger, which reads better at 48 pixels.
func icon(_ n: Int, zoom: CGFloat) -> Canvas {
    let v = Canvas(n, n), s = CGFloat(n), u = s / 1024 * zoom, m = s / 2, dark = CGColor(srgbRed: 0.14, green: 0.14, blue: 0.165, alpha: 1)
    let g = CGGradient(colorsSpace: sRGB, colors: [CGColor(srgbRed: 0.24, green: 0.24, blue: 0.27, alpha: 1), CGColor(srgbRed: 0.09, green: 0.09, blue: 0.11, alpha: 1)] as CFArray, locations: [0, 1])!
    v.c.drawLinearGradient(g, start: CGPoint(x: 0, y: s), end: .zero, options: [])
    func block(_ x: CGFloat, _ y: CGFloat, _ w: CGFloat, _ h: CGFloat, _ k: CGFloat, _ color: CGColor) {
        v.round(CGRect(x: m + (x - 512) * u, y: m + (y - 512) * u, width: w * u, height: h * u), k * u, color)
    }
    for x: CGFloat in [-200, 884] { block(x, 312, 340, 400, 36, CGColor(srgbRed: 0.337, green: 0.337, blue: 0.384, alpha: 1)) }
    block(172, 242, 680, 540, 72, yellow)
    block(276, 294, 472, 436, 28, dark)
    for x: CGFloat in [212, 788] { block(x, 431, 24, 162, 12, dark) }
    v.c.setFillColor(gray: 1, alpha: 1); v.c.setStrokeColor(gray: 1, alpha: 1); v.c.setLineWidth(42 * u); v.c.setLineJoin(.round)
    v.c.addLines(between: [(452, 424), (452, 600), (604, 512)].map { CGPoint(x: m + ($0.0 - 512) * u, y: m + ($0.1 - 512) * u) }); v.c.closePath(); v.c.drawPath(using: .fillStroke)
    return v
}
make("google-icon") { icon(512, zoom: 1.08).save("google-icon", noise: false, alpha: true) }
make("microsoft-tile") { icon(300, zoom: 1.08).save("microsoft-tile", noise: false) }

// MARK: Microsoft's square and upright pictures (the shop may write over the lowest third, so only water is there)

make("microsoft-box") {
    let v = Canvas(1080, 1080)
    v.c.draw(lake(1080, 1080, sun: CGPoint(x: 540, y: 506), unit: 1180, boat: 0.012, vignette: 0.25), in: v.rect(0, 0, 1080, 1080))
    strip(v, top: 572, frame: CGSize(width: 186, height: 130), middle: 540, keep: 3, gap: 4, step: 0.14, line: 7, grip: 32, band: 12)
    v.save("microsoft-box")
}
make("microsoft-poster") {
    let v = Canvas(720, 1080)
    v.c.draw(lake(720, 1080, sun: CGPoint(x: 360, y: 512), unit: 1010, boat: 0.012, vignette: 0.25), in: v.rect(0, 0, 720, 1080))
    strip(v, top: 580, frame: CGSize(width: 120, height: 116), middle: 360, keep: 3, gap: 4, step: 0.14, line: 6, grip: 28, band: 11)
    v.save("microsoft-poster")
}

// MARK: Google's banner (nothing that matters in the outer tenth, or under a play button in the middle)

func banner(sunX: CGFloat, dusk: Double) -> Canvas {
    let v = Canvas(1024, 500)
    v.c.draw(lake(1024, 500, sun: CGPoint(x: sunX, y: 292), unit: 560, boat: 0.02, vignette: 0.25, dusk: dusk), in: v.rect(0, 0, 1024, 500))
    strip(v, top: 342, frame: CGSize(width: 128, height: 90), middle: 512, keep: 3, gap: 3, step: 0.14, line: 5, grip: 24, band: 9)
    return v
}
make("google-banner") { banner(sunX: 664, dusk: 0.15).save("google-banner") }
make("google-banner-words") {
    let v = banner(sunX: 726, dusk: 0.36)
    words(v, "Keep only the", x: 115, baseline: 112, size: 53, color: CGColor(gray: 1, alpha: 1))
    words(v, "best moments", x: 115, baseline: 174, size: 53, color: yellow)
    v.save("google-banner-words")
}
