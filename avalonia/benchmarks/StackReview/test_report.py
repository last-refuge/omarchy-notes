import importlib.util
from pathlib import Path
import unittest

spec=importlib.util.spec_from_file_location("stack_report",Path(__file__).with_name("report.py"))
report=importlib.util.module_from_spec(spec);spec.loader.exec_module(report)

class ReportAggregation(unittest.TestCase):
    def test_distinct_phases_and_median_of_actual_invocations(self):
        samples=[]
        for phase,stack,values in [("clean","rust",[9,11,10]),("clean","csharp",[2,1,3]),("app","rust",[.1,.2])]:
            samples += [{"phase":phase,"language":stack,"metrics":{"wall_seconds":x}} for x in values]
        result=report.fold_build({"samples":samples})
        self.assertEqual(report.pair(result["clean"]),[10,2])
        self.assertIsNone(report.pair(result["app"]))
        self.assertEqual(result["clean"]["rust"]["wall_seconds"]["n"],3)
        self.assertEqual(result["clean"]["rust"]["wall_seconds"]["values"],[9,11,10])

    def test_missing_resource_samples_are_not_invented(self):
        result=report.fold_build({"samples":[{"phase":"test","language":"rust","metrics":{"wall_seconds":1}}]})
        self.assertNotIn("sampled_peak_tree_pss_kib",result["test"]["rust"])

if __name__=="__main__":unittest.main()
