"""Pure fixture/protocol checks. No desktop, clipboard, bus or service access."""
import base64
import contextlib
import io
import json
from pathlib import Path
import sqlite3
import subprocess
import tempfile
from types import SimpleNamespace
import unittest

import private_clipboard as clipboard
import private_portal as portal
import private_rust_launch as rust_launch


class PrivateWorkflowChecks(unittest.TestCase):
    def test_rust_launcher_defaults_to_plan_without_requiring_a_live_session(self):
        command = ["python3", str(Path(rust_launch.__file__)), "--session-file", "/tmp/no-live-native-session/session.json", "--library", "/tmp/no-live-native-session/library", "--note", "12345678-1234-4234-8234-123456789abc"]
        result = subprocess.run(command, capture_output=True, text=True, check=True)
        plan = json.loads(result.stdout); self.assertTrue(plan["plan_only"])
        self.assertEqual(plan["required_reference_sha256"], rust_launch.FROZEN_SHA256)
        self.assertFalse(Path("/tmp/no-live-native-session").exists())

    def test_rust_reference_guard_requires_owned_copy_frozen_revision_and_hash(self):
        with tempfile.TemporaryDirectory(prefix="nava-reference-check-") as temporary:
            root = Path(temporary); artifacts = root / "artifacts"; artifacts.mkdir()
            reference = artifacts / "omarchy-notes-rust"; reference.write_bytes(b"\x7fELF-pure-test-fixture"); reference.chmod(0o700)
            (artifacts / "SOURCE_REVISION").write_text(rust_launch.FROZEN_REVISION + "\n")
            digest = rust_launch.digest(reference)
            self.assertEqual(rust_launch.validate_reference(reference, artifacts, digest), reference)
            with self.assertRaisesRegex(RuntimeError, "hash"): rust_launch.validate_reference(reference, artifacts)
            (artifacts / "SOURCE_REVISION").write_text("wrong-revision\n")
            with self.assertRaisesRegex(RuntimeError, "revision"): rust_launch.validate_reference(reference, artifacts, digest)
            outside = root / "omarchy-notes-rust"; outside.write_bytes(reference.read_bytes()); outside.chmod(0o700)
            with self.assertRaisesRegex(RuntimeError, "copied reference"): rust_launch.validate_reference(outside, artifacts, digest)

    def test_prepared_libraries_are_valid_and_empty_destinations_have_no_media(self):
        original = clipboard.REPO / "avalonia/fixtures/qt-v1/library.sqlite3"
        before = clipboard.digest(original.read_bytes())
        with tempfile.TemporaryDirectory(prefix="nava-fixture-check-") as temporary:
            root = Path(temporary); args = SimpleNamespace(session_file=root / "session.json")
            with contextlib.redirect_stdout(io.StringIO()): clipboard.prepare(args, {}, root, {})
            manifest = json.loads((root / "clipboard-interop/prepared.json").read_text())
            self.assertEqual(len(manifest["libraries"]), 4)
            expected = [json.loads(Path(manifest["libraries"][name]["expected_document"]).read_text()) for name in ("rust-source", "avalonia-source")]
            self.assertNotEqual(expected[0]["blocks"][0]["spans"][0]["text"], expected[1]["blocks"][0]["spans"][0]["text"])
            for name, item in manifest["libraries"].items():
                path = Path(item["path"])
                if name.startswith("rust-"):
                    self.assertEqual(rust_launch.validate_library(path, item["note_id"], root), path)
                with sqlite3.connect(path / "library.sqlite3") as db:
                    self.assertEqual(db.execute("PRAGMA foreign_key_check").fetchall(), [])
                    rows = db.execute("SELECT body FROM notes WHERE deleted_at IS NULL").fetchall(); self.assertEqual(len(rows), 1)
                    body = json.loads(rows[0][0])
                    if name.endswith("target"):
                        self.assertEqual(clipboard.plain(body), ""); self.assertEqual(db.execute("SELECT count(*) FROM attachments").fetchone()[0], 0)
                        self.assertEqual(db.execute("SELECT count(*) FROM blobs").fetchone()[0], 0); self.assertFalse((path / "blobs").exists())
                    else:
                        self.assertEqual(body["blocks"][1]["future-block"], {"retain": [17, True]})
                        self.assertEqual(body["blocks"][3]["cells"][0]["colSpan"], 2)
        self.assertEqual(clipboard.digest(original.read_bytes()), before)

    def test_legacy_preparation_can_nonce_only_unopened_rust_and_keeps_csharp_unchanged(self):
        with tempfile.TemporaryDirectory(prefix="nava-nonce-check-") as temporary:
            root = Path(temporary); args = SimpleNamespace(session_file=root / "session.json")
            with contextlib.redirect_stdout(io.StringIO()): clipboard.prepare(args, {}, root, {})
            path = root / "clipboard-interop/avalonia-source/library.sqlite3"; before = clipboard.digest(path.read_bytes())
            with contextlib.redirect_stdout(io.StringIO()): clipboard.seed_rust_nonce(args, {}, root, {})
            self.assertEqual(clipboard.digest(path.read_bytes()), before)
            manifest = json.loads((root / "clipboard-interop/prepared.json").read_text())
            documents = [json.loads(Path(manifest["libraries"][name]["expected_document"]).read_text()) for name in ("rust-source", "avalonia-source")]
            metadata = {clipboard.ATTACHMENT: {"hash": clipboard.PDF}}
            self.assertNotEqual(clipboard.normalized(documents[0]["blocks"], metadata), clipboard.normalized(documents[1]["blocks"], metadata))

    def test_exact_bundle_checks_bytes_and_preserves_unknowns(self):
        body = clipboard.fixture_document(); fixture = clipboard.REPO / "avalonia/fixtures/qt-v1/blobs"
        assets = []
        for digest in (clipboard.IMAGE, clipboard.PDF):
            assets.append({"hash": digest, "data": base64.b64encode((fixture / digest[:2] / digest).read_bytes()).decode()})
        body["omarchy_clipboard"] = {"version": 1, "assets": assets, "attachments": [{"id": clipboard.ATTACHMENT, "hash": clipboard.PDF, "name": "Q3 roadmap draft.pdf", "mime": "application/pdf", "size": 9600}]}
        _, attachments = clipboard.packet_metadata(body); normalized = clipboard.normalized(body["blocks"], attachments)
        self.assertEqual(normalized[1]["spans"][0]["future-span"], {"retain": True})
        self.assertEqual(normalized[-1]["spans"][-1]["attachment"]["hash"], clipboard.PDF)
        body["omarchy_clipboard"]["assets"][0]["data"] = base64.b64encode(b"corrupt").decode()
        with self.assertRaisesRegex(RuntimeError, "hash"): clipboard.packet_metadata(body)

    def test_portal_prepare_writes_only_private_filechooser_configuration(self):
        with tempfile.TemporaryDirectory(prefix="nava-portal-check-") as temporary:
            root = Path(temporary); args = SimpleNamespace(session_file=root / "session.json"); env = {"XDG_CONFIG_HOME": str(root / "config")}
            with contextlib.redirect_stdout(io.StringIO()): portal.prepare(args, {}, root, env)
            self.assertEqual((root / "config/xdg-desktop-portal/portals.conf").read_text(), portal.CONFIG)
            receipt = json.loads((root / "portal-prepared.json").read_text())
            self.assertEqual(receipt["status"], "prepared_only_no_service_started")
            self.assertIn("default=none", portal.CONFIG)


if __name__ == "__main__": unittest.main()
