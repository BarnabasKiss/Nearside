import Foundation

/// What a connection to the phone can do.
/// - `app`: messages with the Nearside phone app (notifications, texts, photos, …);
/// - `shell`: the shell helper over adb (Wireless debugging): phone apps in windows, call audio,
///   background clipboard, the phone's files by path, installing the phone app.
public enum Capability: String, Hashable, Sendable, CaseIterable {
    case app, shell
}

/// Every feature, and what it needs from the connection. The list the docs and website show
/// (docs/features.json) is checked against this one.
public enum FeatureID: String, CaseIterable, Sendable {
    case notifications, clipboard, messages, calls, dialer, callAudio, nowPlaying, recentPhotos, photoLibrary,
         files, transfers, sharedText, phoneStatus, screenshots, phoneApps, webcam

    /// What it needs to work at all.
    public var requires: Set<Capability> {
        switch self {
        case .callAudio, .phoneApps, .webcam, .files: [.app, .shell]
        default: [.app]
        }
    }
}

/// The link to the phone, whatever carries it: newline-delimited JSON messages both ways.
@MainActor
public protocol PhoneChannel: AnyObject {
    var capabilities: Set<Capability> { get }
    var isConnected: Bool { get }
    var onMessage: (([String: Any]) -> Void)? { get set }
    var onDisconnect: (() -> Void)? { get set }
    func send(_ message: [String: Any])
    func disconnect()
}

/// A feature's part of the engine: the messages it takes from the phone, and what it does when
/// the phone app comes and goes. It sends through what the engine gives it.
@MainActor
protocol Feature: AnyObject {
    var featureID: FeatureID { get }
    /// The message types ("t") it handles; each type belongs to one feature.
    var messageTypes: Set<String> { get }
    func receive(_ message: [String: Any])
    /// The phone app is linked (again).
    func appLinked()
    /// The phone app went away while the connection stayed.
    func appUnlinked()
    /// The connection to the phone is gone.
    func disconnected()
}

extension Feature {
    func appLinked() {}
    func appUnlinked() {}
    func disconnected() {}
}

/// Routes the phone's messages to their features, and tells each when the phone comes and goes.
/// A feature that's off, or that needs more than the connection offers, gets nothing.
@MainActor
final class FeatureRegistry {
    private(set) var features: [Feature] = []
    private var byType: [String: Feature] = [:]
    /// What the current connection can do.
    var capabilities: Set<Capability> = Set(Capability.allCases)
    /// The features the phone app says it has (its "hello"); nil from one too old to say, which
    /// has them all as far as it goes.
    var peerFeatures: Set<FeatureID>?
    /// Whether the user has it on (the engine's settings).
    var isEnabled: (FeatureID) -> Bool = { _ in true }

    func register(_ feature: Feature) {
        for type in feature.messageTypes {
            precondition(byType[type] == nil, "message type \(type) has two features")
            byType[type] = feature
        }
        features.append(feature)
    }

    func isSupported(_ id: FeatureID) -> Bool { id.requires.isSubset(of: capabilities) && peerFeatures.map { $0.contains(id) } ?? true }

    func isActive(_ id: FeatureID) -> Bool { isSupported(id) && isEnabled(id) }

    /// The phone's "hello": its protocol version and features.
    func phoneSaidHello(_ message: [String: Any]) {
        peerFeatures = (message["features"] as? [String]).map { Set($0.compactMap(FeatureID.init(rawValue:))) }
    }

    /// True when a feature owns this message (handled or not), false for the engine's own.
    @discardableResult
    func dispatch(_ message: [String: Any]) -> Bool {
        guard let type = message["t"] as? String, let feature = byType[type] else { return false }
        let id = feature.featureID
        if isActive(id) {
            feature.receive(message)
        } else {
            MessageTrace.dropped(message, !id.requires.isSubset(of: capabilities) ? "\(id.rawValue) needs \(id.requires.subtracting(capabilities).map(\.rawValue).sorted())"
                : peerFeatures.map { !$0.contains(id) } ?? false ? "the phone app doesn't have \(id.rawValue)" : "\(id.rawValue) is off")
        }
        return true
    }

    /// Every feature the connection supports hears of it, on or off: one turned on later must
    /// know the phone is there.
    func appLinked() { for f in features where isSupported(f.featureID) { f.appLinked() } }
    func appUnlinked() { for f in features { f.appUnlinked() } }
    func disconnected() { for f in features { f.disconnected() } }
}

/// A feature whose state still lives in the engine: its messages go to the engine's handler.
/// (Each moves into a feature of its own over time.)
@MainActor
final class EngineFeature: Feature {
    let featureID: FeatureID
    let messageTypes: Set<String>
    private let handler: ([String: Any]) -> Void

    init(_ id: FeatureID, _ types: Set<String>, _ handler: @escaping ([String: Any]) -> Void) {
        featureID = id
        messageTypes = types
        self.handler = handler
    }

    func receive(_ message: [String: Any]) { handler(message) }
}
