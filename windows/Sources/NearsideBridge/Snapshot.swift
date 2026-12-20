import Foundation
import NearsideCore

/// The engine's state as JSON objects for the interface. Dates are milliseconds since 1970.
@MainActor
enum Snapshot {
    /// The snapshot in slices, each rebuilt only when what it reads changes (Bridge.observe): a
    /// photo thumbnail arriving no longer rebuilds the whole engine's state as JSON. Each slice
    /// gives its own top-level keys; together they're the whole snapshot (Snapshot.cs merges them).
    static let slices: [(name: String, make: @MainActor (SyncEngine) -> [String: Any])] = [
        ("core", core),
        ("history", { e in ["history": e.history.items.map(clip), "unseen": e.unseenIDs.map(\.uuidString)] }),
        ("notifications", notifications),
        ("calls", { e in ["calls": calls(e)] }),
        ("media", media),
        ("photos", photos),
        ("library", library),
        ("files", files),
        ("messages", { e in e.messages.isOpen ? ["messages": messages(e.messages)] : [:] }),
        ("phonebook", { e in e.phoneBook.isOpen ? ["phoneBook": phoneBook(e)] : [:] }),
    ]

    /// All of it (at start).
    static func make(_ engine: SyncEngine) -> [String: Any] {
        slices.reduce(into: [:]) { all, slice in all.merge(slice.make(engine)) { a, _ in a } }
    }

    static func core(_ engine: SyncEngine) -> [String: Any] {
        var s: [String: Any] = [
            "state": state(engine.state),
            "overUSB": engine.overUSB,
            "usbInUse": engine.usbInUse,
            "phoneName": engine.phoneName,
            "appLinked": engine.appLinked,
            "isPairing": engine.isPairing,
            "reinstallingPhoneApp": engine.reinstallingPhoneApp,
            "transfers": engine.transfers.map(transfer),
            "setupSteps": engine.setupSteps.map(step),
            "settings": [
                "mirrorNotifications": engine.mirrorNotifications,
                "clipboardSync": engine.clipboardSync,
                "textMessages": engine.textMessages,
                "recentPhotos": engine.recentPhotos,
                "screenshotsToPC": engine.screenshotsToMac,
                "screenshotsToPhone": engine.screenshotsToPhone,
                "showCalls": engine.showCalls,
                "ringHere": engine.ringOnMac,
                "historyLimit": engine.historyLimit,
                "lowBatteryAlert": engine.lowBatteryAlert,
                "mediaControls": engine.mediaControls,
                "mediaKeys": engine.mediaKeys,
                "frameRate": PhoneFrameRate.current,
                "quality": PhoneQuality.current.rawValue,
                "enterSends": UserDefaults.standard.object(forKey: KeyMap.enterSendsKey) as? Bool ?? true,
                "soundHere": PhoneSound.onMac,
                "microphone": PhoneSound.microphone,
            ] as [String: Any],
        ]
        if let inUseOn = engine.inUseOn { s["inUseOn"] = inUseOn }
        if engine.state == .searching {
            let problem = engine.searchProblem ?? .notFound
            let advice = problem.advice(phone: engine.phoneName, computer: "PC", simple: engine.connectionMode == .direct)
            s["away"] = ["problem": problem.rawValue, "needsSetup": problem.needsSetup,
                         "title": advice.title, "detail": advice.detail, "trying": engine.isTrying]
        }
        if let step = engine.resumableSetupStep { s["resumableSetupStep"] = step }
        if let shared = engine.sharedPhone { s["sharedPhone"] = shared }
        s["otherComputers"] = engine.otherComputers
        s["phoneAway"] = engine.phoneAway
        if let until = engine.notificationsMutedUntil {
            s["mutedIndefinitely"] = until == .distantFuture
            if until != .distantFuture { s["mutedUntil"] = millis(until) }
        }
        if let qr = engine.qrPairing { s["qrPayload"] = qr.payload }
        if let offer = engine.directPairing { s["directPairLink"] = offer.link }
        s["connectionMode"] = engine.connectionMode.rawValue
        // What this connection can't do (the simple setup), shown locked with a way to get it.
        s["locked"] = FeatureID.allCases.filter { !engine.isAvailable($0) }.map(\.rawValue)
        s["hasDirectPairing"] = engine.hasDirectPairing
        // Setup's list of what each setup can do (the same on the Mac).
        s["setupFeatures"] = SetupFeature.all(computer: "this PC").map { ["name": $0.name, "simple": $0.simple] }
        s["guides"] = Guide.all.map { ["title": $0.title, "summary": $0.summary, "url": $0.url.absoluteString] }
        if let hidden = engine.clipboardToastHidden { s["clipboardToastHidden"] = hidden }
        if let status = engine.phoneStatus {
            var p: [String: Any] = ["battery": status.battery, "charging": status.charging, "wifi": status.wifi]
            if let signal = status.signal { p["signal"] = signal }
            if let network = status.network { p["network"] = network }
            s["phoneStatus"] = p
        }
        switch engine.phoneAppProblem {
        case nil: break
        case .otherSignature: s["phoneAppProblem"] = ["kind": "otherSignature"]
        case .failed(let message): s["phoneAppProblem"] = ["kind": "failed", "message": message]
        }
        return s
    }

    static func notifications(_ engine: SyncEngine) -> [String: Any] {
        ["mutedApps": Array(engine.mutedApps).sorted(), "notifyingApps": engine.notifyingApps,
         "notifications": engine.phoneNotifications.map { n -> [String: Any] in
             ["key": n.key, "package": n.package, "app": n.app, "title": n.title, "text": n.text, "posted": millis(n.posted),
              "actions": n.actions.map { ["title": $0.title, "reply": $0.isReply] }]
         }]
    }

    static func media(_ engine: SyncEngine) -> [String: Any] {
        guard let now = engine.media.nowPlaying else { return [:] }
        // The cover's bytes come from nearside_media_art, read again when artId changes.
        var m: [String: Any] = ["package": now.package, "app": now.app, "title": now.title, "artist": now.artist,
                                "playing": now.playing, "position": now.position(at: Date()), "duration": now.duration,
                                "rate": now.rate, "can": now.can.map(\.rawValue)]
        if engine.media.art != nil, let id = now.artID { m["artId"] = id }
        return ["media": m]
    }

    static func photos(_ engine: SyncEngine) -> [String: Any] {
        guard Bridge.panelOpen, engine.recentPhotos else { return [:] }
        let photos = engine.photos
        return ["photos": [
            "denied": photos.denied,
            "items": photos.items.map { p -> [String: Any] in
                ["id": p.id, "name": p.name, "date": millis(p.date), "isScreenshot": p.isScreenshot,
                 "width": p.width, "height": p.height, "thumbnail": photos.thumbnails[p.id] != nil]
            },
        ] as [String: Any]]
    }

    static func files(_ engine: SyncEngine) -> [String: Any] {
        guard engine.files.isOpen else { return [:] }
        let files = engine.files
        return ["files": [
            "folder": files.folder, "loading": files.loading, "failed": files.failed,
            "trail": files.trail.map { ["name": $0.name, "path": $0.path] },
            "entries": files.entries.map { f -> [String: Any] in
                ["name": f.name, "path": f.path, "folder": f.isFolder, "size": f.size, "modified": millis(f.modified),
                 "opens": f.opensDirectly]
            },
        ] as [String: Any]]
    }

    static func library(_ engine: SyncEngine) -> [String: Any] {
        guard engine.library.isOpen else { return [:] }
        // The photos themselves come from nearside_library_items, from the first not yet read.
        let library = engine.library
        return ["library": ["loading": library.loading, "more": library.more, "denied": library.denied,
                            "count": library.items.count, "thumbs": library.thumbnails.count] as [String: Any]]
    }

    /// The Messages window's content (only while it's open): conversations, and the selected one's
    /// messages with where each sits in a run (for bubble shapes and date headings).
    static func messages(_ store: MessagesStore) -> [String: Any] {
        var o: [String: Any] = [
            "loaded": store.loaded,
            "threads": store.threads.map { t -> [String: Any] in
                var thread: [String: Any] = ["id": t.id, "address": t.address, "title": t.title, "snippet": t.snippet,
                                             "date": millis(t.date), "outgoing": t.outgoing, "unread": t.unread,
                                             "group": t.isGroup, "people": t.members.count + 1]
                if let name = t.name { thread["name"] = name }
                return thread
            },
        ]
        if let problem = store.problem { o["problem"] = problem }
        if let error = store.sendError { o["sendError"] = error }
        if let selected = store.selected {
            o["selected"] = selected
            o["conversationLoading"] = store.messages[selected] == nil // its messages are on their way
            let list = store.messages[selected] ?? []
            let layout = MessagesStore.layout(list)
            o["conversation"] = zip(list, layout).map { m, l -> [String: Any] in
                // Pictures as "40,41" (and those whose preview is here): the app compares
                // messages to redraw only on change, and lists never compare equal there.
                var message: [String: Any] = ["id": m.id, "body": m.body, "date": millis(m.date), "outgoing": m.outgoing, "failed": m.failed,
                                              "pending": m.pending, "first": l.first, "last": l.last, "header": l.header,
                                              "other": m.otherAttachments]
                if !m.images.isEmpty {
                    message["images"] = m.images.map(String.init).joined(separator: ",")
                    message["ready"] = m.images.filter { store.image($0) != nil }.map(String.init).joined(separator: ",") // asks for the rest
                }
                if let sender = m.sender { message["sender"] = sender }
                return message
            }
        }
        return o
    }

    /// The Calls window's lists (only while it's open): contacts starred first, and recent calls
    /// with a contact's name where the phone had none. Pictures by id (their bytes come from
    /// nearside_contact_photo), with those already here as "4,9" (a string, so it compares equal).
    static func phoneBook(_ engine: SyncEngine) -> [String: Any] {
        let book = engine.phoneBook
        var o: [String: Any] = [
            "contactsLoaded": book.contactsLoaded, "recentsLoaded": book.recentsLoaded,
            "needsNewerPhoneApp": book.needsNewerPhoneApp, "canCall": engine.canPlaceCalls,
            "photosReady": book.photos.keys.sorted().map(String.init).joined(separator: ","),
            "contacts": book.search("").map { c -> [String: Any] in
                var contact: [String: Any] = ["name": c.name, "starred": c.starred,
                                              "numbers": c.numbers.map { ["number": $0.number, "label": $0.label] }]
                if let photo = c.photo { contact["photo"] = photo }
                return contact
            },
            "recents": book.recents.map { r -> [String: Any] in
                var call: [String: Any] = ["number": r.number, "date": millis(r.date), "duration": r.duration, "kind": r.kind.rawValue,
                                           "count": r.count, "dialable": PhoneCalls.dialable(r.number) != nil]
                let contact = r.contact.flatMap { book.contacts.indices.contains($0) ? book.contacts[$0] : nil }
                if let name = r.name ?? contact?.name { call["name"] = name }
                if let photo = contact?.photo { call["photo"] = photo }
                return call
            },
        ]
        if let p = book.contactsProblem { o["contactsProblem"] = p }
        if let p = book.recentsProblem { o["recentsProblem"] = p }
        return o
    }

    /// The phone's calls: the ringing one (a call notification), the one in progress (the in-call
    /// card, unless its app is open in a window), the mute and where a phone call is talked.
    static func calls(_ engine: SyncEngine) -> [String: Any] {
        let calls = engine.calls
        var o: [String: Any] = [
            "show": engine.showCalls, "ringHere": engine.ringOnMac, "muted": calls.muted, "audioHere": calls.audioOnMac,
            "list": calls.calls.map { c -> [String: Any] in
                var call: [String: Any] = [
                    "key": c.key, "package": c.package, "app": c.app, "state": c.state.rawValue,
                    "title": c.name.isEmpty ? (c.number ?? "Unknown caller") : c.name,
                    "kind": c.number != nil || c.package.hasSuffix(".dialer") ? "Phone call" : "\(c.app) call",
                    "can": c.can.map(\.rawValue), "isPhone": calls.isPhoneCall(c),
                ]
                if let since = c.since { call["since"] = millis(since) }
                if let number = c.number { call["number"] = number }
                if let photo = c.photo { call["photo"] = photo.base64EncodedString() }
                return call
            },
        ]
        if let ringing = calls.ringing { o["ringing"] = ringing.key }
        if let placing = calls.placing { o["placing"] = placing } // called from here; the phone is starting it
        if let pinned = calls.pinned { o["pinned"] = pinned.key }
        return o
    }

    static func millis(_ date: Date) -> Int64 { Int64(date.timeIntervalSince1970 * 1000) }

    static func state(_ state: SyncEngine.State) -> String {
        switch state {
        case .needsSetup: "needsSetup"
        case .searching: "searching"
        case .connected: "connected"
        }
    }

    static func clip(_ item: ClipItem) -> [String: Any] {
        // "mac" in the engine is this computer, whichever it is.
        ["id": item.id.uuidString, "text": item.text, "fromPhone": item.source == .android, "date": millis(item.date)]
    }

    static func transfer(_ t: SyncEngine.Transfer) -> [String: Any] {
        var o: [String: Any] = ["id": t.id.uuidString, "name": t.name, "toPhone": t.direction == .toPhone]
        switch t.status {
        case .inProgress: o["status"] = "inProgress"
        case .done(let url):
            o["status"] = "done"
            if let url { o["path"] = url.path }
        case .failed(let message):
            o["status"] = "failed"
            o["message"] = message
        }
        return o
    }

    static func step(_ step: SyncEngine.SetupStep) -> [String: Any] {
        var o: [String: Any] = ["id": step.id, "title": step.title]
        switch step.status {
        case .pending: o["status"] = "pending"
        case .running: o["status"] = "running"
        case .done: o["status"] = "done"
        case .failed(let message):
            o["status"] = "failed"
            o["message"] = message
        }
        return o
    }
}
