import Foundation
import NearsideCore
import Observation
import WindowsPlatform

// The engine for the C# app, as a C API (include/nearside.h). Everything runs on the app's UI
// thread, which is the process's main thread, so it is the engine's main actor too:
// - the app pumps the main queue and run loop (nearside_pump) when nearside_wake_handle is
//   signalled, and on a short timer for the run loop's timers;
// - events (JSON) go to the app's callback during a pump, on that same thread;
// - "changed" means a new snapshot (nearside_snapshot) is ready: what the interface shows.

public typealias NearsideEventCallback = @convention(c) (UnsafePointer<CChar>) -> Void

@MainActor
enum Bridge {
    static var engine: SyncEngine?
    static var onEvent: NearsideEventCallback?
    static var notifications: BridgeNotifications?
    /// Each snapshot slice's latest JSON (Snapshot.slices), rebuilt only when what it read changed.
    static var sliceJSON: [String: String] = [:]
    private static var dirty: Set<String> = []
    private static var flushing = false
    /// The panel is open: the phone's recent photos are watched and shown in it meanwhile.
    static var panelOpen = false

    static func emit(_ event: String, _ fields: [String: Any] = [:]) {
        guard let onEvent else { return }
        var object = fields
        object["e"] = event
        json(object).withCString { onEvent($0) }
    }

    static func json(_ object: Any) -> String {
        guard let data = try? JSONSerialization.data(withJSONObject: object), let text = String(data: data, encoding: .utf8) else { return "{}" }
        return text
    }

    /// Builds every slice and watches each.
    static func observe() {
        for slice in Snapshot.slices { observe(slice.name) }
    }

    /// Rebuilds one slice, and marks it changed again whenever anything it read changes.
    private static func observe(_ name: String) {
        guard let engine, let slice = Snapshot.slices.first(where: { $0.name == name }) else { return }
        sliceJSON[name] = withObservationTracking {
            json(slice.make(engine))
        } onChange: {
            // Called before the change lands (willSet), maybe off the main thread: rebuild after it.
            DispatchQueue.main.async { MainActor.assumeIsolated { changed(name) } }
        }
    }

    /// A slice may have changed: rebuilt with any others in the same turn, then one "changed"
    /// event names those whose JSON is really different (the app reads only them).
    static func changed(_ name: String) {
        dirty.insert(name)
        guard !flushing else { return }
        flushing = true
        DispatchQueue.main.async {
            MainActor.assumeIsolated {
                flushing = false
                let names = dirty
                dirty = []
                var different: [String] = []
                for name in names {
                    let before = sliceJSON[name]
                    observe(name)
                    if sliceJSON[name] != before { different.append(name) }
                }
                if !different.isEmpty { emit("changed", ["slices": different.sorted()]) }
            }
        }
    }
}

@_cdecl("nearside_start")
public func nearside_start(_ apkPath: UnsafePointer<CChar>?, _ callback: NearsideEventCallback) {
    let apk = apkPath.map { URL(fileURLWithPath: String(cString: $0)) }
    nonisolated(unsafe) let callback = callback // a C function pointer, called on this thread only
    MainActor.assumeIsolated {
        guard Bridge.engine == nil else { return }
        // A debug APK is the dev phone app (dev.nearside.dev): phone-app.dev beside it says so.
        if let apk, FileManager.default.fileExists(atPath: apk.deletingLastPathComponent().appendingPathComponent("phone-app.dev").path) {
            Flavor.isDev = true
        }
        Bridge.onEvent = callback
        // The engine's log lines, into the app's log file (from any thread: sent from this one).
        Log.sink = { line in DispatchQueue.main.async { MainActor.assumeIsolated { Bridge.emit("log", ["line": line]) } } }
        let platform = WindowsPlatform()
        platform.notifications = {
            let notifications = BridgeNotifications()
            Bridge.notifications = notifications
            return notifications
        }
        platform.videoDecoder = { codec in
            Media.lock.withLock {
                let decoder = BridgeDecoder(session: Media.opening, codec: codec)
                Media.decoders[Media.opening] = decoder
                return decoder
            }
        }
        platform.audioOutput = {
            let session = Media.lock.withLock { Media.opening }
            let output = BridgeAudio(session: session)
            AudioMedia.lock.withLock { AudioMedia.outputs[session] = output }
            return output
        }
        platform.microphone = { BridgeMicrophone() }
        Platforms.current = platform
        let engine = SyncEngine(apkURL: apk)
        engine.onArrival = { item in Bridge.emit("clip", ["id": item.id.uuidString]) }
        engine.onOpenLink = { url in Bridge.emit("openLink", ["url": url.absoluteString]) }
        engine.onShareFailed = { package, accepts in Sessions.shareFailed(package: package, accepts: accepts) }
        // "Open on PC" in a notification: its app in a window, opening that notification.
        engine.onOpenNotificationOnMac = { key, package, app in
            Bridge.emit("openInWindow", ["key": key, "package": package, "app": app])
        }
        Bridge.engine = engine
        engine.start()
        Bridge.observe()
        Bridge.emit("changed")
    }
}

#if os(Windows)
@_silgen_name("_dispatch_get_main_queue_handle_4CF")
private func dispatchMainQueueHandle() -> UnsafeMutableRawPointer?

/// Runs what's queued on the main queue (what the run loop calls when the handle is signalled).
@_silgen_name("_dispatch_main_queue_callback_4CF")
private func drainMainQueue(_ message: UnsafeMutableRawPointer?)
#endif

/// Signalled when the main queue has work: the app then calls nearside_pump.
@_cdecl("nearside_wake_handle")
public func nearside_wake_handle() -> UnsafeMutableRawPointer? {
    #if os(Windows)
    return dispatchMainQueueHandle()
    #else
    return nil
    #endif
}

/// Runs what's due on the main queue and the main run loop, without waiting. The main queue is
/// drained here directly: the run loop skips it whenever it has no timers or sources of its own.
@_cdecl("nearside_pump")
public func nearside_pump() {
    #if os(Windows)
    drainMainQueue(nil)
    #endif
    _ = RunLoop.main.run(mode: .default, before: Date())
    SettingsSaver.now(every: 30) // what the engine noted by itself (the phone's name, its apps)
}

/// Foundation on Windows writes settings to disk only when asked, or at a clean exit, and an
/// update's installer closes the app by force: so they're written soon after every command, and
/// every half minute, or a change made in Settings came back undone after updating.
@MainActor
enum SettingsSaver {
    private static var pending = false
    private static var last = Date()

    static func soon() {
        guard !pending else { return }
        pending = true
        DispatchQueue.main.asyncAfter(deadline: .now() + 0.5) {
            pending = false
            last = Date()
            saveSettingsNow()
        }
    }

    nonisolated static func now(every seconds: TimeInterval) {
        MainActor.assumeIsolated {
            guard Date().timeIntervalSince(last) >= seconds else { return }
            last = Date()
            saveSettingsNow()
        }
    }
}

/// How the engine sees the calling thread, as JSON (free it with nearside_free): for diagnosing the pump.
@_cdecl("nearside_debug")
public func nearside_debug() -> UnsafeMutablePointer<CChar>? {
    let info: [String: Any] = [
        "isMainThread": Thread.isMainThread,
        "mainRunLoopIsCurrent": RunLoop.main === RunLoop.current,
    ]
    return duplicate(MainActor.assumeIsolated { Bridge.json(info) })
}

/// A recent photo's thumbnail (JPEG), kept in memory only; free it with nearside_free. Null if none.
@_cdecl("nearside_photo_thumbnail")
public func nearside_photo_thumbnail(_ id: Int64, _ length: UnsafeMutablePointer<Int32>) -> UnsafeMutableRawPointer? {
    let data = MainActor.assumeIsolated { Bridge.engine?.photos.thumbnails[id] }
    guard let data, let copy = malloc(data.count) else { length.pointee = 0; return nil }
    data.copyBytes(to: copy.assumingMemoryBound(to: UInt8.self), count: data.count)
    length.pointee = Int32(data.count)
    return copy
}

/// The Photos window's photos from index `from` on, as JSON (free it with nearside_free).
@_cdecl("nearside_library_items")
public func nearside_library_items(_ from: Int32) -> UnsafeMutablePointer<CChar>? {
    duplicate(MainActor.assumeIsolated {
        let items = Bridge.engine?.library.items ?? []
        let start = min(max(Int(from), 0), items.count)
        return Bridge.json(items[start...].map { p -> [String: Any] in
            ["id": p.id, "name": p.name, "date": Snapshot.millis(p.date), "isScreenshot": p.isScreenshot,
             "width": p.width, "height": p.height, "thumbnail": false]
        })
    })
}

/// A Photos window thumbnail (JPEG); free it with nearside_free. Null if it isn't here yet.
@_cdecl("nearside_library_thumbnail")
public func nearside_library_thumbnail(_ id: Int64, _ length: UnsafeMutablePointer<Int32>) -> UnsafeMutableRawPointer? {
    let data = MainActor.assumeIsolated { Bridge.engine?.library.thumbnails[id] }
    guard let data, let copy = malloc(data.count) else { length.pointee = 0; return nil }
    data.copyBytes(to: copy.assumingMemoryBound(to: UInt8.self), count: data.count)
    length.pointee = Int32(data.count)
    return copy
}

/// A picture's preview from a text message (JPEG); free it with nearside_free. Null if not here.
@_cdecl("nearside_sms_image")
public func nearside_sms_image(_ part: Int64, _ length: UnsafeMutablePointer<Int32>) -> UnsafeMutableRawPointer? {
    let data = MainActor.assumeIsolated { Bridge.engine?.messages.images[part] }
    guard let data, let copy = malloc(data.count) else { length.pointee = 0; return nil }
    data.copyBytes(to: copy.assumingMemoryBound(to: UInt8.self), count: data.count)
    length.pointee = Int32(data.count)
    return copy
}

/// A contact's picture (JPEG) for the Calls window; free it with nearside_free. Null if not here.
@_cdecl("nearside_contact_photo")
public func nearside_contact_photo(_ id: Int64, _ length: UnsafeMutablePointer<Int32>) -> UnsafeMutableRawPointer? {
    let data = MainActor.assumeIsolated { Bridge.engine?.phoneBook.photos[id] }
    guard let data, let copy = malloc(data.count) else { length.pointee = 0; return nil }
    data.copyBytes(to: copy.assumingMemoryBound(to: UInt8.self), count: data.count)
    length.pointee = Int32(data.count)
    return copy
}

/// The cover of what's playing on the phone (JPEG); free it with nearside_free. Null if none.
@_cdecl("nearside_media_art")
public func nearside_media_art(_ length: UnsafeMutablePointer<Int32>) -> UnsafeMutableRawPointer? {
    let data = MainActor.assumeIsolated { Bridge.engine?.media.art }
    guard let data, let copy = malloc(data.count) else { length.pointee = 0; return nil }
    data.copyBytes(to: copy.assumingMemoryBound(to: UInt8.self), count: data.count)
    length.pointee = Int32(data.count)
    return copy
}

/// What the interface shows, as JSON (free it with nearside_free): every slice, at start.
@_cdecl("nearside_snapshot")
public func nearside_snapshot() -> UnsafeMutablePointer<CChar>? {
    duplicate(MainActor.assumeIsolated { Bridge.engine.map { Bridge.json(Snapshot.make($0)) } ?? "{}" })
}

/// The top of a log saved for a bug report (SyncEngine.diagnosticsSummary); free it with nearside_free.
@_cdecl("nearside_diagnostics")
public func nearside_diagnostics(_ app: UnsafePointer<CChar>) -> UnsafeMutablePointer<CChar>? {
    let name = String(cString: app)
    return duplicate(MainActor.assumeIsolated { Bridge.engine?.diagnosticsSummary(app: name) ?? name })
}

/// One slice of it (a name from a "changed" event), as JSON with its own top-level keys.
@_cdecl("nearside_snapshot_slice")
public func nearside_snapshot_slice(_ name: UnsafePointer<CChar>) -> UnsafeMutablePointer<CChar>? {
    let slice = String(cString: name)
    return duplicate(MainActor.assumeIsolated { Bridge.sliceJSON[slice] ?? "{}" })
}

@_cdecl("nearside_free")
public func nearside_free(_ text: UnsafeMutablePointer<CChar>?) {
    free(text)
}

/// A command from the interface, as JSON: {"c": name, ...} (see Commands.swift).
@_cdecl("nearside_command")
public func nearside_command(_ json: UnsafePointer<CChar>) {
    let data = Data(String(cString: json).utf8)
    guard let object = try? JSONSerialization.jsonObject(with: data) as? [String: Any], let name = object["c"] as? String else { return }
    MainActor.assumeIsolated {
        Commands.run(name, object)
        SettingsSaver.soon()
    }
}

func duplicate(_ text: String) -> UnsafeMutablePointer<CChar>? {
    text.withCString { source in
        let length = strlen(source) + 1
        let copy = malloc(length)?.assumingMemoryBound(to: CChar.self)
        copy?.initialize(from: source, count: length)
        return copy
    }
}
