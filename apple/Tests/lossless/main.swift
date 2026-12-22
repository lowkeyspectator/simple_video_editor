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
let tests: [(String, ExportSettings)] = [("original", .original), ("1080p", .init(height: 1080)), ("1080p-30", .init(height: 1080, fps: 30)),
 ("720p-25", .init(height: 720, fps: 25)), ("480p-24", .init(height: 480, fps: 24)), ("720p-60", .init(height: 720, fps: 60))]
let want = shots.reduce(0) { $0 + $1.duration }
for (name, k) in tests {
 let o=out.appendingPathComponent("full-\(name).mp4"); try? FileManager.default.removeItem(at:o); let t=Date()
 try await Engine.export(shots,copies:copies,to:o,settings:k){_ in}
 let v=try await AVURLAsset(url:o).loadTracks(withMediaType:.video)[0]
 let (size,fps,f,range)=try await v.load(.naturalSize,.nominalFrameRate,.formatDescriptions,.timeRange), n=try await hashes(o,.video).count
 let codec=String(describing:f[0].mediaSubType)
 print(name,codec,"\(Int(size.width))x\(Int(size.height))","fps",fps,"frames",n,"length",range.duration.seconds,"of",want,"MB",Double(fileSize(o.path)!)/1e6,"took",Date().timeIntervalSince(t))
 if let h=k.height { let r=k.fps.map(Double.init); print(Int(size.height)==h && (r==nil || abs(Double(n)-want*r!)<=2) && abs(range.duration.seconds-want)<0.1 && Double(fileSize(o.path)!)*8/1e6/want <= (k.limit(at:Double(fps)) ?? 99)*1.05 ? "PASS":"FAIL",name) }
 else { for ty in [AVMediaType.video,.audio]{var src=Set<SHA256.Digest>();for s in shots{for h in try await hashes(URL(fileURLWithPath:s.path),ty,CMTimeRange(start:cm(max(0,s.start-12)),end:cm(s.end+2))){src.insert(h)}}
  let g=try await hashes(o,ty),same=g.filter{src.contains($0)}.count;print(same==g.count ? "PASS":"FAIL",name,ty.rawValue,"packets",g.count,"identical",same)} } }

// An upright phone video among the matches: Original must refuse, 1080p must work.
do {
 let first=shots[0], up=out.appendingPathComponent("upright.mov"); try? FileManager.default.removeItem(at:up)
 let c=AVMutableComposition(), t=c.addMutableTrack(withMediaType:.video,preferredTrackID:1)!
 let source=AVURLAsset(url:URL(fileURLWithPath:shots.last!.path))
 try t.insertTimeRange(CMTimeRange(start:.zero,duration:cm(4)),of:try await source.loadTracks(withMediaType:.video)[0],at:.zero)
 t.preferredTransform=CGAffineTransform(rotationAngle:.pi/2)
 let e=AVAssetExportSession(asset:c,presetName:AVAssetExportPresetPassthrough)!; try await e.export(to:up,as:.mov)
 let mixed=[first,Shot(path:up.path,title:"Upright",start:0,end:3,sourceDuration:4,sourceSize:fileSize(up.path)!)]
 let reel=try await Engine.makeReel(mixed,copies:copies); print(reel.needsConversion==["Upright"] ? "PASS":"FAIL","upright clip is noticed")
 let o=out.appendingPathComponent("mixed.mp4"); try? FileManager.default.removeItem(at:o)
 do { try await Engine.export(mixed,copies:copies,to:o,settings:.original){_ in}; print("FAIL original should refuse") } catch { print(fileSize(o.path)==nil ? "PASS":"FAIL","original refuses, nothing written") }
 try await Engine.export(mixed,copies:copies,to:o,settings:.init(height:1080)){_ in}
 let d=try await AVURLAsset(url:o).load(.duration).seconds; print(abs(d-first.duration-3)<0.1 ? "PASS":"FAIL","mixed 1080p length",d)
}
