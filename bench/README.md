# Workflow and dispatcher benchmarks

From the repository root, with the .NET 10 SDK, Python 3.9+ and Git installed, run

```sh
python3 -B bench/run.py
```

The runner restores locked packages, builds in Release and runs [BenchmarkDotNet](https://benchmarkdotnet.org/articles/guides/console-args.html)
with one launch, three warmups and three measured iterations per case (`Short`).
[MemoryDiagnoser](https://benchmarkdotnet.org/articles/configs/diagnosers.html) records managed
allocations per operation. Each run creates a fresh `artifacts/benchmarks/<UTC timestamp>/`
with logs, raw reports in `results/` and a compact `metrics.json` containing the Git revision,
start time and means. Commit or record local edits before comparing revisions.

```sh
# Run just the required CI cases
python3 -B bench/run.py --dispatch-only

# Compare with an earlier local run or downloaded artifact
python3 -B bench/run.py --previous path/to/metrics.json

# Exercise the checks without benchmarking
python3 -B -m unittest discover bench
```

## What counts as one operation

- **Workflow** runs a complete 100-step `Sequence` using a cached definition and invoker with
  fresh workflow state. Each no-op step takes one string input. Super uses 0, 1 or 8 extensions
  that match the steps. A separate preflight counts callbacks and checks the value. The existing
  participant independently subscribes to executing and closed states. It approximates the cost
  of a second tracking consumer. Actual Robot trace costs need [live measurements](../docs/robot-compatibility.md).
- **Scope** compares a `SuperScope` without interceptors against a `Sequence`. Each invokes
  100 direct no-op children with no arguments, tracking or host extensions. Setup verifies
  that both run every child once in order, then warms separate invokers with no counters.
  The reports retain both whole invocations. The summary subtracts `Sequence` from
  `NoInterceptors` and divides by 100 to show the extra cost per child, including a share
  of the fixed cost of entering and leaving the scope.
- **Dispatch** counts one record. The benchmark replays a real child start and close into a warm
  dispatcher with one matching extension and divides by two (`OperationsPerInvoke`). It includes
  context creation, timing, filtering and two counter increments per pair. It excludes host
  scheduling, record creation, registration and network I/O. Setup and cleanup check callback
  counts, states, input visibility, outstanding timings and failure counters.
- **CaptureInput** reads one live input from the retained close record through the dispatcher's
  argument reader. The private delegates bind once in setup. This case has no budget. Pull requests
  run it too, because only a run shows that the delegate still fits the private method. The capture
  path reads arguments on demand. The tracking profile does not subscribe to variables or arguments.
- **Enqueue** constructs one minimal immutable event and calls `TryEnqueue` on a warm
  [sink pipeline](../docs/sink-delivery.md). Each measured iteration makes 8,192 attempts
  against either an empty or full 8,192-slot queue with its reader parked in a prior batch.
  Cleanup releases the reader, drains and checks all counts. Measurements include queue
  growth on admission. They exclude worker startup, export and application-specific
  formatting. Short iterations can trigger a BenchmarkDotNet timing warning.

## Allocation and timing budgets

| Operation | Maximum managed bytes | Advisory mean |
| --- | ---: | ---: |
| Dispatch to one matching extension, capture off | 184 B | 250 ns |
| Dispatch to one matching extension, capture on, one string | 1,424 B | 1,000 ns |
| Construct and enqueue one event | 216 B | 250 ns |
| Construct and reject one event on a full queue | 216 B | 250 ns |
| Super Scope without interceptors, increase over Sequence per direct child | 184 B | 250 ns |

Super Scope uses one capture-off dispatch budget per direct child. The runner compares
the total difference against 18,400 B and 25,000 ns before rounding per-child results.

[The runner](run.py) fails on excess allocations or missing, invalid or duplicate measurements.
The default dispatch path has no allocation headroom. Capture allows for runtime variation in argument
materialization (1,184 B warmed and up to 1,416 B in an early local loop). A deliberate
`GC.KeepAlive(new byte[512])` per record in an isolated checkout raised the results to 752 B
and 1,720 B on the initial baseline and failed both checks. A slower mean produces a warning. Shared runner load and
JIT decisions can move the mean substantially. Repeat on the same host and inspect the raw
distributions before acting on a change. Document repeated measurements and the reason in
the PR before raising a limit.

The job **Tools and packages (ubuntu-latest)** in [CI](../.github/workflows/ci.yml) runs all seven cases
on PRs touching `src/Super.Extensions/`, the harness, shared build settings, feeds or CI itself.
Download `dispatch-results` from that run, including on budget failure.
[Workflow benchmarks](../.github/workflows/benchmarks.yml) runs all cases every Tuesday at
05:37 UTC, on demand and on harness or benchmark workflow PRs. Each scheduled summary
compares matching cases with the last successful scheduled run on the default branch.
Timing changes are percentages and byte changes are signed differences. A missing or unreadable
history leaves the trend blank and the current budget in force. Both artifact types have
90-day retention. Download `benchmark-results` for the full suite.

## Initial local baseline

Recorded against framework revision `fa9922d` on Apple M4 arm64, macOS 27.0.1, SDK 10.0.302
and .NET 10.0.10 at normal process priority. These are in-process host measurements.

| Microbenchmark | Mean ns | Bytes per operation |
| --- | ---: | ---: |
| Dispatch, capture off | 50.51 | 216 |
| Dispatch, capture on | 197.67 | 1,184 |
| CaptureInput | 123.16 | 968 |

| Workflow | Mean µs | Bytes per invocation |
| --- | ---: | ---: |
| Plain | 14.82 | 39,040 |
| Super0 | 1,184.33 | 321,400 |
| Super0Capture | 1,176.48 | 321,404 |
| Super1 | 1,356.00 | 358,163 |
| Super1Capture | 1,428.72 | 648,019 |
| Super8 | 1,844.13 | 548,564 |
| Super8Capture | 1,735.67 | 838,400 |
| Existing | 1,552.42 | 161,592 |
| ExistingSuper1 | 2,400.96 | 455,404 |
| ExistingSuper1Capture | 2,852.65 | 745,236 |

The plain host avoids tracking entirely. Compare `ExistingSuper1` with `Existing` to estimate
the incremental cost for a host already tracking these records. The workflow numbers include
the root, host tracking and setup on every invocation. Use the dispatch cases for the record budget.

## Shared pipeline measurements

The [shared delivery change](https://github.com/marius-bughiu/super-activities/issues/123)
also replaced registry enumeration with a span over the run's snapshot. A repeat on the same
hardware and SDK saved 32 B per dispatch with both capture modes. The capture-off gate now
uses the reduced limit. Each enqueue case uses the original 216 B budget independently.

| Operation | Mean ns | Bytes per operation |
| --- | ---: | ---: |
| Dispatch, capture off | 44.15 | 184 |
| Dispatch, capture on | 174.25 | 1,152 |
| Enqueue, available | 22.94 | 64 |
| Enqueue, full | 17.67 | 48 |

## Tool compatibility

The project is non-packable. BenchmarkDotNet 0.14.0 works with the same
`Microsoft.CodeAnalysis.CSharp` 4.5.0-2.22527.10 used by the locked Studio runtime.
[BenchmarkDotNet 0.15.8](https://www.nuget.org/packages/BenchmarkDotNet/0.15.8)
requires Roslyn 4.14.0 or later, unavailable from the mapped Official feed during baseline
testing. Review upgrades together, keep [source mapping](../nuget.config) intact and run both
the locked restore and a full benchmark before accepting a new toolchain.

The diagnostics client brings in `Microsoft.Extensions.Logging` transitively. The benchmark
project excludes the App Insights version from its central package list so an App Insights
update can leave the benchmark lock unchanged. When updating the harness, check that the
lock records logging as a transitive dependency if the client still needs it.
