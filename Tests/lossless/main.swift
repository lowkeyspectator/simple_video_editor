import AVFoundation
import CryptoKit
struct P:Codable{var shots:[Shot]}
let home=URL(fileURLWithPath:CommandLine.arguments[1]), out=URL(fileURLWithPath:CommandLine.arguments[2]), copies=home.appendingPathComponent("Shots")
let shots=try JSONDecoder().decode(P.self,from:Data(contentsOf:home.appendingPathComponent("highlights.json"))).shots
func hashes(_ u:URL,_ ty:AVMediaType,_ r:CMTimeRange?=nil) async throws->[SHA256.Digest]{
 let a=AVURLAsset(url:u),rd=try AVAssetReader(asset:a); if let r{rd.timeRange=r}
 let o=AVAssetReaderTrackOutput(track:try await a.loadTracks(withMediaType:ty)[0],outputSettings:nil); rd.add(o); rd.startReading(); var h:[SHA256.Digest]=[]
 while let b=o.copyNextSampleBuffer(){guard let d=b.dataBuffer else{continue};let data=try d.dataBytes();var off=0
  for i in 0..<b.numSamples{let s=b.numSamples==1 ? data.count:CMSampleBufferGetSampleSize(b,at:i);h.append(SHA256.hash(data:data[(data.startIndex+off)..<(data.startIndex+off+s)]));off+=s}}
 return h}
for k in ExportKind.allCases {
 let o=out.appendingPathComponent("full-\(k).mp4"); try? FileManager.default.removeItem(at:o); let t=Date()
 try await Engine.export(k == .original ? shots : Array(shots.dropFirst()),copies:copies,to:o,kind:k){_ in}
 print(k,"seconds",Date().timeIntervalSince(t),"size",fileSize(o.path)!,"dur",try await AVURLAsset(url:o).load(.duration).seconds)
 if k == .original { for ty in [AVMediaType.video,.audio]{var src=Set<SHA256.Digest>();for s in shots{for h in try await hashes(URL(fileURLWithPath:s.path),ty,CMTimeRange(start:cm(max(0,s.start-12)),end:cm(s.end+2))){src.insert(h)}}
  let g=try await hashes(o,ty);print(ty.rawValue,"packets",g.count,"identical",g.filter{src.contains($0)}.count)} } }
