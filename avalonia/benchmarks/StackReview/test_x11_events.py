"""No X server, GUI input, native app or service is opened by these tests."""
import ctypes as C
import json
from pathlib import Path
import shutil
import subprocess
import tempfile
import unittest

from x11_events import (CONTROL_MASK, DESTROY_NOTIFY, KEY_PRESS, SUPER_MASK,
                        UNMAP_NOTIFY, XAnyEvent, XDestroyWindowEvent, XEvent,
                        XKeyEvent, XUnmapEvent, decode_event)


class PassiveEventTests(unittest.TestCase):
    def test_layout_matches_installed_xlib_c_headers_without_connecting(self):
        if not shutil.which("cc"):
            self.skipTest("C compiler unavailable for installed-header ABI check")
        source = r'''#include <stdio.h>
#include <stddef.h>
#include <X11/Xlib.h>
int main(void) { printf("{\"event\":%zu,\"key\":%zu,\"any\":%zu,\"unmap\":%zu,\"destroy\":%zu,\"key_window\":%zu,\"key_time\":%zu,\"key_state\":%zu,\"key_code\":%zu,\"unmap_window\":%zu}",sizeof(XEvent),sizeof(XKeyEvent),sizeof(XAnyEvent),sizeof(XUnmapEvent),sizeof(XDestroyWindowEvent),offsetof(XKeyEvent,window),offsetof(XKeyEvent,time),offsetof(XKeyEvent,state),offsetof(XKeyEvent,keycode),offsetof(XUnmapEvent,window)); return 0; }'''
        with tempfile.TemporaryDirectory(prefix="x11-event-abi-") as scratch:
            path = Path(scratch)
            (path / "abi.c").write_text(source)
            subprocess.run(["cc", "-std=c11", str(path / "abi.c"), "-o", str(path / "abi")], check=True, capture_output=True)
            native = json.loads(subprocess.check_output([str(path / "abi")], text=True))
        python = {"event": C.sizeof(XEvent), "key": C.sizeof(XKeyEvent),
            "any": C.sizeof(XAnyEvent), "unmap": C.sizeof(XUnmapEvent),
            "destroy": C.sizeof(XDestroyWindowEvent),
            "key_window": XKeyEvent.window.offset, "key_time": XKeyEvent.time.offset,
            "key_state": XKeyEvent.state.offset, "key_code": XKeyEvent.keycode.offset,
            "unmap_window": XUnmapEvent.window.offset}
        self.assertEqual(native, python)
        self.assertEqual(C.sizeof(XEvent), C.sizeof(C.c_long) * 24)

    def test_exact_window_ctrl_q_and_server_time(self):
        event = XEvent(); event.xkey.type = KEY_PRESS; event.xkey.window = 100
        event.xkey.state = CONTROL_MASK; event.xkey.keycode = 24; event.xkey.time = 12345
        value = decode_event(event, 100, 90000, ord("q"))
        self.assertTrue(value["is_ctrl_q"])
        self.assertEqual(value["server_time_ms"], 12345)
        self.assertEqual(value["observed_ns"], 90000)
        self.assertIsNone(decode_event(event, 101, 90000, ord("q")))

    def test_plain_q_and_super_control_q_do_not_claim_close_chord(self):
        event = XEvent(); event.xkey.type = KEY_PRESS; event.xkey.window = 100
        self.assertFalse(decode_event(event, 100, 1, ord("q"))["is_ctrl_q"])
        event.xkey.state = CONTROL_MASK | SUPER_MASK
        self.assertFalse(decode_event(event, 100, 2, ord("q"))["is_ctrl_q"])

    def test_unmap_and_destroy_decode_real_subject_window(self):
        for kind, name in [(UNMAP_NOTIFY, "unmap"), (DESTROY_NOTIFY, "destroy")]:
            event = XEvent(); event.xdestroywindow.type = kind
            event.xdestroywindow.event = 17; event.xdestroywindow.window = 100
            value = decode_event(event, 100, 33)
            self.assertEqual(value["kind"], name)
            self.assertEqual(value["event_window"], 17)
            self.assertIsNone(decode_event(event, 17, 33))

    def test_other_event_is_ignored(self):
        event = XEvent(); event.type = 22
        self.assertIsNone(decode_event(event, 100, 1))


if __name__ == "__main__": unittest.main()
