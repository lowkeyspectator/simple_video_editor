import Darwin
import Foundation
import VideoToolbox
#if os(macOS)
import IOKit
#endif

struct Usage: Equatable {
    var memory: Int64       // bytes
    var processor: Double   // 0...1 of all active cores
    var graphics: Double?   // 0...1 of the whole Mac's graphics chip, by every app. iOS doesn't tell.
}

struct UsageMeter {
    private var time = UsageMeter.now(), used = UsageMeter.spent(), last = 0.0

    init() {}

    mutating func read() -> Usage {
        let t = Self.now()
        // Too short a stretch gives a wild number, so the old one stays.
        if t - time >= 0.05 {
            let u = Self.spent()
            last = min(max((u - used) / (t - time) / Double(ProcessInfo.processInfo.activeProcessorCount), 0), 1)
            time = t; used = u
        }
        return Usage(memory: Self.footprint(), processor: last, graphics: Self.graphics())
    }

    // This clock cannot be set back or forward by the user.
    private static func now() -> Double { Double(DispatchTime.now().uptimeNanoseconds) / 1e9 }

    private static func spent() -> Double {
        var r = rusage()
        getrusage(RUSAGE_SELF, &r)
        func s(_ t: timeval) -> Double { Double(t.tv_sec) + Double(t.tv_usec) / 1e6 }
        return s(r.ru_utime) + s(r.ru_stime)
    }

    // The footprint is what the system counts against the app's memory limit.
    private static func footprint() -> Int64 {
        var info = task_vm_info_data_t()
        var count = mach_msg_type_number_t(MemoryLayout<task_vm_info_data_t>.size / MemoryLayout<natural_t>.size)
        let result = withUnsafeMutablePointer(to: &info) {
            $0.withMemoryRebound(to: integer_t.self, capacity: Int(count)) {
                task_info(mach_task_self_, task_flavor_t(TASK_VM_INFO), $0, &count)
            }
        }
        return result == KERN_SUCCESS ? Int64(info.phys_footprint) : 0
    }
}

extension UsageMeter {
    private static func graphics() -> Double? {
        #if os(macOS)
        var all: io_iterator_t = 0
        guard IOServiceGetMatchingServices(kIOMainPortDefault, IOServiceMatching("IOAccelerator"), &all) == KERN_SUCCESS else { return nil }
        defer { IOObjectRelease(all) }
        var most: Double?       // a Mac can have two chips
        while case let chip = IOIteratorNext(all), chip != 0 {
            defer { IOObjectRelease(chip) }
            let numbers = IORegistryEntryCreateCFProperty(chip, "PerformanceStatistics" as CFString, nil, 0)?.takeRetainedValue() as? [String: Any]
            if let n = numbers?["Device Utilization %"] as? Double { most = max(most ?? 0, min(max(n / 100, 0), 1)) }
        }
        return most
        #else
        return nil
        #endif
    }

    /// Whether this device has a chip that encodes video in this size and format. The system then uses it by itself.
    static func hasVideoChip(h264: Bool, height: Int) -> Bool {
        var made: VTCompressionSession?
        let need = [kVTVideoEncoderSpecification_RequireHardwareAcceleratedVideoEncoder: true] as CFDictionary
        let status = VTCompressionSessionCreate(allocator: nil, width: Int32(height * 16 / 9), height: Int32(height),
                                                codecType: h264 ? kCMVideoCodecType_H264 : kCMVideoCodecType_HEVC, encoderSpecification: need,
                                                imageBufferAttributes: nil, compressedDataAllocator: nil, outputCallback: nil, refcon: nil, compressionSessionOut: &made)
        if let made { VTCompressionSessionInvalidate(made) }
        return status == noErr && made != nil
    }
}

struct TimeLeft {
    private var samples: [(time: Double, progress: Double)] = []
    // Where the watching began. A long export moves less than 1 % within the recent samples.
    private var first = (time: 0.0, progress: 0.0)

    mutating func add(_ progress: Double, at time: Double) {
        // After a sleep or a restart the old speed says nothing.
        if let l = samples.last, time - l.time > 3 || progress < l.progress { samples = [] }
        if samples.isEmpty { first = (time, progress) }
        samples.append((time, progress))
        // Keep one sample that is at least 20 s old, so the window stays full.
        while samples.count > 2, time - samples[1].time >= 20 { samples.removeFirst() }
    }

    var seconds: Double? {
        guard let a = samples.first, let b = samples.last else { return nil }
        let time = b.time - a.time, done = b.progress - a.progress
        // The small allowance keeps rounding from hiding an exact 1 %.
        guard b.time - first.time >= 2, b.progress - first.progress >= 0.01 - 1e-9, done > 0 else { return nil }
        return max(1 - b.progress, 0) / done * time
    }

    var words: String? {
        guard let s = seconds, s <= 86400 else { return nil }
        if s < 5 { return "Almost done" }
        if s <= 50 { return "About \(Int((s / 10).rounded(.up)) * 10) seconds left" }
        let minutes = max(Int((s / 60).rounded()), 1)
        if minutes < 60 { return "About \(minutes) minute\(minutes == 1 ? "" : "s") left" }
        return "About \(minutes / 60) h \(minutes % 60 == 0 ? "" : "\(minutes % 60) min ")left"
    }
}
