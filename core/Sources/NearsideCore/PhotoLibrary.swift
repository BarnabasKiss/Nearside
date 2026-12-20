import Foundation
import Observation

/// All of the phone's photos, newest first, for the Photos window: fetched a page at a time as
/// it scrolls, with each page's thumbnails. Kept only while the window is open.
@MainActor
@Observable
public final class PhotoLibrary {
    public private(set) var items: [PhonePhoto] = []
    public private(set) var thumbnails: [Int64: Data] = [:]
    /// The phone app may not read photos (the setting is off, or the grant hasn't landed yet).
    public private(set) var denied = false
    /// A page is on its way.
    public private(set) var loading = false
    /// There are older photos than those listed.
    public private(set) var more = true
    public private(set) var isOpen = false

    static let pageSize = 120

    /// Sends a message to the phone (set by the engine).
    @ObservationIgnored var send: ([String: Any]) -> Void = { _ in }
    @ObservationIgnored private var connected = false
    @ObservationIgnored private var known: Set<Int64> = []
    /// Where the last page ended (the phone's cursor), and which ask a reply must answer.
    @ObservationIgnored private var cursor: [String: Any]?
    @ObservationIgnored private var request = 0

    public init() {}

    public func open() {
        guard !isOpen else { return }
        isOpen = true
        reset()
        loadMore()
    }

    public func close() {
        guard isOpen else { return }
        isOpen = false
        reset()
        if connected { send(["t": "library-close"]) }
    }

    /// The next page, unless one is on its way or there's none.
    public func loadMore() {
        guard isOpen, connected, more, !loading else { return }
        loading = true
        request += 1
        var message: [String: Any] = ["t": "library-page", "limit": Self.pageSize, "req": request]
        if let cursor { message["before"] = cursor }
        send(message)
    }

    /// The phone (and its app) is linked: start over if the window is open.
    func linked() {
        connected = true
        guard isOpen else { return }
        reset()
        loadMore()
    }

    func connectionLost() {
        connected = false
        reset()
    }

    private func reset() {
        items = []
        thumbnails = [:]
        denied = false
        loading = false
        more = true
        known = []
        cursor = nil
        request += 1 // a page still on its way is for the old list
    }

    func handle(_ message: [String: Any]) {
        guard isOpen else { return }
        switch message["t"] as? String {
        case "library-page":
            guard (message["req"] as? NSNumber)?.intValue == request, loading else { return }
            loading = false
            denied = message["denied"] as? Bool ?? false
            let page = (message["items"] as? [[String: Any]] ?? []).compactMap(PhonePhoto.init(json:)).filter { !known.contains($0.id) }
            known.formUnion(page.map(\.id))
            items += page
            more = !denied && message["more"] as? Bool ?? false
            if let next = message["next"] as? [String: Any], let date = next["date"] as? NSNumber, let id = next["id"] as? NSNumber {
                cursor = ["date": date, "id": id]
            }
            if !page.isEmpty { send(["t": "library-thumbs", "ids": page.map { NSNumber(value: $0.id) }]) }
        case "library-thumb":
            guard let id = (message["id"] as? NSNumber)?.int64Value, known.contains(id),
                  let data = (message["jpeg"] as? String).flatMap({ Data(base64Encoded: $0) }), data.count < 1_000_000 else { return }
            thumbnails[id] = data
        default:
            break
        }
    }
}
