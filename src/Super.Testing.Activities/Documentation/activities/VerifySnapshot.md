## Create a snapshot

1. Set **Actual** to the text or JSON of the process and **Snapshot name** to a file name such as `invoices/total.json`.
2. Turn on **Project Settings > Super Testing > Update snapshots** and run the workflow from Studio.
3. Read the new file in the `Snapshots` folder of the project. Add it to source control.
4. Turn the setting off. Pass **Matches** to UiPath's **Verify Expression** and **Diff** to its message.

Without the file, **Matches** is false and **Diff** says how to create it.

A name that ends in `.json` compares values like **Compare JSON**. Use **Ignored paths** and **Ignore array order** for it. A
number keeps up to 28 digits, so a Decimal matches its own snapshot. Any other name compares text and accepts **Scrub patterns**. An input for the other kind is an error.

**Diff** starts removed lines with `-` and added lines with `+`. It ends after 200 lines. The values can be personal data. The
activity does not log them. With **Throw on mismatch** the exception has them in its `Diff` property and not in its message.

## Update mode

Only Project Settings can turn the update on, and only Studio can start the run. In a job from Orchestrator, the
Assistant or a command line the activity changes no file and logs a warning with code `SUPER-D024`. Each update logs a warning too.

A snapshot is UTF-8 with LF line ends. CRLF, a byte order mark and a missing last line end are not a difference. A name with
`..`, a drive or a link is an error.

## Minimal XAML

There is no file with this name, so **Matches** is false.

```xml
<super:VerifySnapshot
    xmlns="http://schemas.microsoft.com/netfx/2009/xaml/activities"
    xmlns:super="clr-namespace:Super.Testing.Activities;assembly=Super.Testing.Activities"
    SnapshotName="greeting.txt" Actual="[CObj(&quot;Hello&quot;)]" />
```
