# SampleCompany.Observer

Set `repo` to the absolute path of the trusted Super Activities checkout used to
generate this project. Pass it on every command. This source preview depends on
the experimental observer contracts, which are missing from M.Super.Extensions 1.0.1.
Use the .NET 10 SDK and the .NET 8 runtime.

```sh
repo="/absolute/path/to/super-activities"
dotnet restore tests --locked-mode --configfile "$repo/nuget.config" -p:SuperActivitiesRoot="$repo" -m:1
dotnet build tests -c Release --no-restore -p:SuperActivitiesRoot="$repo" -m:1
dotnet test tests -c Release --no-build -p:SuperActivitiesRoot="$repo" -m:1 -p:TestTfmsInParallel=false
```

Expect four tests per runtime. [StepCounter](src/StepCounter.cs) keeps one counter
per instance and requests no arguments. [The host](tests/StepCounterTests.cs)
adapts a fresh instance for one run or lets Super Initialize discover the assembly
listed in a temporary project. Only a run with lifecycle events reports the count.
The host captures the line locally and sends nothing to a service.
