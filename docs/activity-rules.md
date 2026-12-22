# Per-activity settings

Open **Project Settings → Super Extensions → Activity rules**. Enter a JSON array in each
execution mode that needs it. A self-hosted application passes the same JSON string under
`SuperExtensionsSettingKeys.ActivityRules` in the settings reader for `UseSuperExtensions`.
Leave the setting blank or use `[]` to keep existing behavior.

This example records a business step at order submission, permits one input on a specific
Write Line and suppresses routine container events. Other activities emit only on failure.

```json
[
  {"displayName":"Submit order","level":"Span","milestone":"Order submitted","screenshot":true},
  {"type":"System.Activities.Statements.WriteLine","displayName":"Progress *","level":"Span+Arguments","arguments":["Text"]},
  {"type":"System.Activities.Statements.Sequence","level":"Off"},
  {"displayName":"*","level":"Errors"}
]
```

Only allow an input like `Text` if its contents are safe to export. The rule cannot enable
capture. **Capture arguments** must already be on for App Insights to send `Arg.Text`.

## Matching

The **first matching rule wins**. Put exceptions before general rules. Each rule needs at
least one selector and one setting. All selectors on a rule must match. Matching is case-sensitive.

| Selector | Match |
| --- | --- |
| `type` | Exact CLR full name of the activity definition, including its namespace |
| `displayName` | Whole display name. [Simple patterns](https://learn.microsoft.com/en-us/dotnet/api/system.io.enumeration.filesystemname.matchessimpleexpression) use `*` for any number of characters, `?` for one and a backslash to escape a literal wildcard. Double the backslash in JSON. |
| `idRef` | Exact retained designer ID, for example `WriteLine_23`. A missing ID never matches. |

Use names that are stable and distinct across your project. Multiple files can reuse an ID or
display name. Loading XAML without designer metadata or compiling a project can strip the
attached ID. Super never substitutes the runtime activity ID. Avoid relying on `idRef` exclusions
to protect data, since a later, more general rule could match instead.

## Settings

| `level` | Automatic App Insights events |
| --- | --- |
| `Inherit` or omitted | Keep normal completion events |
| `Off` | Suppress individual events |
| `Summary` | Suppress individual events, reserving this level for summary consumers. This package sends no summary. |
| `Errors` | Emit only for `Faulted` records |
| `Span` | Emit completion events without arguments |
| `Span+Arguments` | Emit completion events with eligible listed arguments. Requires a nonempty `arguments` array. |

Levels describe detail. App Insights still emits custom events. **Track Event** sends explicit
events and properties independently of these rules.

- **`arguments`** is an array of exact names for `Inherit` or `Span+Arguments`. As soon as
  the array of rules is nonempty, every activity needs an explicit list to pass any values.
  An unmatched activity keeps its usual events with zero arguments. The dispatcher applies
  this limit before calling any extension. [Private, exclusions, output settings, sensitive
  names, types and label checks](telemetry-capture.md) still apply.
- **`milestone`** gives a static business name for the `Milestone` property on emitted events.
  Use a non-sensitive constant. Value limits and sensitive-name filtering apply.
- **`screenshot`** defaults to false. A true value records the activity's request for a future
  provider. No images are taken. A provider must also check separate process consent.

Studio validation rejects duplicate or unknown fields and incomplete rules. If the Robot
cannot read or parse a supplied configuration, it logs a warning without the input text,
withholds arguments and selects `Off` for the run. The workflow continues.

Extension authors receive the resolved `context.Settings` on both callbacks, including on
hidden roots. Check `ShouldEmit(context.State)` before exporting an individual activity.
Finish pending work when the root closes even if it emits no event. Third-party extensions
are responsible for honoring the requested levels. The dispatcher enforces the argument limits.

## Decision for existing extensions

For [#107](https://github.com/marius-bughiu/super-activities/issues/107), we deprecated the
dynamic attached-property API. New extensions can omit `DeclaringType`, `XmlNamespace` and
`Properties`. Replace reads of `GetProperty<T>` for the settings above with `context.Settings`.
Keep any other custom settings in your own project category. If a custom host already saved
attached values, open a copy with the original extension and reader, record the values,
remove the dynamic members and verify the resulting file with the standard loader.

UiPath describes the designer through the [activity view model](https://docs.uipath.com/sdk/other/latest/developer-guide/activity-project-structure)
named in [activity metadata](https://docs.uipath.com/sdk/other/latest/developer-guide/configuring-the-activity-metadata).
Our [designer test](../tests/Super.AppInsights.Activities.Tests/DesignerTests.cs) finds
`MaxRetries` in the legacy property descriptor but the registered view model does not add
it on its own. The [standard loader](../tests/Super.Extensions.Tests/LegacyPropertyTests.cs)
rejects that dynamic member even with the extension present. By contrast, the
[rules test](../tests/Super.Extensions.Tests/ActivityRulesTests.cs) saves identical standard
XAML after running with and without a milestone. A separate .NET 8 and 10 host with just
UiPath.Workflow loaded and executed the saved Write Line workflow. Workflows using actual
Super activities still require their packages.

The in-process check does not establish how desktop Studio populates its panel. Keep these
checks in the [live matrix](robot-compatibility.md#live-robot-matrix). In Studio 2024.10
and 2026.10, verify the rule editor in Run and Debug, save and reopen the project,
then run the example on a Robot. Before reconsidering attached properties, demonstrate
visible and editable members on a view-model activity in both releases, standard XAML
accessors, a compatible [ignorable namespace](https://learn.microsoft.com/en-us/dotnet/desktop/wpf/advanced/mc-ignorable-attribute)
and safe loading after removing the extension.
