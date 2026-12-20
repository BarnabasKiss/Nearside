import Foundation
import NativeAdb

/// Talking to the phone, entirely through our own adb client (NativeAdb) over one pinned
/// connection: pairing, shell, file transfer, install, the helper stream. No adb binary.
/// Blocking: call it off the main thread. The `serial` parameters are kept for the callers'
/// sake but there is only ever one phone, the pinned one.
public enum Adb {
    static var appPackage: String { Flavor.phonePackage }

    public struct Result: Sendable {
        public let code: Int32
        public let out: String
        public var ok: Bool { code == 0 }
    }

    static func shell(_ serial: String, _ command: String, timeout: TimeInterval = 30) -> Result {
        guard let adb = Native.current() else { return Result(code: -1, out: "not connected") }
        do {
            let r = try adb.shell(command, timeout: timeout)
            return Result(code: r.exitCode, out: r.output)
        } catch {
            return Result(code: -1, out: "\(error)")
        }
    }

    /// The phone's model ("Pixel 9 Pro"), the name the panel shows. nil when it couldn't be read.
    static func model(_ serial: String) -> String? {
        let r = shell(serial, "getprop ro.product.model")
        return r.ok && !r.out.isEmpty ? r.out : nil
    }

    /// The pairing service a phone advertises after scanning our QR code: "ip:port" for `adb pair`.
    static func pairingEndpoint(named name: String) -> String? {
        Discovery.browse(Discovery.pairingType, timeout: 1).first { $0.name == name }.flatMap(Native.address)
    }

    /// The phone's hardware serial, used to pin the one phone we paired with.
    static func hardwareSerial(_ serial: String) -> String? {
        let r = shell(serial, "getprop ro.serialno")
        return r.ok && !r.out.isEmpty ? r.out : nil
    }

    /// Pairs with the phone's "Pair device" screen. On success: its serial (from the GUID in
    /// the code-authenticated reply) and the IPv4 address the pairing reached.
    static func pair(hostPort: String, code: String) -> Swift.Result<(serial: String, host: String), PairError> {
        let parts = hostPort.split(separator: ":")
        guard parts.count == 2, let port = UInt16(parts[1]) else {
            return .failure(PairError(message: "Couldn't reach the phone. Check the IP address and port."))
        }
        guard let key = Native.key(), let publicKey = Native.publicKey(key) else {
            return .failure(PairError(message: "Couldn't create this Mac's key."))
        }
        do {
            guard let host = Native.ipv4(String(parts[0])) else {
                return .failure(PairError(message: "Couldn't reach the phone. Check the IP address and port."))
            }
            let result = try Pairing.pair(host: host, port: port, code: code, key: key, publicKey: publicKey)
            guard let serial = result.serial else { return .failure(PairError(message: "The phone sent an unexpected reply.")) }
            return .success((serial, host))
        } catch Pairing.Failure.wrongCode {
            return .failure(PairError(message: "The pairing code didn't work. Codes expire quickly; tap \"Pair device with pairing code\" again for a new one."))
        } catch AdbError.connect {
            return .failure(PairError(message: "Couldn't reach the phone. Check the IP address and port, and that both devices are on the same Wi-Fi."))
        } catch {
            return .failure(PairError(message: "Pairing didn't work (\(error)). Try again."))
        }
    }

    public struct PairError: Error, Sendable { public let message: String }

    /// Connects (or reuses the connection) to the pinned phone. Returns its hardware serial,
    /// which callers pass back in as `serial`. Polls for up to `wait` seconds.
    static func ensureConnected(pinned: String, wait: TimeInterval = 0) -> String? {
        let deadline = Date().addingTimeInterval(wait)
        repeat {
            if Native.connect(pinned: pinned) != nil { return pinned }
            if wait > 0 { Thread.sleep(forTimeInterval: 1) }
        } while Date() < deadline
        return nil
    }

    /// True only for a process named exactly `nearside-helper` owned by the shell user:
    /// an app can pick a similar process name, but can never run as shell.
    static func helperRunning(_ serial: String) -> Bool {
        helperListed(shell(serial, "ps -A -o USER,NAME").out)
    }

    private static func helperListed(_ ps: String) -> Bool {
        ps.split(separator: "\n").contains { $0.split(whereSeparator: \.isWhitespace) == ["shell", Substring(Flavor.helperName)] }
    }

    /// Launches the privileged helper in its own session so it outlives this adb connection.
    /// The token travels as an env var: only the shell user can read the helper's environment.
    static func startHelper(_ serial: String) -> Result {
        let command = """
        P=$(pm path \(appPackage) | head -1 | cut -d: -f2); \
        NEARSIDE_TOKEN=\(Token.value) CLASSPATH=$P setsid app_process / dev.nearside.helper.Main \
        </dev/null >/data/local/tmp/\(Flavor.helperName).log 2>&1 &
        """
        return shell(serial, command, timeout: 15)
    }

    public struct Phone: Sendable, Equatable {
        public let serial: String
        public let hardwareSerial: String?
        public let model: String?
    }

    /// Connects and starts the helper if needed. nil when unreachable. (The Mac then opens a
    /// stream straight to the helper's socket over this connection: no port forwarding.)
    ///
    /// One shell command (each one wakes the phone): registers this Mac's token, then reads the
    /// model and what's running. Every Mac paired with the phone has its own token; a helper
    /// another Mac started finds ours in a folder only the shell user can read (apps can't),
    /// named by our token's id. It's only written when it isn't there already.
    static func prepareHelper(pinned: String) -> Swift.Result<Phone, ConnectProblem> {
        guard let serial = ensureConnected(pinned: pinned) else { return .failure(Native.problem) }
        let dir = "/data/local/tmp/nearside-macs", file = "\(dir)/\(Token.id)"
        let r = shell(serial, "mkdir -p \(dir) && chmod 700 \(dir) && umask 077 && "
            + "{ [ \"$(cat \(file) 2>/dev/null)\" = \(Token.value) ] || printf %s \(Token.value) > \(file); }; "
            + "getprop ro.product.model; ps -A -o USER,NAME")
        // No answer at all (-1: our own "couldn't ask"): the connection only looked alive, as
        // when the phone left the Wi-Fi without closing it. Dropped, so the next try connects
        // afresh; reusing it failed every minute until Nearside was restarted.
        guard r.code != -1 else {
            Native.disconnect()
            return .failure(.notFound)
        }
        // When the command fails, `out` is the error ("timed out"), which became the phone's name.
        let out = r.ok ? r.out : ""
        let model = out.split(separator: "\n", omittingEmptySubsequences: false).first.map(String.init)
        if !helperListed(out) {
            _ = startHelper(serial)
            Thread.sleep(forTimeInterval: 1.5)
            guard helperRunning(serial) else {
                // The helper runs from the phone app's APK: without the app it can't start.
                let path = shell(serial, "pm path \(appPackage)")
                // (pm exits non-zero for a missing package; -1 is our own "couldn't ask".)
                return .failure(path.code >= 0 && !path.out.contains("package:") ? .appMissing : .helperFailed)
            }
        }
        return .success(Phone(serial: serial, hardwareSerial: serial, model: model?.isEmpty == false ? model : nil))
    }

    /// Stops the helper (the next connection starts a fresh one): for one that runs but no
    /// longer answers.
    static func stopHelper(_ serial: String) {
        _ = shell(serial, "for p in $(pidof \(Flavor.helperName)); do kill $p; done")
    }

    /// A stream to the helper's abstract socket, over the pinned connection.
    static func openHelperStream() throws -> AdbStream {
        guard let adb = Native.current() else { throw AdbError.closed }
        return try adb.open("localabstract:\(Flavor.helperName)")
    }

    /// Installs (or updates) the phone app.
    static func install(_ apk: URL) -> Result {
        guard let adb = Native.current() else { return Result(code: -1, out: "not connected") }
        do {
            return Result(code: 0, out: try adb.install(apk))
        } catch {
            return Result(code: -1, out: "\(error)")
        }
    }

    /// The installed phone app's versionCode; nil when it isn't installed (or can't be read).
    static func installedAppVersion(_ serial: String) -> Int? {
        let r = shell(serial, "pm list packages --show-versioncode \(appPackage)")
        guard r.ok else { return nil }
        for line in r.out.split(separator: "\n") {
            let parts = line.split(separator: " ")
            guard parts.first == "package:\(appPackage)", let code = parts.last,
                  code.hasPrefix("versionCode:") else { continue }
            return Int(code.dropFirst("versionCode:".count))
        }
        return nil
    }

    public enum AppUpdate: Sendable, Equatable {
        case upToDate, updated
        /// The phone couldn't be reached or asked: check again on the next connection.
        case unknown
        /// Installed from a build signed with another key (e.g. built from source): Android
        /// refuses to update it, only to replace it.
        case otherSignature
        case failed(String)
    }

    /// Updates the phone app when the installed one is older than `version` (never downgrades,
    /// never installs it where it's missing: that's setup's job). The helper runs from the old
    /// APK, so it's stopped and the next connection starts the new one.
    static func updateAppIfOutdated(pinned: String, apk: URL, version: Int) -> AppUpdate {
        guard let serial = ensureConnected(pinned: pinned) else { return .unknown }
        let listed = shell(serial, "pm list packages --show-versioncode \(appPackage)")
        guard listed.ok else { return .unknown }
        guard let installed = installedAppVersion(serial), installed < version else { return .upToDate }
        let r = install(apk)
        guard r.ok else {
            if r.out.contains("INSTALL_FAILED_UPDATE_INCOMPATIBLE") { return .otherSignature }
            // Another computer sharing the phone is installing the same update right now (the
            // phone takes one at a time): wait for it to land rather than call it a failure.
            let othersInstall = r.out.contains("INSTALL_FAILED_DUPLICATE_PACKAGE") || r.out.contains("pending install")
            for _ in 0..<(othersInstall ? 30 : 1) {
                if let now = installedAppVersion(serial), now >= version { return .upToDate }
                if othersInstall { Thread.sleep(forTimeInterval: 2) }
            }
            return .failed(r.out)
        }
        stopHelper(serial)
        return .updated
    }

    /// Replaces an app signed with another key: uninstall (its data and grants go with it),
    /// install ours, grant the background permissions again.
    static func reinstallApp(pinned: String, apk: URL) -> Result {
        guard let serial = ensureConnected(pinned: pinned) else { return Result(code: -1, out: "not connected") }
        _ = shell(serial, "for p in $(pidof \(Flavor.helperName)); do kill $p; done; pm uninstall \(appPackage)")
        let r = install(apk)
        guard r.ok else { return r }
        grantBackground(serial)
        return r
    }

    /// What setup grants so the app works in the background. False when the phone refused the
    /// app the right to turn Wireless debugging back on (Xiaomi's phones do, unless "USB
    /// debugging (Security settings)" is on).
    @discardableResult
    static func grantBackground(_ serial: String) -> Bool {
        let secure = shell(serial, "pm grant \(appPackage) android.permission.WRITE_SECURE_SETTINGS")
        _ = shell(serial, "cmd deviceidle whitelist +\(appPackage)")
        // Launching once takes the app out of the "stopped" state so it gets BOOT_COMPLETED.
        _ = shell(serial, "am start -n \(appPackage)/dev.nearside.MainActivity")
        return secure.ok && !secure.out.contains("Exception")
    }

    /// A Xiaomi, Redmi or POCO phone (MIUI or HyperOS), whose extra developer switches setup names.
    static func isXiaomi(_ serial: String) -> Bool {
        let r = shell(serial, "getprop ro.product.manufacturer; getprop ro.product.brand")
        return r.ok && ["xiaomi", "redmi", "poco"].contains { r.out.lowercased().contains($0) }
    }

    /// Grants or revokes the app's notification access (no settings screen needed).
    @discardableResult
    static func setNotificationAccess(_ serial: String, allowed: Bool) -> Bool {
        let component = "\(appPackage)/dev.nearside.NotificationMirror"
        return shell(serial, "cmd notification \(allowed ? "allow_listener" : "disallow_listener") \(component)").ok
    }

    /// Lets the phone app post "Received from your Mac" notifications.
    static func grantPostNotifications(_ serial: String) -> Bool {
        shell(serial, "pm grant \(appPackage) android.permission.POST_NOTIFICATIONS").ok
    }

    /// Lets the phone app read the network type (5G, LTE) for the Mac's phone status, and
    /// contacts and recent calls for the Calls window.
    static func grantPhoneStatus(_ serial: String) -> Bool {
        ["READ_PHONE_STATE", "READ_CONTACTS", "READ_CALL_LOG"]
            .map { "pm grant \(appPackage) android.permission.\($0)" }
            .allSatisfy { shell(serial, $0).ok }
    }

    /// Grants or revokes the phone app's access to photos (for the panel's recent photos).
    static func setPhotoAccess(_ serial: String, allowed: Bool) -> Bool {
        shell(serial, "pm \(allowed ? "grant" : "revoke") \(appPackage) android.permission.READ_MEDIA_IMAGES").ok
    }

    /// Grants or revokes reading/sending SMS. Contacts (names in Messages) stay: the Calls window
    /// needs them too (grantPhoneStatus).
    static func setSmsAccess(_ serial: String, allowed: Bool) -> Bool {
        let verb = allowed ? "grant" : "revoke"
        var commands = ["READ_SMS", "SEND_SMS"].map { "pm \(verb) \(appPackage) android.permission.\($0)" }
        // Without this app-op Android silently ignores our writes (marking texts read).
        commands.append("appops set \(appPackage) WRITE_SMS \(allowed ? "allow" : "default")")
        return shell(serial, commands.joined(separator: "; ")).ok
    }

    /// Android's "<app> pasted from your clipboard" toast is a phone-wide setting
    /// (Settings → Privacy → Show clipboard access). nil when unknown.
    static func clipboardToastHidden(_ serial: String) -> Bool? {
        let r = shell(serial, "settings get secure clipboard_show_access_notifications")
        guard r.ok else { return nil }
        return r.out == "0" // "null" (never changed) and "1" both mean shown
    }

    static func setClipboardToastHidden(_ serial: String, _ hidden: Bool) -> Bool {
        shell(serial, "settings put secure clipboard_show_access_notifications \(hidden ? 0 : 1)").ok
    }

    static let phoneInbox = "/sdcard/Download/Nearside"
    /// Mac screenshots, where the phone's gallery shows them.
    static let phoneScreenshots = "/sdcard/Pictures/Nearside"
    /// Files dropped on a phone-app window: the Nearside app serves them to the app (DroppedFiles).
    static var appShareFolder: String { "/sdcard/Android/data/\(appPackage)/files/shared" }

    /// Single-quotes a string for the phone's shell.
    static func shellQuote(_ s: String) -> String {
        "'" + s.replacingOccurrences(of: "'", with: "'\\''") + "'"
    }

    /// Pushes a file into Download/Nearside (or `folder`), renaming "x.pdf" to "x (2).pdf" if it
    /// exists. Returns the name it got on the phone, or an error message.
    static func push(_ serial: String, file: URL, to folder: String = phoneInbox) -> Swift.Result<String, PushError> {
        // The app makes its own folder (one the shell made there would be closed to the app).
        let shared = folder != appShareFolder // in the phone's shared storage, for every app
        if shared { _ = shell(serial, "mkdir -p \(shellQuote(folder))") }
        let name = FileNames.safe(file.lastPathComponent)
        var candidate = name
        var n = 2
        while shell(serial, "test -e \(shellQuote("\(folder)/\(candidate)"))").ok, n < 1000 {
            candidate = FileNames.numbered(name, n)
            n += 1
        }
        let remote = "\(folder)/\(candidate)"
        guard let adb = Native.current() else { return .failure(PushError(message: "not connected")) }
        do {
            // Dated now (not the Mac's modification date) so it shows at the top of Downloads.
            try adb.push(file, to: remote, modified: Date())
        } catch {
            return .failure(PushError(message: "\(error)"))
        }
        if shared { // shows in Downloads or the gallery (app drops are the app's own files)
            let uri = URL(fileURLWithPath: remote).absoluteString
            _ = shell(serial, "am broadcast -a android.intent.action.MEDIA_SCANNER_SCAN_FILE -d \(shellQuote(uri))")
        }
        return .success(candidate)
    }

    public struct PushError: Error, Sendable { public let message: String }

    static func pull(_ serial: String, remote: String, to local: URL) -> Bool {
        guard let adb = Native.current() else { return false }
        return (try? adb.pull(remote, to: local)) != nil
    }

    /// A folder's entries on the phone, or nil when it couldn't be read.
    static func list(_ remote: String) -> [AdbConnection.Entry]? {
        guard let adb = Native.current() else { return nil }
        return try? adb.list(remote)
    }

    /// Android revokes an ADB host after 7 days without a fresh connection; reconnecting renews it.
    static func renewAuthorization(pinned: String) {
        Native.disconnect()
        _ = ensureConnected(pinned: pinned)
    }
}
