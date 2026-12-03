#!/usr/bin/env python3
"""Prepare synthetic libraries; attest a controller-copied rich offer and paste.

Never writes the clipboard, starts applications, or sends input. All clipboard
reads require an attested private compositor and explicitly owned focused app.
"""
import argparse
import base64
import copy
import hashlib
import json
import os
from pathlib import Path
import selectors
import signal
import sqlite3
import subprocess
import time
import uuid
from private_services import app_identity, require, session

MIME = "application/x-omarchy-notes-fragment+json"
MAXIMUM = 48 * 1024 * 1024
ASSET_LIMIT = 32 * 1024 * 1024
REPO = Path(__file__).resolve().parents[3]
IMAGE = "bdec1de53e3c856d6973c7324a5d719d6f6169e01a6f75ae3b4453f419d625e2"
PDF = "d7449961543b028f75a5778a6cbcfb8d3b7ea2dfe66da1efc60d9747f4fc4803"
SOURCE_NOTE = "d3f14be2-bd3d-49a7-b046-4c7c71f464f8"
ATTACHMENT = "38f6d2f5-f68a-44ae-933c-2deb5e79b280"


def digest(data): return hashlib.sha256(data).hexdigest()
def write_json(path, value):
    path.write_text(json.dumps(value, indent=2, ensure_ascii=False) + "\n"); path.chmod(0o600)


def block(text="", kind="paragraph", **extra):
    return {"id": str(uuid.uuid4()), "type": kind, "spans": [{"text": text}], **extra}


def fixture_document():
    marked = block(); marked["future-block"] = {"retain": [17, True]}
    marked["spans"] = [{"text": "BOLD é 日本語 ", "marks": ["bold", "italic"], "future-span": {"retain": True}}, {"text": "safe link", "href": "https://example.invalid/private-clipboard"}]
    return {"schema": 1, "blocks": [block("Private cross-stack clipboard", "heading", level=2), marked,
        block("Keep the checked item", "list", list="check", indent=0, checked=True),
        {"id": str(uuid.uuid4()), "type": "table", "rows": 2, "columns": 2, "future-table": "preserve", "cells": [
            {"row": 0, "col": 0, "colSpan": 2, "blocks": [block("Merged heading")]},
            {"row": 1, "col": 0, "blocks": [block("Left cell")]}, {"row": 1, "col": 1, "blocks": [block("Right cell")]}]},
        {"id": str(uuid.uuid4()), "type": "paragraph", "spans": [{"image": IMAGE, "alt": "Owned fixture chart", "width": 200, "height": 90, "future-image": "retain"}]},
        {"id": str(uuid.uuid4()), "type": "paragraph", "spans": [{"text": "Owned PDF: "}, {"attachment": ATTACHMENT, "future-file": "retain"}]}]}


def leaves(document):
    for item in document["blocks"]:
        if item["type"] == "table":
            for cell in item["cells"]: yield from leaves(cell)
        else: yield item


def plain(document): return "\n".join("".join(s.get("text", "\ufffc") for s in b.get("spans", [])) for b in leaves(document))


def prepare(args, info, root, env):
    directory = root / "clipboard-interop"; require(not directory.exists(), "Clipboard fixtures already exist; preserve their receipt")
    directory.mkdir(mode=0o700); source = REPO / "avalonia/fixtures/qt-v1"
    require(source.is_dir(), "Checked-in isolated Qt compatibility fixture missing")
    document = fixture_document(); write_json(directory / "expected-document.json", document)
    result = {"status": "prepared_only_no_app_or_clipboard_access", "directory": str(directory), "expected_document": str(directory / "expected-document.json"), "libraries": {}}
    for name in ("rust-source", "avalonia-source", "rust-target", "avalonia-target"):
        target = directory / name; target.mkdir()
        selected_document = copy.deepcopy(document)
        if name.endswith("source"):
            selected_document["blocks"][0]["spans"][0]["text"] = "Private " + name + " clipboard " + uuid.uuid4().hex
        with sqlite3.connect(f"file:{source / 'library.sqlite3'}?mode=ro&immutable=1", uri=True) as original, sqlite3.connect(target / "library.sqlite3") as db:
            original.backup(db); db.execute("PRAGMA foreign_keys=ON")
            if name.endswith("source"):
                import shutil
                shutil.copytree(source / "blobs", target / "blobs")
                db.execute("UPDATE notes SET deleted_at=1 WHERE id<>?", (SOURCE_NOTE,))
                revision = db.execute("SELECT revision FROM notes WHERE id=?", (SOURCE_NOTE,)).fetchone()[0] + 1
                now = int(time.time() * 1000); body = json.dumps(selected_document)
                db.execute("UPDATE notes SET title=?,snippet=?,plain_text=?,body=?,body_schema=1,has_attachments=1,has_checklist=1,deleted_at=NULL,revision=?,updated_at=? WHERE id=?", (selected_document["blocks"][0]["spans"][0]["text"], plain(selected_document)[:120], plain(selected_document), body, revision, now, SOURCE_NOTE))
                db.execute("INSERT INTO note_revisions(note_id,revision,body,body_schema,created_at) VALUES(?,?,?,?,?)", (SOURCE_NOTE, revision, body, 1, now)); note = SOURCE_NOTE
            else:
                db.execute("DELETE FROM notes"); db.execute("DELETE FROM blobs")
                note = str(uuid.uuid4()); body = json.dumps({"schema": 1, "blocks": [block()]}); now = int(time.time() * 1000)
                db.execute("INSERT INTO notes(id,title,snippet,plain_text,body,body_schema,has_attachments,has_checklist,pinned,created_at,updated_at,revision) VALUES(?,?,?,?,?,1,0,0,0,?,?,1)", (note, "Untitled", "", "", body, now, now))
                db.execute("INSERT INTO note_revisions(note_id,revision,body,body_schema,created_at) VALUES(?,1,?,1,?)", (note, body, now))
            db.commit(); require(db.execute("PRAGMA foreign_key_check").fetchall() == [], "Prepared fixture has invalid foreign keys")
        result["libraries"][name] = {"path": str(target), "note_id": note, "database_sha256_before_launch": digest((target / "library.sqlite3").read_bytes())}
        if name.endswith("source"):
            expected_path = directory / ("expected-document-" + name + ".json")
            write_json(expected_path, selected_document); result["libraries"][name]["expected_document"] = str(expected_path)
    write_json(directory / "prepared.json", result); print(json.dumps(result, indent=2))


def seed_rust_nonce(args, info, root, env):
    """Upgrade a prepared, still-unopened Rust source without touching an open C# source."""
    directory = root / "clipboard-interop"; manifest_path = directory / "prepared.json"; manifest = json.loads(manifest_path.read_text())
    library = directory / "rust-source"; database = library / "library.sqlite3"
    require(Path(manifest["libraries"]["rust-source"]["path"]).resolve() == library.resolve(), "Prepared Rust source identity changed")
    require(digest(database.read_bytes()) == manifest["libraries"]["rust-source"]["database_sha256_before_launch"], "Rust source changed since preparation; refuse to modify it")
    require(not (library / "library.sqlite3-wal").exists() and not (library / "library.sqlite3-shm").exists(), "Rust source may already be open; refuse to modify it")
    with sqlite3.connect(database) as db:
        body, revision = db.execute("SELECT body,revision FROM notes WHERE id=?", (SOURCE_NOTE,)).fetchone(); document = json.loads(body)
        document["blocks"][0]["spans"][0]["text"] = "Private rust-source clipboard " + uuid.uuid4().hex
        revision += 1; now = int(time.time() * 1000); encoded = json.dumps(document)
        db.execute("UPDATE notes SET title=?,snippet=?,plain_text=?,body=?,revision=?,updated_at=? WHERE id=?", (document["blocks"][0]["spans"][0]["text"], plain(document)[:120], plain(document), encoded, revision, now, SOURCE_NOTE))
        db.execute("INSERT INTO note_revisions(note_id,revision,body,body_schema,created_at) VALUES(?,?,?,1,?)", (SOURCE_NOTE, revision, encoded, now)); db.commit()
    manifest["libraries"]["rust-source"]["database_sha256_before_launch"] = digest(database.read_bytes())
    for name in ("rust-source", "avalonia-source"):
        path = directory / name / "library.sqlite3"
        with sqlite3.connect(f"file:{path}?mode=ro", uri=True) as db: document = json.loads(db.execute("SELECT body FROM notes WHERE id=?", (SOURCE_NOTE,)).fetchone()[0])
        expected_path = directory / ("expected-document-" + name + ".json"); write_json(expected_path, document)
        manifest["libraries"][name]["expected_document"] = str(expected_path)
    manifest["source_attribution"] = "Distinct source payloads; only the unopened Rust source was changed. Avalonia source library was read only."
    write_json(manifest_path, manifest); print(json.dumps(manifest, indent=2))


def bounded(command, env, maximum, timeout=10):
    process = subprocess.Popen(command, env=env, stdout=subprocess.PIPE, stderr=subprocess.DEVNULL, start_new_session=True)
    result = bytearray(); selector = selectors.DefaultSelector(); selector.register(process.stdout, selectors.EVENT_READ); deadline = time.monotonic() + timeout
    try:
        while selector.get_map():
            require(time.monotonic() < deadline, "Private clipboard read timed out")
            for key, _ in selector.select(.1):
                data = os.read(key.fd, 65536)
                if not data: selector.unregister(key.fileobj); continue
                result.extend(data); require(len(result) <= maximum, "Private clipboard transfer exceeds its bounded limit")
        require(process.wait(timeout=2) == 0, "Private clipboard tool failed")
        return bytes(result)
    finally:
        selector.close()
        if process.poll() is None:
            os.killpg(process.pid, signal.SIGTERM)
            try: process.wait(timeout=2)
            except subprocess.TimeoutExpired: os.killpg(process.pid, signal.SIGKILL); process.wait(timeout=2)


def packet_metadata(packet):
    bundle = packet.get("omarchy_clipboard"); require(isinstance(bundle, dict), "No self-contained clipboard bundle")
    require(type(bundle.get("version")) is int and 0 <= bundle["version"] <= 1, "Unsupported bundle version")
    assets, attachments = bundle.get("assets"), bundle.get("attachments")
    require(isinstance(assets, list) and isinstance(attachments, list) and len(assets) <= 64 and len(attachments) <= 64, "Invalid resource count")
    hashes = {}; total = 0
    for item in assets:
        value = base64.b64decode(item["data"], validate=True); total += len(value)
        require(len(value) <= ASSET_LIMIT and total <= ASSET_LIMIT and digest(value) == item["hash"] and item["hash"] not in hashes, "Clipboard resource size/hash/identity failed")
        hashes[item["hash"]] = {"hash": item["hash"], "bytes": len(value)}
    metadata = {}
    for item in attachments:
        require(item["id"] not in metadata and item["hash"] in hashes and item["size"] == hashes[item["hash"]]["bytes"], "Clipboard attachment metadata failed")
        metadata[item["id"]] = {k: item[k] for k in ("hash", "name", "mime", "size")}
    for b in leaves(packet):
        for span in b.get("spans", []):
            if "image" in span: require(span["image"] in hashes, "Image bytes missing from offer")
            if "attachment" in span: require(span["attachment"] in metadata, "Attachment bytes missing from offer")
    return hashes, metadata


def normalized(value, attachments):
    if isinstance(value, list): return [normalized(x, attachments) for x in value]
    if isinstance(value, dict):
        result = {key: normalized(item, attachments) for key, item in value.items() if not (key == "id" and "type" in value) and key != "omarchy_clipboard"}
        if "attachment" in result: result["attachment"] = attachments[result["attachment"]]
        return result
    return value


def snapshot(args, info, root, env):
    require(args.allowed_pid, "An explicitly owned source PID is required")
    artifacts = REPO / "avalonia/artifacts"; start = app_identity(args.allowed_pid, env, (root, artifacts.resolve()))
    command = Path(f"/proc/{args.allowed_pid}/cmdline").read_bytes().decode().split("\0")
    profile = next((part.split("=", 1)[1] for part in command if part.startswith("--data-dir=")), None)
    if "--data-dir" in command: profile = command[command.index("--data-dir") + 1]
    require(Path(profile).resolve() in {(root / "clipboard-interop/rust-source").resolve(), (root / "clipboard-interop/avalonia-source").resolve()}, "Copy must originate in a prepared synthetic source library")
    active = json.loads(bounded(["hyprctl", "-j", "activewindow"], env, 65536))
    require(active.get("pid") == args.allowed_pid and active.get("mapped"), "Only the explicitly owned focused source may be read")
    offered = bounded(["wl-paste", "--list-types"], env, 65536).decode().splitlines(); require(MIME in offered, "Native rich MIME was not offered across Wayland/XWayland")
    data = bounded(["wl-paste", "--no-newline", "--type", MIME], env, MAXIMUM)
    require(app_identity(args.allowed_pid, env, (root, artifacts.resolve())) == start, "Source PID changed during clipboard read")
    after = json.loads(bounded(["hyprctl", "-j", "activewindow"], env, 65536)); require(after.get("pid") == args.allowed_pid and after.get("address") == active.get("address"), "Source focus/window changed during clipboard read")
    packet = json.loads(data); assets, attachments = packet_metadata(packet)
    manifest = json.loads((root / "clipboard-interop/prepared.json").read_text())
    source = manifest["libraries"][Path(profile).name]
    expected_path = Path(source["expected_document"]).resolve(strict=True)
    require(expected_path.is_relative_to(root / "clipboard-interop"), "Expected source is outside the prepared fixture")
    expected = json.loads(expected_path.read_text())
    fixture_meta = {ATTACHMENT: {"hash": PDF, "name": "Q3 roadmap draft.pdf", "mime": "application/pdf", "size": 9600}}
    require(normalized(packet["blocks"], attachments) == normalized(expected["blocks"], fixture_meta), "Native clipboard did not contain the complete selected fixture semantics")
    output = args.session_file.parent / ("clipboard-" + str(args.allowed_pid) + "-" + str(time.monotonic_ns())); output.mkdir(mode=0o700)
    (output / "fragment.json").write_bytes(data); (output / "fragment.json").chmod(0o600)
    receipt = {"status": "native_offer_attested", "source_pid": args.allowed_pid, "source_starttime": start, "active_address": active.get("address"), "mime": MIME, "offered_types": offered,
               "bytes": len(data), "sha256": digest(data), "assets": assets, "attachments": attachments, "fragment": str(output / "fragment.json"), "private_root": str(root)}
    write_json(output / "snapshot.json", receipt); print(json.dumps(receipt, indent=2))


def verify(args, info, root, env):
    require(args.snapshot and args.library and args.note, "verify requires --snapshot, --library and --note")
    require(args.snapshot.resolve(strict=True).is_relative_to(args.session_file.parent.resolve()), "Snapshot is outside the owned session artifacts")
    receipt = json.loads(args.snapshot.read_text()); require(receipt["private_root"] == str(root), "Offer came from another private desktop")
    library = args.library.resolve(strict=True); require(library.is_relative_to(root / "clipboard-interop"), "Destination library is not the prepared private fixture")
    fragment_path = Path(receipt["fragment"]).resolve(strict=True); require(fragment_path.is_relative_to(args.snapshot.parent.resolve()), "Fragment is outside its owned snapshot")
    fragment = fragment_path.read_bytes(); require(digest(fragment) == receipt["sha256"], "Offer receipt changed")
    packet = json.loads(fragment); _, source_meta = packet_metadata(packet); wanted = normalized(packet["blocks"], source_meta)
    deadline = time.monotonic() + 12; last = "not committed yet"
    while time.monotonic() < deadline:
        with sqlite3.connect(f"file:{library / 'library.sqlite3'}?mode=ro", uri=True, timeout=1) as db:
            row = db.execute("SELECT body,revision FROM notes WHERE id=? AND deleted_at IS NULL", (args.note,)).fetchone(); require(row, "Destination note disappeared")
            body = json.loads(row[0]); mapped = {}
            for b in leaves(body):
                for span in b.get("spans", []):
                    if "image" in span:
                        path = library / "blobs" / span["image"][:2] / span["image"]
                        require(path.is_file() and digest(path.read_bytes()) == span["image"], "Pasted image bytes are not installed/intact")
                    if "attachment" in span:
                        meta = db.execute("SELECT blob_hash,file_name,mime_type,size FROM attachments WHERE id=? AND note_id=?", (span["attachment"], args.note)).fetchone(); require(meta, "Pasted attachment metadata missing")
                        mapped[span["attachment"]] = dict(zip(("hash", "name", "mime", "size"), meta))
                        path = library / "blobs" / meta[0][:2] / meta[0]; require(path.is_file() and digest(path.read_bytes()) == meta[0] and path.stat().st_size == meta[3], "Pasted attachment bytes failed integrity")
            actual = normalized(body["blocks"], mapped)
            if actual == wanted:
                require(not set(mapped) & set(source_meta), "Attachment identity was not remapped across libraries")
                result = {"status": "passed", "snapshot": str(args.snapshot), "library": str(library), "note_id": args.note, "revision": row[1], "blocks": len(actual), "fresh_attachments": mapped,
                          "checks": ["actual native rich MIME offer", "marks/links/checklist/merged-table/unknown attributes", "committed destination body", "image and attachment SHA-256 bytes", "fresh attachment identities"]}
                write_json(args.snapshot.parent / ("verified-" + args.note + ".json"), result); print(json.dumps(result, indent=2)); return
            last = {"observed_revision": row[1], "actual_blocks": actual, "expected_blocks": wanted}
        time.sleep(.1)
    write_json(args.snapshot.parent / "verification-failure.json", {"status": "failed", "detail": last}); raise RuntimeError("Committed paste semantics did not match; inspect verification-failure.json")


def main():
    parser = argparse.ArgumentParser(description=__doc__); parser.add_argument("--session-file", type=Path, required=True)
    parser.add_argument("command", choices=("prepare", "seed-rust-nonce", "snapshot", "verify")); parser.add_argument("--allowed-pid", type=int)
    parser.add_argument("--snapshot", type=Path); parser.add_argument("--library", type=Path); parser.add_argument("--note")
    args = parser.parse_args(); require(__debug__, "Use normal Python for ownership guards")
    info, root, env = session(args.session_file); {"prepare": prepare, "seed-rust-nonce": seed_rust_nonce, "snapshot": snapshot, "verify": verify}[args.command](args, info, root, env)


if __name__ == "__main__": main()
