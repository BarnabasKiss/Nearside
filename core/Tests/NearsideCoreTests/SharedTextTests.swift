import Foundation
import Testing
@testable import NearsideCore

@Suite struct SharedTextTests {
    @Test func aLinkOpens() {
        #expect(SharedText.link(in: "https://example.com/a?b=1")?.absoluteString == "https://example.com/a?b=1")
        #expect(SharedText.link(in: "  HTTP://example.com \n")?.host == "example.com")
    }

    @Test func aTitleWithALinkOpens() {
        let url = SharedText.link(in: "A good read: https://example.com/story.")
        #expect(url?.absoluteString == "https://example.com/story") // the full stop isn't the link's
    }

    @Test func otherTextIsText() {
        #expect(SharedText.link(in: "Meet at 5, by the station") == nil)
        #expect(SharedText.link(in: "https://a.com and https://b.com") == nil) // two links
        #expect(SharedText.link(in: String(repeating: "word ", count: 50) + "https://example.com") == nil) // a paragraph
    }

    @Test func onlyWebLinksOpen() {
        #expect(SharedText.link(in: "javascript:alert(1)") == nil)
        #expect(SharedText.link(in: "file:///etc/passwd") == nil)
        #expect(SharedText.link(in: "ms-settings:privacy") == nil)
        #expect(SharedText.link(in: "https://") == nil)
    }
}
