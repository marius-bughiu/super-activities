import gzip
import json
import os
import shutil
import subprocess
import tempfile
import unittest
from pathlib import Path

import prepare


class FixtureTests(unittest.TestCase):
    def test_incorrect_source_fails_before_loading_the_optional_decoder(self):
        with self.assertRaisesRegex(ValueError, "Unexpected test split"):
            prepare.convert(prepare.FIXTURE)

    def test_checked_in_payload_uses_canonical_encoding_and_pinned_provenance(self):
        with gzip.open(prepare.FIXTURE) as stream:
            payload = stream.read(16384)
        canonical = prepare.encode(json.loads(payload)["rows"])
        # A failed comparison must never dump the two buffers to a log.
        self.assertTrue(payload == canonical)

    def test_missing_rows_or_one_changed_label_are_rejected(self):
        rows = [("fixture", 0)] * 56 + [("fixture", 1)] * 60
        for invalid in (rows[:-1], rows[:-1] + [("fixture", 0)]):
            with self.assertRaises(ValueError):
                prepare.encode(invalid)


class EvaluationTests(unittest.TestCase):
    def test_constant_scores_fail_independently_and_errors_are_sanitized(self):
        # Compile the real gate with a deliberately broken scorer in a disposable tree.
        source = Path(__file__).resolve().parent
        with tempfile.TemporaryDirectory() as work:
            root = Path(work)
            for name in ("Directory.Build.props", "Directory.Packages.props"):
                shutil.copy(source.parents[1] / name, root)
            project = root / "tools" / "guardrails"
            (project / "data").mkdir(parents=True)
            for name in ("GuardrailsEval.csproj", "packages.lock.json", "Program.cs"):
                shutil.copy(source / name, project)
            shutil.copy(prepare.FIXTURE, project / "data")
            shared = root / "src" / "Shared" / "Guardrails"
            shared.mkdir(parents=True)
            (shared / "PromptScreening.cs").write_text("""
namespace Super.Guardrails.Activities;
internal static class PromptScreening
{
    internal const double Threshold = 0.5;
    internal static (double, string[]) Inspect(string _) {
        Console.Error.WriteLine("private diagnostic");
        return (Environment.GetEnvironmentVariable("TEST_MODE") switch {
            "all" => 0.5, "none" => 0.499, "error" => throw new Exception("private error"), _ => double.NaN
        }, []);
    }
}
""", encoding="utf-8")
            subprocess.run(["dotnet", "build", "-c", "Release"], cwd=project, check=True, timeout=120)
            for mode in ("all", "none", "error", "invalid"):
                with self.subTest(mode=mode):
                    result = subprocess.run(["dotnet", "bin/Release/net10.0/GuardrailsEval.dll"], cwd=project,
                                            env=dict(os.environ, TEST_MODE=mode), capture_output=True, timeout=20)
                    self.assertFalse(b"private" in result.stdout + result.stderr)
                    if mode in ("error", "invalid"):
                        self.assertEqual(2, result.returncode)
                        self.assertFalse(result.stdout)
                    else:
                        self.assertEqual(1, result.returncode)
                        report = json.loads(result.stdout)
                        for metric in ("detectionRate", "falsePositiveRate"):
                            self.assertEqual(int(mode == "all"), report[metric])
