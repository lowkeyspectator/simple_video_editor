import AppKit
// Usage: icon <iconset folder>  or  icon <file.png> ios
let args = CommandLine.arguments
func draw(_ n: CGFloat, full: Bool, to path: String) {
    let r = NSBitmapImageRep(bitmapDataPlanes: nil, pixelsWide: Int(n), pixelsHigh: Int(n), bitsPerSample: 8, samplesPerPixel: full ? 3 : 4, hasAlpha: !full, isPlanar: false, colorSpaceName: .deviceRGB, bytesPerRow: 0, bitsPerPixel: 32)!
    NSGraphicsContext.current = NSGraphicsContext(bitmapImageRep: r)
    let inset = full ? 0 : n * 0.1, k = full ? 0 : n * 0.18
    let box = NSRect(x: inset, y: inset, width: n - 2 * inset, height: n - 2 * inset)
    NSGradient(starting: NSColor(red: 0.24, green: 0.24, blue: 0.27, alpha: 1), ending: NSColor(red: 0.09, green: 0.09, blue: 0.11, alpha: 1))!
        .draw(in: NSBezierPath(roundedRect: box, xRadius: k, yRadius: k), angle: -90)
    NSColor(red: 1, green: 0.82, blue: 0.19, alpha: 1).setFill()
    NSBezierPath(ovalIn: NSRect(x: n*0.25, y: n*0.25, width: n*0.5, height: n*0.5)).fill()
    let p = NSBezierPath(); p.move(to: NSPoint(x: n*0.44, y: n*0.38)); p.line(to: NSPoint(x: n*0.44, y: n*0.62)); p.line(to: NSPoint(x: n*0.64, y: n*0.5)); p.close()
    NSColor.black.setFill(); p.fill()
    try! r.representation(using: .png, properties: [:])!.write(to: URL(fileURLWithPath: path))
}
if args.count > 2 { draw(1024, full: true, to: args[1]) } else {
    for (pt, k) in [(16,1),(16,2),(32,1),(32,2),(128,1),(128,2),(256,1),(256,2),(512,1),(512,2)] {
        draw(CGFloat(pt * k), full: false, to: "\(args[1])/icon_\(pt)x\(pt)\(k == 2 ? "@2x" : "").png")
    }
}
