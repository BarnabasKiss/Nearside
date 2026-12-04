#if os(Linux)
import Foundation
import Glibc

/// adb over a USB cable through usbfs, as AOSP adb's client/usb_linux.cpp does it (no libusb):
/// the phone's adb interface (vendor class 0xFF, subclass 0x42, protocol 1) found in sysfs, its
/// /dev/bus/usb node opened and the interface claimed. The same protocol as the Mac's (USB.swift):
/// no TLS, the phone checks this computer's key (AUTH), and the caller checks it's the paired phone.
/// Opening the node needs a udev rule (linux/udev/51-nearside-android.rules, or Fedora's
/// android-udev-rules).
public enum USB {
    /// A phone's adb interface, as sysfs lists it right now.
    public struct Device: Sendable, Equatable {
        /// The phone's serial number (its USB serial string, the same as ro.serialno).
        public let serial: String
        /// New each time the phone is plugged in (bus, device number and the sysfs entry's
        /// inode: the device number alone comes round again after 127 plug-ins).
        public let id: UInt64
        let node: String         // /dev/bus/usb/BBB/DDD
        let interface: UInt32    // bInterfaceNumber
        let inEndpoint: UInt8, outEndpoint: UInt8
        let outPacketSize: Int
    }

    static let sysfs = "/sys/bus/usb/devices"

    /// adb interfaces plugged in now (cheap: the kernel's own device list, the phone isn't asked).
    public static func devices() -> [Device] {
        guard let entries = try? FileManager.default.contentsOfDirectory(atPath: sysfs) else { return [] }
        return entries.sorted().compactMap { describe("\(sysfs)/\($0)") }
    }

    /// The adb interface at `path` ("…/1-2:1.0"), or nil if it's something else. The serial,
    /// bus and device numbers are its device's, the directory above it.
    private static func describe(_ path: String) -> Device? {
        guard hex(path, "bInterfaceClass") == 0xFF, hex(path, "bInterfaceSubClass") == 0x42,
              hex(path, "bInterfaceProtocol") == 1, // adb's, not fastboot's (3)
              let number = hex(path, "bInterfaceNumber"),
              let real = realpath(path, nil) else { return nil }
        let interfacePath = String(cString: real)
        free(real)
        let device = (interfacePath as NSString).deletingLastPathComponent
        guard let serial = text(device, "serial"), !serial.isEmpty,
              let bus = text(device, "busnum").flatMap({ Int($0) }),
              let address = text(device, "devnum").flatMap({ Int($0) }) else { return nil }
        // The bulk endpoints, from the active setting's ep_XX entries.
        var inEndpoint: UInt8?, outEndpoint: UInt8?, packetSize = 0
        for entry in (try? FileManager.default.contentsOfDirectory(atPath: interfacePath)) ?? [] where entry.hasPrefix("ep_") {
            let endpoint = "\(interfacePath)/\(entry)"
            guard text(endpoint, "type") == "Bulk", let address = hex(endpoint, "bEndpointAddress") else { continue }
            if address & 0x80 != 0 {
                inEndpoint = UInt8(address)
            } else {
                outEndpoint = UInt8(address)
                packetSize = hex(endpoint, "wMaxPacketSize").map { $0 & 0x7FF } ?? 0
            }
        }
        guard let inEndpoint, let outEndpoint else { return nil }
        var info = stat()
        let inode = stat(device, &info) == 0 ? UInt64(info.st_ino) : 0
        let id = UInt64(bus) << 56 ^ UInt64(address) << 48 ^ inode
        return Device(serial: serial, id: id, node: String(format: "/dev/bus/usb/%03d/%03d", bus, address),
                      interface: UInt32(number), inEndpoint: inEndpoint, outEndpoint: outEndpoint,
                      outPacketSize: max(packetSize, 64))
    }

    private static func text(_ directory: String, _ name: String) -> String? {
        (try? String(contentsOfFile: "\(directory)/\(name)", encoding: .utf8))?.trimmingCharacters(in: .whitespacesAndNewlines)
    }

    private static func hex(_ directory: String, _ name: String) -> Int? {
        text(directory, name).flatMap { Int($0, radix: 16) }
    }

    /// Opens `device`'s adb interface. Fails if it's gone or another program holds it (stock adb's
    /// server, Android Studio: a claimed interface is exclusive).
    static func open(_ device: Device) throws -> USBChannel {
        guard devices().contains(device) else { throw AdbError.connect("the phone isn't plugged in") }
        return try USBChannel(device: device)
    }
}

/// usbfs' ioctls (linux/usbdevice_fs.h), numbered as asm-generic's _IOC does it: x86_64 and
/// aarch64 alike (direction in bits 30-31, size in 16-29, type 'U' in 8-15, number in 0-7).
private enum USBDevFS {
    static func ioc(_ direction: UInt, _ number: UInt, _ size: Int) -> UInt {
        direction << 30 | UInt(size) << 16 | UInt(UInt8(ascii: "U")) << 8 | number
    }
    static let write: UInt = 1, read: UInt = 2
    static let bulk = ioc(read | write, 2, MemoryLayout<BulkTransfer>.size)  // _IOWR('U', 2, struct usbdevfs_bulktransfer)
    static let submitURB = ioc(read, 10, MemoryLayout<URB>.size)            // _IOR('U', 10, struct usbdevfs_urb)
    static let discardURB = ioc(0, 11, 0)                                   // _IO('U', 11)
    static let reapURB = ioc(write, 12, MemoryLayout<UnsafeMutableRawPointer>.size) // _IOW('U', 12, void *)
    static let claimInterface = ioc(read, 15, MemoryLayout<UInt32>.size)    // _IOR('U', 15, unsigned int)
    static let releaseInterface = ioc(read, 16, MemoryLayout<UInt32>.size)  // _IOR('U', 16, unsigned int)
    static let urbTypeBulk: UInt8 = 3

    /// struct usbdevfs_bulktransfer
    struct BulkTransfer {
        var endpoint: UInt32 = 0
        var length: UInt32 = 0
        var timeout: UInt32 = 0 // milliseconds
        var data: UnsafeMutableRawPointer?
    }

    /// struct usbdevfs_urb, without the isochronous frames it may end with.
    struct URB {
        var type: UInt8 = 0
        var endpoint: UInt8 = 0
        var status: Int32 = 0
        var flags: UInt32 = 0
        var buffer: UnsafeMutableRawPointer?
        var bufferLength: Int32 = 0
        var actualLength: Int32 = 0
        var startFrame: Int32 = 0
        var numberOfPackets: Int32 = 0 // or stream_id
        var errorCount: Int32 = 0
        var signalNumber: UInt32 = 0
        var userContext: UnsafeMutableRawPointer?
    }
}

/// Bytes over the adb interface's bulk endpoints, as on the Mac (USB.swift): each packet's 24-byte
/// header in a transfer of its own, then the payload, and a zero-length packet after a write that
/// fills whole USB packets. Reads take whole transfers into a buffer and hand out pieces (usbfs,
/// like IOUSBHost, keeps nothing over from a transfer bigger than the read).
///
/// Reads are asynchronous URBs, so `close` can discard one in progress: the read is submitted, or
/// `close` discards it, under `ioLock`, so none can start unnoticed after. Only the reader reaps,
/// and writes are synchronous bulk transfers (never on usbfs' completion list), so the reader
/// can't take a write's completion. A write can't be aborted: it gives up after 10 s, as the Mac's.
final class USBChannel: Channel, @unchecked Sendable {
    private let fd: Int32
    private let interface: UInt32
    private let inEndpoint: UInt8, outEndpoint: UInt8
    private let outPacketSize: Int
    private let ioLock = NSLock()
    private var closed = false, reading = false // under ioLock
    private let readLock = NSLock(), writeLock = NSLock() // header + payload + zero-length packet stay together
    private let urb = UnsafeMutablePointer<USBDevFS.URB>.allocate(capacity: 1)
    /// What the last transfer brought that hasn't been read yet (under `readLock`).
    private let transferSize = 1 << 18 // more than adb's largest payload, a multiple of any packet size
    private let transferBuffer: UnsafeMutableRawPointer
    private var buffered = 0, bufferedStart = 0

    init(device: USB.Device) throws {
        let fd = Glibc.open(device.node, O_RDWR | O_CLOEXEC)
        guard fd >= 0 else {
            let error = errno
            if error == EACCES || error == EPERM {
                throw AdbError.connect("no permission to open the phone's USB connection (\(device.node)): install the udev rule (linux/udev/51-nearside-android.rules), then plug the phone in again")
            }
            throw AdbError.connect("can't open the phone's USB connection (\(String(cString: strerror(error))))")
        }
        var number = device.interface
        guard ioctl(fd, USBDevFS.claimInterface, &number) == 0 else {
            let error = errno
            Glibc.close(fd)
            if error == EBUSY { throw AdbError.usbInUse }
            throw AdbError.connect("can't claim the phone's adb interface (\(String(cString: strerror(error))))")
        }
        self.fd = fd
        interface = device.interface
        inEndpoint = device.inEndpoint
        outEndpoint = device.outEndpoint
        outPacketSize = device.outPacketSize
        transferBuffer = UnsafeMutableRawPointer.allocate(byteCount: transferSize, alignment: 16)
        urb.initialize(to: USBDevFS.URB())
        drainStale()
    }

    /// What the last program's connection left in the phone's queue (adbd's answer to its CLSE,
    /// sent after that program stopped reading): read and dropped before our CNXN, or the
    /// handshake reads it first and fails, and a second failure in a row made adbd restart its
    /// USB side (the phone dropped off the bus). IOUSBHost and WinUSB lose it when they close.
    private func drainStale() {
        let scratch = UnsafeMutableRawPointer.allocate(byteCount: 16_384, alignment: 16)
        defer { scratch.deallocate() }
        for _ in 0..<64 { // bounded: whatever the phone keeps sending
            var request = USBDevFS.BulkTransfer(endpoint: UInt32(inEndpoint), length: 16_384, timeout: 50, data: scratch)
            if ioctl(fd, USBDevFS.bulk, &request) < 0 { return } // ETIMEDOUT: nothing (more) queued
        }
    }

    deinit {
        var number = interface
        _ = ioctl(fd, USBDevFS.releaseInterface, &number)
        Glibc.close(fd) // kills a read still in flight; usbfs copies into the buffer only when reaped
        urb.deallocate()
        transferBuffer.deallocate()
    }

    func read(into buffer: UnsafeMutableRawBufferPointer) throws -> Int {
        guard let base = buffer.baseAddress, buffer.count > 0 else { return 0 }
        return try readLock.withLock {
            while buffered == 0 {
                bufferedStart = 0
                buffered = try transferIn() // 0: a zero-length packet ending the last payload
            }
            let n = min(buffer.count, buffered)
            base.copyMemory(from: transferBuffer + bufferedStart, byteCount: n)
            bufferedStart += n
            buffered -= n
            return n
        }
    }

    /// One bulk-in transfer into `transferBuffer`: submitted, then waited for.
    private func transferIn() throws -> Int {
        try ioLock.withLock {
            guard !closed else { throw AdbError.closed }
            urb.pointee = USBDevFS.URB()
            urb.pointee.type = USBDevFS.urbTypeBulk
            urb.pointee.endpoint = inEndpoint
            urb.pointee.buffer = transferBuffer
            urb.pointee.bufferLength = Int32(transferSize)
            guard ioctl(fd, USBDevFS.submitURB, UnsafeMutableRawPointer(urb)) == 0 else { throw AdbError.closed } // unplugged
            reading = true
        }
        var reaped: UnsafeMutableRawPointer?
        while ioctl(fd, USBDevFS.reapURB, &reaped) != 0 {
            guard errno == EINTR else {
                ioLock.withLock { reading = false }
                throw AdbError.closed // unplugged
            }
        }
        ioLock.withLock { reading = false }
        guard reaped == UnsafeMutableRawPointer(urb), urb.pointee.status == 0 else { throw AdbError.closed } // closed (discarded), or unplugged
        return Int(urb.pointee.actualLength)
    }

    func write(_ data: Data) throws {
        try writeLock.withLock {
            // Packets arrive whole (AdbConnection.send): header, then payload.
            try transfer(data.prefix(24))
            if data.count > 24 { try transfer(data.dropFirst(24)) }
        }
    }

    private func transfer(_ bytes: Data) throws {
        var copy = bytes // the ioctl takes a mutable pointer
        try copy.withUnsafeMutableBytes { raw in
            guard let base = raw.baseAddress else { return }
            try send(base, raw.count)
            if raw.count % outPacketSize == 0 { try send(base, 0) }
        }
    }

    private func send(_ base: UnsafeMutableRawPointer, _ count: Int) throws {
        guard ioLock.withLock({ !closed }) else { throw AdbError.closed }
        var request = USBDevFS.BulkTransfer(endpoint: UInt32(outEndpoint), length: UInt32(count), timeout: 10_000, data: base)
        var n: Int32
        repeat { n = ioctl(fd, USBDevFS.bulk, &request) } while n < 0 && errno == EINTR
        guard n == Int32(count) else { throw AdbError.closed } // unplugged, timed out
    }

    /// Discards the read in progress (the reader thread ends); nothing starts after.
    func close() {
        ioLock.withLock {
            guard !closed else { return }
            closed = true
            if reading { _ = ioctl(fd, USBDevFS.discardURB, UnsafeMutableRawPointer(urb)) }
        }
    }
}
#endif
