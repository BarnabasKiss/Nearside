import Foundation

/// A line for every message between this computer and the phone, and for every one dropped on
/// the way (and why), so any feature's path can be followed end to end. Only the message's type,
/// request and stream ids, and size: never what's in it (texts, names, numbers stay out).
///
/// The phone keeps the same lines (android/.../Trace.kt): match them by type and `req`.
enum MessageTrace {
    private static let log = Log("trace")

    /// `link`: "helper" (Wireless debugging) or "direct" (the simple setup).
    static func sent(_ link: String, _ message: [String: Any], bytes: Int) {
        log.notice("\(link) → \(summary(message)) \(bytes)B")
    }

    static func received(_ link: String, _ message: [String: Any], bytes: Int) {
        log.notice("\(link) ← \(summary(message)) \(bytes)B")
    }

    /// Not sent, or not handled: the message and why.
    static func dropped(_ message: [String: Any], _ why: String) {
        log.notice("dropped \(summary(message)): \(why)")
    }

    static func summary(_ message: [String: Any]) -> String {
        var parts = [message["t"] as? String ?? "?"]
        // Not "to" or "from": in some messages those are phone numbers.
        for key in ["req", "stream"] {
            if let value = message[key] { parts.append("\(key)=\(value)") }
        }
        return parts.joined(separator: " ")
    }
}
