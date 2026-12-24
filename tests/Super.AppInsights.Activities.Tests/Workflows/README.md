# Workflow fixtures

Run the [golden tests](../WorkflowGoldenTests.cs) from the repository root.

```sh
dotnet test tests/Super.AppInsights.Activities.Tests -c Release --filter WorkflowGoldenTests
```

The [host](../WorkflowTestHost.cs) loads each XAML definition with `ActivityXamlServices`
and compiles its expressions. It supplies a fake [Robot runtime](../TestRobot.cs) with
project settings, job information and a captured log to `WorkflowApplication`. The
minimal `project.json` declares a dependency for discovery. Its version is a placeholder.
The host resolves the assemblies built by this checkout.

Super Initialize discovers the parameterless App Insights extension. The real Azure Monitor
exporter sends synthetic data to a loopback HTTP receiver. The tests require no Azure account.
The host checks the target key, envelope timestamps and `WorkflowInstanceId` for every event.
It turns **Legacy events** on, because the expected files describe one event per activity.
[TransactionTests](../TransactionTests.cs) check the requests, dependencies and exceptions.
For automatic events it also checks the activity instance ID. Each `Step` or `Resumed step`
line contains the configured event name, activity definition ID, display name, CLR type, state
and either `DurationMs` or `No duration`. The host parses each reported duration using invariant
culture and requires a finite, nonnegative number of milliseconds. The comparison keeps only
the presence or absence of that value.

Each explicit Track Event call produces a single `Event` line with the computed name and
custom properties sorted by key. Track Event itself produces no additional `Step`.
The host checks that these events share a nonzero `OperationId` of 32 lowercase hexadecimal
digits within one run. The resume fixture compares each explicit event's `OperationId`
with that host's `RunContext.TraceId` at the bookmark. The comparison omits runtime IDs and timestamps.
Ordering, duplicates and gaps are significant. The host sets
`Super.Extensions.VolumePolicy` to `{"successPercent":100,"exclude":[]}` so the fixtures
include nested sequences and preserve the order of automatic and explicit submissions.
[VolumePolicyTests](../VolumePolicyTests.cs) exercise the [default policy](../../../docs/volume-control.md)
separately, including a 1,000-iteration loop.

| Fixture | What the test observes |
| --- | --- |
| [CSharpParallel](CSharpParallel.xaml) | C# evaluates to `CSharp 42` in one of two parallel branches. With telemetry disabled the two Track Event calls produce one Robot warning and no events. |
| [VisualBasicCatch](VisualBasicCatch.xaml) | A faulted Throw, a typed catch with a VB expression and a finally block. |
| [Child](Child.xaml) | A parent sequence composes a loaded child definition under one initialization. The child binds an integer `ItemCount` in XAML and exports it as `42`. |
| [Resume](Resume.xaml) | An idle workflow unloads, loads into a second host and resumes its bookmark with the same workflow ID. |

These are hand-authored XAML fixtures based on UiPath's portable project templates.
The two expression fixtures also passed local UiPath CLI analysis and packaging in separate
portable .NET 8 projects. Each reported an Automation Hub URL warning (ST-USG-034).
Desktop Studio authoring, real Invoke Workflow File, isolated processes and live Robot
execution remain separate [compatibility checks](../../../docs/robot-compatibility.md).

## What survives a reload

The test [instance store](../../Super.TestFixtures/MemoryInstanceStore.cs) serializes
the executor to bytes in memory for sequential hosts in one process. A
[separate test](../../Super.Extensions.Tests/PersistenceTests.cs) checks that a variable
survives and the final save removes the completed instance. The store has no crash recovery.

The fixture runs Super Initialize only once, before the bookmark. The first host must flush
its events on unload without a call to `Dispose` from the test. The second host reloads the XAML
and uses a different Robot, connection key and loopback receiver. Both hosts must log
`path=Provider` and discover App Insights once. The second host must log `binding=reload`
before the host resumes the bookmark. The callback sees its own exporter and run context.
The workflow ID survives. The fake Robots supply no job ID, so the first execution has a random trace ID.
The second one keeps it, has the segment number 2 and names the segment ID of the first as its predecessor. From
the second part on, versioned events also carry `run.segment`. The events here have the legacy names and do not change.

With telemetry enabled, the new host sends the bookmark activity's completion, the explicit
`Resumed` event and both enclosing completions. Its automatic events use the new
`Resumed step` setting. All three activities started before unload, so the new host has
no matching start times and must omit `DurationMs` on those completions.
With telemetry disabled after load, the new host records one warning
and sends no events. These tests cover the in-process host. Live Robot reloads still need
verification.

## Update expected events

Each run writes normalized output next to the copied expectations under `bin`.
Review the difference and explain intentional changes in the PR. For example, after
changing the C# fixture, compare both runtimes and copy the reviewed output.

```sh
suite=tests/Super.AppInsights.Activities.Tests
file=CSharpParallel.events.txt
diff -u "$suite/bin/Release/net8.0/Workflows/$file.received" "$suite/bin/Release/net10.0/Workflows/$file.received"
diff -u "$suite/Workflows/$file" "$suite/bin/Release/net10.0/Workflows/$file.received"
cp "$suite/bin/Release/net10.0/Workflows/$file.received" "$suite/Workflows/$file"
dotnet test "$suite" -c Release --filter WorkflowGoldenTests
```

For a new fixture add the XAML, an explicit test and the corresponding `.events.txt` file.
Use only synthetic inputs and keep the assembly list in the host aligned with the fixture.
