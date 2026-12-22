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
The host checks the target key and envelope timestamps. For step events it also checks the
workflow ID and presence of an activity instance ID. It omits those variable values from the
comparison. Each line contains the configured event name, activity definition ID, display name,
CLR type and state. Explicit Track Event calls produce an `Event` line with the computed name.
Ordering, duplicates and gaps are significant.

| Fixture | What the test observes |
| --- | --- |
| [CSharpParallel](CSharpParallel.xaml) | C# evaluates to `CSharp 42` in one of two parallel branches. A second run disables telemetry. |
| [VisualBasicCatch](VisualBasicCatch.xaml) | A faulted Throw, a typed catch with a VB expression and a finally block. |
| [Child](Child.xaml) | A parent sequence composes a loaded child definition under one initialization. This models non-isolated invocation. |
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

At the bookmark callback the new host sees zero registered extensions. The dispatcher
belongs to the old host. The fixture runs Super Initialize again after the bookmark, so
the new exporter misses the bookmark activity's completion. The test explicitly disposes
the first exporter on unload because the root has not closed. This does not establish
automatic flushing or reattachment on a Robot.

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
