import Foundation
import Testing
@testable import NearsideCore

@MainActor @Suite struct FeatureRegistryTests {
    final class Probe: Feature {
        let featureID: FeatureID
        let messageTypes: Set<String>
        var received: [String] = []
        var events: [String] = []
        init(_ id: FeatureID, _ types: Set<String>) { featureID = id; messageTypes = types }
        func receive(_ message: [String: Any]) { received.append(message["t"] as? String ?? "") }
        func appLinked() { events.append("linked") }
        func disconnected() { events.append("gone") }
    }

    @Test func routesByTypeAndLeavesTheRestToTheEngine() {
        let registry = FeatureRegistry()
        let media = Probe(.nowPlaying, ["media"])
        registry.register(media)
        #expect(registry.dispatch(["t": "media"]))
        #expect(!registry.dispatch(["t": "clip"]))
        #expect(!registry.dispatch(["no": "type"]))
        #expect(media.received == ["media"])
    }

    @Test func aFeatureThatsOffOwnsItsMessagesButGetsNone() {
        let registry = FeatureRegistry()
        let media = Probe(.nowPlaying, ["media"])
        registry.register(media)
        registry.isEnabled = { $0 != .nowPlaying }
        #expect(registry.dispatch(["t": "media"])) // not the engine's either
        #expect(media.received.isEmpty)
    }

    @Test func featuresNeedingTheShellWaitForIt() {
        let registry = FeatureRegistry()
        let apps = Probe(.phoneApps, ["display-apps"])
        let media = Probe(.nowPlaying, ["media"])
        registry.register(apps)
        registry.register(media)
        registry.capabilities = [.app]
        registry.dispatch(["t": "display-apps"])
        registry.appLinked()
        #expect(apps.received.isEmpty && apps.events.isEmpty)
        #expect(media.events == ["linked"])
        registry.disconnected()
        #expect(apps.events == ["gone"] && media.events == ["linked", "gone"])
    }

    @Test func linkedReachesFeaturesThatAreOff() {
        // One turned on later must already know the phone is there.
        let registry = FeatureRegistry()
        let media = Probe(.nowPlaying, ["media"])
        registry.register(media)
        registry.isEnabled = { _ in false }
        registry.appLinked()
        #expect(media.events == ["linked"])
    }
}
