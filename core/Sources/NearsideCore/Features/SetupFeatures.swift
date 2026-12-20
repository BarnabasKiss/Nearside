import Foundation

/// What each setup can do, in the words setup shows on both computers: every feature, and
/// whether the simple setup (no Wireless debugging) has it. The full setup has them all.
public struct SetupFeature: Sendable, Hashable, Identifiable {
    public let name: String
    public let simple: Bool
    public var id: String { name }

    /// `computer`: "this Mac" or "this PC".
    public static func all(computer: String) -> [SetupFeature] {
        [
            .init(name: "Notifications, with replies", simple: true),
            .init(name: "Text messages", simple: true),
            .init(name: "Answer and decline calls", simple: true),
            .init(name: "Contacts and recent calls", simple: true),
            .init(name: "Now playing and media controls", simple: true),
            .init(name: "Photos and screenshots", simple: true),
            .init(name: "Send files both ways", simple: true),
            .init(name: "Clipboard to your phone", simple: true),
            .init(name: "Battery and signal", simple: true),
            .init(name: "Your phone's clipboard as you copy", simple: false),
            .init(name: "Calling from \(computer), with the sound here", simple: false),
            .init(name: "Your phone's apps in windows", simple: false),
            .init(name: "Your phone's Download and Documents", simple: false),
            .init(name: "Your phone as a webcam", simple: false),
            .init(name: "Connecting over USB", simple: false),
        ]
    }
}
