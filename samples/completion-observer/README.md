# Run the completion observer without Studio

This source sample calls the experimental [observer contract](../../docs/extension-contracts.md)
directly. The released NuGet 1.0.1 packages predate this API.

## Prepare once

Use a Git checkout of this revision and a stable [.NET 10 SDK](../../global.json)
(10.0.100 or later in the 10.0 series). The SDK includes the runtime for
the probe. You don't need a .NET 6 runtime, Studio, a Robot or credentials.

From the repository root in Bash or PowerShell, leave `NUGET_PACKAGES` unset and run
the locked restore. An empty [repository cache](../../nuget.config) needs NuGet access
for the .NET 6 targeting packs, MinVer and the public API analyzer. NuGet can also
check for advisories during restore.

```sh
dotnet restore samples/completion-observer --locked-mode --configfile nuget.config -warnaserror:NU1603
```

## Build and run offline

Keep the restored files in this checkout. Run both commands from the repository root.

```sh
dotnet build samples/completion-observer -c Release --no-restore
dotnet run --project samples/completion-observer -c Release --no-build
```

The second command exits with code 0 and prints one line.

```text
Received 1 Completed event.
```

The [probe](CompletionProbe.cs) creates a [CompletionObserver](../../tests/Super.ContractSample/CompletionObserver.cs)
from the sample library and sets `Publish` to append events to an in-memory list.
It calls `OnRun` with a synthetic `RunStage.Completed` and `RunOutcome.Closed`.
If the list doesn't contain exactly one event named `Completed`, the probe writes
`Expected exactly one Completed event.` to standard error and exits with code 1.
It sends nothing over the network. This checks the callback only. It doesn't
exercise workflow discovery, queue delivery or Robot compatibility.

## Next in Studio

- **Building from source?** [Register your own observer](../../docs/extension-contracts.md#observe-completions)
  as a direct project dependency. Put **Super Initialize** first and select
  **Additional events → Run lifecycle**. Your observer must handle its own events.
  Studio won't supply this probe's callback.
- **Using NuGet 1.0.1?** [Install the released extension](../../docs/getting-started.md#install-in-studio)
  in a blank Windows process and [check loading with the key left blank](../../docs/getting-started.md#check-loading-without-azure).
