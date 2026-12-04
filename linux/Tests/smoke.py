#!/usr/bin/env python3
"""Loads libNearsideBridge.so, starts the engine, pumps its main queue from this (the main) thread
for a few seconds as the app's UI loop will, and prints the events and the snapshot.

    python3 linux/Tests/smoke.py [path/to/libNearsideBridge.so] [seconds]

Without a paired phone the snapshot's state is a needs-setup one. The engine keeps its settings
and keys in ~/.local/share/Nearside, as the app does.
"""
import ctypes
import json
import os
import select
import sys
import time

here = os.path.dirname(os.path.abspath(__file__))
library = sys.argv[1] if len(sys.argv) > 1 else os.path.join(here, "..", ".build", "debug", "libNearsideBridge.so")
seconds = float(sys.argv[2]) if len(sys.argv) > 2 else 3

bridge = ctypes.CDLL(os.path.abspath(library))
Callback = ctypes.CFUNCTYPE(None, ctypes.c_char_p)
bridge.nearside_start.argtypes = [ctypes.c_char_p, Callback]
bridge.nearside_linux_wake_fd.restype = ctypes.c_int
bridge.nearside_snapshot.restype = ctypes.c_void_p
bridge.nearside_free.argtypes = [ctypes.c_void_p]

events = []


@Callback
def on_event(text):
    event = json.loads(text.decode())
    events.append(event["e"])
    print("event:", text.decode()[:200])


bridge.nearside_start(None, on_event)
fd = bridge.nearside_linux_wake_fd()
print("wake fd:", fd, "flags:", open(f"/proc/self/fdinfo/{fd}").read().split("\n")[1])

wakes = 0
poller = select.poll()
poller.register(fd, select.POLLIN)
end = time.monotonic() + seconds
while time.monotonic() < end:
    # Readable: the main queue has work. Otherwise a 100 ms tick, for the run loop's timers.
    if poller.poll(100):
        wakes += 1
        bridge.nearside_linux_drain()
    bridge.nearside_pump()

pointer = bridge.nearside_snapshot()
snapshot = json.loads(ctypes.string_at(pointer).decode())
bridge.nearside_free(pointer)
print("wakes:", wakes, "events:", {e: events.count(e) for e in set(events)})
print("snapshot:", json.dumps(snapshot, indent=1)[:1500])
assert "changed" in events, "no 'changed' event: the main queue wasn't pumped"
print("state:", snapshot.get("state"))
