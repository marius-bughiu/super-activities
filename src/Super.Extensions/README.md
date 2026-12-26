![Super Activities logo](https://raw.githubusercontent.com/marius-bughiu/super-activities/main/assets/super-activities.png)

# M.Super.Extensions

**Super Initialize** connects a UiPath workflow to the tracking extensions installed
in its project. Extensions can observe activity completions, elapsed time when a
matching start was recorded, and selected workflow events. For Azure telemetry,
install [M.Super.AppInsights.Activities](https://www.nuget.org/packages/M.Super.AppInsights.Activities)
directly. It brings this package with it.

For plugin authors, [M.Super.Extensions.Abstractions](https://github.com/marius-bughiu/super-activities/blob/main/docs/extension-contracts.md)
supplies the sink and observer contracts. NuGet brings the contract assembly with this runtime.
Use [the Orchestrator client](https://github.com/marius-bughiu/super-activities/blob/main/docs/orchestrator.md)
in an activity to read jobs or a Robot asset with the current executor's access provider.

## Select the environment

Use [per-run configuration](https://github.com/marius-bughiu/super-activities/blob/main/docs/configuration.md)
to override project defaults with job variables, named assets, Super Initialize inputs
or a protected machine file. Keep credentials out of project files. Set
`SUPER_DISABLED=true` to suspend tracking or `SUPER_DISABLED_EXTENSIONS` to exclude
specific extension types. The startup log identifies configuration sources.

## Set up a workflow

1. Enable the [UiPath Official feed](https://pkgs.uipath.com/official/index.json)
   for the designer dependency. Install each trusted extension package as a direct
   dependency and confirm it appears in the project's `project.json`.
2. Place **Super Initialize** first in every XAML entry point, including test cases.
   If using [Load Configuration](https://github.com/marius-bughiu/super-activities/blob/main/docs/configuration-activities.md),
   run it immediately before Super Initialize in the same Sequence.
   In a Flowchart, use the start step. In a State Machine, use the first activity
   in the initial state's Entry. **SUPER-001** reports missing, late or disabled
   initialization as an error by default. **SUPER-007** flags coded entry points,
   which need the [adapter for coded workflows](#report-coded-workflows). The [coverage rules and policy template](https://github.com/marius-bughiu/super-activities/blob/main/docs/governance.md)
   also cover isolated calls, persistence, capture settings and handoffs. Review
   Project Settings separately when the analyzer lacks a Studio settings reader.
   A workflow that another one starts in its own executor can [attach without Super Initialize](https://github.com/marius-bughiu/super-activities/blob/main/docs/workflow-attachment.md#attach-without-super-initialize)
   if it receives the caller's trace context.
3. Check `extension inventory` on the Robot startup line. If it lists `none`, check the
   direct dependencies and **Project Settings → Super Extensions → Allowed extension
   types**. A blank list permits all valid declarations. To restrict it, enter
   full type names with exact casing. Extension code runs inside the Robot.

For activity defaults and XAML examples, open `content/docs/overview.md` in the
package. Studio versions that mirror package docs also expose it at
`.local/docs/packages/M.Super.Extensions/overview.md`.

## Report coded workflows

C# code uses `SuperCode` instead of an activity. Copy the [adapter](https://github.com/marius-bughiu/super-activities/blob/main/docs/coded-workflows.md)
into the project once. It starts a run before each coded workflow and completes it afterwards
with the exception, if any. Then report the parts that matter.

```csharp
using (SuperCode.Scope("Post invoices"))
{
    var invoice = SuperCode.Step("Read the invoice", () => Read(path));
    await SuperCode.Step("Post the invoice", () => PostAsync(invoice));
    SuperCode.Track("InvoicePosted", new Dictionary<string, object?> { ["Amount"] = invoice.Amount });
}
```

Extensions, sinks, settings and redaction work as in a XAML workflow. A step rethrows the original
exception. No Studio or Robot has run this yet.

## Follow suspended jobs and separate workflows

A resumed workflow attaches again before its next step and continues the same trace. Each part has a number
and an ID that follow from the job key, and a link to the part before it. A workflow in another executor
continues the trace if you pass **Get Trace Context** to its argument `in_TraceParent`.
[Automatic tests](https://github.com/marius-bughiu/super-activities/blob/main/docs/workflow-attachment.md#verification) cover this with a workflow host, a store
and separate processes. No Robot has run it yet. See the
[open checks](https://github.com/marius-bughiu/super-activities/blob/main/docs/robot-compatibility.md#coverage-across-executors).

## Check a step before it starts

Place steps directly inside [Super Scope](https://github.com/marius-bughiu/super-activities/blob/main/docs/super-scope.md)
after Super Initialize. An `ISuperScopeInterceptor` can allow, deny or wrap each child.
Catch `SuperPolicyViolationException` around the scope to handle a denial. Wrappers can
measure asynchronous work and request up to two retries on an eligible fault. Wrapped
steps cannot persist. Without registered interceptors, every step runs normally.

## Set one policy for all robots

An operator can sign a policy, publish it as an Orchestrator asset or bucket file and name it on each Robot. Every job then
applies it above the settings of the project. A policy can only make settings stricter, for example forbid exception
messages or require an extension. Nothing is read until the operator sets it up. Follow the
[policy guide](https://github.com/marius-bughiu/super-activities/blob/main/docs/signed-policy.md).

## Check tracking and delivery

Place [Get Super Status](https://github.com/marius-bughiu/super-activities/blob/main/src/Super.Extensions/Documentation/activities/GetSuperStatus.md)
after **Super Initialize** or in a Catch block after an initialization failure.
Bind **Status** to a `Super.Extensions.SuperStatus` variable. Its `Attach` property
is null until the first attempt. Inspect `Extensions`, `DisabledExtensions` and
`Sinks` to check what loaded and how many events reached each queue. The activity
reads a snapshot without starting tracking or waiting for exports.

To send a HEAD request to each registered HTTP destination, use **Check Super
Connections**. Inspect `Connectivity` on each sink for the latest UTC check time,
network stage and HTTP status. See [outbound HTTP settings](https://github.com/marius-bughiu/super-activities/blob/main/docs/outbound-http.md)
for proxy configuration, private CA bundles, client certificates and timeouts.

The startup line reports the attachment path, settings sources and redaction policy ID.
After the run, check `Super run summary` for dropped, failed or pending events.
Set `SUPER_DIAGNOSTICS=1` in the job environment for additional Verbose detail.
See the [diagnostic codes and troubleshooting guide](https://github.com/marius-bughiu/super-activities/blob/main/docs/diagnostics.md).

## Connect the traces of several jobs

Super Initialize continues the W3C trace in the job's `TRACEPARENT` variable or in its `in_TraceParent`
argument. **Inject Trace Context** adds the trace to HTTP headers, job arguments or the content of a
queue item, and **Get Trace Context** returns it as text. **Link Trace From Item** connects the processing of
a queue item to the job that added it. Install an exporter such as M.Super.OpenTelemetry.Activities to
send the spans. See [how to connect traces](https://github.com/marius-bughiu/super-activities/blob/main/docs/trace-context.md).

## Write an extension

This C# example prints `Closed` when the root finishes. For a self-hosted
console project, reference this package and the host libraries. The example
uses `UiPath.Workflow` 6.0.0-20240401-07 and `UiPath.Activities.Api` 24.10.1
from the UiPath Official feed. The host supplies the extension explicitly.

```csharp
using System;
using System.Activities;
using System.Activities.Statements;
using Super.Extensions;

var root = new Sequence();
new WorkflowInvoker(root).UseSuperExtensions(root, new[] { new PrintOutcome() }).Invoke();

public sealed class PrintOutcome : IActivityExtension
{
    public string Name => "PrintOutcome";
    public bool AppliesTo(Activity activity) => activity is Sequence;

    public void OnActivityClosed(ExtensionExecutionContext context)
    {
        if (context.IsRoot && context.Settings.ShouldEmit(context.State))
            Console.WriteLine(context.State);
    }
}
```

For Robot discovery, put the public class in a library and declare it in the
same assembly with `[assembly: SuperExtension(typeof(PrintOutcome))]` after
`using Super.Extensions;`. See [discovery and naming](https://github.com/marius-bughiu/super-activities/blob/main/README.md#how-super-finds-extensions).
For [workflow events](https://github.com/marius-bughiu/super-activities/blob/main/docs/workflow-events.md),
implement `IWorkflowEventExtension` and select the categories under **Additional
events** on Super Initialize. Use `context.Run` for job identity and
`TelemetryConventions` for [versioned attribute names](https://github.com/marius-bughiu/super-activities/blob/main/docs/telemetry/1.2.0.md).
Use [SinkPipeline](https://github.com/marius-bughiu/super-activities/blob/main/docs/sink-delivery.md)
to deliver redacted events on a worker. Implement `IStaticActivityFilter` only for filters
whose results stay constant for an activity definition across a run.

Calls to `SinkPipeline.TryEnqueue` inside `OnActivityClosed` share one
[volume policy](https://github.com/marius-bughiu/super-activities/blob/main/docs/volume-control.md)
decision per activity across destinations. On short successful runs the default
keeps the root and up to ten of the slowest other activities. At the root, use
`context.FlushOnCompletion` to drain after selection, even if the root event
is hidden. Read the dispatcher's live counters through `context.Run.Volume`.

## Upgrading from 1.0.1

Upgrade this package and App Insights together. Replace copied extension DLLs
with declared project dependencies. In custom hosts, replace global `Register`
and `Clear` with `UseSuperExtensions` per host. The host owns the supplied
instances. Migrate attached settings to [activity rules](https://github.com/marius-bughiu/super-activities/blob/main/docs/activity-rules.md).
For immediate submission of eligible completions, including nested `Sequence`
activities, set `Super.Extensions.VolumePolicy` to `{"successPercent":100,"exclude":[]}`.
Rate and queue limits still apply.

## Limits and data handling

Tracking records can arrive after the activity runs. A tracking callback cannot prevent
execution. An attachment failure normally logs a warning and lets the workflow
continue. Review [attachment behavior](https://github.com/marius-bughiu/super-activities/blob/main/docs/workflow-attachment.md)
and the [Robot compatibility matrix](https://github.com/marius-bughiu/super-activities/blob/main/docs/robot-compatibility.md)
before deployment. Windows-Legacy is unsupported. Studio Desktop and live Robot
checks remain pending.

If one extension enables argument capture, every applicable extension can see
the redacted string snapshots. Read `context.Arguments` as strings even for numeric inputs.
Choose masking, omission or credential-backed tokens in the
[redaction policy](https://github.com/marius-bughiu/super-activities/blob/main/docs/redaction-policy.md). Super also [masks the passwords and secrets](https://github.com/marius-bughiu/super-activities/blob/main/docs/secret-masking.md) that the workflow reads. Review the [capture rules](https://github.com/marius-bughiu/super-activities/blob/main/docs/telemetry-capture.md)
before enabling capture. See [security advisories](https://github.com/marius-bughiu/super-activities/security/advisories)
and [telemetry cleanup](https://github.com/marius-bughiu/super-activities/blob/main/docs/telemetry-remediation.md)
if sensitive data may have been sent.

## Security review

The [security page of this package](https://github.com/marius-bughiu/super-activities/blob/main/docs/security/M.Super.Extensions.md)
lists every connection, local file, secret and permission. It also says what happens when something fails.

## Verify the package

Use the [release verification guide](https://github.com/marius-bughiu/super-activities/blob/main/SECURITY.md#verify-a-release)
to check the original GitHub archive and CycloneDX inventory with `gh attestation verify`.
For NuGet.org downloads, run `dotnet nuget verify --all` on the package, then verify the
extracted `lib/net6.0/Super.Extensions.dll` against the release workflow and commit.
