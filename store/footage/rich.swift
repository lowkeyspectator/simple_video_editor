import Metal
import Foundation
// Which seconds of a scene are the brightest and most colourful? rich <folder> <scene> <from> <to> <step>
let a = CommandLine.arguments, W = 320, H = 180
let dev = MTLCreateSystemDefaultDevice()!, q = dev.makeCommandQueue()!
let lib = try dev.makeLibrary(source: String(contentsOfFile: a[1] + "/scenes.metal", encoding: .utf8), options: nil)
let pipe = try dev.makeComputePipelineState(function: lib.makeFunction(name: "draw")!)
struct Args { var size: SIMD2<Float>; var t: Float; var scene: Int32 }
let d = MTLTextureDescriptor.texture2DDescriptor(pixelFormat: .bgra8Unorm, width: W, height: H, mipmapped: false)
d.usage = [.shaderWrite]; d.storageMode = .shared
let tex = dev.makeTexture(descriptor: d)!
var px = [UInt8](repeating: 0, count: W * H * 4), t = Float(a[3])!
while t < Float(a[4])! {
    let b = q.makeCommandBuffer()!, e = b.makeComputeCommandEncoder()!
    var g = Args(size: .init(Float(W), Float(H)), t: t, scene: Int32(a[2])!), n: Int32 = 1
    e.setComputePipelineState(pipe); e.setTexture(tex, index: 0); e.setBytes(&g, length: MemoryLayout<Args>.stride, index: 0); e.setBytes(&n, length: 4, index: 1)
    e.dispatchThreads(MTLSize(width: W, height: H, depth: 1), threadsPerThreadgroup: MTLSize(width: 16, height: 16, depth: 1)); e.endEncoding(); b.commit(); b.waitUntilCompleted()
    tex.getBytes(&px, bytesPerRow: W * 4, from: MTLRegionMake2D(0, 0, W, H), mipmapLevel: 0)
    // colourful = bright and saturated; count by column so a picture filled from left to right wins
    var sum = 0.0, cols = [Double](repeating: 0, count: 8)
    for y in 0..<(H * 6 / 10) { for x in 0..<W { let i = (y * W + x) * 4; let c = [Double(px[i]), Double(px[i+1]), Double(px[i+2])]; let hi = c.max()!, lo = c.min()!; let v = hi > 110 ? (hi - lo) * hi / 65025 : 0; sum += v; cols[x * 8 / W] += v } }
    let spread = cols.map { min($0, 60) }.reduce(0, +)
    print(String(format: "%.2f %.0f %.0f", t, sum, spread)); t += Float(a[5])!
}
