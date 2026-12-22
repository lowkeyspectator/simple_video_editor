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
/// The picture itself, without the decoder settings that a join repeats in front of key pictures, or the key picture's exact kind.
func bare(_ d:Data,_ hevc:Bool)->Data{
 var out=Data(),at=d.startIndex
 while at+4<d.endIndex{let n=d[at..<at+4].reduce(0){$0<<8|Int($1)},u=d[at+4..<at+4+n],t=hevc ? Int(u.first!)>>1&63 : Int(u.first!)&31; at+=4+n
  if hevc ? (32...34).contains(t) : (7...8).contains(t){continue}
  if hevc,(16...21).contains(t){out.append(18<<1);out+=u.dropFirst()}else{out+=u}}
 return out}
func pictures(_ u:URL,_ r:CMTimeRange?=nil) async throws->[(hash:SHA256.Digest,time:Double,key:Bool)]{
 let a=AVURLAsset(url:u),rd=try AVAssetReader(asset:a); if let r{rd.timeRange=r}
 let t=try await a.loadTracks(withMediaType:.video)[0],hevc=try await t.load(.formatDescriptions)[0].mediaSubType == .hevc
 let o=AVAssetReaderTrackOutput(track:t,outputSettings:nil); rd.add(o); rd.startReading(); var l:[(hash:SHA256.Digest,time:Double,key:Bool)]=[]
 while let b=o.copyNextSampleBuffer(){guard b.numSamples==1,let d=b.dataBuffer else{continue}
  let no=((CMSampleBufferGetSampleAttachmentsArray(b,createIfNecessary:false) as? [[CFString:Any]])?.first?[kCMSampleAttachmentKey_NotSync] as? Bool) ?? false
  l.append((SHA256.hash(data:bare(try d.dataBytes(),hevc)),b.presentationTimeStamp.seconds,!no))}
 return l}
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
 else { for ty in [AVMediaType.audio]{var src=Set<SHA256.Digest>();for s in shots{for h in try await hashes(URL(fileURLWithPath:s.path),ty,CMTimeRange(start:cm(max(0,s.start-12)),end:cm(s.end+2))){src.insert(h)}}
  let g=try await hashes(o,ty),same=g.filter{src.contains($0)}.count;print(same==g.count ? "PASS":"FAIL",name,ty.rawValue,"packets",g.count,"identical",same)}
  // Only the pictures from a cut to the next key picture, and a few at the end of a clip, may be encoded again.
  var src=Set<SHA256.Digest>(),may=0
  for s in shots{let l=try await pictures(URL(fileURLWithPath:s.path),CMTimeRange(start:cm(max(0,s.start-12)),end:cm(s.end+12))); l.forEach{src.insert($0.hash)}
   let key=l.filter{$0.key && $0.time>=s.start-0.001}.map(\.time).min() ?? .infinity; may+=l.filter{$0.time>=s.start-0.03 && $0.time<min(key,s.end)}.count+5}
  let g=try await pictures(o),same=g.filter{src.contains($0.hash)}.count
  let one=f.count==1,plain=try await v.load(.segments).count==1
  print(g.count-same<=may && same>0 && one && plain ? "PASS":"FAIL",name,"pictures",g.count,"identical",same,"encoded",g.count-same,"allowed",may,"descriptions",f.count) } }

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
