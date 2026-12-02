import importlib.util
import json
import os
from pathlib import Path
import subprocess
import tempfile
import unittest

FILE = Path(__file__).with_name("compare_builds.py")
spec = importlib.util.spec_from_file_location("compare_builds", FILE)
benchmark = importlib.util.module_from_spec(spec)
spec.loader.exec_module(benchmark)


class HarnessChecks(unittest.TestCase):
    def test_default_only_plans(self):
        result = subprocess.run(["python3", str(FILE), "--repeat", "2"], capture_output=True, text=True, check=True)
        value = json.loads(result.stdout)
        self.assertTrue(value["plan_only"])
        self.assertEqual(value["repeat"], 2)
        self.assertFalse(Path(value["output"]).exists())

    def test_time_receipt_keeps_failure_and_raw_logs(self):
        with tempfile.TemporaryDirectory() as temporary:
            root = Path(temporary)
            result = benchmark.measure(["/bin/sh", "-c", "printf fixture-output; exit 7"], root, dict(os.environ), root / "receipt", 5)
            self.assertEqual(result["process_exit_code"], 7)
            self.assertEqual(result["metrics"]["exit_code"], 7)
            self.assertGreaterEqual(result["metrics"]["max_rss_kib"], 0)
            self.assertEqual(Path(result["stdout"]).read_text(), "fixture-output")

    def test_semantic_edit_and_snapshot_exclusions(self):
        with tempfile.TemporaryDirectory() as temporary:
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


if __name__ == "__main__":
    unittest.main()
