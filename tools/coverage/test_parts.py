from pathlib import Path
import re
from types import SimpleNamespace
import unittest

import check
import parts


ROOT = Path(__file__).resolve().parents[2]


class PartTests(unittest.TestCase):
    def test_every_suite_is_in_exactly_one_part(self):
        everything = sorted(path.name for path in (ROOT / "tests").glob("*.Tests"))
        for tfm, expected in ((None, everything), ("net10.0", everything), ("net8.0", sorted(check.suites()))):
            for count in (1, 2, 3):
                with self.subTest(tfm=tfm, count=count):
                    names = [parts.select(f"{part}-of-{count}", tfm) for part in range(1, count + 1)]
                    self.assertEqual(expected, sorted(sum(names, [])))

    def test_workflows_run_each_part(self):
        for workflow, count in (("ci.yml", 2), ("community.yml", 1)):
            text = (ROOT / ".github/workflows" / workflow).read_text(encoding="utf-8")
            lists = re.findall(r"^ +part: \[(.+)\]$", text, re.MULTILINE)
            self.assertEqual(count, len(lists), workflow)
            for names in lists:
                names = names.split(", ")
                self.assertEqual([f"{part}-of-{len(names)}" for part in range(1, len(names) + 1)], names)

    def test_unknown_suite_is_kept(self):
        first, second = parts.split(["Super.New.Tests", "Super.Siem.Activities.Tests"], 2, 0)
        self.assertEqual((["Super.Siem.Activities.Tests"], ["Super.New.Tests"]), (first, second))

    def test_table_has_no_deleted_suite(self):
        self.assertEqual(set(), set(parts.SECONDS) - set(parts.suites()))

    def test_parts_take_about_the_same_time(self):
        for column in (0, 1):
            seconds = [sum(parts.SECONDS.get(name, parts.DEFAULT)[column] for name in part)
                       for part in parts.split(parts.suites(), 2, column)]
            self.assertLess(max(seconds), 1.2 * min(seconds))

    def test_rejects_a_wrong_part(self):
        for part in ("0-of-2", "3-of-2", "2", "1/2", ""):
            with self.subTest(part=part), self.assertRaises(ValueError):
                parts.select(part)

    def test_failure_does_not_hide_other_suites(self):
        started = []

        def execute(command, **_):
            started.append(command)
            return SimpleNamespace(returncode=command[2] == "tests/A", stdout=b"")

        self.assertEqual(["A"], parts.run(["A", "B", "C"], "net8.0", execute))
        self.assertEqual(3, len(started))
        for command in started:
            self.assertEqual("RunConfiguration.TreatNoTestsAsError=true", command[-1])

    def test_only_activity_suites_measure_coverage(self):
        collect = "--collect:XPlat Code Coverage"
        self.assertIn(collect, parts.command("Super.Extensions.Tests", "net10.0"))
        self.assertNotIn(collect, parts.command("Super.Cli.Tests", "net10.0"))
        self.assertNotIn(collect, parts.command("Super.Extensions.Tests"))


if __name__ == "__main__":
    unittest.main()
