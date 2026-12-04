import Foundation
import NativeAdb

// nearside-spike find                                  phones advertising wireless debugging and pairing (mDNS)
// nearside-spike usb                                   phones on a USB cable
// nearside-spike pair <host> <pairing port> <code> [<debugging port>]   pair, then pin the phone's key
// nearside-spike shell <host> <port> <command>         run a command over wireless debugging
// nearside-spike usb-shell [<serial>] <command>        run a command over the cable (the phone asks to
//                                                      allow this computer's key the first time: tap
//                                                      Allow within 30 s)
// The key and the phone's pinned TLS key live in ~/.local/share/Nearside/spike/.

let folder = FileManager.default.urls(for: .applicationSupportDirectory, in: .userDomainMask)[0]
    .appendingPathComponent("Nearside/spike", isDirectory: true)
let keyFile = folder.appendingPathComponent("adbkey.pem")
let pinFile = folder.appendingPathComponent("phone-key.sha256")
let comment = "nearside-spike@linux"

func key() throws -> AdbKey {
    if let pem = FileManager.default.contents(atPath: keyFile.path) { return try AdbKey(pem: pem) }
    try FileManager.default.createDirectory(at: folder, withIntermediateDirectories: true)
    let fresh = try AdbKey.generate()
    try fresh.pemData().write(to: keyFile)
    chmod(keyFile.path, 0o600)
    return fresh
}

func fail(_ message: String) -> Never {
    FileHandle.standardError.write(Data("error: \(message)\n".utf8))
    exit(1)
}

func ms(since start: Date) -> Int { Int(Date().timeIntervalSince(start) * 1000) }

func printResult(_ r: AdbConnection.ShellResult) {
    print(String(decoding: r.stdout, as: UTF8.self), terminator: "")
    FileHandle.standardError.write(r.stderr)
    if r.exitCode != 0 { print("exit \(r.exitCode)") }
}

let usage = "usage: nearside-spike find | usb | pair <host> <pairing port> <code> [<debugging port>] | shell <host> <port> <command> | usb-shell [<serial>] <command>"
let args = CommandLine.arguments.dropFirst().map { $0 }

do {
    switch args.first {
    case "find":
        for type in [Discovery.connectType, Discovery.pairingType] {
            let started = Date()
            let found = Discovery.browse(type)
            print("\(type): \(found.count) found in \(ms(since: started)) ms")
            for s in found { print("  \(s.name) at \(s.host):\(s.port)") }
        }

    case "usb":
        let devices = USB.devices()
        print("\(devices.count) plugged in")
        for d in devices { print("  \(d.serial) (id \(String(d.id, radix: 16)))") }

    case "usb-shell" where args.count >= 2:
        let devices = USB.devices()
        // A serial first if it names a plugged-in phone; otherwise the only phone plugged in.
        var command = Array(args.dropFirst())
        let device: USB.Device
        if command.count >= 2, let named = devices.first(where: { $0.serial.caseInsensitiveCompare(command[0]) == .orderedSame }) {
            device = named
            command.removeFirst()
        } else if devices.count == 1 {
            device = devices[0]
        } else {
            fail(devices.isEmpty ? "no phone with USB debugging on a cable" : "\(devices.count) phones plugged in: name one by serial")
        }
        let key = try key()
        let started = Date()
        let adb = try AdbConnection.connectUSB(device, key: key, publicKey: try key.androidPublicKey(comment: comment),
                                               waitForApproval: 30)
        defer { adb.close() }
        print("connected over USB in \(ms(since: started)) ms: \(adb.banner)")
        printResult(try adb.shell(command.joined(separator: " ")))

    case "pair" where args.count == 4 || args.count == 5:
        guard let port = UInt16(args[2]) else { fail("bad pairing port") }
        let host = args[1]
        let key = try key()
        let started = Date()
        let result = try Pairing.pair(host: host, port: port, code: args[3], key: key,
                                      publicKey: try key.androidPublicKey(comment: comment))
        guard let serial = result.serial else { fail("the phone sent no serial") }
        print("paired with \(serial) in \(ms(since: started)) ms")
        // The debugging port: given, or found over mDNS by the serial in its service name.
        var debugPort = args.count == 5 ? UInt16(args[4]) : nil
        if args.count == 5, debugPort == nil { fail("bad debugging port") }
        if debugPort == nil {
            debugPort = Discovery.browse(Discovery.connectType, timeout: 3).first { $0.name.hasPrefix("adb-\(serial)-") }?.port
        }
        guard let debugPort else { fail("the phone's debugging port wasn't found over mDNS: give it as the last argument; nothing pinned") }
        // The debugging service has its own TLS key, so this is trust on first use, not proof of
        // identity: pinned seconds after the code-checked pairing, only if the device reports the
        // paired serial, and only if three connections a second apart all show the same key (a
        // second device answering would show up as a conflict). As the Mac app's pinAfterPairing.
        try? FileManager.default.removeItem(at: pinFile)
        var seen: Data?
        for pass in 0..<3 {
            if pass > 0 { Thread.sleep(forTimeInterval: 1) }
            let adb = try AdbConnection.connect(host: host, port: debugPort, key: key, expectedPeerKey: nil)
            defer { adb.close() }
            let answered = String(decoding: try adb.shell("getprop ro.serialno").stdout, as: UTF8.self)
                .trimmingCharacters(in: .whitespacesAndNewlines)
            guard answered == serial else { fail("the device at \(host):\(debugPort) isn't the phone that paired; nothing pinned") }
            guard seen == nil || seen == adb.peerKeySHA256 else { fail("different keys answered; nothing pinned") }
            seen = adb.peerKeySHA256
        }
        try seen!.write(to: pinFile)
        print("pinned its debugging key (port \(debugPort))")

    case "shell" where args.count >= 4:
        guard let port = UInt16(args[2]) else { fail("bad port") }
        guard let pin = FileManager.default.contents(atPath: pinFile.path), pin.count == 32 else {
            fail("no pinned phone: pair first")
        }
        let started = Date()
        let adb = try AdbConnection.connect(host: args[1], port: port, key: try key(), expectedPeerKey: pin)
        defer { adb.close() }
        print("connected (TLS, phone key matches the pin) in \(ms(since: started)) ms")
        printResult(try adb.shell(args[3...].joined(separator: " ")))

    default:
        fail(usage)
    }
} catch {
    fail("\(error)")
}
