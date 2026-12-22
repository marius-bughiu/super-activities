import contextlib
import io
import json
import os
from pathlib import Path
import tempfile
import unittest
from unittest.mock import patch

import run


def case(name):
    return {
        "FullName": "Super.Benchmarks." + name,
        "Statistics": {"N": 3, "Mean": 100.0},
        "Memory": {"TotalOperations": 16384, "BytesAllocatedPerOperation": 184},
    }


class Benchmarks(unittest.TestCase):
    def setUp(self):
        directory = tempfile.TemporaryDirectory()
        self.addCleanup(directory.cleanup)
        self.root = Path(directory.name)
        self.cases = [case(name) for name in run.BUDGET]

    def write(self, cases, directory=None):
        report = (directory or self.root) / "probe-report-full-compressed.json"
        report.write_text(json.dumps({"Benchmarks": cases}), encoding="utf-8-sig")

    def test_requires_complete_requested_suite(self):
        self.write(self.cases)
        self.assertEqual(run.measurements(self.root, True).keys(), run.BUDGET.keys())
        with self.assertRaises(ValueError):
            run.measurements(self.root, False)
        self.cases = [case(name) for name in run.SUITE]
        self.write(self.cases)
        self.assertEqual(len(run.measurements(self.root, False)), 15)
        with self.assertRaises(ValueError):
            run.measurements(self.root, True)
        self.assertEqual(self.invoke(dispatch_only=False), 0)

    def test_pr_gate_requires_both_sink_paths(self):
        self.write([row for row in self.cases if "SinkBenchmarks" not in row["FullName"]])
        with self.assertRaisesRegex(ValueError, "SinkBenchmarks"):
            run.measurements(self.root, True)
        for full in (False, True):
            name = f"SinkBenchmarks.Enqueue(Full: {full})"
            self.assertEqual(run.BUDGET[name], (216, 250))
            summary, messages = run.assess({name: {"ns": 250, "bytes": 217}}, {})
            self.assertIn("one event construction", summary)
            self.assertTrue(messages[0].startswith(f"::error::{name}"))

    def test_missing_duplicates_and_unexpected_cases_fail(self):
        for invalid in [[], self.cases[:1], self.cases * 2, self.cases + [case("Unknown")]]:
            self.write(invalid)
            with self.assertRaises(ValueError):
                run.measurements(self.root, True)

    def test_dry_runs_and_invalid_measurements_fail(self):
        for field, key, values in [
                ("Statistics", "N", [1, 2]), ("Statistics", "Mean", [float("nan"), float("inf"), 0]),
                ("Memory", "TotalOperations", [0, 1]),
                ("Memory", "BytesAllocatedPerOperation", [0, -1, 1.2, True, None])]:
            for value in values:
                with self.subTest(key=key, value=value):
                    cases = [case(name) for name in run.BUDGET]
                    cases[0][field][key] = value
                    self.write(cases)
                    with self.assertRaises(ValueError):
                        run.measurements(self.root, True)

    def test_budget_boundaries_and_timing_warnings(self):
        for name, (size, elapsed) in run.BUDGET.items():
            row = {"ns": elapsed, "bytes": size}
            self.assertEqual(run.assess({name: row}, {})[1], [])
            row["ns"] += 1
            self.assertTrue(run.assess({name: row}, {})[1][0].startswith("::warning::"))
            row["bytes"] += 1
            self.assertTrue(run.assess({name: row}, {})[1][0].startswith("::error::"))

    def test_trend_uses_matching_case_names(self):
        name = next(iter(run.BUDGET))
        prior = self.root / "metrics.json"
        prior.write_text(json.dumps({"measurements": {name: {"ns": 80, "bytes": 240}}}))
        self.write(self.cases)
        report, messages = run.assess(run.measurements(self.root, True), run.load_previous(prior))
        self.assertIn("| +25.0% | -56 |", report)
        self.assertIn("| — | — |", report)
        self.assertFalse(messages)

    def test_failure_retains_current_results_even_with_bad_history(self):
        previous = self.root / "previous.json"
        previous.write_text('{"measurements": {"case": {"ns": 0, "bytes": 216}}}')
        self.cases[0]["Memory"]["BytesAllocatedPerOperation"] = 2000
        self.assertEqual(self.invoke(previous), 1)
        self.assertIn("::warning::Previous measurements", self.log)
        self.assertIn("::error::", self.log)
        self.assertTrue((self.root / "out" / "metrics.json").is_file())
        self.assertIn("2,000", (self.root / "summary").read_text())

    def test_timing_only_passes_and_output_is_never_reused(self):
        self.cases[0]["Statistics"]["Mean"] = 10000
        self.assertEqual(self.invoke(), 0)
        self.assertIn("::warning::", self.log)
        self.assertNotIn("::error::", self.log)
        with self.assertRaises(FileExistsError):
            self.invoke()

    def invoke(self, prior=None, dispatch_only=True):
        output = self.root / "out"
        args = ["bench/run.py", "--output", str(output)]
        if dispatch_only:
            args.append("--dispatch-only")
        if prior:
            args.extend(["--previous", str(prior)])

        def fake_process(command, **kwargs):
            if command[:2] == ["dotnet", "run"]:
                filters = command[command.index("--filter") + 1:command.index("--job")]
                expected = ["*DispatchBenchmarks*", "*SinkBenchmarks*"] if dispatch_only else ["*"]
                self.assertEqual(filters, expected)
                (output / "results").mkdir()
                self.write(self.cases, output / "results")

        log = io.StringIO()
        with patch("sys.argv", args), patch.dict(os.environ, GITHUB_STEP_SUMMARY=str(self.root / "summary")), \
                patch("subprocess.run", side_effect=fake_process), patch("subprocess.check_output", return_value="abc"), \
                contextlib.redirect_stdout(log):
            result = run.main()
        self.log = log.getvalue()
        return result
