import Foundation
import NativeAdb
import Testing
@testable import NearsideCore

/// Finding the phone when mDNS doesn't reach the computer (PhoneAddress, Neighbours).
@Suite struct PhoneAddressTests {
    @Test func theNetworkIsEveryOtherAddressOfTheSlash24() {
        let all = Neighbours.addresses(around: "192.168.0.63")
        #expect(all.count == 253)
        #expect(all.first == "192.168.0.1" && all.last == "192.168.0.254")
        #expect(!all.contains("192.168.0.63") && !all.contains("192.168.0.0") && !all.contains("192.168.0.255"))
    }

    @Test func onlyIPv4AddressesHaveANetwork() {
        #expect(Neighbours.addresses(around: "fe80::1").isEmpty)
        #expect(Neighbours.addresses(around: "192.168.0").isEmpty)
        #expect(Neighbours.addresses(around: "192.168.0.300").isEmpty)
        #expect(Neighbours.addresses(around: "phone.local").isEmpty)
    }

    @Test func storedAddressesParse() {
        #expect(PhoneAddress.parse("192.168.0.76:38391") == PhoneAddress.Endpoint(host: "192.168.0.76", port: 38391))
        #expect(PhoneAddress.parse("192.168.0.76") == nil)
        #expect(PhoneAddress.parse("192.168.0.76:0") == nil)
        #expect(PhoneAddress.parse("192.168.0.76:70000") == nil)
        #expect(PhoneAddress.parse("phone.local:5555") == nil)
    }

    @Test func wirelessDebuggingIsReadFromThePhone() {
        let on = "37123\n42: wlan0    inet 192.168.0.76/24 brd 192.168.0.255 scope global wlan0\\       valid_lft forever"
        #expect(Native.wirelessDebugging(on) == PhoneAddress.Endpoint(host: "192.168.0.76", port: 37123))
        // Wireless debugging off: no port. Not on Wi-Fi: no wlan0 address.
        #expect(Native.wirelessDebugging("\n42: wlan0    inet 192.168.0.76/24 brd 192.168.0.255") == nil)
        #expect(Native.wirelessDebugging("37123\n") == nil)
        #expect(Native.wirelessDebugging("37123\nDevice \"wlan0\" does not exist.") == nil)
    }
}
