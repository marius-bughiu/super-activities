# What can leave a workflow

**Start with argument capture off.** If you need values, use the [redaction policy](redaction-policy.md)
with `allowListOnly` and [activity rules](activity-rules.md) to permit only reviewed arguments.
The built-in detectors can miss personal data in free text such as `Message = "call me at 555-0100"`.
Keep secrets out of activity names, event names, labels and exception messages.

If capture was already enabled, [review stored events, restrict access and rotate exposed credentials](telemetry-remediation.md).

Super [masks the passwords and secrets that a workflow reads](secret-masking.md) in every text that it filters.

These examples assume default masking, eligible inputs and [legacy events](app-insights-transactions.md#move-from-the-events-of-version-1)
with their original dimension names. A dependency has the same value under
`io.github.marius_bughiu.super.activity.argument.` plus the name.

| Source | Example | Application Insights output |
| --- | --- | --- |
| Captured input | `Message = "ready"` | `Arg.Message` with value `ready` |
| Captured input | `Message = "card 4111 1111 1111 1111"` | `Arg.Message` with value `card 411111******1111` |
| Captured input | `Password = "example"` | Property omitted |
| Captured input | `Login` holding a NetworkCredential | `Arg.Login` with value `[redacted:NetworkCredential]` |
| Track Event property | `Body` holding `{"token":"example","count":2}` | `Body` with the token value replaced by `[redacted]` and the count preserved |
| Track Event property | `Name = "DB_PASSWORD"` paired with `Value` | Value withheld |
| Captured table | Two rows with Name and Amount columns | Row count, column names and types. Cell contents are omitted. |

## Where filtering takes place

The default provider reads arguments on demand when any selected extension opts in at binding.
A host that creates the dispatcher chooses capture explicitly. Capture includes inputs by default.
**Capture output arguments** also permits Output and In/Out values. Super requests no variables
and reads no arguments during [replay](workflow-attachment.md). Review nested implementation
activities, which can also produce records.

Super excludes inputs and child expressions of activities implementing `ISuppressArgumentCapture`,
including Super Initialize, Track Event and the [data protection activities](data-protection.md). It also excludes activities with **Private** set to
true and activities whose display names match a project exclusion. It reads
`runtimeOptions.excludedLoggedData` from the process's `project.json`, with `Private:*` and
`*password*` as fallbacks. An excluded container also withholds values and
fault messages for its nested steps and expressions in the same workflow.
This does not change the capture settings of later siblings or separately
invoked workflows. Excluded activities can still emit identity and state.
[MCP Client Scope](mcp.md#know-what-telemetry-sees), [Coding Agent Scope](coding-agents.md#follow-each-run) and
[If Feature Enabled](feature-flags.md#read-the-result) exclude only their own inputs, not the steps inside them.
The [flight recorder](flight-recorder.md) follows the same exclusions.
With [failure snapshots](failure-snapshot.md),
[security event inputs](security-events.md#record-selected-inputs) or
captured text in [OpenTelemetry traces](opentelemetry.md#private-data) or
[App Insights dependencies](app-insights-transactions.md#private-data) enabled, the dispatcher
omits exception-valued arguments across all listeners to avoid duplicating
fault text in ordinary activity records. Save Failure Snapshot also suppresses
automatic capture of its inputs, outputs and argument expressions.

With a nonempty rule set, only argument names listed by the first matching rule are eligible.
With `allowListOnly`, leaving **Activity rules** blank or setting it to `[]` withholds every
argument. Label checks still consider the original arguments, including omitted labels.

The dispatcher applies the run's policy **before activity callbacks**. Every applicable
`IActivityExtension` can see the same read-only snapshot in `context.Arguments`. The dictionary
retains its `object?` value type for compatibility. Its values are already formatted strings.
Use them directly. A portable observer must request `ObserverCapabilities.Arguments` to receive them.

**Track Event** sends explicit properties independently of argument capture and activity rules.
The policy's `properties` list controls these names. An empty list under `allowListOnly` withholds
all explicit properties. [Workflow fault observers](workflow-events.md#faults) can receive filtered
messages even with capture off. The [App Insights](app-insights-transactions.md#private-data) and
[OpenTelemetry](opentelemetry.md#private-data) exporters send the type of an exception. They send
argument values and filtered messages only after a separate opt-in for each, and never a stack trace.

**Log messages** leave the Robot only if [Send log messages](logs.md#private-data) of the OpenTelemetry package is on,
in the project or through the variable `SUPER_OPENTELEMETRY_LOGS`. The same policy and rules filter them, but they need
no argument capture. A logged exception then leaves with its type and message, also without the opt-in for exception messages.

**Install only trusted extensions.** They execute in the workflow process and can access
activity definitions and [run metadata](run-context.md). For new properties, call
`context.Redaction.SerializeProperties` with the complete set so Super can check label pairs.
`SinkPipeline` checks event names and properties before queuing. Enqueue within the callback
to use the run policy. [Volume selection](volume-control.md) runs after redaction, so
sampling cannot restrict what an extension sees in a callback. Outside a run's scope,
the queue uses the built-in defaults.

## Shared filtering rules

Add project-specific name fragments and sensitive types under **Project Settings → Super Extensions**.
Use fixed property names that contain no personal data.

| What Super checks | What reaches the observer or sink |
| --- | --- |
| Names containing `password`, `pwd`, `secret`, `token`, `key`, `credential`, `authorization` or `cookie`, ignoring case | Super omits matching top-level arguments and properties. Matching JSON fields use `[redacted]`. It also drops property names it cannot check. |
| Sensitive types, including SecureString, credentials, certificates, streams, delegates and byte sequences | A marker names the type. Checks apply inside serialized structures, including Newtonsoft JSON. Character arrays can become readable text. |
| A `Key` or `Name` paired with `Value` | A sensitive or unreadable label withholds the value, even alongside other fields or when the label is an excluded In/Out argument. |
| Structured values | Records, anonymous types and key/value pairs use JSON. Tuples generally expose item types. Tasks, lazy values, readers and queries use type descriptions. Dates use ISO 8601. |
| Other values | Capture uses the object's string form. Track Event serializes public properties. Super checks embedded JSON, including JSON inside labels, and applies [value detectors](redaction-policy.md) before truncation. |

## Limits

**Project Settings → Super Extensions → Longest value sent** defaults to 1,024 characters.
When Super cuts an argument or property to this length, it appends a marker with the original
length. In Application Insights the length is also a
[dimension](app-insights-transactions.md#long-names-and-values), and the limits of Azure Monitor apply there too:
8,192 characters, or 262,144 for the [content of generative AI](app-insights-transactions.md#prompts-and-answers-of-generative-ai).
Truncation alone leaves sensitive prefixes visible.

**Tables never contribute cells.** Super reads column names and types and the table's row count.
A data row contributes only columns. A data set contributes table names and row counts.
The summary fits within both the configured limit and 1,024 characters,
including any `[truncated]` marker. The same cap applies to nested summaries after token
expansion. The summary includes up to 64 entries and replaces names longer than
128 characters with the marker. [RedactionLimitTests](../tests/Super.Extensions.Tests/RedactionLimitTests.cs)
allows 5 ms per call under the default policy, averaged over 100 warm calls on a 10,000-row,
two-column table. This excludes fixture setup.

**JSON input limits remain fixed when you raise the output limit.** Super withholds JSON
text over 1,000,000 characters, containers nested beyond 64 levels and JSON embedded in strings
beyond four layers. Before copying a Newtonsoft token tree, Super charges 32 units per token
plus text against a 4,000,000-unit budget. Unreadable values and cycles can produce
`[unformattable:<type>]`. An unreadable label can withhold its paired value.

**A slow pattern cannot hold up a job for long.** All [searches](redaction-policy.md) in one value share one second. Super
withholds the texts of the value that it has not checked by then.

Run [SafeCaptureTests](../tests/Super.Extensions.Tests/SafeCaptureTests.cs) for the value and exclusion rules and [SafeTelemetryTests](../tests/Super.AppInsights.Activities.Tests/SafeTelemetryTests.cs) for assertions against recorded telemetry. Review your own extension outputs and access controls before using real data.
