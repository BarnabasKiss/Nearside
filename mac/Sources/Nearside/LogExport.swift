import AppKit
import NearsideCore
import OSLog

/// "Save Logs…" in Settings: what Nearside logged since it started, and the phone's logs when
/// it's connected, into a text file to attach to a bug report. Connection steps, message types
/// and sizes, app and device names; never what's in a message, notification or the clipboard
/// (see Log.swift, MessageTrace.swift and Trace.kt).
@MainActor
enum LogExport {
    /// Returns once the file is written (the phone's part can take a while).
    static func save(engine: SyncEngine) async {
        let panel = NSSavePanel()
        let stamp = Date().formatted(.iso8601.year().month().day().dateSeparator(.dash))
        panel.nameFieldStringValue = "Nearside logs \(stamp).txt"
        panel.allowedContentTypes = [.plainText]
        panel.message = "Nearside's logs from this Mac and the phone, without your messages, notifications or clipboard"
        NSApp.activate()
        guard panel.runModal() == .OK, let url = panel.url else { return }
        await save(engine: engine, to: url)
    }

    /// Writes the report to `url` (also the test hook NEARSIDE_TEST_LOGS, once connected).
    static func save(engine: SyncEngine, to url: URL) async {
        let version = Bundle.main.object(forInfoDictionaryKey: "CFBundleShortVersionString") as? String ?? "dev"
        let build = Bundle.main.object(forInfoDictionaryKey: "CFBundleVersion") as? String ?? "?"
        let header = engine.diagnosticsSummary(app: "\(Flavor.appName) \(version) (\(build)) for Mac")
        let phone = await engine.phoneLogs() // up to 30 seconds
        await write(header + "\n\n== This Mac ==\n", phone, to: url)
    }

    private nonisolated static func write(_ header: String, _ phone: String, to url: URL) async {
        do {
            let text = header + lines() + "\n\n" + phone
            try text.write(to: url, atomically: true, encoding: .utf8)
            await MainActor.run { NSWorkspace.shared.activateFileViewerSelecting([url]) }
        } catch {
            await MainActor.run {
                let alert = NSAlert()
                alert.messageText = "Couldn't save the logs"
                alert.informativeText = error.localizedDescription
                alert.runModal()
            }
        }
    }

    /// This process's lines from Nearside's subsystems, oldest first.
    private nonisolated static func lines() -> String {
        guard let store = try? OSLogStore(scope: .currentProcessIdentifier) else { return "(the log couldn't be read)" }
        let entries = (try? store.getEntries()) ?? AnySequence([])
        var out: [String] = []
        let time = Date.FormatStyle().year().month().day().hour().minute().second()
        for case let entry as OSLogEntryLog in entries {
            let ours = entry.subsystem.hasPrefix("dev.nearside") || entry.subsystem.isEmpty && entry.composedMessage.hasPrefix("Nearside")
            guard ours else { continue }
            let level = switch entry.level {
            case .error, .fault: "error"
            case .notice: "notice"
            default: "info"
            }
            out.append("\(entry.date.formatted(time)) \(level) [\(entry.category)] \(entry.composedMessage)")
        }
        return out.isEmpty ? "(nothing logged yet)" : out.joined(separator: "\n")
    }
}
