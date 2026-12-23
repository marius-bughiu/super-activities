"""Demonstrate independent source and binary API gates on an isolated library copy."""

import os
from pathlib import Path
import shutil
import subprocess
import tempfile
import unittest


ROOT = Path(__file__).resolve().parents[2]


class ApiGateTests(unittest.TestCase):
    def test_removing_a_shipped_member_fails_build_and_pack(self):
        with tempfile.TemporaryDirectory() as temp:
            root = Path(temp).resolve()
            for path in ("Directory.Build.props", "Directory.Build.targets", "Directory.Packages.props",
                         "global.json", "nuget.config", "src/Directory.Build.props"):
                (root / path).parent.mkdir(parents=True, exist_ok=True)
                shutil.copyfile(ROOT / path, root / path)
            for folder in ("assets", "tools/PackageDocs", "src/Shared", "src/Super.Extensions",
                           "src/Super.Extensions.Abstractions", "src/Super.Extensions.Core"):
                shutil.copytree(ROOT / folder, root / folder, ignore=shutil.ignore_patterns("bin", "obj"))
            project = root / "src/Super.Extensions"
            env = dict(os.environ, NUGET_PACKAGES=str(ROOT / ".nuget/packages"),
                       CI="false", SuperPackageHistory="false")

            def dotnet(*args, expected=None, member="MagicLabel"):
                command = ["dotnet", args[0], str(project), *args[1:], "-p:MinVerVersionOverride=2.0.0"]
                result = subprocess.run(command, cwd=root, env=env, stdout=subprocess.PIPE,
                                        stderr=subprocess.STDOUT, text=True, encoding="utf-8")
                if expected:
                    self.assertNotEqual(0, result.returncode, result.stdout)
                    self.assertRegex(result.stdout, rf"error {expected}: .*{member}")
                else:
                    self.assertEqual(0, result.returncode, result.stdout)

            dotnet("restore", "--locked-mode", "--configfile", str(root / "nuget.config"))
            # Even before Abstractions has a NuGet baseline, Roslyn must reject an
            # unrecorded addition. Restore the original copy before testing the runtime.
            sink = root / "src/Super.Extensions.Abstractions/ISink.cs"
            original = sink.read_text(encoding="utf-8")
            sink.write_text(original.replace("public sealed class SinkEvent\n{",
                "public sealed class SinkEvent\n{\n    /// <summary>Probe.</summary>\n    public int Untracked => 0;"),
                encoding="utf-8")
            dotnet("build", "-c", "Release", "--no-restore", expected="RS0016", member="Untracked")
            sink.write_text(original, encoding="utf-8")

            source = project / "SuperInitialize.cs"
            source.write_text(source.read_text(encoding="utf-8").replace(
                "public const string MagicLabel", "internal const string MagicLabel"), encoding="utf-8")
            dotnet("build", "-c", "Release", "--no-restore", expected="RS0017")

            # Acknowledging the change to Roslyn alone must still leave the binary check in force.
            shipped = (project / "PublicAPI.Shipped.txt").read_text(encoding="utf-8").splitlines()
            member, = (line for line in shipped if ".SuperInitialize.MagicLabel " in line)
            with (project / "PublicAPI.Unshipped.txt").open("a", encoding="utf-8") as file:
                file.write(f"\n*REMOVED*{member}\n")
            dotnet("pack", "-c", "Release", "--no-restore", expected="CP0002")


if __name__ == "__main__":
    unittest.main()
