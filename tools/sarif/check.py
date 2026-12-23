"""Check the Super SARIF action's report for the matching UiPath fixture."""
import argparse
import json
from pathlib import Path
import shutil
import subprocess
import tempfile

SCHEMA = ("https://raw.githubusercontent.com/oasis-tcs/sarif-spec/"
          "d428b42f8d4770c02cad2978d55b17252462eb2b/sarif-2.1/schema/sarif-schema-2.1.0.json")


def validate_schema(report):
    with tempfile.TemporaryDirectory() as work:
        script = Path(work) / "ValidateSarif.cs"
        shutil.copyfile(Path(__file__).with_name(script.name), script)
        # Isolate the file-based app even if the runner keeps temporary files in the checkout.
        for name in ("Directory.Build.props", "Directory.Build.targets", "Directory.Packages.props"):
            (Path(work) / name).write_text("<Project />", encoding="utf-8")
        schema = Path(work) / "sarif-schema-2.1.0.json"
        subprocess.run(["curl", "-fsSL", "--retry", "3", "-o", str(schema), SCHEMA], check=True, timeout=90)
        # ValidateSarif checks the schema digest and rejects four invalid report mutations.
        subprocess.run(["dotnet", "run", "--file", str(script), "--", str(schema), str(report.resolve())],
                       cwd=work, check=True, timeout=180)


def check_findings(platform, report):
    run, = report["runs"]
    if run["properties"]["effectivePolicy"] != "compiler":
        raise ValueError("Expected the compiler policy label")
    root = f"tools/sarif/fixtures/{platform}"
    main = f"{root}/Main.xaml"
    expected = {
        # The unlabeled WriteLine has no IdRef and can only be placed at file level.
        ("ST-MRD-011", main, 1, "file"),
        ("ST-MRD-011", main, 6, "activity"),
        ("ST-PRR-004", main, 7, "activity"),
        ("ST-MRD-011", main, 8, "activity"),
        ("ST-MRD-011", main, 9, "activity"),
        ("ST-USG-034", f"{root}/project.json", 1, "file"),
    }
    found = set()
    for result in run["results"]:
        primary, = result["locations"]
        location = primary["physicalLocation"]
        artifact = location["artifactLocation"]
        if artifact.get("uriBaseId") != "SRCROOT" or artifact["uri"] not in (main, f"{root}/project.json"):
            raise ValueError("Unexpected path outside the synthetic fixture")
        found.add((result["ruleId"], artifact["uri"], location["region"]["startLine"],
                   result["properties"]["locationKind"]))
    missing = expected - found
    if missing:
        raise ValueError(f"Missing SARIF locations {sorted(missing)}")
    print(f"Matched {len(expected)} expected SARIF locations for {platform}.")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("platform", choices=("Portable", "Windows"))
    parser.add_argument("report", type=Path)
    args = parser.parse_args()
    check_findings(args.platform, json.loads(args.report.read_bytes()))
    validate_schema(args.report)


if __name__ == "__main__":
    main()
