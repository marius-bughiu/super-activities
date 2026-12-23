# Compare telemetry assembly binding

Run from the repository root with Python 3.9+, the .NET 10 SDK on `PATH` and the
selected .NET runtimes installed. Use `dotnet --list-runtimes` to check availability.
The first command runs all three runtimes. Repeat `--target` to select a subset.

```sh
python3 tools/robot-checks/binding/check.py
python3 tools/robot-checks/binding/check.py --target net8.0 --target net10.0
```

The driver builds five temporary console projects outside the solution. It copies
the repository's `nuget.config` for package restore. Only the diagnostic pins the
candidate package versions in [check.py](check.py). Restore needs access to the
configured feeds or an existing package cache. The `super` candidate references
[Super.OpenTelemetry.Activities](../../../src/Super.OpenTelemetry.Activities), which
the driver builds from this checkout.

Each candidate runs the same [workflow activity](Probe.cs) twice in fresh processes.
The standalone process resolves its own dependencies. The [preloaded host](Host.cs)
starts a `System.Diagnostics.Activity` before loading the candidate through the
default assembly load context. Both processes construct the SDK objects without
requesting tokens, recording events or invoking export. The `super` candidate runs
a small workflow and must deliver its trace to a loopback receiver. The probes use
loopback endpoints and synthetic IDs, and the driver disables SDK statistics.

Read each line for the runtime, candidate, host mode and observed assembly versions.
`EXPECTED BINDING FAILURE` records a real `FileLoadException` with the expected
`System.Diagnostics.DiagnosticSource` version. The `super` candidate brings no copy
of that assembly and must succeed on every runtime. The driver exits zero when all
observations match the recorded baseline. Unexpected success, a different failure
or a missing runtime produces a nonzero exit. These in-process results do not
establish [live Robot compatibility](../../../docs/robot-compatibility.md).

Run the driver tests without .NET or package restore using
`python3 -B -m unittest discover tools/robot-checks/binding`.
