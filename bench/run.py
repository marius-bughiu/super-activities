"""Measure workflow costs and enforce the dispatch and sink allocation budgets."""
import argparse
from datetime import datetime, timezone
import json
import math
import os
from pathlib import Path
import subprocess
import sys


ROOT = Path(__file__).resolve().parents[1]
PROJECT = "bench/Super.Benchmarks"
# (bytes per record, advisory mean nanoseconds per record)
BUDGET = {
    "DispatchBenchmarks.Dispatch(Capture: False)": (184, 250),
    "DispatchBenchmarks.Dispatch(Capture: True)": (1424, 1000),
    "SinkBenchmarks.Enqueue(Full: False)": (216, 250),
    "SinkBenchmarks.Enqueue(Full: True)": (216, 250),
}
SUITE = set(BUDGET) | {"ArgumentCaptureBenchmarks.CaptureInput"} | {
    f"WorkflowBenchmarks.{method}(Steps: 100)"
    for method in ("Plain", "Super0", "Super1", "Super8", "Super0Capture", "Super1Capture", "Super8Capture",
                   "Existing", "ExistingSuper1", "ExistingSuper1Capture")
}


def measurements(directory, dispatch_only):
    results = {}
    for file in directory.glob("*-report-full-compressed.json"):
        for case in json.loads(file.read_text(encoding="utf-8-sig"))["Benchmarks"]:
            name = case["FullName"].removeprefix("Super.Benchmarks.")
            if name in results:
                raise ValueError(f"Duplicate measurement for {name}")
            stats = case["Statistics"]
            memory = case["Memory"]
            mean = stats["Mean"]
            size = memory["BytesAllocatedPerOperation"]
            # A dry run or a missing diagnoser is not evidence that dispatch is allocation-free.
            if (stats["N"] < 3 or memory["TotalOperations"] <= 1 or
                    not math.isfinite(mean) or mean <= 0 or type(size) is not int or size <= 0):
                raise ValueError(f"Invalid measurement for {name}")
            results[name] = {"ns": round(mean, 2), "bytes": size}
    expected = set(BUDGET) if dispatch_only else SUITE
    if results.keys() != expected:
        raise ValueError(f"Missing or unexpected benchmarks: {sorted(results.keys() ^ expected)}")
    return results


def load_previous(path):
    if path is None:
        return {}
    try:
        previous = json.loads(path.read_text(encoding="utf-8"))["measurements"]
        if isinstance(previous, dict) and all(
            type(row["ns"]) in (int, float) and math.isfinite(row["ns"]) and row["ns"] > 0
            and type(row["bytes"]) is int and row["bytes"] >= 0 for row in previous.values()
        ):
            return previous
    except (OSError, KeyError, TypeError, ValueError, OverflowError):
        pass
    print("::warning::Previous measurements unavailable or invalid, skipping trend comparison")
    return {}


def assess(results, previous):
    messages = []
    rows = ["## Workflow costs", "",
            "| Operation | Mean ns | Bytes | Time vs previous | Bytes vs previous |",
            "| --- | ---: | ---: | ---: | ---: |"]
    for name, result in sorted(results.items()):
        elapsed, size = result["ns"], result["bytes"]
        trend, delta = "—", "—"
        if name in previous:
            baseline = previous[name]
            trend = f"{elapsed / baseline['ns'] - 1:+.1%}"
            delta = f"{size - baseline['bytes']:+d}"
        rows.append(f"| {name} | {elapsed:,.2f} | {size:,} | {trend} | {delta} |")
        if name in BUDGET:
            max_bytes, max_ns = BUDGET[name]
            if size > max_bytes:
                messages.append(f"::error::{name} allocated {size} B per record (budget {max_bytes} B)")
            if elapsed > max_ns:
                messages.append(f"::warning::{name} averaged {elapsed:.2f} ns per record (target {max_ns} ns)")
    rows.extend(["", "Dispatch counts one record. Enqueue counts one event construction and admission attempt. "
                     "Workflow methods count one complete 100-step invocation."])
    return "\n".join(rows), messages


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--dispatch-only", action="store_true", help="Run the dispatch and sink PR cases")
    parser.add_argument("--previous", type=Path, help="Previous full run's metrics.json for comparison")
    parser.add_argument("--output", type=Path, help="Fresh artifact directory")
    args = parser.parse_args()
    stamp = datetime.now(timezone.utc).strftime("%Y%m%dT%H%M%SZ")
    output = args.output.resolve() if args.output else ROOT / "artifacts/benchmarks" / stamp
    output.mkdir(parents=True, exist_ok=False)
    subprocess.run(["dotnet", "restore", PROJECT, "--locked-mode", "--configfile", "nuget.config",
                    "-warnaserror:NU1603"], cwd=ROOT, check=True)
    filters = ["*DispatchBenchmarks*", "*SinkBenchmarks*"] if args.dispatch_only else ["*"]
    subprocess.run(["dotnet", "run", "--project", PROJECT, "--no-restore", "-c", "Release", "--",
                    "--filter", *filters,
                    "--job", "Short", "--exporters", "JSON", "--artifacts", str(output)], cwd=ROOT, check=True)
    results = measurements(output / "results", args.dispatch_only)
    commit = subprocess.check_output(["git", "rev-parse", "HEAD"], cwd=ROOT, text=True).strip()
    report = {"revision": commit, "startedUtc": stamp, "measurements": results}
    (output / "metrics.json").write_text(json.dumps(report, indent=2) + "\n", encoding="utf-8")
    summary, messages = assess(results, load_previous(args.previous))
    print(summary)
    if "GITHUB_STEP_SUMMARY" in os.environ:
        with open(os.environ["GITHUB_STEP_SUMMARY"], "a", encoding="utf-8") as handle:
            print(summary, file=handle)
    for line in messages:
        print(line)
    print(f"Results saved in {output}")
    return int(any(line.startswith("::error::") for line in messages))


if __name__ == "__main__":
    try:
        sys.exit(main())
    except (OSError, KeyError, TypeError, ValueError, subprocess.CalledProcessError) as error:
        sys.exit(f"Benchmark check failed: {error}")
