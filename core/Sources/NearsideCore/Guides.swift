import Foundation

/// The guides on Nearside's website (site/guides/index.html), as Settings lists them on both
/// computers; the phone app has the same list (Guides.kt). Each id is a section on that page.
public struct Guide: Sendable, Identifiable, Hashable {
    public let id: String
    public let title: String
    public let summary: String

    public var url: URL { URL(string: "https://ramiejleh.github.io/Nearside/guides/#\(id)")! }

    public static let all: [Guide] = [
        Guide(id: "xiaomi", title: "Xiaomi, Redmi and POCO phones", summary: "Two developer switches these phones need before setup."),
        Guide(id: "install-blocked", title: "If Android blocks installing Nearside", summary: "Play Protect and Advanced Protection, without Wireless debugging."),
        Guide(id: "not-found", title: "If your computer can't find the phone", summary: "Wi-Fi, Wireless debugging and networks that keep devices apart."),
        Guide(id: "background", title: "Keep Nearside running in the background", summary: "So Android doesn't pause it."),
        Guide(id: "setups", title: "With or without Wireless debugging", summary: "What each way does, and how to switch without pairing again."),
        Guide(id: "report", title: "Report a problem", summary: "Save the logs and open an issue."),
    ]
}
