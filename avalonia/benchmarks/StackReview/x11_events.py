"""Passive events for one controller-attested private X11 application window.

No input, activation, grabs, host discovery, property mutation, or root-window
subscription. XSelectInput changes only THIS connection's event subscription;
it does not replace another client's mask (installed libX11 XSelectInput(3)).
The caller must already attest the private display/socket and app child, then
use this connection from one thread at a time. Cua remains the sole input route.

Timestamps are when the observer DEQUEUES server events, not when the app runs
its key handler or the physical display presents a frame. Retain actual drain
gaps and the nominal poll interval. Sub-poll-interval close durations cannot be
resolved reliably; a missing key event is missing evidence, never a zero time.
"""
from __future__ import annotations

import ctypes as C
import time


KEY_PRESS = 2
DESTROY_NOTIFY = 17
UNMAP_NOTIFY = 18
KEY_PRESS_MASK = 1 << 0
STRUCTURE_NOTIFY_MASK = 1 << 17
CONTROL_MASK = 1 << 2
ALT_MASK = 1 << 3
SUPER_MASK = 1 << 6

_PREFIX = [("type", C.c_int), ("serial", C.c_ulong),
           ("send_event", C.c_int), ("display", C.c_void_p)]


class XAnyEvent(C.Structure):
    _fields_ = _PREFIX + [("window", C.c_ulong)]


class XKeyEvent(C.Structure):
    _fields_ = _PREFIX + [("window", C.c_ulong), ("root", C.c_ulong),
        ("subwindow", C.c_ulong), ("time", C.c_ulong), ("x", C.c_int),
        ("y", C.c_int), ("x_root", C.c_int), ("y_root", C.c_int),
        ("state", C.c_uint), ("keycode", C.c_uint), ("same_screen", C.c_int)]


class XDestroyWindowEvent(C.Structure):
    _fields_ = _PREFIX + [("event", C.c_ulong), ("window", C.c_ulong)]


class XUnmapEvent(C.Structure):
    _fields_ = XDestroyWindowEvent._fields_ + [("from_configure", C.c_int)]


class XEvent(C.Union):
    _fields_ = [("type", C.c_int), ("xany", XAnyEvent), ("xkey", XKeyEvent),
        ("xdestroywindow", XDestroyWindowEvent), ("xunmap", XUnmapEvent),
        ("pad", C.c_long * 24)]


def decode_event(event, window, observed_ns, keysym=None):
    """Decode only this exact window. Pure function for ABI/semantic tests."""
    kind = int(event.type)
    if kind == KEY_PRESS:
        value = event.xkey
        if value.window != window:
            return None
        state = int(value.state)
        return {"kind": "key_press", "window": int(value.window),
            "observed_ns": observed_ns, "server_time_ms": int(value.time),
            "serial": int(value.serial), "send_event": bool(value.send_event),
            "state": state, "keycode": int(value.keycode), "keysym": keysym,
            "is_ctrl_q": keysym in (ord("q"), ord("Q")) and bool(state & CONTROL_MASK)
                and not bool(state & (ALT_MASK | SUPER_MASK))}
    if kind in (UNMAP_NOTIFY, DESTROY_NOTIFY):
        value = event.xunmap if kind == UNMAP_NOTIFY else event.xdestroywindow
        if value.window != window:
            return None
        return {"kind": "unmap" if kind == UNMAP_NOTIFY else "destroy",
            "window": int(value.window), "event_window": int(value.event),
            "observed_ns": observed_ns, "serial": int(value.serial),
            "send_event": bool(value.send_event)}
    return None


class PassiveX11Events:
    """Own a separate read-only event connection for one exact app PID/window."""
    def __init__(self, display_name: str, window: int, pid: int):
        if not display_name or window <= 0 or pid <= 0:
            raise ValueError("Explicit attested private display, window and PID required")
        self.window = int(window)
        self.pid = int(pid)
        self.display = None
        self.events = []
        self.drain_gaps_ns = []
        self._last_drain_ns = None
        self.x = C.CDLL("libX11.so.6")
        signatures = {
            "XOpenDisplay": ([C.c_char_p], C.c_void_p),
            "XCloseDisplay": ([C.c_void_p], C.c_int),
            "XInternAtom": ([C.c_void_p, C.c_char_p, C.c_int], C.c_ulong),
            "XGetWindowProperty": ([C.c_void_p, C.c_ulong, C.c_ulong,
                C.c_long, C.c_long, C.c_int, C.c_ulong, C.POINTER(C.c_ulong),
                C.POINTER(C.c_int), C.POINTER(C.c_ulong), C.POINTER(C.c_ulong),
                C.POINTER(C.c_void_p)], C.c_int),
            "XFree": ([C.c_void_p], C.c_int),
            "XSelectInput": ([C.c_void_p, C.c_ulong, C.c_long], C.c_int),
            "XSync": ([C.c_void_p, C.c_int], C.c_int),
            "XPending": ([C.c_void_p], C.c_int),
            "XNextEvent": ([C.c_void_p, C.POINTER(XEvent)], C.c_int),
            "XLookupKeysym": ([C.POINTER(XKeyEvent), C.c_int], C.c_ulong),
        }
        for name, (args, result) in signatures.items():
            function = getattr(self.x, name)
            function.argtypes, function.restype = args, result
        try:
            self.display = self.x.XOpenDisplay(display_name.encode())
            if not self.display:
                raise RuntimeError("Attested private X11 display is unavailable")
            self._verify_pid()
            self.x.XSelectInput(self.display, self.window,
                                KEY_PRESS_MASK | STRUCTURE_NOTIFY_MASK)
            # Wait until our subscription is actually installed BEFORE Cua
            # sends the chord. False retains any already queued server events.
            self.x.XSync(self.display, 0)
            self.armed_ns = time.monotonic_ns()
        except BaseException:
            self.close()
            raise

    def _verify_pid(self):
        atom = self.x.XInternAtom(self.display, b"_NET_WM_PID", 1)
        if not atom:
            raise RuntimeError("Owned window has no PID property atom")
        actual, count, remaining = C.c_ulong(), C.c_ulong(), C.c_ulong()
        format_ = C.c_int()
        pointer = C.c_void_p()
        status = self.x.XGetWindowProperty(self.display, self.window, atom,
            0, 1, 0, 0, C.byref(actual), C.byref(format_), C.byref(count),
            C.byref(remaining), C.byref(pointer))
        try:
            if status or format_.value != 32 or count.value != 1 or not pointer.value:
                raise RuntimeError("Exact owned window PID property is unavailable")
            observed = int(C.cast(pointer, C.POINTER(C.c_ulong))[0])
            if observed != self.pid:
                raise RuntimeError("Exact window does not belong to the attested app PID")
        finally:
            if pointer.value:
                self.x.XFree(pointer)

    def drain(self):
        """Nonblocking drain of this connection, returning newly observed events.

        Call before checking child.poll(), and once again after noticing exit,
        so a fast-close key is not lost from the observer's queued server events.
        No app/window operation occurs; the server survives the owned app exit.
        """
        if not self.display:
            raise RuntimeError("Passive event connection is closed")
        now = time.monotonic_ns()
        if self._last_drain_ns is not None:
            self.drain_gaps_ns.append(now - self._last_drain_ns)
        self._last_drain_ns = now
        new = []
        while self.x.XPending(self.display):
            event = XEvent()
            self.x.XNextEvent(self.display, C.byref(event))
            observed = time.monotonic_ns()
            keysym = int(self.x.XLookupKeysym(C.byref(event.xkey), 0)) if event.type == KEY_PRESS else None
            value = decode_event(event, self.window, observed, keysym)
            if value is not None:
                self.events.append(value)
                new.append(value)
        return new

    def receipt(self):
        return {"window": self.window, "app_pid": self.pid,
            "armed_ns": self.armed_ns, "events": list(self.events),
            "max_drain_gap_ms": max(self.drain_gaps_ns, default=0) / 1e6,
            "drain_gap_samples_ms": [x / 1e6 for x in self.drain_gaps_ns],
            "scope": "Server event notification dequeue on a separate connection; no input injection or app handler timestamps. Caller supplies process-exit observation. Missing Ctrl+Q is unverified, never zero latency."}

    def close(self):
        if self.display:
            self.x.XCloseDisplay(self.display)
            self.display = None

    def __enter__(self):
        return self

    def __exit__(self, *_):
        self.close()
