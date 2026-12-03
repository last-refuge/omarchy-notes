import importlib.util
from pathlib import Path
import unittest
import numpy as np

spec = importlib.util.spec_from_file_location("native_review", Path(__file__).with_name("native_review.py"))
review = importlib.util.module_from_spec(spec)
spec.loader.exec_module(review)


class MeasurementContracts(unittest.TestCase):
    def test_quantiles_retain_tail_instead_of_interpolating(self):
        result = review.summary(range(1, 101))
        self.assertEqual((result["median"], result["p95"], result["p99"]), (50.5, 95, 99))
        self.assertEqual(result["values"], list(range(1, 101)))

    def test_alpha_is_not_content(self):
        a = np.zeros((20, 80), dtype=np.uint8)
        b = a.copy(); b[:, 3::4] = 255
        self.assertEqual(review.difference(a, b), 0)

    def test_changed_text_and_small_caret_are_distinct(self):
        a = np.zeros((180, 2704), dtype=np.uint8)
        caret = a.copy(); caret[20:40, 40:44] = 255
        text = a.copy(); text[20:40, 40:240] = 255
        self.assertLess(review.difference(a, caret), .0005)
        self.assertGreater(review.difference(a, text), .002)

    def test_geometry_mismatch_cannot_satisfy_reference(self):
        with self.assertRaises(RuntimeError):
            review.difference(np.zeros((2, 8)), np.zeros((2, 16)))


if __name__ == "__main__":
    unittest.main()
