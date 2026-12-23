## Placement

For **SUPER-001**, start each XAML entry point and test case with
**Super Initialize**. If using **Load Configuration**, place it immediately
before the initializer in the same Sequence. Set `SUPER_FLIGHT_RECORDER=true`
before the job starts and select **Run lifecycle** and **Activity faults**
under **Additional events** on the initializer.

Place **Get Flight Recorder** after the work you want to inspect. For
example, use it at the start of a Catch block before recovery adds more
transitions. The activity reads the current history without sending or
clearing it.

## Read a snapshot

Bind **Enabled** to a Boolean variable and **JSON** to a String variable.
When **Enabled** is false, **JSON** is an empty string and both counters
are zero. When active, the JSON document contains a `transitions` array.
Each transition describes one state change, such as `Executing` or `Closed`.

**Count** is the number of retained transitions. **Dropped** counts those
lost to recording limits or discarded after the run resolves a new credential.
A zero value does not
guarantee that every activity is present. Filters and tracking delays can
affect what the recorder has observed at the time of the read.

Keep the snapshot private. It can contain workflow and job identifiers,
display names and, when enabled, filtered argument text.

## Minimal XAML

Bind the outputs in Studio to inspect the result.

```xml
<diag:GetFlightRecorder
    xmlns:diag="clr-namespace:Super.Diagnostics.Activities;assembly=Super.Diagnostics.Activities" />
```
