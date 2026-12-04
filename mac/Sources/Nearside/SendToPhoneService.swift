import AppKit
import NearsideCore

/// "Send to Phone with Nearside" in Finder's right-click menu (Quick Actions, or Services): the
/// chosen files go to the phone as if dropped on the menu-bar icon. Declared in Info.plist
/// (NSServices, bundle.sh); macOS starts Nearside for it if it isn't running.
@MainActor
final class SendToPhoneService: NSObject {
    private let engine: SyncEngine
    private let show: () -> Void

    init(engine: SyncEngine, show: @escaping () -> Void) {
        self.engine = engine
        self.show = show
        super.init()
        NSApp.servicesProvider = self
        NSUpdateDynamicServices()
    }

    @objc func sendToPhone(_ pasteboard: NSPasteboard, userData: String?, error: AutoreleasingUnsafeMutablePointer<NSString?>) {
        let urls = (pasteboard.readObjects(forClasses: [NSURL.self], options: [.urlReadingFileURLsOnly: true]) as? [URL] ?? [])
            .filter { !$0.hasDirectoryPath } // files only: a folder can't be sent
        guard !urls.isEmpty else {
            error.pointee = "Choose one or more files (not folders) to send." as NSString
            return
        }
        guard engine.state == .connected else {
            error.pointee = "Your \(engine.phoneName) isn't connected." as NSString
            return
        }
        engine.sendFiles(urls)
        show() // the panel's transfers list shows them go
    }
}
