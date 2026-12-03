#!/usr/bin/env python3
"""Opt-in services for the controller-owned private desktop; never sends input.

prepare writes only private configuration and an invocation receipt. The two run
commands are deliberately foreground processes for the controller to own/stop.
Orca keeps its actual event/generation path but has no speech/sound transport.
"""
import argparse
import hashlib
import json
import os
from pathlib import Path
import re
import runpy
import socket
import struct
import sys
import time
from urllib.parse import unquote


def require(condition, message):
    if not condition:
        raise RuntimeError(message)


def peer(path, pid):
    with socket.socket(socket.AF_UNIX, socket.SOCK_STREAM) as stream:
        stream.connect(str(path))
        actual, uid, _ = struct.unpack("3i", stream.getsockopt(socket.SOL_SOCKET, socket.SO_PEERCRED, 12))
    require(actual == pid and uid == os.getuid(), "Private socket peer identity changed")


def session(path):
    info = json.loads(path.read_text())
    root = Path(info["root"]).resolve(strict=True)
    require(root.name.startswith("nava-") and root.parent == Path("/tmp"), "Expected the owned nava scratch session")
    require(root.stat().st_uid == os.getuid() and root.stat().st_mode & 0o077 == 0, "Private root ownership/mode invalid")
    env = dict(info["environment"])
    for name in ("XDG_RUNTIME_DIR", "XDG_CONFIG_HOME", "XDG_DATA_HOME", "XDG_CACHE_HOME", "XDG_STATE_HOME"):
        require(Path(env[name]).resolve().is_relative_to(root), name + " is not private")
    wayland = Path(info["private_socket"]).resolve(strict=True)
    require(wayland.is_relative_to(root) and str(wayland) != info["host_socket"], "Host Wayland socket refused")
    peer(wayland, info["nested_pid"])
    address = env["DBUS_SESSION_BUS_ADDRESS"]
    match = re.fullmatch(r"unix:path=([^,;]+)(?:,guid=[0-9a-f]+)?", address)
    require(match is not None, "Expected a single private path-addressed session bus")
    bus_path = Path(unquote(match[1])).resolve(strict=True)
    require(bus_path.is_relative_to(root), "Host session bus refused")
    peer(bus_path, info["bus_pid"])
    require(env["DISPLAY"] == info["private_display"] and env["DISPLAY"] != info["host_display"], "Host X11 display refused")
    for name in ("DBUS_STARTER_ADDRESS", "DBUS_STARTER_BUS_TYPE", "AT_SPI_BUS_ADDRESS", "PULSE_COOKIE", "SSH_AUTH_SOCK", "NOTIFY_SOCKET"):
        env.pop(name, None)
    home = root / "silent-home"
    home.mkdir(mode=0o700, exist_ok=True)
    env.update(HOME=str(home), GSETTINGS_BACKEND="memory", NO_AT_BRIDGE="0",
               PULSE_SERVER="unix:" + str(root / "no-audio-pulse"),
               PIPEWIRE_REMOTE=str(root / "no-audio-pipewire"),
               SPEECHD_ADDRESS="unix_socket:" + str(root / "no-speechd"),
               XMODIFIERS="@im=fcitx", QT_IM_MODULE="fcitx", GTK_IM_MODULE="fcitx",
               IBUS_ADDRESS=address)
    return info, root, env


def app_identity(pid, env, private_roots):
    raw = Path(f"/proc/{pid}/environ").read_bytes().split(b"\0")
    actual = dict(part.split(b"=", 1) for part in raw if b"=" in part)
    require(actual.get(b"DBUS_SESSION_BUS_ADDRESS") == env["DBUS_SESSION_BUS_ADDRESS"].encode(), "Application is not on the owned bus")
    require(actual.get(b"DISPLAY") == env["DISPLAY"].encode(), "Application is not on the owned display")
    require(Path(f"/proc/{pid}").stat().st_uid == os.getuid(), "Application UID mismatch")
    command = Path(f"/proc/{pid}/cmdline").read_bytes().decode().split("\0")
    profile = next((part.split("=", 1)[1] for part in command if part.startswith("--data-dir=")), None)
    if "--data-dir" in command:
        profile = command[command.index("--data-dir") + 1]
    require(profile is not None, "Application must use an explicit synthetic --data-dir")
    profile_path = Path(profile).resolve(strict=True)
    require(any(profile_path.is_relative_to(base) for base in private_roots), "Application profile is not in private scratch/artifacts")
    return Path(f"/proc/{pid}/stat").read_text().rsplit(")", 1)[1].split()[19]


def prepare(args, info, root, env):
    require(Path("/usr/share/fcitx5/inputmethod/pinyin.conf").is_file(), "Pinyin engine is not installed")
    profile = Path(env["XDG_CONFIG_HOME"]) / "fcitx5/profile"
    profile.parent.mkdir(parents=True, exist_ok=True)
    content = """[Groups/0]
Name=Private Notes QA
Default Layout=us
DefaultIM=pinyin
[Groups/0/Items/0]
Name=keyboard-us
[Groups/0/Items/1]
Name=pinyin
[GroupOrder]
0=Private Notes QA
"""
    require(not profile.exists() or profile.read_text() == content, "Refusing to replace a different private Fcitx profile")
    profile.write_text(content)
    profile.chmod(0o600)
    command = [sys.executable, str(Path(__file__).resolve()), "--session-file", str(args.session_file.resolve())]
    receipt = {"status": "prepared_only_no_process_started", "private_root": str(root),
               "nested_pid": info["nested_pid"], "bus_pid": info["bus_pid"],
               "profile": str(profile), "profile_sha256": hashlib.sha256(profile.read_bytes()).hexdigest(),
               "fcitx_command": command + ["run-fcitx"],
               "orca_command_template": command + ["run-orca", "--allowed-pid", "OWNED_APP_PID"],
               "application_environment_overlay": {key: env[key] for key in ("XMODIFIERS", "QT_IM_MODULE", "GTK_IM_MODULE", "IBUS_ADDRESS")},
               "limits": "Silent generated utterances are diagnostic evidence, not human audible screen-reader acceptance. Controller owns process lifetime and all input."}
    output = args.session_file.parent / "private-services-prepared.json"
    output.write_text(json.dumps(receipt, indent=2) + "\n")
    output.chmod(0o600)
    print(json.dumps(receipt, indent=2))


def run_orca(args, info, root, env):
    require(args.allowed_pid is not None and args.allowed_pid > 1, "An owned application PID is required")
    artifacts = Path(__file__).resolve().parents[2] / "artifacts"
    private_roots = (root, artifacts.resolve())
    started = app_identity(args.allowed_pid, env, private_roots)
    # libatspi 2.62.2 chooses its direct X11 device only in the absence of
    # WAYLAND_DISPLAY. The app and compositor environment remain unchanged.
    # session() has already attested this process's DISPLAY/bus/socket namespace.
    if args.keyboard_backend == "x11":
        env = dict(env)
        env.pop("WAYLAND_DISPLAY", None)
        env.pop("ATSPI_USE_LEGACY_DEVICE", None)
        env.pop("ATSPI_USE_A11Y_MANAGER_DEVICE", None)
    os.environ.clear()
    os.environ.update(env)
    # Import before executing the engine. These modules do not open a speech
    # transport; that is exclusively SpeechManager._init_server below.
    from orca import debug, speech_manager, sound, speech_presenter, speech_generator, focus_manager, braille_presenter, event_manager, input_event_manager, ax_device_manager, orca as engine
    from orca.ax_object import AXObject
    from orca.ax_utilities_event import AXUtilitiesEvent
    from gi.repository import GLib, Atspi

    speech_manager.SPEECH_FACTORY_MODULES.clear()
    speech_manager.SpeechManager._init_server = lambda self: setattr(self, "_server", None)
    speech_manager.SpeechManager._init_server_from_module = staticmethod(lambda *args, **kwargs: None)
    speech_manager.SpeechManager.get_speech_is_enabled = lambda self: True
    speech_manager.SpeechManager.get_speech_is_muted = lambda self: False
    sound.Player.init = lambda self: None
    sound.Player.play = lambda self, *args, **kwargs: None
    braille_presenter.BraillePresenter.init_braille = lambda self: None
    # No unfiltered engine debug file: it can contain text from other private
    # services. Only the exact supplied app PID may write generated strings.
    debug.debugLevel = debug.LEVEL_OFF
    log_path = args.session_file.parent / f"orca-generated-{args.allowed_pid}-{os.getpid()}.jsonl"
    fd = os.open(log_path, os.O_WRONLY | os.O_CREAT | os.O_EXCL, 0o600)
    log = os.fdopen(fd, "w", buffering=1)
    count = 0
    status_path = log_path.with_suffix(".status.json")
    status = {"orca_pid": os.getpid(), "app_pid": args.allowed_pid, "engine_activated": False,
              "object_events": 0, "owned_object_events": 0, "presentation_calls": 0,
              "owned_presentations": 0, "filtered_presentations": 0, "generated_object_calls": 0,
              "utterances_recorded": 0, "audio_transport": "disabled",
              "keyboard_events": 0, "owned_keyboard_events": 0, "filtered_keyboard_events": 0,
              "diagnostic_rows": 0, "diagnostic_rows_dropped": 0, "diagnostic_errors": 0,
              "keyboard_backend_requested": args.keyboard_backend,
              "orca_wayland_display_set": "WAYLAND_DISPLAY" in os.environ,
              "orca_x11_display": os.environ["DISPLAY"]}

    def diagnostic(kind, **fields):
        # Logs only the allowed app's events/keys. Bounded diagnostic output never
        # changes Orca's focus, input cause, event filtering or presentation logic.
        if status["diagnostic_rows"] >= 10000:
            status["diagnostic_rows_dropped"] += 1
            return
        status["diagnostic_rows"] += 1
        log.write(json.dumps({"monotonic_ns": time.monotonic_ns(), "kind": kind,
                              "pid": args.allowed_pid, **fields}, ensure_ascii=False) + "\n")

    def describe_owned(obj):
        if obj is None or AXObject.get_process_id(obj) != args.allowed_pid:
            return None
        states = Atspi.Accessible.get_state_set(obj)
        return {"object_key": hash(obj), "role": int(AXObject.get_role(obj)),
                "name": AXObject.get_name(obj), "focused": states.contains(Atspi.StateType.FOCUSED),
                "editable": states.contains(Atspi.StateType.EDITABLE),
                "multiline": states.contains(Atspi.StateType.MULTI_LINE)}

    def write_status():
        focus = focus_manager.get_manager().get_locus_of_focus()
        status["focus_pid"] = AXObject.get_process_id(focus) if focus is not None else None
        devices = ax_device_manager.get_manager()
        device = devices._device
        status["atspi_device_type"] = device.__gtype__.name if device is not None else None
        status["keyboard_watcher_ids"] = [devices._key_pressed_id, devices._key_released_id]
        if device is not None:
            status["last_live_atspi_device_type"] = device.__gtype__.name
            status["last_live_keyboard_watcher_ids"] = [devices._key_pressed_id, devices._key_released_id]
        status["utterances_recorded"] = count
        status["monotonic_ns"] = time.monotonic_ns()
        temporary = status_path.with_suffix(".tmp")
        temporary.write_text(json.dumps(status, indent=2) + "\n")
        temporary.chmod(0o600)
        temporary.replace(status_path)

    original_activate = engine._activate_services
    def activate():
        result = original_activate()
        status["engine_activated"] = True
        write_status()
        print("SILENT_ORCA_ENGINE_ACTIVATED", flush=True)
        return result
    engine._activate_services = activate
    original_enqueue = event_manager.EventManager._enqueue_object_event
    def enqueue(self, event):
        status["object_events"] += 1
        if AXObject.get_process_id(event.source) == args.allowed_pid:
            status["owned_object_events"] += 1
            status["last_owned_event_type"] = event.type
            try:
                focus = focus_manager.get_manager().get_locus_of_focus()
                diagnostic("owned_object_event", type=event.type, detail1=event.detail1, detail2=event.detail2,
                           source=describe_owned(event.source), locus=describe_owned(focus),
                           source_is_locus=event.source == focus)
            except Exception as error:
                status["diagnostic_errors"] += 1
                diagnostic("diagnostic_error", stage="object_event", error=type(error).__name__)
        return original_enqueue(self, event)
    event_manager.EventManager._enqueue_object_event = enqueue
    # The module constructs its singleton/listener during import, binding the
    # old method. Replace that not-yet-registered listener before activation so
    # the counters observe the real callback rather than a later class lookup.
    events = event_manager.get_manager()
    require(not events._script_listener_counts, "Event listener already registered before silent instrumentation")
    events._listener = Atspi.EventListener.new(events._enqueue_object_event)

    original_keyboard = input_event_manager.InputEventManager.process_keyboard_event
    def keyboard(self, device, pressed, keycode, keysym, modifiers, text):
        status["keyboard_events"] += 1
        result = original_keyboard(self, device, pressed, keycode, keysym, modifiers, text)
        focus = focus_manager.get_manager().get_locus_of_focus()
        if focus is not None and AXObject.get_process_id(focus) == args.allowed_pid:
            status["owned_keyboard_events"] += 1
            try:
                diagnostic("owned_keyboard_event", pressed=pressed, keycode=keycode, keysym=keysym,
                           modifiers=modifiers, text=text, processed=result, locus=describe_owned(focus))
            except Exception as error:
                status["diagnostic_errors"] += 1
                diagnostic("diagnostic_error", stage="keyboard_event", error=type(error).__name__)
        else:
            status["filtered_keyboard_events"] += 1
        return result
    input_event_manager.InputEventManager.process_keyboard_event = keyboard

    original_reason = AXUtilitiesEvent.get_text_event_reason
    def text_reason(event):
        result = original_reason(event)
        if AXObject.get_process_id(event.source) == args.allowed_pid:
            diagnostic("owned_text_event_reason", type=event.type, detail1=event.detail1, reason=str(result))
        return result
    AXUtilitiesEvent.get_text_event_reason = staticmethod(text_reason)

    def record(kind, obj, text):
        nonlocal count
        status["presentation_calls"] += 1
        if obj is None:
            obj = focus_manager.get_manager().get_locus_of_focus()
        if obj is None or AXObject.get_process_id(obj) != args.allowed_pid:
            status["filtered_presentations"] += 1
            return
        status["owned_presentations"] += 1
        if count >= 10000:
            return
        count += 1
        log.write(json.dumps({"monotonic_ns": time.monotonic_ns(), "kind": kind,
                              "pid": args.allowed_pid, "text": text}, ensure_ascii=False) + "\n")

    original_process = speech_presenter.SpeechPresenter._process_speech_output
    def process(self, text, obj=None):
        result = original_process(self, text, obj)
        record("processed_utterance", obj, result[0])
        return result
    speech_presenter.SpeechPresenter._process_speech_output = process
    original_generate = speech_generator.SpeechGenerator.generate_speech
    def generate(self, obj, *args, **kwargs):
        status["generated_object_calls"] += 1
        result = original_generate(self, obj, *args, **kwargs)
        def strings(value):
            if isinstance(value, str):
                return [value]
            if isinstance(value, list):
                return [part for item in value for part in strings(item)]
            return []
        record("generated_object", obj, strings(result))
        return result
    speech_generator.SpeechGenerator.generate_speech = generate

    def guard():
        require(app_identity(args.allowed_pid, env, private_roots) == started, "Owned application PID changed")
        peer(Path(info["private_socket"]), info["nested_pid"])
        require(speech_manager.get_manager().get_server() is None, "Audio transport unexpectedly initialized")
        require(not any(name.startswith(("speechd", "orca.speechdispatcherfactory", "orca.spiel")) for name in sys.modules), "Speech backend unexpectedly imported")
        return True
    def check_guard():
        try:
            return guard()
        except Exception as error:
            log.write(json.dumps({"kind": "guard_failure", "error": str(error)}) + "\n")
            log.flush()
            os._exit(3)
        finally:
            write_status()
    GLib.timeout_add(500, check_guard)
    GLib.timeout_add_seconds(args.seconds, lambda: os.kill(os.getpid(), 15) or False)
    print(f"SILENT_ORCA_STARTING pid={os.getpid()} app={args.allowed_pid} log={log_path} limit_seconds={args.seconds}", flush=True)
    sys.argv = ["orca"]
    try:
        runpy.run_path("/usr/bin/orca", run_name="__main__")
    finally:
        status["engine_stopped"] = True
        write_status()
        log.close()


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--session-file", type=Path, required=True)
    parser.add_argument("command", choices=("prepare", "run-orca", "run-fcitx"))
    parser.add_argument("--allowed-pid", type=int)
    parser.add_argument("--seconds", type=int, default=120)
    parser.add_argument("--keyboard-backend", choices=("auto", "x11"), default="auto",
                        help="Orca only: select libatspi's direct X11 watcher on the attested private display")
    args = parser.parse_args()
    require(__debug__, "Do not use optimized Python for private-session guards")
    require(1 <= args.seconds <= 600, "Duration must be 1..600 seconds")
    require(args.keyboard_backend == "auto" or args.command == "run-orca", "Keyboard backend is only valid for run-orca")
    info, root, env = session(args.session_file)
    if args.command == "prepare":
        prepare(args, info, root, env)
    elif args.command == "run-orca":
        run_orca(args, info, root, env)
    else:
        require((Path(env["XDG_CONFIG_HOME"]) / "fcitx5/profile").is_file(), "Run prepare first")
        # Explicitly retain ibusfrontend+xcb+xim; unlike the old Wayland-only
        # fixture those are required by this native X11 comparison. Never -r.
        os.execvpe("fcitx5", ["fcitx5", "-D", "--disable=all", "--enable=dbus,dbusfrontend,ibusfrontend,xcb,xim,pinyin,pinyinhelper,keyboard,classicui,punctuation,unicode,chttrans", "--verbose=default=4"], env)


if __name__ == "__main__":
    main()
