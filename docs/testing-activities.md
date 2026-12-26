# Test workflows

`M.Super.Testing.Activities` adds checks that [UiPath.Testing.Activities](https://docs.uipath.com/activities/other/latest/workflow/release-notes-uipath-testing-activities)
does not have. Use both packages together.

| Question | Activity |
| --- | --- |
| Does this table have the right values? | [Diff Data Tables](../src/Super.Testing.Activities/Documentation/activities/DiffDataTables.md) |
| Is this text or JSON still the same as last time? | [Verify Snapshot](../src/Super.Testing.Activities/Documentation/activities/VerifySnapshot.md) |
| What does the workflow do when a step fails? | [Inject Fault](../src/Super.Testing.Activities/Documentation/activities/InjectFault.md) |
| Which steps ran, and how often? | [Check Activity Runs](../src/Super.Testing.Activities/Documentation/activities/CheckActivityRuns.md) |

UiPath has activities for expressions, ranges, text and PDF documents. Use **Verify Expression**, **Verify Range**,
**Compare Text** and the test data activities for those.

Three [sample test cases](../samples/test-cases/README.md) show all four activities.

The package also installs `M.Super.Extensions`. Its rule SUPER-001 reports an Error for a test case without
**Super Initialize**, so put this activity first in each one. You can also turn the rule off in a project that has only tests.

## Report a result

The activities return their result and do not fail the test. Pass the Boolean output to UiPath's
**Verify Expression** and the text output to its **Output message format**:

| Activity | Expression | Message |
| --- | --- | --- |
| Diff Data Tables | **Are equal** | **Difference count**, or your own text from **Differences** |
| Verify Snapshot | **Matches** | **Diff** |
| Check Activity Runs | **Passed** | **Message** |

Differences can contain personal data. The activities write none of it to the log. A message that you pass to
Verify Expression is stored with the test result.

UiPath documents no way for another package to add a result to Test Manager. Direct reporting is therefore
unverified, and this package does not try it.

## Compare tables

Set **Key columns** to the columns that identify a row. Diff Data Tables then finds the partner of each row in
any order. A row with one wrong cell is one difference with the key of the row and the name of the column:

| Kind | RowKey | Column | Expected | Actual | ExpectedRow | ActualRow |
| --- | --- | --- | --- | --- | --- | --- |
| ChangedCell | OrderId=2 | Total | 20.5 | 21 | 1 | 0 |
| MissingRow | OrderId=3 | | | | 2 | |
| ExtraColumn | | ReadAt | | | | |

The kinds are `ChangedCell`, `MissingRow`, `ExtraRow`, `MovedRow`, `MissingColumn` and `ExtraColumn`. Row numbers start at 0.

| Topic | Rule |
| --- | --- |
| No key columns | Rows are compared by position. The key is `row 0`, `row 1` and so on. |
| Duplicate keys | Rows with the same key are compared in their order. The key gets a number, such as `OrderId=2 [2]`. **Duplicate keys** counts them. |
| Row order | Ignored with key columns. **Check row order** reports the smallest number of rows that moved. |
| Column order and column types | Never a difference. Only values count. |
| Column names | The same name goes first. A column without such a partner takes one whose name differs only in upper and lower case. |
| Numbers | An Int32, a Double and a Decimal with the same value are equal, and all their digits count. The Double `0.1` is equal to the Decimal `0.1`. The Double result of `0.1 + 0.2` is `0.30000000000000004` and differs from `0.3` without a tolerance. **Numeric tolerance** includes its limit and applies to the exact difference, whatever the size of the numbers. |
| Dates | **Date tolerance** includes its limit. |
| Text | Exact by default. **Ignore case** and **Trim text** apply to key columns too. |
| Text and numbers | `"10.5"` and `10.5` differ. **Convert text** compares them by value with a decimal point and ISO 8601 dates, whatever the language of the Robot. Do not mix dates with and without a time zone in one key column. All digits of the text count, also those that a Double or a Decimal cannot hold. |
| DBNull and empty text | Different. **Empty equals null** treats them as equal. |
| Tolerances and keys | A tolerance never applies to a key column. |

The time grows with the number of cells. A table of 100,000 rows with a difference in every row is part of the
[tests](../tests/Super.Testing.Activities.Tests/TableDiffTests.cs). **Differences** has the first 10,000 rows, and
**Difference count** has the full number.

## Compare with a snapshot

A snapshot, or golden file, is a file with the correct result. It is in the folder `Snapshots` of the project and belongs in
source control.

1. Add **Verify Snapshot** with a **Snapshot name** such as `invoices/total.json`.
2. Turn on **Project Settings > Super Testing > Update snapshots** and run the test from Studio. The file appears.
3. Read the file. It is now the expected result.
4. Turn the setting off again.

When the result changes on purpose, repeat steps 2 to 4 and review the change in source control. Every update logs a warning with
code `SUPER-D024` and the name of the file.

A name that ends in `.json` compares values with the rules of [Compare JSON](../src/Super.Json.Activities/Documentation/activities/CompareJson.md).
**Ignored paths** leaves out values such as `/createdAt`. Numbers keep up to 28 digits here, so two long IDs that differ
only in the last digit are a difference. Every other name compares text line by line. **Scrub patterns** replaces
changing text, such as a date, with `{scrubbed}` in both texts before the comparison.

A pattern may also match the word `scrubbed`. It leaves an earlier replacement as it is.

Files are UTF-8 without a byte order mark, with LF line ends. A checkout with CRLF, a byte order mark or a
missing last line end does not make a difference.

**The update mode cannot run by accident in production.** It needs the project setting. An environment
variable, a machine file or a workflow input can only turn it off. The run must also come from Studio. If
Orchestrator, the Assistant or a command line started it, the file stays unchanged and a warning says why. UiPath's
[Robot API](https://www.nuget.org/packages/UiPath.Activities.Api) reports who started a job. [How each kind of test run
reports itself](robot-compatibility.md#check-the-testing-activities) is not verified yet.

A name cannot leave the snapshot folder. Drives, `..` and links are errors.

## Turn on the test profile

Inject Fault does nothing by default. It does not even evaluate its inputs, so it can stay in a workflow.
**Project Settings > Super Extensions > Test profile** turns on two things for a run:

- Inject Fault throws its exceptions.
- The [flight recorder](flight-recorder.md#record-a-test) keeps the whole run if `M.Super.Diagnostics.Activities` is
  installed.

A published package contains its project settings, so a process could reach production with the profile on.
These rules make that visible and preventable:

| Protection | Effect |
| --- | --- |
| Only Project Settings can turn it on | The change is in the source of the project, where a review sees it. |
| Every run with the profile logs a warning | Search the Robot logs for `SUPER-D023`. The message says so if Studio did not start the run. |
| Every fault logs a warning | `SUPER-D025` names the exception type. |
| Any other source can turn it off | Set `Super.Extensions.TestProfile` to `false` in the [machine file](machine-configuration.md) of each production Robot, or set `SUPER_EXTENSIONS_TEST_PROFILE=false`. A [signed policy](signed-policy.md#what-a-policy-can-set) does it for all robots. |

Studio keeps [separate settings for Run and Debug](https://docs.uipath.com/studio/standalone/latest/user-guide/configuring-activity-project-settings). UiPath does not document which one a test case or a
published process uses. Turn both off before you publish.

## Test a failure

Put **Inject Fault** into a [Super Scope](super-scope.md), before the step that should fail:

```text
Retry With Backoff (3 attempts, retry on System.TimeoutException)
  Super Scope "Attempt"
    Inject Fault (System.TimeoutException, 2 times)
    Send order
```

The first two attempts fail before **Send order**, and the third one reaches it. The count belongs to one workflow run and
goes on across loops and retries.

**Exception type** is a full type name, such as `System.TimeoutException` or `UiPath.Core.BusinessRuleException`. The type must be a
public exception class in an assembly that is already loaded. Inject Fault calls its constructor for a message and
nothing else. Exceptions that damage the process, such as `System.StackOverflowException`, are refused.

The Robot can log the message of an exception. Use test data only.

## Check which steps ran

1. Install `M.Super.Diagnostics.Activities` in the project itself. Super starts only the extensions of direct dependencies.
2. Put **Super Initialize** first in the workflow and turn on the test profile.
3. At the end, or in a Catch block, read the **JSON** output of **Get Flight Recorder**.
4. Pass it to **Check Activity Runs** with the display name of a step.

| Check | Passes if |
| --- | --- |
| Ran N times | The step ran exactly **Times** times. Each loop and each retry counts. |
| Never ran | The step did not run. |
| Ran before | Both steps ran, and the first run of **Activity** started before the first run of **Other activity**. |

Give a step a unique display name. Two steps with the same name count together. You can match by designer ID (IdRef)
instead, but the [host does not always keep it](flight-recorder.md#read-the-record).

A check never passes with an empty or incomplete recording. **Message** gives the reason:

| Reason | Fix |
| --- | --- |
| The recorder had to drop transitions. It keeps 10,000 transitions and 4 MiB in the test profile. | Raise its [limits](flight-recorder.md#choose-a-target-and-limits). |
| A [capture level](capture-level.md) hides a step. | Raise the level for the test. |
| Too many steps ran before **Super Initialize**. | Put it first. |
| The recorder ran without the test profile, or it started in the middle of the run. | Turn on the profile and put **Super Initialize** first. |
| The display name of any step has more than 256 characters, or its designer ID more than 128. The recorder cuts it. | Shorten the name. |
| The designer ID is not in the recording, but a step of the same type has no ID there. It could be the step you look for. | Match by display name. |
| The [redaction rules](telemetry-capture.md) change the name of a step, for example an email address in it. | Give the step another display name. |

A step whose input cannot be evaluated is in the recording as a failed run, although its own work never began. The
[run summary](run-summary.md#activities) counts it as `notStarted`. Retry With Backoff counts such an attempt too.

A [suspended job](workflow-attachment.md#persistence) starts a new recording when it continues, so a check in a later part does not pass. Inject Fault also
starts to count again. Test the parts before and after the suspension on their own.

The recording has names and times but no argument values. It covers one workflow instance. Whether a file called with **Invoke Workflow
File** is part of it is [not verified](robot-compatibility.md#check-the-testing-activities).

.NET tests can use the same checks:

```csharp
var recording = ActivityRecording.Parse(json);
if (!recording.IsComplete) throw new InvalidOperationException("The recording was cut.");
// A name that the redaction rules changed is never found. Only the activity can tell you.
int attempts = recording.CountRuns("Attempt");
bool order = recording.RanBefore("Read order", "Send order");
```
