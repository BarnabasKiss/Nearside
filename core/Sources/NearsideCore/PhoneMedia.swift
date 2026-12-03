import Foundation
import Observation

/// What's playing on the phone: a song, a podcast, a video. From the helper's "media" messages.
public struct NowPlaying: Equatable, Sendable {
    public enum Control: String, Sendable { case prev, next, seek }

    public let package: String
    public let app: String
    public let title: String
    public let artist: String
    public let playing: Bool
    /// The position when the phone said it (seconds), and how fast it moves (1 = normal).
    public let position: TimeInterval
    public let rate: Double
    /// 0 when the app doesn't say (a live stream, say).
    public let duration: TimeInterval
    public let can: Set<Control>
    /// Which cover this is: the art itself comes once per cover.
    public let artID: String?
    /// When the message came: the position is counted from then (the phone's clock may differ).
    public let receivedAt: Date

    public init?(message: [String: Any], receivedAt: Date = Date()) {
        guard message["none"] as? Bool != true,
              let title = message["title"] as? String, !title.isEmpty else { return nil }
        package = message["pkg"] as? String ?? ""
        app = String((message["app"] as? String ?? "").prefix(60))
        self.title = String(title.prefix(200))
        artist = String((message["artist"] as? String ?? "").prefix(200))
        playing = message["playing"] as? Bool ?? false
        position = max(0, (message["pos"] as? NSNumber)?.doubleValue ?? 0) / 1000
        rate = (message["rate"] as? NSNumber)?.doubleValue ?? 1
        duration = max(0, (message["dur"] as? NSNumber)?.doubleValue ?? 0) / 1000
        can = Set((message["can"] as? [String] ?? []).compactMap(Control.init(rawValue:)))
        artID = message["artId"] as? String
        self.receivedAt = receivedAt
    }

    /// Where it is at [date]: moving while it plays, never past the end.
    public func position(at date: Date) -> TimeInterval {
        let moved = playing ? max(0, date.timeIntervalSince(receivedAt)) * rate : 0
        return duration > 0 ? min(duration, position + moved) : position + moved
    }
}

/// The phone's Now Playing, for the panel and the computer's own media controls. Play, pause,
/// skip and seek press the app's own controls on the phone.
@MainActor @Observable
public final class PhoneMedia {
    public private(set) var nowPlaying: NowPlaying?
    /// The cover of [nowPlaying] (JPEG), when it has one.
    public private(set) var art: Data?
    @ObservationIgnored private var artFor: String?
    @ObservationIgnored public var send: ([String: Any]) -> Void = { _ in }

    public init() {}

    public func handle(_ message: [String: Any]) {
        let now = NowPlaying(message: message)
        if let id = now?.artID {
            if let data = (message["art"] as? String).flatMap({ Data(base64Encoded: $0) }), data.count <= 512_000 {
                art = data
                artFor = id
            } else if id != artFor {
                art = nil // a new cover that hasn't come (yet)
            }
        } else {
            art = nil
            artFor = nil
        }
        nowPlaying = now
    }

    /// The phone went away, or showing it was turned off.
    public func clear() {
        nowPlaying = nil
        art = nil
        artFor = nil
    }

    public func play() { command("play") }
    public func pause() { command("pause") }
    public func toggle() { command("toggle") }
    public func next() { command("next") }
    public func previous() { command("prev") }
    public func seek(to seconds: TimeInterval) { command("seek", ["pos": Int64(max(0, seconds) * 1000)]) }

    private func command(_ action: String, _ extra: [String: Any] = [:]) {
        guard nowPlaying != nil else { return }
        send(["t": "media-cmd", "do": action].merging(extra) { a, _ in a })
    }
}
