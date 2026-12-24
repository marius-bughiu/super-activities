## Placement

Start the workflow with **Super Initialize**. The summary is on by default
and needs no switch. To count exceptions by type, select **Activity faults**
under **Additional events** on the initializer.

Place **Get Run Summary** after the work you want to describe, for example
at the end of the process before a **Send Mail** activity. Super sends the
final summary of the run to its destinations without this activity.

## Read the result

**JSON** holds the whole summary as one document. **Table** has the same data
in rows with the columns `Section`, `Name`, `Value` and `Detail`. Use it for
the body of a message or for a spreadsheet.

**Partial** is always true, because the workflow still runs when it reads the
summary. **Available** is false without Super Initialize, with
`SUPER_DISABLED=true` and when the summary is turned off. The activity does
not fail then. All counts are zero.

The counts include every activity that Super tracked, also when the volume
policy or a capture level keeps its details out of your telemetry. Names
follow the redaction policy. The summary contains no argument values and no
transaction references.

## Transactions

Only **Set Transaction Status** activities count, by the status in their
definition. A status from a variable counts as `unknown`.

## Minimal XAML

Bind the outputs in Studio to use the result.

```xml
<diag:GetRunSummary
    xmlns:diag="clr-namespace:Super.Diagnostics.Activities;assembly=Super.Diagnostics.Activities" />
```
