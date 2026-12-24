// Checks the memory and processor readings and the time-left estimate.
// Compile with Sources/Usage.swift.
import Darwin
import Foundation
var failed = false
func ok(_ name: String, _ pass: Bool, _ detail: Any = "") { if !pass { failed = true }; print(pass ? "PASS" : "FAIL", name, detail) }

// Progress rising by `rate` each second, sampled twice a second.
func run(_ t: inout TimeLeft, from p: Double = 0, rate: Double, start: Double = 0, seconds: Double) {
    for i in 0...Int(seconds * 2) { t.add(p + rate * Double(i) / 2, at: start + Double(i) / 2) }
}

var t = TimeLeft()
ok("nothing yet", t.seconds == nil && t.words == nil)
run(&t, rate: 0.01, seconds: 10)
ok("steady speed", abs((t.seconds ?? 0) - 90) < 0.01, t.seconds as Any)
run(&t, from: 0.105, rate: 0.01, start: 10.5, seconds: 40)
ok("steady speed over a long run", abs((t.seconds ?? 0) - 49.5) < 0.01, t.seconds as Any)
run(&t, from: 0.505, rate: 0.005, start: 50.5, seconds: 25)
ok("only the recent speed counts", abs((t.seconds ?? 0) - 74) < 0.01, t.seconds as Any)

t = TimeLeft(); run(&t, rate: 0.1, seconds: 1.5)
ok("under 2 s is too early", t.seconds == nil)
t = TimeLeft(); run(&t, rate: 0.001, seconds: 8)
ok("under 1 % is too early", t.seconds == nil)
t = TimeLeft(); run(&t, rate: 0.005, seconds: 2)
ok("exactly 2 s and 1 % is enough", t.seconds != nil, t.seconds as Any)

t = TimeLeft(); run(&t, from: 0.3, rate: 0, seconds: 30)
ok("stalled", t.seconds == nil && t.words == nil)
t = TimeLeft(); run(&t, rate: 0.01, seconds: 10); run(&t, from: 0.1, rate: 0, start: 10.5, seconds: 25)
ok("stops estimating once a stall fills the window", t.seconds == nil, t.seconds as Any)

t = TimeLeft(); run(&t, rate: 0.01, seconds: 10); t.add(0.11, at: 100)
ok("a gap drops the earlier samples", t.seconds == nil)
run(&t, from: 0.11, rate: 0.02, start: 100, seconds: 5)
ok("after a gap the new speed counts", abs((t.seconds ?? 0) - 39.5) < 0.01, t.seconds as Any)
t = TimeLeft(); t.add(0, at: 0); t.add(0.1, at: 3)
ok("exactly 3 s is not a gap", t.seconds != nil)

t = TimeLeft(); run(&t, from: 0.5, rate: 0.01, seconds: 10); t.add(0.02, at: 10.5)
ok("going back drops the earlier samples", t.seconds == nil)
run(&t, from: 0.02, rate: 0.01, start: 10.5, seconds: 4)
ok("after going back it starts again", abs((t.seconds ?? 0) - 94) < 0.01, t.seconds as Any)

// A steady export watched until just over 1 % is done, with exactly `s` seconds still to go.
func words(_ s: Double) -> String? {
    var t = TimeLeft()
    let watched = (s / 98).rounded(.up) + 3, rate = 1 / (s + watched)
    for time in stride(from: 0, to: watched, by: 1) { t.add(rate * time, at: time) }
    t.add(rate * watched, at: watched)
    return t.words
}
for (s, w) in [(1.0, "Almost done"), (4.99, "Almost done"), (5.01, "About 10 seconds left"), (11, "About 20 seconds left"),
               (19.9, "About 20 seconds left"), (49.9, "About 50 seconds left"), (54.9, "About 1 minute left"),
               (55.1, "About 1 minute left"), (89, "About 1 minute left"), (91, "About 2 minutes left"),
               (180, "About 3 minutes left"), (3569, "About 59 minutes left"), (3571, "About 1 h left"),
               (4800, "About 1 h 20 min left"), (86399, "About 24 h left")] {
    ok("\(s) s reads \(w)", words(s) == w, words(s) ?? "nil")
}
ok("beyond 24 h says nothing", words(86401) == nil, words(86401) ?? "nil")

func busy(_ s: Double) {
    let end = Date().addingTimeInterval(s); var x = 1.0
    while Date() < end { x = sin(x) + 1 }
    if x == 0 { print() }
}
var m = UsageMeter()
busy(0.5)
let first = m.read()
ok("the first reading measures since init", first.processor > 0, first.processor)
Thread.sleep(forTimeInterval: 0.5)
let idle = m.read()
ok("processor near 0 after sleeping", idle.processor < 0.02, idle.processor)
busy(0.5)
let loaded = m.read()
let core = 1 / Double(ProcessInfo.processInfo.activeProcessorCount)
ok("processor rises in a busy loop", loaded.processor > core / 2 && loaded.processor > idle.processor + core / 3, loaded.processor)
busy(0.01)
ok("too soon keeps the previous value", m.read().processor == loaded.processor)
DispatchQueue.concurrentPerform(iterations: ProcessInfo.processInfo.activeProcessorCount * 2) { _ in busy(0.2) }
let all = m.read()
ok("never outside 0...1", [first, idle, loaded, all].allSatisfy { (0...1).contains($0.processor) }, all.processor)

let before = m.read().memory, size = 100 << 20
let block = malloc(size)!
arc4random_buf(block, size)     // random bytes cannot be compressed away
let after = m.read().memory
ok("memory grows with 100 MB", before > 0 && after - before > 90 << 20, (before, after))
free(block)

ok("graphics use stays inside 0...1", m.read().graphics.map { (0...1).contains($0) } ?? true, m.read().graphics as Any)
ok("a video chip that can't exist isn't reported", !UsageMeter.hasVideoChip(h264: true, height: 100_000))
print("     video chip: HEVC \(UsageMeter.hasVideoChip(h264: false, height: 2160)), H.264 \(UsageMeter.hasVideoChip(h264: true, height: 1080)), graphics \(m.read().graphics as Any)")
exit(failed ? 1 : 0)
