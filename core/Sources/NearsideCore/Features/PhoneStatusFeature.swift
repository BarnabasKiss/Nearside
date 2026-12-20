import Foundation
import Observation

/// The phone's battery, charging, Wi-Fi and signal, as it reports them; and the one-time alert
/// when its battery runs low.
@MainActor
@Observable
final class PhoneStatusFeature: Feature {
    private(set) var status: PhoneStatus?
    /// The battery just ran low (the engine shows the alert, if it's on).
    @ObservationIgnored var onLowBattery: (PhoneStatus) -> Void = { _ in }
    @ObservationIgnored private var lowBattery = PhoneStatus.LowBatteryAlert()

    var featureID: FeatureID { .phoneStatus }
    var messageTypes: Set<String> { ["phone-status"] }

    func receive(_ message: [String: Any]) {
        guard let status = PhoneStatus(message: message) else { return }
        self.status = status
        if lowBattery.update(status) { onLowBattery(status) }
    }

    // Sent again when the phone or its app is back.
    func appUnlinked() { status = nil }
    func disconnected() { status = nil }
}
