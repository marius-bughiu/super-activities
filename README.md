<img src="assets/super-activities.png" alt="Super Activities" width="120" align="left" />

# Super Activities for UiPath

**Production-grade monitoring and extensibility for your UiPath automations — drop in one activity and see every step.**

Stream every activity your robot runs straight to **Azure Application Insights** for real-time dashboards, alerting, and end-to-end observability. No per-activity wiring, no boilerplate.

<br clear="left" />

## Why Super Activities?

- **See everything.** Every activity emits a rich telemetry event — name, status, duration, and (optionally) argument values — so you can trace, measure, and alert on your automations like first-class software.
- **One activity, whole process.** Add **Super Initialize** at the top of `Main` and the entire run is instrumented, including the workflows it invokes. That's it.
- **Configured where it belongs.** Set your Application Insights key and toggle argument capture in **Project Settings** — no code, no hardcoded secrets in the workflow.
- **Built-in guardrails.** A Workflow Analyzer rule flags any process that forgot to add Super Initialize, so monitoring never silently goes dark.
- **Extensible by design.** A clean framework for adding cross-cutting behavior — telemetry, logging, auditing — across every activity, that other packages can build on.

## Packages

| Package | What it gives you |
| --- | --- |
| **M.Super.AppInsights.Activities** | Azure Application Insights monitoring for UiPath — automatic per-activity telemetry. |
| **M.Super.Extensions** | The **Super Initialize** activity, project extension discovery, runtime dispatch and the analyzer rule. |
| **M.Super.Activities** | Handy building-block activities for everyday automation. |

## Quick start

1. Enable the **Official** package source in Studio and install **M.Super.AppInsights.Activities**. It brings **M.Super.Extensions** with it. For the published 1.0.1 packages, enable *Include Prerelease* to resolve their designer dependency.
2. Drop **Super Initialize** as the first activity in **Main**.
3. Open **Project Settings → App Insights** and paste your **Instrumentation Key** (a key or full connection string). Optionally enable **Capture arguments**.
4. Run. Open Application Insights and query your activity stream:

   ```kusto
   customEvents
   | where name == "Activity"
   | project timestamp,
             tostring(customDimensions.ActivityName),
             tostring(customDimensions.State)
   | order by timestamp desc
   ```

Each activity shows up with `ActivityName`, `State`, `WorkflowInstanceId`, and (when capture is on) `Arg.*` values.

The Studio designers depend on `System.Activities.ViewModels` from the [UiPath Official feed](https://pkgs.uipath.com/official/index.json).
The package lists the [UiPath MSSA](https://www.uipath.com/hubfs/legalspot/UiPath_MSSA.pdf) as its license.
Source builds use stable version `1.20251103.2`. See the [build guide](https://github.com/marius-bughiu/super-activities/blob/main/CLAUDE.md#designer-compatibility) for compatibility checks.

### What happens when a workflow ends

When the tracked root closes, faults or is canceled, Super asks Application Insights to send
the buffered events on a worker thread. **Project Settings → App Insights → Flush timeout (seconds)**
limits how long the workflow waits. The default is **5 seconds**. Choose 1–30 seconds. An invalid
setting falls back to 5. A slow send can continue in the background after the workflow returns.

The Robot log reports a timeout or send failure once at the end of the run. For an HTTP rejection
such as 403 or 429 the warning includes the status code. Super omits the response body and exception
text. A successful flush cannot confirm that every event was ingested. The in-memory channel has
no durable queue. During a graceful process exit or plugin unload, Super stops accepting events,
lets calls already in progress finish, sends the last batch and releases the channels it owns.
All clients share one shutdown window capped at the longest configured timeout. The Robot log
reports failures or timeouts during shutdown without repeating a warning for the same batch.
Events can be lost when that window expires or the process is killed. An aborted job may never
emit a terminal root record.

Self-hosted clients can call `AppInsightsActivityExtension.Flush()` after sending custom events.
It uses the same timeout. If you supply your own `TelemetryConfiguration`, you own its lifetime.
Super can observe SDK diagnostics from explicit sends and the background sender it creates.
Independent background sends from a caller-owned channel may have separate diagnostics.

### What capture and Track Event send

Super keeps secrets out of telemetry by default. The same rules cover argument capture (`Arg.*`) and **Track Event** properties:

- **Secrets by type are never sent.** A `SecureString`, a credential (such as `NetworkCredential`), a certificate, a stream, a delegate, or a `byte[]` or any other sequence of bytes is sent as `[redacted:<type>]`; characters (`char[]`) are sent as text, also when it sits inside another object or Newtonsoft JSON, whatever type the member is declared as.
- **Secrets by name are never sent.** An argument or property whose name contains `password`, `pwd`, `secret`, `token`, `key`, `credential`, `authorization` or `cookie` (case ignored) is left out. Inside JSON, JSON text held in a string (a request body, say) or in a member's name included, such a key's value becomes `[redacted]`, and so does the value of a `{Key, Value}` or `{Name, Value}` pair whose key is such a name or an object holding one (an object under `Key` is itself sent as `[redacted]`; a live one isn't read to judge it, so it withholds the `Value` too), also beside other members, as in a list of HTTP headers, cookies or app settings (`{"name": "DB_PASSWORD", "value": …, "slotSetting": false}`). Comments in JSON that could hide such a name are dropped. Text that starts like JSON but can't be read (cut off, or in single quotes) is sent as `[unformattable:String]` when it contains such a name, a `\u` escape or one of Super's markers, and JSON text over 1,000,000 characters long, or JSON held in JSON more than four levels deep, always is. An object that refers back to itself is sent as `[unformattable:<type>]` where it loops. A pair's label, a member's name or a dictionary key with one of Super's markers anywhere in it, or holding JSON that can't be checked, withholds the value it labels. A value withheld by its name or its pair's label is never read: its getter isn't run, and a list in it isn't enumerated.
- **Your project's logging exclusions apply.** An activity whose display name matches one of the project's `excludedLoggedData` patterns sends no argument values; UiPath's defaults are `Private:*` and `*password*`. An activity with its **Private** flag set sends none either, where the activity exposes that flag.
- **An activity's arguments, and Track Event's properties, are judged as one object.** A `Key` or `Name` argument that names a secret withholds the `Value` argument (an Add To Dictionary with key `password`, say), though the `Key` argument itself is left out, and so does one that isn't captured (an In/Out `Key` while outputs aren't). A `Key` or `Name` that isn't text, a number, an enum, a GUID, a date or a time withholds the `Value` too, without being read: reading it could run its getters, or use up a sequence the workflow still needs. A Track Event property whose name holds JSON or a `\u` escape is left out with its value.
- **Inputs only.** Output and In/Out arguments, which can carry what an activity fetched or wrote (an asset's value, say), aren't captured unless you turn on **Capture output arguments**. Variables are never captured.
- **Safe shapes.** A `DataTable` is sent as its row count and columns (`DataTable(rows: 2; columns: Name:String, Amount:Decimal)`), never its cells; an exception as its type and message, the message checked as any text (JSON in it has its names checked); dates in ISO 8601. Records, anonymous types and key/value pairs are sent as JSON under the name rule. A tuple's items have no names at run time, so only their types are sent (`ValueTuple(String, String)`), or `[redacted:<type>]` when an item is text that names a secret; a pair or dictionary entry it labels then has its value withheld too. Groups from `GroupBy` or `ToLookup` are sent as `{Key, Value}` pairs. Tasks, lazy values, readers and queries are sent as their type, never read. Values longer than 1024 characters are cut and marked `...[truncated, N chars]`. Newtonsoft JSON whose text would pass 4,000,000 characters, counting at least 32 for each value (one long string shared by many values, say, or a million empty lists), is sent as `[unformattable:<type>]` without that text being built.

Captured values of other types are sent with their own string form, as before, checked as any text: a string form that is JSON has its names checked. Track Event writes them as JSON (their public properties), with the rules above applied at every depth to what each value actually is; a value it can't write is sent as `[unformattable:<type>]`, and the Robot log says why. An extension that captures arguments receives the live values, minus the names and types above; it should write them with `context.Redaction` before sending them anywhere. Under **Project Settings → Super Extensions** you can add sensitive names and types, include output arguments, and change the length limit; Track Event uses the settings of the workflow that sends the event.

## How Super finds extensions

**Breaking change since 1.0.1.** Upgrade **M.Super.Extensions** and
**M.Super.AppInsights.Activities** together. Earlier App Insights packages lack the declaration
required by this version. Remove any copied plugin DLLs from your deployment procedure.

1. Install each extension package as a direct [project dependency](https://docs.uipath.com/studio/standalone/latest/user-guide/managing-dependencies).
   Confirm it appears under `dependencies` in the process's `project.json`, including after
   removing unused packages. App Insights can be the only direct Super dependency.
2. Optionally restrict **Project Settings → Super Extensions → Allowed extension types**.
   Enter exact, case-sensitive full names separated by commas or semicolons. To allow only
   App Insights, enter `Super.AppInsights.Activities.AppInsightsActivityExtension`.
   Blank permits every valid declaration. Wildcards are unsupported.
3. Check the first **Super Initialize** log entry containing `extension inventory`. It lists the
   selected types, assembly versions and file SHA-256 digests, or `none`. An unavailable file
   has no digest. A dormant App Insights extension still appears in the inventory.

Super reads the process directory reported by the Robot's job information. A missing directory
or unreadable manifest disables automatic discovery. For each direct dependency, Super asks the
host's [.NET load context](https://learn.microsoft.com/en-us/dotnet/core/dependency-loading/loading-managed)
for an assembly with the package ID as its simple name. For `M.Super.*` it drops the `M.` prefix.
It skips design assemblies and never searches folders. The host resolves the version.
If the host cannot resolve the package assembly, check the installed version and the run log.
The [Robot compatibility matrix](https://github.com/marius-bughiu/super-activities/blob/main/docs/robot-compatibility.md)
separates CLI checks from live verification. Successful attachment logs the runtime versions and OS. In-process tests cover .NET 8 and 10 with a Robot API test double.

Extension authors should declare each public, concrete implementation in its own assembly.
It needs a public parameterless constructor.

```csharp
using Super.Extensions;
[assembly: SuperExtension(typeof(Contoso.Audit.AuditExtension))]
```

Super checks the allow-list before constructing an extension. In a name collision it keeps the
first instance and logs both assemblies. Only assembly metadata is cached between jobs. The
run releases discovered disposable extensions after its final root record. An abort may skip
that record. Install only packages you trust. Extension code runs inside the Robot, and a type
name or file digest cannot authenticate its publisher. Review your feeds and
[package signature settings](https://docs.uipath.com/robot/standalone/latest/admin-guide/package-signature-verification).

### Migrating a self-hosted workflow

Replace `SuperExtensions.Register` and `Clear` with an explicit list on each `WorkflowInvoker` or
`WorkflowApplication`. Replace `AppInsights.Register` and `RegisterFromProjectSettings` with
`Create` and `CreateFromProjectSettings`. Keep the instances alive until the last run finishes.

```csharp
using var telemetry = AppInsights.CreateFromProjectSettings(settings);
var invoker = new WorkflowInvoker(root).UseSuperExtensions(
    root, new[] { telemetry }, captureArguments: telemetry.CapturesArguments,
    projectSettings: settings);
invoker.Invoke();
```

The host owns the supplied instances. Registration takes a snapshot of the list.
`SuperRuntime.Host` and `ProjectSettings` are read-only to callers. Pass a settings reader
to the host overload to configure redaction, capture and the failure threshold. In an activity,
use `SuperExtensions.ForRun(context)` to read the current registry. For property grids or XAML,
call `SuperExtensions.EnableDesignTime(extensions)` once. `SuperExtensions.All` exposes the
design-time list, separate from Robot jobs.

## How it works

`Super Initialize` runs first and wires up the whole execution. Subsequent activities at any depth, including non-isolated invoked workflows, report through the framework.

Extensions can't stop a running workflow. If an extension throws while the workflow runs, Super logs a warning (extension, callback and exception type) and the workflow carries on; other extensions keep receiving events. An extension whose `AppliesTo` check or one of whose callbacks fails 10 times in a row is disabled for the rest of the run, with one warning saying so. Change that limit in **Project Settings → Super Extensions → Extension failure threshold**.

Each workflow gets one dispatcher. The first successful Super Initialize seals its extension
list for that run. Repeating it in a loop keeps the same instances and avoids duplicate events.
After a failed attach, the next Super Initialize retries. A nested `WorkflowInvoker` gets its
own dispatcher and failure counts. A dispatcher already installed by `UseSuperExtensions`
keeps its `captureArguments` choice. Super warns if an extension requests unavailable arguments.

Super attaches through internals of the workflow runtime, which a Robot update can change. If it can't attach, the workflow runs without extensions and Super logs a warning for each attempt, naming the step, the missing runtime member and the runtime versions. To stop the job instead, turn on **Project Settings → Super Extensions → Fail the job if Super can't attach**: Super Initialize then throws a `SuperAttachException`, which a Try Catch can handle.

## Building from source

Install the .NET 10 SDK. The activity assemblies target `net6.0` for the UiPath host. The SDK
resolves package versions from `Directory.Packages.props` and uses a repository-local package cache.

```powershell
dotnet restore --locked-mode
.\pack.ps1   # builds, auto-versions (1.0.1-alpha.<n>), writes .nupkg to .\artifacts
dotnet nuget add source <repo>\artifacts -n super-local
```
