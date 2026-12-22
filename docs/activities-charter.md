# M.Super.Activities charter

## What belongs here

Accept a building block when it fills a gap in
[UiPath's activity catalog](https://docs.uipath.com/activities/other/latest/workflow/system-activities),
works across business domains and runs in both Windows and cross-platform projects.
Its behavior must be the same with or without Super Initialize. Document the closest
UiPath activity and the specific capability missing from it. The
[building blocks roadmap](../ROADMAP.md#building-blocks-in-msuperactivities) proposes
polling, validation and deterministic templating.

## Retry With Backoff

Use [UiPath Retry Scope](https://docs.uipath.com/activities/other/latest/workflow/retry-scope)
for a fixed interval and optional condition. [Retry With Backoff](../src/Super.Activities/Documentation/activities/RetryWithBackoff.md)
adds a time budget covering the whole operation, exception filters and increasing or
randomized delays. It counts the first execution as an attempt. Business exceptions
stop retries by default. Its [decorrelated jitter](https://aws.amazon.com/blogs/architecture/exponential-backoff-and-jitter/)
samples before applying the cap. The workflow engine schedules the body and delays,
so workflow cancellation interrupts the current wait. For Orchestrator's
graceful Stop, use [Should Stop in parallel](../tools/robot-checks/retry/README.md#graceful-orchestrator-stop).
Check the
[Windows and cross-platform workflows](../tools/robot-checks/retry/README.md) before release.

Keep sample activities and test doubles in non-packable test projects. Shared stores
and cross-robot state belong in Coordination. The [package map](../ROADMAP.md#package-map)
places structured logging and capture controls in Diagnostics, and spans, metrics,
business events and trace propagation in OpenTelemetry. Define those activities once
for all sinks. Keep exporters and vendor SDKs in their integration packages.

## Implementation rules

- Target `net6.0` for the UiPath host. Keep host runtime and API references private.
  Use the shared Studio designer dependency. Reference no other Super package,
  including `M.Super.Extensions`. Prefer the framework. Justify any extra runtime
  dependency and keep it small, managed and licensed under MIT, BSD-2-Clause,
  BSD-3-Clause or Apache-2.0.
- Use `Super.Activities` for activity types. Choose distinct type and display names
  that avoid UiPath names and the `uip` namespace. Give each Workflow Analyzer rule
  a unique, stable `SUPER-` ID. `SUPER-001` already belongs to Extensions.
- Follow the [designer and testing checklist](../CONTRIBUTING.md#add-an-activity).
  Exercise success, failure and cancellation where applicable. Verify that optional
  integrations can be absent.

## Cooperation by convention

The following contracts apply to the planned activities. Document and test both
sides before changing a public name.

- When the [circuit breaker](https://github.com/marius-bughiu/super-activities/issues/74)
  is open, it throws `Super.Coordination.Activities.CircuitOpenException`.
  [Retry With Backoff](https://github.com/marius-bughiu/super-activities/issues/73)
  compares the exception's `GetType().FullName` to that exact string using ordinal
  comparison. On a match, propagate the original exception immediately, without
  another attempt or delay. A same-named exception in another namespace follows
  the ordinary retry policy.
- For optional telemetry use the built-in `System.Diagnostics.ActivitySource` and
  `System.Diagnostics.Metrics.Meter`. Name both `Super.Activities` for this package
  and `Super.Coordination.Activities` for Coordination. Listeners subscribe by name.
  Keep the source name stable across versions and allow `StartActivity` to return
  null when no listener is interested.

## Migrating from 1.0.1

Before upgrading, open each affected workflow with 1.0.1 installed. Replace the
**Write Message** sample with UiPath's [Log Message](https://docs.uipath.com/activities/other/latest/workflow/log-message)
for Robot logs or [Write Line](https://docs.uipath.com/activities/other/latest/workflow/write-line)
for Studio's Output panel. Transfer the message expression, save, validate and test the
output destination. Remove the dependency if the sample was its only use.

Removing the public sample and its designer is a breaking change. Publish **2.0.0**
only when the first standalone activity is ready. Keep empty builds local or in CI.
Once 2.0.0 is available and verified on NuGet.org,
[deprecate 1.0.1](https://learn.microsoft.com/en-us/nuget/nuget-org/deprecate-packages)
with a link to these migration steps. Keep 1.0.1 listed for existing workflows.
