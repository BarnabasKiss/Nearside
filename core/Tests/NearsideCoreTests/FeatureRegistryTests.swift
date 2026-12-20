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

@MainActor @Suite struct FeatureNegotiationTests {
    @Test func featuresAnOlderPhoneLacksAreOff() {
        let registry = FeatureRegistry()
        let media = FeatureRegistryTests.Probe(.nowPlaying, ["media"])
        let photos = FeatureRegistryTests.Probe(.recentPhotos, ["photos"])
        registry.register(media)
        registry.register(photos)
        registry.phoneSaidHello(["t": "hello"]) // too old to say: everything
        #expect(registry.isActive(.nowPlaying) && registry.isActive(.recentPhotos))
        registry.phoneSaidHello(["t": "hello", "proto": 1, "features": ["recentPhotos", "somethingNewer"]])
        #expect(!registry.isActive(.nowPlaying) && registry.isActive(.recentPhotos))
        registry.dispatch(["t": "media"])
        #expect(media.received.isEmpty)
    }

    @Test func thePhoneListsEveryFeatureTheComputerKnows() throws {
        // The phone app's list (Protocol.features in Features.kt) names only real features.
        let source = try String(contentsOf: URL(fileURLWithPath: #filePath)
            .deletingLastPathComponent().deletingLastPathComponent().deletingLastPathComponent().deletingLastPathComponent()
            .appendingPathComponent("android/app/src/main/java/dev/nearside/feature/Features.kt"), encoding: .utf8)
        let list = try #require(source.range(of: "val features = listOf(").map { source[$0.upperBound...] }?.prefix { $0 != ")" })
        let ids = list.split(separator: ",").map { $0.trimmingCharacters(in: .whitespacesAndNewlines).trimmingCharacters(in: CharacterSet(charactersIn: "\"")) }.filter { !$0.isEmpty }
        #expect(Set(ids) == Set(FeatureID.allCases.map(\.rawValue)))
    }

    @Test func theSimpleSetupsListNeedsNoHelper() throws {
        // Protocol.direct (what the phone app does over the direct link) names real features,
        // none of which need the shell helper.
        let source = try String(contentsOf: URL(fileURLWithPath: #filePath)
            .deletingLastPathComponent().deletingLastPathComponent().deletingLastPathComponent().deletingLastPathComponent()
            .appendingPathComponent("android/app/src/main/java/dev/nearside/feature/Features.kt"), encoding: .utf8)
        let list = try #require(source.range(of: "val direct = listOf(").map { source[$0.upperBound...] }?.prefix { $0 != ")" })
        let ids = list.split(separator: ",").map { $0.trimmingCharacters(in: .whitespacesAndNewlines).trimmingCharacters(in: CharacterSet(charactersIn: "\"")) }.filter { !$0.isEmpty }
        let features = ids.compactMap(FeatureID.init(rawValue:))
        #expect(features.count == ids.count)
        #expect(features.allSatisfy { !$0.requires.contains(.shell) })
    }
}

@Suite struct GuidesTests {
    /// Every guide the apps list is a section of the website's guides page, and the phone app
    /// lists the same ones.
    @Test func guidesExistOnThePageAndInThePhoneApp() throws {
        let root = URL(fileURLWithPath: #filePath)
            .deletingLastPathComponent().deletingLastPathComponent().deletingLastPathComponent().deletingLastPathComponent()
        let page = try String(contentsOf: root.appendingPathComponent("site/guides/index.html"), encoding: .utf8)
        let phone = try String(contentsOf: root.appendingPathComponent("android/app/src/main/java/dev/nearside/Guides.kt"), encoding: .utf8)
        for guide in Guide.all {
            #expect(page.contains("id=\"\(guide.id)\""), "\(guide.id) isn't on the page")
            #expect(phone.contains("\"\(guide.id)\""), "\(guide.id) isn't in the phone app")
        }
    }
}

@Suite struct FeatureListTests {
    /// docs/features.json, the list the README and the website show, covers every feature the
    /// engine has, and says the simple setup includes only what works without the shell helper.
    @Test func theFeatureListMatchesTheEngine() throws {
        let root = URL(fileURLWithPath: #filePath)
            .deletingLastPathComponent().deletingLastPathComponent().deletingLastPathComponent().deletingLastPathComponent()
        let data = try Data(contentsOf: root.appendingPathComponent("docs/features.json"))
        let json = try #require(try JSONSerialization.jsonObject(with: data) as? [String: Any])
        let features = try #require(json["features"] as? [[String: Any]])
        var listed = Set<String>()
        for feature in features {
            let name = feature["id"] as? String ?? "?"
            let setup = feature["setup"] as? String
            for engineID in feature["engine"] as? [String] ?? [] {
                let id = try #require(FeatureID(rawValue: engineID), "\(name): no FeatureID \(engineID)")
                listed.insert(engineID)
                if setup == "both" || setup == "partial" {
                    #expect(id.requires == [.app], "\(name) is listed as working without Wireless debugging but needs it")
                } else {
                    #expect(id.requires.contains(.shell), "\(name) is listed as needing Wireless debugging but needs only the app")
                }
            }
        }
        #expect(listed == Set(FeatureID.allCases.map(\.rawValue)), "missing: \(Set(FeatureID.allCases.map(\.rawValue)).subtracting(listed))")
    }
}
