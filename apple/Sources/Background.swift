import SwiftUI
#if os(iOS)
import BackgroundTasks
import UIKit
#endif

/// Keeps an export going while the app isn't in front, as far as the system allows.
@MainActor
final class KeepGoing: ObservableObject {
    private(set) var isActive = false
    /// Whether the app has been in the background, or the Mac asleep, since this was last set to false.
    var wasAway = false

    #if os(macOS)
    private var activity: NSObjectProtocol?
    private var watch: NSObjectProtocol?

    func begin() {
        guard !isActive else { return }
        isActive = true
        // Otherwise macOS slows down an app whose window can't be seen, and a Mac left alone falls asleep.
        activity = ProcessInfo.processInfo.beginActivity(options: .userInitiated, reason: "Exporting highlights")
        // A closed lid or the Sleep command still puts the Mac to sleep.
        watch = NSWorkspace.shared.notificationCenter.addObserver(forName: NSWorkspace.willSleepNotification, object: nil, queue: .main) { [weak self] _ in
            MainActor.assumeIsolated { self?.wasAway = true }
        }
    }

    func show(_ progress: Double) {
        let badge = progress.formatted(.percent.precision(.fractionLength(0)))
        if NSApp.dockTile.badgeLabel != badge { NSApp.dockTile.badgeLabel = badge }
    }

    func end(finished: Bool) {
        guard isActive else { return }
        isActive = false
        if let activity { ProcessInfo.processInfo.endActivity(activity) }
        activity = nil
        if let watch { NSWorkspace.shared.notificationCenter.removeObserver(watch) }
        watch = nil
        NSApp.dockTile.badgeLabel = nil
    }

    func untilBack() async {}
    func again() {}
    #else
    private var grace = UIBackgroundTaskIdentifier.invalid
    private var request: String?
    private var job: BGTask? { didSet { if canLeave != (job != nil) { canLeave = job != nil } } }   // a BGContinuedProcessingTask, which only iOS 26 and later know
    /// Whether iOS has agreed to let the export go on in the background. Without that, it takes the video encoder away.
    @Published private(set) var canLeave = false
    private var progress = 0.0
    private var watch: NSObjectProtocol?

    func begin() {
        guard !isActive else { return }
        isActive = true
        progress = 0
        wasAway = UIApplication.shared.applicationState == .background
        watch = NotificationCenter.default.addObserver(forName: UIApplication.didEnterBackgroundNotification, object: nil, queue: .main) { [weak self] _ in
            MainActor.assumeIsolated {
                guard let self else { return }
                self.wasAway = true
                // iOS closes an app that is late to hand this back, and gives about 30 seconds. So it goes back well
                // before that, and not from the main thread, which may be busy.
                let grace = self.grace
                DispatchQueue.global(qos: .userInitiated).asyncAfter(deadline: .now() + 20) {
                    if grace != .invalid { UIApplication.shared.endBackgroundTask(grace) }
                    DispatchQueue.main.async { if self.grace == grace { self.grace = .invalid } }
                }
            }
        }
        // A short while longer on every iOS, enough for a quick look at a message.
        grace = UIApplication.shared.beginBackgroundTask(withName: "Export") { [weak self] in self?.endGrace() }
        // As long as the export takes, with its progress shown by the system. iOS may refuse or stop this at any time.
        if #available(iOS 26, *) { ask() }
    }

    /// Asks once more, for an export that starts again after iOS stopped the first permission.
    func again() {
        guard isActive, job == nil else { return }
        if #available(iOS 26, *) { ask() }
    }

    @available(iOS 26, *)
    private func ask() {
        // Each needs a name of its own, because a name can only be registered once.
        let name = "\(Bundle.main.bundleIdentifier ?? "").export.\(UUID().uuidString)"
        request = name
        BGTaskScheduler.shared.register(forTaskWithIdentifier: name, using: .main) { [weak self] task in
            MainActor.assumeIsolated {
                guard let self, self.isActive, self.request == name, let task = task as? BGContinuedProcessingTask else {
                    return task.setTaskCompleted(success: false)
                }
                self.job = task
                task.progress.totalUnitCount = 1000
                self.show(self.progress)
                // The export itself isn't cancelled. It stands still with the app, and goes on or starts again later.
                task.expirationHandler = { [weak self, weak task] in
                    DispatchQueue.main.async {
                        guard let self, let task, self.job === task else { return }
                        self.job = nil
                        task.setTaskCompleted(success: false)
                    }
                }
            }
        }
        let request = BGContinuedProcessingTaskRequest(identifier: name, title: "Exporting highlights", subtitle: "Your video is being made")
        request.strategy = .fail
        try? BGTaskScheduler.shared.submit(request)
    }

    func show(_ progress: Double) {
        self.progress = progress
        if #available(iOS 26, *), let job = job as? BGContinuedProcessingTask { job.progress.completedUnitCount = Int64(progress * 1000) }
    }

    func end(finished: Bool) {
        guard isActive else { return }
        isActive = false
        if finished { show(1) }
        if let request { BGTaskScheduler.shared.cancel(taskRequestWithIdentifier: request) }
        request = nil
        job?.setTaskCompleted(success: finished)
        job = nil
        if let watch { NotificationCenter.default.removeObserver(watch) }
        watch = nil
        endGrace()
    }

    private func endGrace() {
        guard grace != .invalid else { return }
        UIApplication.shared.endBackgroundTask(grace)
        grace = .invalid
    }

    /// Returns when the app is in front again.
    func untilBack() async {
        while UIApplication.shared.applicationState != .active, !Task.isCancelled { try? await Task.sleep(for: .milliseconds(300)) }
    }
    #endif
}
