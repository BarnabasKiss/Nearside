import Foundation

// The stores that were already self-contained, as features. Their own names for coming and going
// stay; these map them.

extension RecentPhotos: Feature {
    var featureID: FeatureID { .recentPhotos }
    var messageTypes: Set<String> { ["photos", "photo-thumb"] }
    func receive(_ message: [String: Any]) { handle(message) }
    func appLinked() { linked() }
    func appUnlinked() { connectionLost() }
    func disconnected() { connectionLost() }
}

extension PhotoLibrary: Feature {
    var featureID: FeatureID { .photoLibrary }
    var messageTypes: Set<String> { ["library-page", "library-thumb"] }
    func receive(_ message: [String: Any]) { handle(message) }
    func appLinked() { linked() }
    func appUnlinked() { connectionLost() }
    func disconnected() { connectionLost() }
}

extension MessagesStore: Feature {
    var featureID: FeatureID { .messages }
    var messageTypes: Set<String> { ["sms-threads", "sms-thread", "sms-sent", "sms-read", "sms-changed", "sms-error", "sms-image", "sms-saved"] }
    func receive(_ message: [String: Any]) { handle(message) }
}

extension PhoneBook: Feature {
    var featureID: FeatureID { .dialer }
    var messageTypes: Set<String> { ["phonebook-contacts", "phonebook-calls", "phonebook-photos", "phonebook-error", "phonebook-changed"] }
    func receive(_ message: [String: Any]) { handle(message) }
    // Lists may have changed while the phone was away.
    func appLinked() { if isOpen { refresh() } }
}

extension PhoneCalls: Feature {
    var featureID: FeatureID { .calls }
    var messageTypes: Set<String> { ["call", "call-ended", "call-number", "call-muted"] }
    func receive(_ message: [String: Any]) { handle(message) }
    // Kept while the app relinks: its catch-up ("notif-active") prunes ended ones.
    func disconnected() { connectionLost() }
}

extension PhoneMedia: Feature {
    var featureID: FeatureID { .nowPlaying }
    var messageTypes: Set<String> { ["media"] }
    func receive(_ message: [String: Any]) { handle(message) }
    func disconnected() { clear() }
}

extension PhoneFiles: Feature {
    var featureID: FeatureID { .files }
    var messageTypes: Set<String> { [] } // read over adb, not by message
    func receive(_ message: [String: Any]) {}
    func appLinked() { reconnected() }
}

extension HelperLink: PhoneChannel {
    var capabilities: Set<Capability> { [.app, .shell] }
}
