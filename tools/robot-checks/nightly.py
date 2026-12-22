"""Run synthetic projects on an isolated, licensed Windows Robot and keep only verified facts."""
import argparse
from datetime import datetime, timezone
import hashlib
import json
import os
from pathlib import Path
import re
import shutil
import subprocess
import sys
import tempfile
import time
from zipfile import BadZipFile, ZipFile

import check
from evidence import verify_run

HERE = Path(__file__).resolve().parent
CLI_VERSION = json.loads((HERE / "package.json").read_text(encoding="utf-8"))["dependencies"]["@uipath/cli"]
CASES = [(platform, kind) for platform in ("Windows", "Portable") for kind in ("Control", "Evidence", "Retry")]


def command(args, folder):
    # CLI logs and refusals can contain machine paths and account information.
    # Never inherit the CI console, even on failure. No remote execution or input arguments.
    return subprocess.run(args, cwd=folder, capture_output=True, encoding="utf-8", timeout=240, check=True,
                          env=dict(os.environ, UIPATH_CLI_DISABLE_VERSION_SYNC="1"))


def execute(cli, config, folder, kind, expected, hashes):
    result = command([cli, "rpa", "restore", str(folder), "--exclude-configured-sources",
                      "--nuget-sources-config-path", str(config), "--output", "json"], folder)
    restore = json.loads(result.stdout)
    if not isinstance(restore, dict) or restore.get("Result") != "Success" or restore["Data"]["Success"] is not True:
        raise ValueError("Restore failed")
    check.check_restore(folder, kind, hashes)
    start = time.monotonic()
    result = command([cli, "rpa", "run", "--project-dir", str(folder), "--file-path", str(folder / "Main.xaml"),
                      "--execution-log-level", "Trace", "--output", "json"], folder)
    duration = round((time.monotonic() - start) * 1000)
    facts = verify_run(kind, result.stdout, result.stderr)
    if kind == "Evidence" and any(facts.get(key) != value for key, value in expected.items()):
        raise ValueError("Loaded extension identity differs from the local build")
    return {**facts, "commandElapsedMs": duration}


def run(output, feed, version, target, observer, report):
    cli = shutil.which("uip")
    if not cli or command([cli, "--version"], output).stdout.strip() != CLI_VERSION:
        raise ValueError("Install the pinned CLI")
    hashes = check.package_hashes(feed, version)
    with ZipFile(feed / f"{check.SINK}.{version}.nupkg") as package:
        expected = {
            "appInsightsSha256": hashlib.sha256(package.read("lib/net6.0/Super.AppInsights.Activities.dll")).hexdigest(),
            "observerSha256": hashlib.sha256(observer.read_bytes()).hexdigest(),
        }
    config = check.sources(output, feed, check.observer_feed(output, version, observer))
    for platform, kind in CASES:
        folder = check.project(output, kind, target, platform, version)
        case = {"platform": platform, "fixture": kind, "status": "failed"}
        report["cases"].append(case)
        try:
            case.update(execute(cli, config, folder, kind, expected, hashes))
        except subprocess.TimeoutExpired:
            # A timeout may leave a Robot running. Do not start another job on top of it.
            case["status"] = "timeout"
            break
        except subprocess.CalledProcessError:
            case["status"] = "cli-failed"
        except (ValueError, KeyError, TypeError):
            case["status"] = "invalid-evidence"
        else:
            case["status"] = "passed"
    if len(report["cases"]) == len(CASES) and all(case["status"] == "passed" for case in report["cases"]):
        report["status"] = "passed"


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--version", required=True, help="Local feed version, unique to this run")
    parser.add_argument("--target", choices=check.TARGETS, default="net8.0")
    parser.add_argument("--feed", type=Path, required=True)
    parser.add_argument("--observer", type=Path, default=check.OBSERVER_DLL)
    parser.add_argument("--report", type=Path, required=True, help="New sanitized result file")
    args = parser.parse_args()
    if sys.platform != "win32":
        parser.error("Live execution requires a licensed Windows host.")
    if not re.fullmatch(r"[0-9]+\.[0-9]+\.[0-9]+(?:-[A-Za-z0-9.-]+)?", args.version):
        parser.error("Invalid local package version.")
    build = os.environ.get("ROBOT_BUILD", "")
    if build and not re.fullmatch(r"[0-9]{1,6}(?:\.[0-9]{1,6}){1,3}", build):
        parser.error("ROBOT_BUILD should be a dotted product version.")
    commit = subprocess.check_output(["git", "rev-parse", "HEAD"], cwd=HERE, text=True).strip()
    report = {"startedUtc": datetime.now(timezone.utc).isoformat(), "commit": commit,
              "packageVersion": args.version, "projectTarget": args.target, "cli": CLI_VERSION,
              "mode": "uip rpa run (local)", "declaredRobotBuild": build or "unknown",
              "status": "failed", "cases": []}
    args.report.parent.mkdir(parents=True, exist_ok=True)
    with args.report.open("x", encoding="utf-8") as result:
        try:
            with tempfile.TemporaryDirectory() as output:
                run(Path(output), args.feed.resolve(), args.version, args.target, args.observer, report)
        except (OSError, ValueError, KeyError, BadZipFile, subprocess.SubprocessError):
            report["status"] = "setup-failed"
        json.dump(report, result, indent=2)
    for case in report["cases"]:
        print(case["platform"], case["fixture"], case["status"])
    if report["status"] != "passed":
        raise SystemExit("Incomplete Robot evidence. Check the sanitized report and inspect logs privately on the runner.")


if __name__ == "__main__":
    main()
