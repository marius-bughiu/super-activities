# M.Super.Activities charter

## What belongs here

Accept a building block when it fills a gap in
[UiPath's activity catalog](https://docs.uipath.com/activities/other/latest/workflow/system-activities),
works across business domains and runs in both Windows and cross-platform projects.
Its behavior must be the same with or without Super Initialize. Document the closest
UiPath activity and the specific capability missing from it. The
[building blocks roadmap](../ROADMAP.md#building-blocks-in-msuperactivities) lists the
proposals.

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

## Poll Until

[UiPath Retry Scope](https://docs.uipath.com/activities/other/latest/workflow/retry-scope)
can repeat a check a fixed number of times. [Timeout Scope](https://docs.uipath.com/activities/other/latest/workflow/timeout-scope)
limits the time of one block without repeating it.
[Poll Until](../src/Super.Activities/Documentation/activities/PollUntil.md) combines a
condition with one time limit for all checks and waits. It returns the last value with
its type. It shares the delay calculator, exception matching and wait diagnostics with
Retry With Backoff.

- **The activity is generic.** UiPath ships generic activities with generic view models in
  its System, WebAPI and Python packages. The designer library reads the same
  `DefaultArgumentType` entry that WebAPI uses for Deserialize JSON. A fixed `Object`
  result would need a cast in every condition. How Studio handles this third-party
  designer is a [pending check](../tools/robot-checks/poll/README.md).
- **The value is its own field.** The body assigns a variable and **Value** reads it, like
  the condition of Retry With Backoff. The workflow engine also accepts an
  `ActivityFunc<T>` as body, but the user would have to assign its delegate result
  inside the container.
- **The timeout never stops a running check.** Stopping an activity in the middle of a
  request or a file operation can leave work half done. Activities have their own
  timeouts for that.
- **The timeout error names the type of the last value.** The value itself is opt-in,
  since Robot and Orchestrator logs keep error messages and a status or response can
  contain a secret. An enclosing Try Catch can read the value from **Result**.

Check the [polling workflows](../tools/robot-checks/poll/README.md) before release.

## Validate Arguments and Validate Data Table

[Check True](https://docs.uipath.com/activities/other/latest/workflow/check-true) tests one
condition and raises an error with a text that you write.
[Verify Expression](https://docs.uipath.com/activities/other/latest/workflow/verify-expression)
does this in a test case. [Evaluate Business Rule](https://docs.uipath.com/activities/other/latest/workflow/evaluate-business-rule)
runs a DMN decision model from Orchestrator. The
[System 26.4 catalog](https://github.com/UiPath/skills/blob/HEAD/skills/uipath-rpa/references/activity-docs/UiPath.System.Activities/26.4/overview.md)
has no activity that checks the columns of a table or reports all problems of an input at
once. [Validate Arguments](../src/Super.Activities/Documentation/activities/ValidateArguments.md)
and [Validate Data Table](../src/Super.Activities/Documentation/activities/ValidateDataTable.md)
do that and raise one business exception.

- **Rules are a table with a name and a text such as `required; number 0..100`.** UiPath's
  [widget guide](https://github.com/UiPath/Community.Activities/blob/HEAD/.claude/activity-development-guide/design/widgets/index.md)
  lists a key-value editor for this shape and no table editor for custom rule objects.
  Track Event already uses that editor, and the rules stay short in XAML. How each Studio
  version shows them is a [pending check](../tools/robot-checks/validate/README.md#studio-designer).
- **Validate Arguments reads its values by name.** A second table with an expression for
  each value would repeat every name. To check another expression, assign it to a variable
  first.
- **An exception is the default.** Both activities guard the steps after them, so going on
  with invalid data must be a choice. Validate JSON Schema returns its list by default,
  because it sorts items for a queue.
- **Mistakes in rules are found first.** They are all reported in one `ArgumentException`
  before any value is read. They never become a business exception, because no change to
  the data would help.
- **The exception type comes from the project.** UiPath's `BusinessRuleException` is in the
  assembly `UiPath.System.Activities`. The activity loads it by name, since a package
  reference would tie every project to one version.
  [Validate JSON Schema](json-schema-engine.md) uses the [same code](../src/Shared/Business/BusinessFailure.cs).
  Without a compatible type the activity raises
  [DataValidationException](../src/Super.Activities/DataValidationException.cs) and explains
  what REFramework does with it. Retry With Backoff and Poll Until stop at both.
- **A wrong table has no valid rows.** If a column is missing or extra, every row goes to
  the error table. Otherwise a workflow could process the wrong file because its rows look
  complete.
- **Messages leave out the values.** They reach logs and queue items. Writing the values is
  opt-in, as in Poll Until. The name of an extra column counts as a value, because a file
  without a header turns its first data row into names.
- **IBANs are checked for country, length and check digits only.** National account formats
  change more often. In 2026 [Brazil's bank code](https://github.com/mdomke/schwifty/pull/340)
  began to allow letters while the length stayed the same. The
  [89 lengths](../src/Super.Activities/Validation/TextFormats.cs) stand for release 103 of
  the SWIFT registry (September 2026). They match
  [schwifty](https://github.com/mdomke/schwifty/blob/main/schwifty/iban_registry/generated.json),
  which read the registry file in October 2026, and
  [python-stdnum](https://github.com/arthurdejong/python-stdnum/blob/master/stdnum/iban.dat)
  with release 101. They have not been compared with
  [SWIFT's own file](https://www.swift.com/standards/data-standards/iban-international-bank-account-number),
  because the site rejects automated requests. Compare them before a release.
- **There is no JSON Schema engine here.** Queue items belong to Orchestrator's
  [queue schemas](https://docs.uipath.com/orchestrator/automation-cloud/latest/user-guide/about-queues-and-transactions)
  and to Validate JSON Schema.

Check the [validation workflow and a real REFramework run](../tools/robot-checks/validate/README.md)
before release.

## Render Template, Render Template File and Validate Template

[Create HTML Content](https://docs.uipath.com/activities/other/latest/productivity/create-html-content)
inserts values into HTML from a visual editor. Its documentation describes no loops, conditions
or encoding. [Render Template](../src/Super.Activities/Documentation/activities/RenderTemplate.md) writes
one part for each row, encodes values and gives the same text on every machine if no culture is set.

**The engine is part of this package.** On 2026-12-26 the libraries compared as follows. The dependencies
are those of their .NET Standard 2.0 build, which this `net6.0` package would use.

| Library | License | Dependencies | Reason against it |
| --- | --- | --- | --- |
| [Fluid.Core 3.0.1](https://www.nuget.org/packages/Fluid.Core) | MIT | Nine, among them Parlot, System.Text.Json 8 and three Microsoft packages of version 10 or 11 | Most dependencies. [Encoding is off and the limits are open](https://github.com/sebastienros/fluid) until the caller sets them. |
| [Handlebars.Net 2.5.0](https://www.nuget.org/packages/Handlebars.Net) | MIT | Microsoft.CSharp and System.Text.Json 8 | [Compiles templates to IL](https://github.com/Handlebars-Net/Handlebars.Net) and reads .NET properties by reflection. Its guide names no limit for time, recursion or output. |
| [Stubble.Core 1.10.8](https://www.nuget.org/packages/Stubble.Core) | MIT | Microsoft.CSharp and two more | Last release in August 2022. Mustache has no format for numbers and dates. |
| [Scriban 7.7.0](https://www.nuget.org/packages/Scriban) | BSD-2-Clause | Microsoft.CSharp, System.Text.Json 10 and one more | Several advisories in 2026. One is about [members that its filter should hide](https://osv.dev/vulnerability/GHSA-5wr9-m6jw-xx44) and is fixed in 7.0.0. Studio [brings its own version](https://docs.uipath.com/studio/standalone/2025.10/release-notes/2025-10-16). |

Each of them would add an assembly that can conflict with another version in Studio or in the
project. The needed part of the language is small, so the package has a parser and a renderer of its own and
no new dependency.

- **The tags look like Handlebars, but this is no Handlebars engine.** There are no helpers, no
  recursion and no compatibility promise. `{{Amount:N2}}` uses the format of .NET that workflow authors
  know from expressions.
- **Closing braces end a tag, also inside of a name in brackets.** Otherwise a forgotten `]` would turn the
  text up to the next `]` into a name, and Validate Template would find no mistake.
- **A template reads data only.** Other engines read the properties of any object. Here an object
  that is not a value, list, dictionary, JSON object, data row or data table raises an error. A
  value of Newtonsoft.Json is recognized by the name of its type, because a reference would tie each project to one
  version of Newtonsoft.Json.
- **The defaults are the safe ones.** Values are encoded and unknown names are errors. A cleared
  field in Studio keeps these defaults.
- **Limits count steps and characters.** A time limit would let a template pass on one Robot
  and fail on another.
- **Without a culture, nothing depends on the computer.** Dates are written with the year first. A
  `DateTime` that is not in UTC cannot show a time zone, because .NET would use the one of the Robot. The entries
  of a dictionary that has no stable order are sorted. The names, patterns and calendar of a culture come from
  Windows, Linux or .NET, so they can change with the version.
- **Files stay in the project folder.** Paths are resolved as text, so a template means the same on
  Windows and Linux. Links are refused, as for the [snapshots](testing-activities.md) of the testing package.

Check the [template workflow](../tools/robot-checks/template/README.md) before release.

## What belongs elsewhere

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
  a unique, stable `SUPER-` ID and list it in the [rule registry](governance.md#add-a-rule).
- Follow the [designer and testing checklist](../CONTRIBUTING.md#add-an-activity).
  Exercise success, failure and cancellation where applicable. Verify that optional
  integrations can be absent.

## Cooperation by convention

The following contracts connect packages that do not reference each other. Document and test
both sides before changing a public name.

- When the circuit of a [Circuit Breaker Scope](resilience.md) is open, the scope throws `Super.Coordination.Activities.CircuitOpenException`.
  [Retry With Backoff](https://github.com/marius-bughiu/super-activities/issues/73) and
  [Poll Until](https://github.com/marius-bughiu/super-activities/issues/72) compare the
  exception's `GetType().FullName` to that exact string using ordinal comparison. On a
  match, propagate the original exception immediately, without another attempt or delay,
  even if a listed type matches. A same-named exception in another namespace follows
  the ordinary rules of each scope. Other packages that repeat work should do
  [the same](resilience.md#recognize-an-open-circuit-in-other-packages).
- A Circuit Breaker Scope does not count `UiPath.Core.BusinessRuleException` and
  `Super.Activities.DataValidationException` as failures. It compares the names of the type
  and its base types.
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
