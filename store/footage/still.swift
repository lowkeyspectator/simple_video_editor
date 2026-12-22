import Metal
import CoreGraphics
import Foundation
import ImageIO
import UniformTypeIdentifiers
let a = CommandLine.arguments, dir = a[1], W = 960, H = 540
let dev = MTLCreateSystemDefaultDevice()!, q = dev.makeCommandQueue()!
let lib = try dev.makeLibrary(source: String(contentsOfFile: dir + "/scenes.metal", encoding: .utf8), options: nil)
let pipe = try dev.makeComputePipelineState(function: lib.makeFunction(name: "draw")!)
struct Args { var size: SIMD2<Float>; var t: Float; var scene: Int32 }
let d = MTLTextureDescriptor.texture2DDescriptor(pixelFormat: .bgra8Unorm, width: W, height: H, mipmapped: false)
d.usage = [.shaderWrite]; d.storageMode = .shared
let cols = 2, rows = 3
let sheet = CGContext(data: nil, width: W * cols, height: H * rows, bitsPerComponent: 8, bytesPerRow: 0, space: CGColorSpace(name: CGColorSpace.sRGB)!, bitmapInfo: CGImageAlphaInfo.noneSkipLast.rawValue)!
let times: [Float] = a.count > 3 ? a[3].split(separator: ",").map { Float($0)! } : [12, 9.2, 20, 14, 8, 5]
for s in 0..<6 {
    let which = a.count > 4 ? Int32(a[4])! : Int32(s)
    let tex = dev.makeTexture(descriptor: d)!, b = q.makeCommandBuffer()!, e = b.makeComputeCommandEncoder()!
    var g = Args(size: .init(Float(W), Float(H)), t: times[s], scene: which)
    e.setComputePipelineState(pipe); e.setTexture(tex, index: 0); e.setBytes(&g, length: MemoryLayout<Args>.stride, index: 0)
    var n: Int32 = 4; e.setBytes(&n, length: 4, index: 1)
    e.dispatchThreads(MTLSize(width: W, height: H, depth: 1), threadsPerThreadgroup: MTLSize(width: 16, height: 16, depth: 1)); e.endEncoding()
    b.commit(); b.waitUntilCompleted()
    print("scene", s, Int((b.gpuEndTime - b.gpuStartTime) * 1000), "ms", b.error?.localizedDescription ?? "ok")
    var px = [UInt8](repeating: 0, count: W * H * 4)
    tex.getBytes(&px, bytesPerRow: W * 4, from: MTLRegionMake2D(0, 0, W, H), mipmapLevel: 0)
    let c = CGContext(data: &px, width: W, height: H, bitsPerComponent: 8, bytesPerRow: W * 4, space: CGColorSpace(name: CGColorSpace.sRGB)!, bitmapInfo: CGImageAlphaInfo.noneSkipFirst.rawValue | CGBitmapInfo.byteOrder32Little.rawValue)!
    sheet.draw(c.makeImage()!, in: CGRect(x: (s % cols) * W, y: (rows - 1 - s / cols) * H, width: W, height: H))
}
let out = CGImageDestinationCreateWithURL(URL(fileURLWithPath: a[2]) as CFURL, UTType.png.identifier as CFString, 1, nil)!
CGImageDestinationAddImage(out, sheet.makeImage()!, nil); CGImageDestinationFinalize(out)
