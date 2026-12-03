#!/usr/bin/env python3
"""Controller-launched GTK3 text control for private Orca input calibration.

Starts only this control, never services, input injection or audio. All socket,
display and scratch-profile checks reuse the established private service guard.
"""
import argparse
import hashlib
import json
import os
from pathlib import Path
import signal
import time

from private_services import require, session, peer


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--session-file", type=Path, required=True)
    parser.add_argument("--data-dir", type=Path, required=True)
    parser.add_argument("--seconds", type=int, default=120)
    args = parser.parse_args()
    require(__debug__, "Optimized Python disables private guard assertions")
    require(1 <= args.seconds <= 600, "Duration must be 1..600 seconds")
    info, root, env = session(args.session_file)
    data = args.data_dir.resolve()
    artifacts = Path(__file__).resolve().parents[2] / "artifacts"
    require(data.is_relative_to(root) or data.is_relative_to(artifacts.resolve()), "Calibration data must be private scratch/artifacts")
    require(not (data / "library.sqlite3").exists(), "Use a separate calibration directory, not a notes library")
    data.mkdir(mode=0o700, parents=True, exist_ok=True)
    require(data.stat().st_uid == os.getuid(), "Calibration directory UID differs")
    env["GDK_BACKEND"] = "x11"
    os.environ.clear()
    os.environ.update(env)

    import gi
    gi.require_version("Gtk", "3.0")
    from gi.repository import Gdk, GLib, Gtk

    text = "Alpha bravo.\nSecond line for actual Down narration.\nUnicode: é 😀 日本語."
    view = Gtk.TextView()
    view.set_wrap_mode(Gtk.WrapMode.WORD_CHAR)
    view.get_accessible().set_name("Private GTK text calibration")
    buffer = view.get_buffer()
    buffer.set_text(text)
    buffer.place_cursor(buffer.get_start_iter())
    window = Gtk.Window(title="Private Orca keyboard calibration")
    window.set_default_size(640, 420)
    scroll = Gtk.ScrolledWindow()
    scroll.add(view)
    window.add(scroll)
    status = {"pid": os.getpid(), "private_display": env["DISPLAY"], "data_dir": str(data),
              "fixture_text_sha256": hashlib.sha256(text.encode()).hexdigest(),
              "key_events": [], "key_events_dropped": 0, "closed": False,
              "scope": "Real GTK3 control, no injected keys, services or audio; controller owns all input."}
    output = data / f"gtk-calibration-{os.getpid()}.json"
    require(not output.exists(), "Refusing to overwrite a calibration receipt")

    def write():
        status["monotonic_ns"] = time.monotonic_ns()
        status["caret"] = buffer.get_property("cursor-position")
        status["focus"] = view.has_focus()
        current = buffer.get_text(buffer.get_start_iter(), buffer.get_end_iter(), True)
        status["current_text_sha256"] = hashlib.sha256(current.encode()).hexdigest()
        selection = buffer.get_selection_bounds()
        status["selection"] = [it.get_offset() for it in selection]
        temporary = output.with_suffix(".tmp")
        temporary.write_text(json.dumps(status, indent=2) + "\n")
        temporary.chmod(0o600)
        temporary.replace(output)

    def key(_view, event):
        if len(status["key_events"]) < 512:
            status["key_events"].append({"monotonic_ns": time.monotonic_ns(),
                "type": "press" if event.type == Gdk.EventType.KEY_PRESS else "release",
                "keyval": event.keyval, "key_name": Gdk.keyval_name(event.keyval),
                "modifiers": int(event.state), "send_event": bool(event.send_event)})
        else:
            status["key_events_dropped"] += 1
        return False

    def tick():
        try:
            peer(Path(info["private_socket"]), info["nested_pid"])
        except Exception as error:
            status["guard_failure"] = type(error).__name__
            return stop()
        write()
        return True

    def stop(*_args):
        status["closed"] = True
        write()
        Gtk.main_quit()
        return False

    view.connect("key-press-event", key)
    view.connect("key-release-event", key)
    window.connect("destroy", stop)
    GLib.timeout_add(500, tick)
    GLib.timeout_add_seconds(args.seconds, stop)
    GLib.unix_signal_add(GLib.PRIORITY_DEFAULT, signal.SIGTERM, stop)
    GLib.unix_signal_add(GLib.PRIORITY_DEFAULT, signal.SIGINT, stop)
    window.show_all()
    view.grab_focus()
    write()
    print(json.dumps({"status": "calibration_ready", "pid": os.getpid(), "receipt": str(output)}), flush=True)
    try:
        Gtk.main()
    finally:
        status["closed"] = True
        write()
    if "guard_failure" in status:
        raise SystemExit(3)


if __name__ == "__main__":
    main()
