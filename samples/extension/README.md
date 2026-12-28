# Build a portable Super observer

Generate a .NET 6 library and an xUnit host that runs a workflow in process.
The [observer](template/src/StepCounter.cs) counts closed steps and prints the total
at run completion. The [tests](template/tests/StepCounterTests.cs) exercise both
explicit registration and discovery by **Super Initialize**. They use synthetic
inputs and a fake executor. No Studio, Robot, tenant or telemetry service is needed.

This starter builds against source. **M.Super.Extensions 1.0.1** predates
`IActivityObserver`, `SuperExtensionAttribute` and `SuperExtensions.Adapt`.
Abstractions and Core are unreleased. [Issue #10](https://github.com/marius-bughiu/super-activities/issues/10)
tracks template packaging and publication.

## Try it

Use the [.NET 10 SDK](../../global.json) and the .NET 8 runtime. Review the
[template](template) and choose a trusted checkout of this revision. Both templates
and referenced projects can run code. Keep the checkout available for future builds.

In Bash, start in an empty directory outside the checkout. Set `repo` to the absolute
path of the checkout. The private template hive keeps your usual template list unchanged.
Choose a dotted C# name you control, such as `Acme.Observer`. Avoid the reserved
`M.Super.` prefix and the `.Design` suffix because [discovery](../../README.md#how-super-finds-extensions)
treats them specially.

```sh
repo="/absolute/path/to/super-activities"
hive="$PWD/template hive"
dotnet new install "$repo/samples/extension/template" --debug:custom-hive "$hive"
dotnet new super-extension -n Acme.Observer --no-update-check --debug:custom-hive "$hive"
dotnet new uninstall "$repo/samples/extension/template" --debug:custom-hive "$hive"
cd Acme.Observer
dotnet restore tests --locked-mode --configfile "$repo/nuget.config" -p:SuperActivitiesRoot="$repo" -m:1
dotnet build tests -c Release --no-restore -p:SuperActivitiesRoot="$repo" -m:1
dotnet test tests -c Release --no-build -p:SuperActivitiesRoot="$repo" -m:1 -p:TestTfmsInParallel=false
```

Restore uses the checkout's [feed mappings](../../nuget.config) and may need network
access. Build and test can then run offline. Expect four passing tests on each runtime.
With only the .NET 10 runtime, add `-f net10.0` to the test command.
Pass `SuperActivitiesRoot` on every command after generation. If the build asks for
it, check that `repo` contains both `src/Super.Extensions.Abstractions` and
`src/Super.Extensions`, then repeat the locked restore.

## What to change

Start with `src/StepCounter.cs` and `tests/StepCounterTests.cs`. The library references
only Abstractions. Keep the assembly declaration, public parameterless constructor
and unique observer name. The host supplies the workflow runtime. Its synthetic
`project.json` declares the generated assembly as a direct dependency.

`SuperExtensions.Adapt` supplies one observer to the host. The test captures
`Completed steps 1` for one child. With discovery, expect `Completed steps 2` for
**Super Initialize** and the inner sequence. Both counts exclude the workflow root.
Turning off **Additional events → Run lifecycle** leaves the observer in the startup
inventory but suppresses that line. Omitting the dependency removes the observer.
See the [extension contracts](../../docs/extension-contracts.md) for the experimental
API, callback timing and per-run ownership.
