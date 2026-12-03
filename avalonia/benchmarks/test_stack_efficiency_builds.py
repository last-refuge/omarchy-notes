import importlib.util
import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest

HERE=Path(__file__).resolve().parent
sys.path.insert(0,str(HERE))
import stack_efficiency_builds as bench


class CurrentBuildChecks(unittest.TestCase):
    def test_current_snapshot_keeps_untracked_product_and_excludes_generated(self):
        with tempfile.TemporaryDirectory() as temp:
            root=Path(temp);src=root/'input';src.mkdir()
            for name in ('src/Added.cs','vendor/A/B.cs','fixtures/test.json','Directory.Build.props','src/bin/output.dll','src/obj/Gen.cs','artifacts/frame.png','docs/evidence/a.json','benchmarks/runs/x/a'):
                path=src/name;path.parent.mkdir(parents=True,exist_ok=True);path.write_text(name)
            snapshot=bench.working_snapshot(src,root/'copy')
            self.assertEqual(set(snapshot['files']),{'src/Added.cs','vendor/A/B.cs','fixtures/test.json','Directory.Build.props'})

    def test_each_app_and_core_edit_is_distinct_compiled_literal(self):
        with tempfile.TemporaryDirectory() as temp:
            root=Path(temp)
            for name,body,kind in [('app.rs','"Omarchy Notes: hello"','app'),('doc.rs','"32 MiB editing limit."','core'),('RichDocument.cs','"The document exceeds 32 MiB."','core')]:
                path=root/name;path.write_text(body)
                first=bench.change(path,kind,1);second=bench.change(path,kind,2)
                self.assertNotEqual(first['after_sha256'],second['after_sha256'])
                self.assertEqual(path.read_text().count('efficiency-'),1)

    def test_resource_sampler_measures_child_memory_without_large_parent_floor(self):
        with tempfile.TemporaryDirectory() as temp:
            root=Path(temp)
            # This is deliberately allocated before the exec-isolated collector.
            # A wait4-only child of this test process would inherit that floor.
            parent_floor=bytearray(160*1024*1024)
            command=[sys.executable,'-c','import time; a=bytearray(48*1024*1024); time.sleep(1.25)']
            result=bench.measure(command,root,dict(os.environ),root/'receipt',5)
            sample=result['metrics']
            self.assertEqual(sample['exit_code'],0)
            self.assertGreater(sample['sampled_peak_tree_pss_kib'],45*1024)
            self.assertLess(sample['max_rss_kib'],100*1024)
            self.assertLess(sample['sampled_peak_tree_rss_kib'],100*1024)
            self.assertGreaterEqual(sample['wall_seconds'],1.25)
            self.assertGreater(sample['sample_count'],2)
            del parent_floor


if __name__=='__main__':
    unittest.main()
