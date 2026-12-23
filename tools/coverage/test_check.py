from io import StringIO
from pathlib import Path
import unittest

from check import check, line_counts, suites


def report(path, hits, source=""):
    return StringIO(f"""
      <coverage><sources><source>{source}</source></sources><packages><package name="Super.Extensions"><classes>
        <class filename="{path}"><lines>
          <line number="1" hits="{hits}" />
          <line number="2" hits="0" />
        </lines></class>
      </classes></package></packages></coverage>
    """)


class CoverageTests(unittest.TestCase):
    def test_every_package_with_a_library_has_a_suite(self):
        self.assertEqual(["Super.Extensions.Tests", "Super.New.Activities.Tests"], suites(
            ["M.Super.Extensions.Abstractions", "M.Super.Extensions", "M.Super.New.Activities", "M.Super.Cli"]))
        tests = Path(__file__).resolve().parents[2] / "tests"
        for suite in suites():
            with self.subTest(suite=suite):
                self.assertTrue((tests / suite / f"{suite}.csproj").is_file())

    def test_counts_each_line_once_across_suites(self):
        reports = [report("src/file.cs", 2), report(r"src\file.cs", 0), report("src/other.cs", 0)]
        self.assertEqual((1, 4), line_counts(reports))

    def test_merges_different_coverlet_roots_without_conflating_matching_basenames(self):
        for root in ("/repo/src/", "D:\\repo\\src\\"):
            with self.subTest(root=root):
                reports = [report("File.cs", 2, root + "Super.Extensions"),
                           report("Super.Extensions/File.cs", 0, root),
                           report("Super.Extensions/Sub/File.cs", 0, root)]
                self.assertEqual((1, 4), line_counts(reports))

    def test_ambiguous_source_root_fails(self):
        with self.assertRaisesRegex(ValueError, "source root"):
            line_counts([report("File.cs", 2, "first</source><source>second")])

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
