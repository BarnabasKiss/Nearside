import Foundation
#if canImport(Glibc)
import Glibc
#endif

// The main queue for the C# app's loop. The bridge's nearside_pump drains it only on Windows (and
// nearside_wake_handle is nil elsewhere), so on Linux the app watches the queue's eventfd from its
// UI thread and, when it's readable, calls nearside_linux_drain and then nearside_pump. These live
// here, not in the bridge, so the bridge stays upstream's.

/// libdispatch's main-queue eventfd (dispatch_runloop_handle_t is an int on Linux), made on first use.
@_silgen_name("_dispatch_get_main_queue_handle_4CF")
private func dispatchMainQueueHandle() -> Int32

/// Runs what's queued on the main queue, as CFRunLoop does when the eventfd fires.
@_silgen_name("_dispatch_main_queue_callback_4CF")
private func drainMainQueue(_ message: UnsafeMutableRawPointer?)

/// Readable when the main queue has work: poll() it, then call nearside_linux_drain and nearside_pump.
@_cdecl("nearside_linux_wake_fd")
public func nearside_linux_wake_fd() -> Int32 {
    dispatchMainQueueHandle()
}

/// Runs what's queued on the main queue. On the main (UI) thread only.
@_cdecl("nearside_linux_drain")
public func nearside_linux_drain() {
    // Clear the eventfd first (it's non-blocking): work queued during the drain sets it again.
    // Unread, it would stay readable and the app's loop would spin.
    let fd = dispatchMainQueueHandle()
    if fd >= 0 {
        var count: UInt64 = 0
        _ = read(fd, &count, MemoryLayout<UInt64>.size)
    }
    drainMainQueue(nil)
}
