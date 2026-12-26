"""Run one part of the test suites, two suites at a time and the longest first.

With --tfm this measures coverage on one runtime. With --all it runs every suite on both runtimes.
With --list it only prints the names of the suites in the part.
"""

import argparse
from concurrent.futures import ThreadPoolExecutor, as_completed
from pathlib import Path
import re
import subprocess
import sys
import time

import check


TESTS = Path(__file__).resolve().parents[2] / "tests"
# Seconds on the runners of GitHub, the mean of Windows and Linux on 2026-12-26. They only balance the parts.
# First with coverage and servers on one runtime, then on both runtimes without them.
SECONDS = {
    "IconRender.Tests": (4, 3),
    "ReleaseTools.Tests": (20, 86),
    "Super.Activities.Tests": (12, 21),
    "Super.AppInsights.Activities.Tests": (45, 84),
    "Super.Audit.Activities.Tests": (40, 150),
    "Super.Banking.Activities.Tests": (9, 14),
    "Super.Calendar.Activities.Tests": (11, 13),
    "Super.Cli.Tests": (270, 370),
    "Super.CodingAgents.Activities.Tests": (25, 45),
    "Super.Config.Activities.Tests": (8, 14),
    "Super.Coordination.Activities.Tests": (240, 70),
    "Super.Data.Activities.Tests": (33, 70),
    "Super.DataProtection.Activities.Tests": (16, 24),
    "Super.Diagnostics.Activities.Tests": (24, 35),
    "Super.Edi.Activities.Tests": (9, 9),
    "Super.Extensions.Core.Tests": (11, 18),
    "Super.Extensions.Tests": (80, 168),
    "Super.Governance.Activities.Tests": (42, 58),
    "Super.Guardrails.Activities.Tests": (5, 3),
    "Super.Http.Activities.Tests": (12, 27),
    "Super.Json.Activities.Tests": (14, 24),
    "Super.Mcp.Activities.Tests": (120, 245),
    "Super.Messaging.Activities.Tests": (28, 47),
    "Super.Messaging.Kafka.Activities.Tests": (108, 213),
    "Super.Messaging.RabbitMQ.Activities.Tests": (9, 13),
    "Super.Messaging.ServiceBus.Activities.Tests": (23, 44),
    "Super.OpenTelemetry.Activities.Tests": (55, 106),
    "Super.SecOps.Activities.Tests": (240, 63),
    "Super.Siem.Activities.Tests": (240, 462),
    "Super.Testing.Activities.Tests": (30, 43),
}
# For a suite that nobody has measured yet.
DEFAULT = (60, 90)


def suites(tfm=None):
    # The suites of the tools need .NET 10.
    activities = set(check.suites())
    found = {project.stem for project in TESTS.glob("*.Tests/*.Tests.csproj")}
    if not activities <= found:
        raise ValueError(f"No test project for {sorted(activities - found)}")
    return sorted(found if tfm in (None, "net10.0") else activities)


def split(names, count, column):
    parts = [[] for _ in range(count)]
    totals = [0] * count
    for name in sorted(names, key=lambda name: (-SECONDS.get(name, DEFAULT)[column], name)):
        shortest = totals.index(min(totals))
        parts[shortest].append(name)
        totals[shortest] += SECONDS.get(name, DEFAULT)[column]
    return parts


def select(part, tfm=None):
    match = re.fullmatch(r"([1-9])-of-([1-9])", part)
    if not match or match[1] > match[2]:
        raise ValueError(f"Expected a part such as 1-of-2, not {part}")
    return split(suites(tfm), int(match[2]), 0 if tfm else 1)[int(match[1]) - 1]


def command(suite, tfm=None):
    start = ["dotnet", "test", f"tests/{suite}", "-c", "Release", "--no-build"]
    end = ["--", "RunConfiguration.TreatNoTestsAsError=true"]
    if not tfm:
        return [*start, "-p:TestTfmsInParallel=false", *end]
    if suite in check.suites():
        start += ["--settings", "tests/coverage.runsettings", "--collect:XPlat Code Coverage"]
    return [*start, "-f", tfm, "--logger", "trx;LogFileName=results.trx",
            "--results-directory", f"TestResults/{suite}", *end]


def run(names, tfm=None, execute=subprocess.run):
    """Runs all suites, also after a failure, and returns the failed ones."""
    def one(suite):
        print(f"Started {suite}", flush=True)
        start = time.monotonic()
        result = execute(command(suite, tfm), stdout=subprocess.PIPE, stderr=subprocess.STDOUT, cwd=TESTS.parent)
        return suite, result, time.monotonic() - start

    failed = []
    with ThreadPoolExecutor(2) as pool:
        for finished in as_completed([pool.submit(one, suite) for suite in names]):
            suite, result, seconds = finished.result()
            state = "Passed" if result.returncode == 0 else "FAILED"
            print(f"{state} {suite} in {seconds:.0f} s", flush=True)
            sys.stdout.buffer.write(result.stdout + b"\n")
            sys.stdout.buffer.flush()
            if result.returncode:
                failed.append(suite)
    return failed


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("part", help="For example 1-of-2")
    mode = parser.add_mutually_exclusive_group(required=True)
    mode.add_argument("--tfm", choices=["net8.0", "net10.0"])
    mode.add_argument("--all", action="store_true")
    parser.add_argument("--list", action="store_true")
    args = parser.parse_args()
    names = select(args.part, args.tfm)
    if args.list:
        print(*names, end="")
        return
    failed = run(names, args.tfm)
    if failed:
        sys.exit(f"::error::Failed: {', '.join(failed)}")


if __name__ == "__main__":
    main()
