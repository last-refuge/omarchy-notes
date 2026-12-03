#!/usr/bin/env python3
"""Controller-invoked private FileChooser portal supervisor/observer. No input.

prepare writes scratch configuration only. run starts only two foreground
services on the attested private bus. monitor observes an explicitly owned app's
real frontend call, backend call and Request.Response; it never opens a picker.
"""
import argparse
import hashlib
import json
import os
from pathlib import Path
import queue
import signal
import subprocess
import sys
import time
from urllib.parse import unquote, urlparse
from private_services import app_identity, peer, require, session

FRONT = "org.freedesktop.portal.Desktop"
BACK = "org.freedesktop.impl.portal.desktop.gtk"
CONFIG = "[preferred]\ndefault=none\norg.freedesktop.impl.portal.FileChooser=gtk\n"


def environment(env):
    env = dict(env, GTK_USE_PORTAL="0", GDK_BACKEND="x11")
    os.environ.clear(); os.environ.update(env)
    from gi.repository import Gio, GLib
    bus = Gio.bus_get_sync(Gio.BusType.SESSION, None)
    return env, Gio, GLib, bus


def bus_call(bus, Gio, GLib, member, signature, values):
    return bus.call_sync("org.freedesktop.DBus", "/org/freedesktop/DBus", "org.freedesktop.DBus", member,
                         GLib.Variant(signature, values), None, Gio.DBusCallFlags.NO_AUTO_START, 3000, None).unpack()[0]


def owner(bus, Gio, GLib, name):
    if not bus_call(bus, Gio, GLib, "NameHasOwner", "(s)", (name,)): return None
    unique = bus_call(bus, Gio, GLib, "GetNameOwner", "(s)", (name,))
    return {"name": name, "unique": unique, "pid": bus_call(bus, Gio, GLib, "GetConnectionUnixProcessID", "(s)", (unique,))}


def write_json(path, value):
    path.write_text(json.dumps(value, indent=2) + "\n"); path.chmod(0o600)


def prepare(args, info, root, env):
    config = Path(env["XDG_CONFIG_HOME"]) / "xdg-desktop-portal/portals.conf"
    config.parent.mkdir(parents=True, exist_ok=True)
    require(not config.exists() or config.read_text() == CONFIG, "Different private portal configuration already exists")
    config.write_text(CONFIG); config.chmod(0o600)
    for executable in ("/usr/lib/xdg-desktop-portal", "/usr/lib/xdg-desktop-portal-gtk"):
        require(Path(executable).is_file(), "Required installed portal service is missing: " + executable)
    receipt = {"status": "prepared_only_no_service_started", "config": str(config), "config_sha256": hashlib.sha256(config.read_bytes()).hexdigest(),
               "run": [sys.executable, str(Path(__file__).resolve()), "--session-file", str(args.session_file.resolve()), "run"],
               "policy": "Private FileChooser=gtk only; all other portal backends disabled. No systemd activation, replace flag, host configuration or input."}
    write_json(args.session_file.parent / "portal-prepared.json", receipt); print(json.dumps(receipt, indent=2))


def run(args, info, root, env):
    config = Path(env["XDG_CONFIG_HOME"]) / "xdg-desktop-portal/portals.conf"
    require(config.read_text() == CONFIG, "Run prepare first; private FileChooser-only policy required")
    env, Gio, GLib, bus = environment(env)
    for name in (FRONT, BACK): require(owner(bus, Gio, GLib, name) is None, "Refusing to replace an existing private portal")
    output = args.session_file.parent / ("portal-" + str(os.getpid())); output.mkdir(mode=0o700)
    children = []; logs = []; stopped = False
    def stop(*_):
        nonlocal stopped
        stopped = True
    signal.signal(signal.SIGTERM, stop); signal.signal(signal.SIGINT, stop)
    try:
        identities = {}
        for label, executable, name, flags in (("gtk", "/usr/lib/xdg-desktop-portal-gtk", BACK, []), ("frontend", "/usr/lib/xdg-desktop-portal", FRONT, ["--verbose"])):
            log = (output / (label + ".log")).open("w"); logs.append(log)
            process = subprocess.Popen([executable, *flags], env=env, stdout=log, stderr=log, start_new_session=True); children.append((label, process))
            deadline = time.monotonic() + 15
            while time.monotonic() < deadline and not stopped:
                require(process.poll() is None, label + " portal exited; inspect its private log")
                found = owner(bus, Gio, GLib, name)
                if found:
                    require(found["pid"] == process.pid, "Portal bus owner does not match the owned foreground process")
                    identities[label] = found; break
                time.sleep(.05)
            require(label in identities, "Private portal startup timeout")
        version = bus.call_sync(FRONT, "/org/freedesktop/portal/desktop", "org.freedesktop.DBus.Properties", "Get",
                                GLib.Variant("(ss)", ("org.freedesktop.portal.FileChooser", "version")), None, Gio.DBusCallFlags.NO_AUTO_START, 3000, None).unpack()[0]
        receipt = {"status": "ready", "supervisor_pid": os.getpid(), "services": identities, "filechooser_version": version,
                   "session_file": str(args.session_file.resolve()), "private_root": str(root), "output": str(output), "config_sha256": hashlib.sha256(config.read_bytes()).hexdigest()}
        write_json(output / "ready.json", receipt); print("PRIVATE_PORTAL_READY " + str(output / "ready.json"), flush=True)
        deadline = time.monotonic() + args.seconds
        while not stopped and time.monotonic() < deadline and not (output / "STOP").exists():
            peer(Path(info["private_socket"]), info["nested_pid"])
            require(all(child.poll() is None for _, child in children), "An owned private portal exited")
            time.sleep(.2)
    finally:
        for _, child in reversed(children):
            if child.poll() is None:
                os.killpg(child.pid, signal.SIGTERM)
                try: child.wait(timeout=3)
                except subprocess.TimeoutExpired: os.killpg(child.pid, signal.SIGKILL); child.wait(timeout=3)
        for log in logs: log.close()
        write_json(output / "cleanup.json", [{"label": label, "pid": child.pid, "exit_code": child.returncode} for label, child in children])


def monitor(args, info, root, env):
    require(args.allowed_pid and args.portal_ready, "monitor requires --allowed-pid and --portal-ready")
    artifacts = Path(__file__).resolve().parents[2] / "artifacts"
    start = app_identity(args.allowed_pid, env, (root, artifacts.resolve()))
    ready = json.loads(args.portal_ready.read_text()); require(ready["private_root"] == str(root), "Portal receipt belongs to a different private desktop")
    env, Gio, GLib, bus = environment(env)
    for label, name in (("frontend", FRONT), ("gtk", BACK)):
        require(owner(bus, Gio, GLib, name) == ready["services"][label], "Portal bus identity changed")
    output = args.session_file.parent / ("portal-observe-" + str(os.getpid())); output.mkdir(mode=0o700)
    events = []; calls = {}; handles = set(); backend_handles = set(); complete = []; monitoring = False; loop = GLib.MainLoop()
    pending = queue.Queue(maxsize=128); candidate_senders = set(); queue_overflow = False
    deadline = time.monotonic() + args.seconds
    def append(value):
        if len(events) < 1000:
            value["monotonic_ns"] = time.monotonic_ns(); events.append(value)
            with (output / "events.jsonl").open("a") as stream: stream.write(json.dumps(value) + "\n")
        else: raise RuntimeError("Portal monitor event budget exceeded")
    def is_app(sender):
        return sender and bus_call(bus, Gio, GLib, "GetConnectionUnixProcessID", "(s)", (sender,)) == args.allowed_pid
    def process_message(message):
        try:
            interface, member, sender = message.get_interface(), message.get_member(), message.get_sender()
            body = message.get_body().unpack() if message.get_body() else ()
            if interface == "org.freedesktop.portal.FileChooser" and message.get_destination() in (FRONT, ready["services"]["frontend"]["unique"]) and member in ("OpenFile", "SaveFile", "SaveFiles") and is_app(sender):
                calls[(sender, message.get_serial())] = member
                append({"kind": "frontend_call", "sender": sender, "app_pid": args.allowed_pid, "member": member, "parent_window": body[0], "title": body[1]})
            elif message.get_message_type() == Gio.DBusMessageType.METHOD_RETURN and (message.get_destination(), message.get_reply_serial()) in calls:
                handle = str(body[0]); handles.add(handle); append({"kind": "request_handle", "path": handle})
            elif interface == "org.freedesktop.impl.portal.FileChooser" and sender == ready["services"]["frontend"]["unique"] and message.get_destination() in (BACK, ready["services"]["gtk"]["unique"]):
                handle = str(body[0])
                prefixes = ("/org/freedesktop/portal/desktop/request/" + app.lstrip(":").replace(".", "_") + "/" for app, _ in calls)
                if any(handle.startswith(prefix) for prefix in prefixes):
                    backend_handles.add(handle); append({"kind": "gtk_backend_call", "member": member, "path": handle, "backend_pid": ready["services"]["gtk"]["pid"]})
            elif interface == "org.freedesktop.portal.Request" and member == "Response" and sender == ready["services"]["frontend"]["unique"] and message.get_path() in handles:
                code, results = body; uris = results.get("uris", [])
                for uri in uris:
                    parsed = urlparse(uri); require(parsed.scheme == "file" and parsed.netloc in ("", "localhost"), "Non-local portal result refused")
                    selected = Path(unquote(parsed.path)).resolve(); require(selected.is_relative_to(root) or selected.is_relative_to(artifacts), "Portal result is outside owned scratch/artifacts")
                record = {"kind": "response", "path": message.get_path(), "code": code, "uris": uris, "backend_matched": message.get_path() in backend_handles}
                append(record); complete.append(record); loop.quit()
        except Exception as error:
            append({"kind": "collection_error", "error": str(error)}); loop.quit()

    def drain():
        nonlocal queue_overflow
        if queue_overflow:
            append({"kind": "queue_overflow", "error": "Bounded portal message queue overflowed"}); loop.quit(); return False
        for _ in range(128):
            try: message = pending.get_nowait()
            except queue.Empty: break
            process_message(message)
        return False

    def receive(connection, message, incoming, _):
        nonlocal queue_overflow
        if not incoming or not monitoring: return message
        # GDBus runs filters on a shared I/O worker. Never make a synchronous
        # D-Bus call, touch files, or wait for the main loop from this callback.
        # Candidate sender names only limit queue traffic; authorization still
        # happens in process_message on the main thread before anything is logged.
        interface = message.get_interface()
        relevant = interface in ("org.freedesktop.portal.FileChooser", "org.freedesktop.impl.portal.FileChooser", "org.freedesktop.portal.Request")
        if interface == "org.freedesktop.portal.FileChooser" and message.get_message_type() == Gio.DBusMessageType.METHOD_CALL:
            if message.get_sender() not in candidate_senders:
                if len(candidate_senders) < 64: candidate_senders.add(message.get_sender())
                else: queue_overflow = True
        if message.get_message_type() == Gio.DBusMessageType.METHOD_RETURN and message.get_destination() in candidate_senders:
            relevant = True
        if relevant:
            try: pending.put_nowait(message.copy())
            except queue.Full: queue_overflow = True
            GLib.idle_add(drain)
        return None
    # BecomeMonitor is confined to the already-attested private bus. A separate
    # control connection performs identity queries; this observer sends no UI requests.
    address = env["DBUS_SESSION_BUS_ADDRESS"]
    observer = Gio.DBusConnection.new_for_address_sync(address, Gio.DBusConnectionFlags.AUTHENTICATION_CLIENT | Gio.DBusConnectionFlags.MESSAGE_BUS_CONNECTION, None, None)
    observer.add_filter(receive, None)
    rules = ["interface='org.freedesktop.portal.FileChooser'", "interface='org.freedesktop.impl.portal.FileChooser'", "interface='org.freedesktop.portal.Request'", "type='method_return'"]
    observer.call_sync("org.freedesktop.DBus", "/org/freedesktop/DBus", "org.freedesktop.DBus.Monitoring", "BecomeMonitor", GLib.Variant("(asu)", (rules, 0)), None, Gio.DBusCallFlags.NONE, 3000, None)
    monitoring = True
    def check():
        try:
            require(app_identity(args.allowed_pid, env, (root, artifacts.resolve())) == start, "Application PID changed")
            peer(Path(info["private_socket"]), info["nested_pid"])
            if time.monotonic() < deadline: return True
        except Exception as error: append({"kind": "guard_failure", "error": str(error)})
        loop.quit(); return False
    GLib.timeout_add(250, check)
    print("PRIVATE_PORTAL_MONITOR_READY " + str(output), flush=True)
    loop.run(); observer.close_sync(None)
    passed = bool(complete and not any(e["kind"] in ("collection_error", "guard_failure", "queue_overflow") for e in events) and complete[-1]["backend_matched"] and complete[-1]["code"] == (1 if args.expect == "cancel" else 0) and (args.expect == "cancel" or complete[-1]["uris"]))
    result = {"status": "passed" if passed else "failed", "app_pid": args.allowed_pid, "services": ready["services"], "events": events,
              "scope": "Actual app frontend FileChooser -> owned GTK portal backend -> matched Response. File publication/content must be checked separately by the controller."}
    write_json(output / "result.json", result); print(json.dumps(result, indent=2)); require(passed, "Actual private portal workflow did not complete as expected")


def main():
    parser = argparse.ArgumentParser(description=__doc__); parser.add_argument("--session-file", type=Path, required=True)
    parser.add_argument("command", choices=("prepare", "run", "monitor")); parser.add_argument("--allowed-pid", type=int)
    parser.add_argument("--portal-ready", type=Path); parser.add_argument("--seconds", type=int, default=180); parser.add_argument("--expect", choices=("success", "cancel"), default="success")
    args = parser.parse_args(); require(__debug__ and 1 <= args.seconds <= 900, "Use normal Python and a bounded duration")
    info, root, env = session(args.session_file)
    {"prepare": prepare, "run": run, "monitor": monitor}[args.command](args, info, root, env)


if __name__ == "__main__": main()
