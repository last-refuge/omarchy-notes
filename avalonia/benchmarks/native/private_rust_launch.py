#!/usr/bin/env python3
"""Plan by default; --run launches only the frozen copied Rust in private scratch.

GPUI uses the private X11 display. Its rich clipboard receives a separately
attested inherited Wayland fd before platform initialization. No source patch,
socket alias, overlay, GUI input, host profile or supporting service is started.
The foreground supervisor records and owns only its app child for cleanup.
"""
import argparse
import hashlib
import json
import os
from pathlib import Path
import signal
import socket
import sqlite3
import struct
import subprocess
import time
import uuid
from private_services import app_identity, peer, require, session

REPO = Path(__file__).resolve().parents[3]
ARTIFACTS = REPO / "avalonia/artifacts"
REFERENCE = ARTIFACTS / "native-parity/rust-reference/omarchy-notes-rust"
FROZEN_REVISION = "248c22716dd0cf6fdf0940e8fc0b68b254821aa9"
# The installed 1.1.0 reference, also recorded in the committed build evidence.
FROZEN_SHA256 = "7ccc40b5786e58689562870b842c5ae418f0d50e6a2ddc4f0e7b8f6efa6c2c0a"


def digest(path):
    result = hashlib.sha256()
    with path.open("rb") as stream:
        for chunk in iter(lambda: stream.read(1024 * 1024), b""): result.update(chunk)
    return result.hexdigest()


def validate_reference(path, artifacts=ARTIFACTS, expected_sha=FROZEN_SHA256):
    path = path.resolve(strict=True)
    require(path.is_relative_to(artifacts.resolve()) and path.name == "omarchy-notes-rust", "Only the copied reference under Avalonia artifacts is allowed")
    require(path.stat().st_uid == os.getuid() and os.access(path, os.X_OK), "Copied reference owner/executable mode is invalid")
    require((path.parent / "SOURCE_REVISION").read_text().strip() == FROZEN_REVISION, "Reference source revision is not the frozen Rust 1.1.0 revision")
    require(digest(path) == expected_sha, "Reference executable hash does not match the frozen copied binary")
    return path


def validate_library(library, note, root):
    library = library.resolve(strict=True); directory = root / "clipboard-interop"
    require(directory.resolve(strict=True).is_relative_to(root.resolve()) and library.is_relative_to(directory.resolve()), "Prepared library resolves outside the owned scratch root")
    require(library in ((directory / "rust-source").resolve(), (directory / "rust-target").resolve()), "Only prepared private Rust source/target libraries are allowed")
    manifest = json.loads((directory / "prepared.json").read_text()); item = manifest["libraries"][library.name]
    require(Path(item["path"]).resolve() == library and item["note_id"] == note, "Library/note identity does not match its prepared receipt")
    with sqlite3.connect(f"file:{library / 'library.sqlite3'}?mode=ro", uri=True) as db:
        require(db.execute("SELECT 1 FROM notes WHERE id=? AND deleted_at IS NULL", (note,)).fetchone(), "Prepared target note is unavailable")
    return library


def existing_owner(library):
    """No command contents are logged; only matching private-profile PIDs return."""
    result = []
    for path in Path("/proc").glob("[0-9]*/cmdline"):
        try:
            if path.parent.stat().st_uid != os.getuid(): continue
            values = path.read_bytes().decode().split("\0")
            profile = next((x.split("=", 1)[1] for x in values if x.startswith("--data-dir=")), None)
            if "--data-dir" in values: profile = values[values.index("--data-dir") + 1]
            if profile and Path(profile).resolve() == library: result.append(int(path.parent.name))
        except (OSError, UnicodeError, IndexError): continue
    return result


def plan(args):
    return {"plan_only": True, "command": [str(args.reference.resolve()), "--data-dir", str(args.library.resolve()), "--note", args.note],
            "reference_revision": FROZEN_REVISION, "required_reference_sha256": FROZEN_SHA256,
            "checks_before_launch": ["private compositor and session bus peer PID/UID", "copied reference path/revision/SHA-256", "prepared scratch library/note", "no existing profile owner", "inherited Wayland fd peer PID/UID"],
            "route": "Unset WAYLAND_DISPLAY; pass attested connected fd through WAYLAND_SOCKET. Clipboard initializes first; GPUI then selects private DISPLAY/X11.",
            "cleanup": "Foreground supervisor records child PID/starttime, waits for controller's normal app close, and closes only that child if the supervisor is stopped.",
            "note": "Nothing launched or connected. Use --run only during the coordinated native slot."}


def run(args):
    info, root, env = session(args.session_file)
    reference = validate_reference(args.reference); library = validate_library(args.library, args.note, root)
    require(not existing_owner(library), "This prepared library already has an app owner; close/reap it before relaunching")
    output = args.session_file.parent / ("rust-fd-launch-" + str(os.getpid())); output.mkdir(mode=0o700)
    def receipt(name, data):
        path = output / name; path.write_text(json.dumps(data, indent=2) + "\n"); path.chmod(0o600)
    child = None; stop = False; start = None; error = None
    def request_stop(*_):
        nonlocal stop
        stop = True
    signal.signal(signal.SIGTERM, request_stop); signal.signal(signal.SIGINT, request_stop)
    try:
        with socket.socket(socket.AF_UNIX, socket.SOCK_STREAM) as stream:
            stream.connect(info["private_socket"])
            compositor_pid, uid, gid = struct.unpack("3i", stream.getsockopt(socket.SOL_SOCKET, socket.SO_PEERCRED, 12))
            require(compositor_pid == info["nested_pid"] and uid == os.getuid(), "Inherited Wayland connection peer is not the owned compositor")
            child_env = dict(env); child_env.pop("WAYLAND_DISPLAY", None); child_env.pop("WAYLAND_SOCKET", None)
            child_env["WAYLAND_SOCKET"] = str(stream.fileno())
            with (output / "app.log").open("w") as log:
                child = subprocess.Popen([str(reference), "--data-dir", str(library), "--note", args.note], env=child_env,
                                         pass_fds=(stream.fileno(),), stdout=log, stderr=log, start_new_session=True)
        # The parent closes its fd above; the clipboard thread owns the inherited
        # child fd, consumes WAYLAND_SOCKET and sets CLOEXEC before GPUI starts.
        deadline = time.monotonic() + 30; mapped = None
        while not stop and time.monotonic() < deadline:
            require(child.poll() is None, "Reference exited before a private X11 window appeared; inspect app.log")
            start = app_identity(child.pid, child_env, (root, ARTIFACTS.resolve()))
            require(Path(f"/proc/{child.pid}/exe").resolve() == reference, "Launched executable identity changed")
            windows = subprocess.run(["hyprctl", "-j", "clients"], env=env, capture_output=True, text=True, timeout=3, check=True)
            mapped = next((x for x in json.loads(windows.stdout) if x.get("pid") == child.pid and x.get("mapped") and x.get("xwayland")), None)
            if mapped: break
            time.sleep(.1)
        require(mapped is not None and start is not None, "No owned XWayland window was attested")
        value = {"status": "ready", "supervisor_pid": os.getpid(), "app_pid": child.pid, "app_starttime": start,
                 "reference": str(reference), "reference_sha256": FROZEN_SHA256, "source_revision": FROZEN_REVISION,
                 "library": str(library), "note_id": args.note, "private_root": str(root), "session_bus_pid": info["bus_pid"],
                 "connected_wayland_peer": {"pid": compositor_pid, "uid": uid, "gid": gid, "socket": info["private_socket"]},
                 "ui_backend": "X11/XWayland", "rich_clipboard_backend": "inherited private Wayland WLR fd", "window_address": mapped["address"],
                 "limits": "This is a mixed-backend test route. Launch readiness alone is not rich clipboard interoperability proof. Controller owns all input and must save before cleanup."}
        receipt("ready.json", value); print("PRIVATE_RUST_FD_READY " + str(output / "ready.json"), flush=True)
        while child.poll() is None and not stop:
            peer(Path(info["private_socket"]), info["nested_pid"])
            require(app_identity(child.pid, child_env, (root, ARTIFACTS.resolve())) == start, "Owned app PID identity changed")
            time.sleep(.2)
    except Exception as caught:
        error = f"{type(caught).__name__}: {caught}"
        raise
    finally:
        if child is not None and child.poll() is None:
            # A direct unreaped child cannot have its PID recycled. Never signal
            # by process name, library wildcard, driver PID or another app.
            os.killpg(child.pid, signal.SIGTERM)
            try: child.wait(timeout=5)
            except subprocess.TimeoutExpired: os.killpg(child.pid, signal.SIGKILL); child.wait(timeout=5)
        receipt("cleanup.json", {"app_pid": child.pid if child else None, "app_starttime": start, "exit_code": child.returncode if child else None,
                                 "controller_requested_stop": stop, "error": error, "scope": "Only this supervisor's app child's private process group was owned/signalled."})


def main():
    parser = argparse.ArgumentParser(description=__doc__); parser.add_argument("--run", action="store_true")
    parser.add_argument("--session-file", type=Path, required=True); parser.add_argument("--library", type=Path, required=True)
    parser.add_argument("--note", required=True); parser.add_argument("--reference", type=Path, default=REFERENCE)
    args = parser.parse_args(); require(__debug__, "Use normal Python for identity guards")
    require(str(uuid.UUID(args.note)) == args.note, "Use a canonical prepared note UUID")
    if not args.run: print(json.dumps(plan(args), indent=2)); return
    run(args)


if __name__ == "__main__": main()
