import importlib.util
import json
import os
from pathlib import Path
import subprocess
import tempfile
import unittest
from unittest.mock import patch

FILE = Path(__file__).with_name("compare_builds.py")
spec = importlib.util.spec_from_file_location("compare_builds", FILE)
benchmark = importlib.util.module_from_spec(spec)
spec.loader.exec_module(benchmark)


class HarnessChecks(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        (FILE.parent / "runs").mkdir(exist_ok=True)

    def test_default_only_plans(self):
        result = subprocess.run(["python3", str(FILE), "--repeat", "2"], capture_output=True, text=True, check=True)
        value = json.loads(result.stdout)
        self.assertTrue(value["plan_only"])
        self.assertEqual(value["repeat"], 2)
        self.assertFalse(Path(value["output"]).exists())

    def test_time_receipt_keeps_failure_and_raw_logs(self):
        with tempfile.TemporaryDirectory(dir=FILE.parent / "runs") as temporary:
            root = Path(temporary)
            result = benchmark.measure(["/bin/sh", "-c", "printf fixture-output; exit 7"], root, dict(os.environ), root / "receipt", 5)
            self.assertEqual(result["process_exit_code"], 7)
            self.assertEqual(result["metrics"]["exit_code"], 7)
            self.assertGreaterEqual(result["metrics"]["max_rss_kib"], 0)
            self.assertEqual(Path(result["stdout"]).read_text(), "fixture-output")

    def test_semantic_edit_and_snapshot_exclusions(self):
        with tempfile.TemporaryDirectory(dir=FILE.parent / "runs") as temporary:
            root = Path(temporary)
            entry = root / "Program.cs"
            entry.write_text('Console.WriteLine("Omarchy Notes: sample");\n')
            for name in ("artifacts/output.txt", "TestResults/result.xml", "obj/generated.cs", "source-build.log"):
                path = root / name
                path.parent.mkdir(parents=True, exist_ok=True)
                path.write_text("excluded")
            benchmark.incremental_edit(entry, "semantic")
            self.assertIn('"Omarchy Notes [build comparison]: sample"', entry.read_text())
            self.assertEqual(set(benchmark.inventory(root)), {"Program.cs"})

    def test_snapshot_uses_committed_git_inputs_only(self):
        with tempfile.TemporaryDirectory(dir=FILE.parent / "runs") as temporary:
            root = Path(temporary)
            repo = root / "repo"
            (repo / "avalonia").mkdir(parents=True)
            (repo / "avalonia/tracked.cs").write_text("committed")
            subprocess.run(["git", "init", "-q", str(repo)], check=True)
            subprocess.run(["git", "-C", str(repo), "add", "."], check=True)
            subprocess.run(["git", "-C", str(repo), "-c", "user.name=Benchmark fixture", "-c", "user.email=fixture@example.invalid", "commit", "-qm", "snapshot"], check=True)
            (repo / "avalonia/tracked.cs").write_text("dirty")
            (repo / "avalonia/untracked.cs").write_text("untracked")
            original = benchmark.ROOT
            try:
                benchmark.ROOT = repo
                revision, archive = benchmark.git_snapshot("HEAD", root / "snapshot", "avalonia")
            finally:
                benchmark.ROOT = original
            self.assertEqual(len(revision), 40)
            self.assertGreater(len(archive), 0)
            self.assertEqual((root / "snapshot/tracked.cs").read_text(), "committed")
            self.assertFalse((root / "snapshot/untracked.cs").exists())

    def test_nuget_fallback_is_rejected(self):
        with tempfile.TemporaryDirectory(dir=FILE.parent / "runs") as temporary:
            root = Path(temporary)
            (root / "project.assets.json").write_text(json.dumps({"packageFolders": {"/unexpected/global/packages/": {}}}))
            with self.assertRaisesRegex(ValueError, "leaked"):
                benchmark.validate_nuget_cache(root, root / "owned-packages")

    def test_build_environment_contains_outputs_and_ignores_inherited_flags(self):
        with tempfile.TemporaryDirectory(dir=FILE.parent / "runs") as temporary:
            root = Path(temporary)
            inherited = {"CARGO_PROFILE_RELEASE_LTO": "true", "CARGO_TARGET_X86_64_UNKNOWN_LINUX_GNU_LINKER": "/foreign/linker", "CARGO_BUILD_JOBS": "100", "RUSTUP_TOOLCHAIN": "foreign", "OutputPath": "/foreign/output", "GIT_DIR": "/foreign/git"}
            with patch.dict(os.environ, inherited):
                env = benchmark.build_environment(root / "trial", root, 4)
            self.assertEqual(env["CARGO_BUILD_JOBS"], "4")
            self.assertEqual(env["GIT_CEILING_DIRECTORIES"], str(root))
            self.assertTrue(Path(env["CARGO_TARGET_DIR"]).is_relative_to(root))
            self.assertTrue(Path(env["NUGET_PACKAGES"]).is_relative_to(root))
            for name in inherited.keys() - {"CARGO_BUILD_JOBS"}:
                self.assertNotIn(name, env)

    def test_summary_keeps_variance_and_rejects_failed_samples(self):
        summary_spec = importlib.util.spec_from_file_location("summarize_builds", FILE.with_name("summarize_builds.py"))
        summary = importlib.util.module_from_spec(summary_spec)
        summary_spec.loader.exec_module(summary)
        report = {"status": "partial", "rust_revision": "r", "csharp_revision": "c", "definitions": {}, "trials": []}
        for value, code in ((1., 0), (2., 0), (3., 0), (999., 1)):
            metrics = {"wall_seconds": value, "user_seconds": value, "system_seconds": .1, "max_rss_kib": 100, "exit_code": code}
            report["trials"].append({"language": "rust", "phases": {"build_noop": {"process_exit_code": code, "metrics": metrics}}})
        sample = summary.summarize(report)["samples"]["rust"]["build_noop"]["wall_seconds"]
        self.assertEqual(sample["values"], [1., 2., 3.])
        self.assertEqual(sample["median"], 2.)
        self.assertEqual(sample["sample_stdev"], 1.)


if __name__ == "__main__":
    unittest.main()
