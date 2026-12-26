# Change the capture level

A capture level decides how much Super records about an activity. Raise it for one process
while you look into a problem, or lower it around a noisy or sensitive part of a workflow.
Neither change touches the robot's own log level or its log entries.

The levels are those of the [activity rules](activity-rules.md#settings): `Off`, `Summary`,
`Errors`, `Span` and `Span+Arguments`. `Inherit` means that a source chooses nothing.

## Which level applies

| Order | Source | Where to set it | Effect |
| --- | --- | --- | --- |
| Cap | Limit of the machine or of the [signed policy](signed-policy.md) | `Super.Extensions.CaptureLevelLimit` in the [machine file](machine-configuration.md) or the policy. The lower one wins. | Lowers any higher result. Nothing below can raise it again. |
| 1 | Capture level override | `Super.Extensions.CaptureLevel` from any [configuration source](configuration.md) | Applies to every activity of the run. |
| 2 | **Set Capture Level** | Around steps in the workflow | Applies to the body. The innermost scope wins. |
| 3 | Activity rule | The `level` of the first matching [rule](activity-rules.md) | Applies to the matching activity. If that rule has no `level`, the default applies. Later rules do not count. |
| 4 | Default | `defaultLevel` in the [volume policy](volume-control.md) | Permits completions and eligible arguments if nothing else is set. |

The first source in the table that names a level wins. The limit then caps the result. From least
to most detail the order is `Off`, `Summary`, `Errors`, `Span`, `Span+Arguments`.

A few rules hold at every level:

- The [redaction policy](redaction-policy.md) and the [capture restrictions](telemetry-capture.md)
  always apply. **Capture arguments** must be on before any value is recorded. As soon as the project
  has activity rules, only the arguments listed on the first matching rule are eligible.
- The volume policy still selects which eligible activities a sink receives. By default a short
  successful job sends its root and its ten slowest activities, also at `Span`.
- If the activity rules or the volume policy cannot be read, automatic events stay off. An override
  or a scope does not turn them on.
- The level covers the [flight recorder](flight-recorder.md), the [failure snapshot](failure-snapshot.md)
  and the automatic telemetry of all sinks. These are App Insights, [OpenTelemetry](opentelemetry.md)
  and [security events](security-events.md). Explicit events ignore it, such as **Track Event**
  and **Send Security Event**. A [custom span](custom-spans.md#what-always-holds) and its attributes follow it.
- The [metrics](metrics.md) include activities at `Summary` and `Errors`, but not those at `Off`.
- [Log messages](logs.md#private-data) are argument values, so they need `Span+Arguments` or no level at all. They do not
  need **Capture arguments**.
- The counts of the [run summary](run-summary.md#what-off-means) include every activity at any level. The names of
  activities at `Off` and `Summary` stay out of it.
- `Off` and `Summary` also remove a failed activity from the recorder and the snapshot. Choose
  `Errors` to keep failures.

## Change it for one process

The override needs no new package version. A job reads it when **Super Initialize** runs, so a change
applies to the next run.

1. In Orchestrator, open the process or the **Start Job** page and find **Environment Configuration**.
   UiPath applies it [only on Robot 2025.10 and later](https://docs.uipath.com/orchestrator/automation-cloud/latest/user-guide/managing-jobs).
2. Enter one line with the level.

   ```text
   SUPER_EXTENSIONS_CAPTURE_LEVEL=Span
   ```

3. Start a job. The robot log contains `configuration Super.Extensions.CaptureLevel from Environment.`
   at Verbose level.
4. Remove the line when you are done.

On an older Robot, or to change the level without access to the process, use an asset. Enter
`asset:CaptureLevel` under **Project Settings → Super Extensions → Capture level override** and publish
once. Then [supply the asset](configuration.md#supply-assets-from-the-workflow) `CaptureLevel` to Super
Initialize. A blank value means no override.

An environment variable of the machine applies to all processes on it. Restart the Robot Service after
you change one.

### When the override cannot be read

An unknown level or a missing asset does not stop the job. Super logs one warning with code
`SUPER-D013` and uses the first readable default. It looks in the machine file, then in the files of
[Load Configuration](configuration-activities.md), then in **Project Settings**. Asset references do not
count. Without a default, the scopes and rules apply as if there were no override. The warning contains
neither the value nor the name of the asset. **Load Configuration** also accepts such an override and
leaves it out of **Provenance**. If the level is the only setting that it reads from a folder, a failed
connection to Orchestrator does not stop it either.

A level that the host's [configuration policy](configuration.md#integrate-an-extension) rejects is
different. Super then tries no other source. The configuration of the run fails, as it does for any other
rejected setting, and Super records nothing. The same happens if the policy rejects the default.

## Change it for a part of a workflow

Install [M.Super.Diagnostics.Activities](../src/Super.Diagnostics.Activities). Put the steps in the
body of **Set Capture Level** and choose a **Level**. The [activity reference](../src/Super.Diagnostics.Activities/Documentation/activities/SetCaptureLevel.md)
has a minimal example. If you edit the XAML by hand, write `SpanWithArguments` for `Span+Arguments`.

The level belongs to the activities in the body, not to a moment in time. Steps after the scope and in
other branches of a Parallel keep their own level. This also holds when the body fails or is canceled,
and after a suspended workflow resumes. The scope itself is recorded at the level around it.

A separate workflow instance starts without the scope. Examples are another job or an isolated
**Invoke Workflow File**. It still reads the override and the machine limit if Super attaches to it.
How each Robot version runs a child file that is not isolated is [unverified](robot-compatibility.md#check-capture-levels).

Do not use a level as the only protection for sensitive data. The process can override it. Mark the
activity as **Private** or use the redaction policy.

## Set a limit for a machine

An administrator can add these keys to the protected [machine file](machine-configuration.md) or, for all
machines, to a [signed policy](signed-policy.md). Super ignores them in every other source.

| Key | Values | Effect |
| --- | --- | --- |
| `Super.Extensions.CaptureLevelLimit` | A level. `Inherit` sets no limit. | No rule, scope or override exceeds it. |
| `Super.Extensions.CaptureLevelRequired` | `true` or `false` | A run needs a readable `Super.Extensions.CaptureLevel` with a value from any source. |

```json
{
  "Super.Extensions.CaptureLevelLimit": "Span",
  "Super.Extensions.CaptureLevelRequired": true
}
```

If the limit is invalid, or a required level is missing or invalid, the configuration of the run fails.
Super then records nothing and follows the [attach failure policy](configuration.md). A plain
`Super.Extensions.CaptureLevel` in the machine file is only a default. A process can replace it.
**Load Configuration** also fails for a missing or invalid level, if its **Rules** include that key. In a host
that calls `UseSuperExtensions`, it can supply the required level, also from a folder asset. The extensions receive
nothing before that. It cannot repair an invalid machine file or a level that a policy rejects.

## UiPath's own log levels

UiPath's log level and Super's capture level are independent. **Super does not read or change the
robot's log level, and it changes no entry that the robot or your Log Message activities write.** The
only addition is Super's own Verbose entry that names the source of the override.

| | UiPath robot log | Super capture level |
| --- | --- | --- |
| Set for | A user or robot account in Orchestrator, or in Assistant. [Orchestrator wins.](https://docs.uipath.com/robot/standalone/2026.10/admin-guide/logging-levels) | A process, a job, a machine, a part of a workflow or one activity |
| Per activity | At Verbose, for all activities of the job | By rule or scope |
| Argument values | [Logged at Trace and Verbose](https://docs.uipath.com/robot/standalone/2026.10/admin-guide/logging-levels), except for private data and excluded names | Only with **Capture arguments** on, after redaction |
| Limit | [10,000 Verbose entries per executor process](https://docs.uipath.com/robot/standalone/2026.10/admin-guide/logging-levels) sent to Orchestrator. `UIPATH_VERBOSE_LOG_LIMIT` changes it. | [Volume policy](volume-control.md) |
| Destination | Orchestrator and local files | The recorder, the snapshot and the sinks you configure |

UiPath can also change some robot settings for one process through environment variables. The
[release notes of January 2026](https://docs.uipath.com/orchestrator/automation-cloud/latest/release-notes/dedicated-january-2026)
name the log level as an example. The [Robot variables](https://docs.uipath.com/robot/standalone/2026.10/admin-guide/environment-variables)
list `UIPATH_FILE_LOG_LEVEL` for the level of local files. Which variable changes the level sent to
Orchestrator is not stated there and is unverified here.
