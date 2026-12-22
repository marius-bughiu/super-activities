from io import StringIO
import unittest

from check import check, line_counts


def report(path, hits):
    return StringIO(f"""
      <coverage><packages><package name="Super.Extensions"><classes>
        <class filename="{path}"><lines>
          <line number="1" hits="{hits}" />
          <line number="2" hits="0" />
        </lines></class>
      </classes></package></packages></coverage>
    """)


class CoverageTests(unittest.TestCase):
    def test_counts_each_line_once_across_suites(self):
        reports = [report("src/file.cs", 2), report(r"src\file.cs", 0), report("src/other.cs", 0)]
        self.assertEqual((1, 4), line_counts(reports))

    def test_empty_coverage_fails(self):
        with self.assertRaises(ValueError):
            line_counts([])

    def test_rejects_reducing_the_floor_even_with_full_coverage(self):
        with self.assertRaises(ValueError):
            check(100, 100, 89, 90)

    def test_does_not_round_up_to_the_threshold(self):
        check(90, 100, 90, 89)
        with self.assertRaises(ValueError):
            check(89999, 100000, 90, 89)
