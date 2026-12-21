import AppKit
let dir = CommandLine.arguments[1]
for (pt, k) in [(16,1),(16,2),(32,1),(32,2),(128,1),(128,2),(256,1),(256,2),(512,1),(512,2)] {
    let n = CGFloat(pt * k)
    let r = NSBitmapImageRep(bitmapDataPlanes: nil, pixelsWide: Int(n), pixelsHigh: Int(n), bitsPerSample: 8, samplesPerPixel: 4, hasAlpha: true, isPlanar: false, colorSpaceName: .deviceRGB, bytesPerRow: 0, bitsPerPixel: 0)!
    NSGraphicsContext.current = NSGraphicsContext(bitmapImageRep: r)
    let box = NSRect(x: n*0.1, y: n*0.1, width: n*0.8, height: n*0.8)
    NSGradient(starting: NSColor(red: 0.15, green: 0.5, blue: 0.28, alpha: 1), ending: NSColor(red: 0.07, green: 0.3, blue: 0.17, alpha: 1))!
        .draw(in: NSBezierPath(roundedRect: box, xRadius: n*0.18, yRadius: n*0.18), angle: -90)
    NSColor(red: 0.75, green: 0.1, blue: 0.12, alpha: 1).setFill()
    NSBezierPath(ovalIn: NSRect(x: n*0.25, y: n*0.25, width: n*0.5, height: n*0.5)).fill()
    let p = NSBezierPath(); p.move(to: NSPoint(x: n*0.44, y: n*0.38)); p.line(to: NSPoint(x: n*0.44, y: n*0.62)); p.line(to: NSPoint(x: n*0.64, y: n*0.5)); p.close()
    NSColor.white.setFill(); p.fill()
    try! r.representation(using: .png, properties: [:])!.write(to: URL(fileURLWithPath: "\(dir)/icon_\(pt)x\(pt)\(k == 2 ? "@2x" : "").png"))
}
