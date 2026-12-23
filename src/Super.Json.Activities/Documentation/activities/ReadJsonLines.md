## Process a file in batches

1. Set **File path** to a UTF-8 file with one JSON value per line.
2. Put the steps for one batch in the body. The argument `records` is an array of JTokens. Use
   **For Each** with the type `JToken`, or pass the batch to another activity.
3. Set **Batch size**. More records per batch need more memory. Fewer start the body more often.

Only one batch is in memory, so the size of the file does not matter. A batch also ends before
16 MiB of text. **Record count** is the number of records in completed batches.

[Query JSON](QueryJson.md) can filter a whole batch at once. Set its document to
`New JArray(records)`. [Write JSON Lines](WriteJsonLines.md) with **Append** on saves the result. The repository has a
[complete sample](https://github.com/marius-bughiu/super-activities/tree/main/samples/json-lines).

## Errors and cancellation

A line that is not valid JSON stops the scope. The error names the line number and leaves out its
content. Earlier batches have already been processed, but the batch with the bad line has not. Lines longer than 16 MiB
and text that is not UTF-8 also stop the scope. Blank lines and a byte order mark are skipped.

An error in the body reaches the enclosing Try Catch unchanged. The file is closed while the body runs. Do
not change it before the scope ends. The scope reports a file that it finds shortened or rewritten, but it cannot detect
every change.

After a workflow cancellation no further batch starts. UiPath's **Break** has not been tested inside this scope.
The scope prevents persistence while it runs. In an Orchestration Process, use it outside Main or
inside a **No Persist Scope**.

## Minimal XAML

```xml
<super:ReadJsonLines FilePath="export.jsonl"
    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
    xmlns:linq="clr-namespace:Newtonsoft.Json.Linq;assembly=Newtonsoft.Json"
    xmlns="http://schemas.microsoft.com/netfx/2009/xaml/activities"
    xmlns:super="clr-namespace:Super.Json.Activities;assembly=Super.Json.Activities">
  <super:ReadJsonLines.Body>
    <ActivityAction x:TypeArguments="linq:JToken[]">
      <ActivityAction.Argument>
        <DelegateInArgument x:TypeArguments="linq:JToken[]" Name="records" />
      </ActivityAction.Argument>
      <Sequence DisplayName="Process records" />
    </ActivityAction>
  </super:ReadJsonLines.Body>
</super:ReadJsonLines>
```
