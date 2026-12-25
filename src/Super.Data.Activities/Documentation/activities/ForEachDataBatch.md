## Process a large file

1. Set **File path** to a Parquet or Avro file. The activity recognizes the format by its first bytes.
2. Put the steps for one batch in the body. The argument `batch` is a DataTable with typed columns.
3. Set **Batch size** and list only the **Columns** you need.

One batch and the current page of each column are in memory, so the size of the file does not matter. A batch
also ends after 64 MiB of text and binary data or 100,000,000 values (rows times columns).
**Row count** counts the rows of completed batches.

## Errors and cancellation

A damaged value stops the scope before the batch that contains it. Earlier batches have already been
processed. An error in the body reaches the enclosing Try Catch unchanged. The file is closed while the body runs. The
scope stops with an error if the file has another size or time of change afterwards.

After a workflow cancellation no further batch starts. UiPath's **Break** has not been tested inside this scope.
The scope prevents persistence while it runs. In an Orchestration Process, use it outside Main or
inside a **No Persist Scope**.

## Minimal XAML

```xml
<super:ForEachDataBatch FilePath="orders.parquet"
    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
    xmlns:data="clr-namespace:System.Data;assembly=System.Data.Common"
    xmlns="http://schemas.microsoft.com/netfx/2009/xaml/activities"
    xmlns:super="clr-namespace:Super.Data.Activities;assembly=Super.Data.Activities">
  <super:ForEachDataBatch.Body>
    <ActivityAction x:TypeArguments="data:DataTable">
      <ActivityAction.Argument>
        <DelegateInArgument x:TypeArguments="data:DataTable" Name="batch" />
      </ActivityAction.Argument>
      <Sequence DisplayName="Process batch" />
    </ActivityAction>
  </super:ForEachDataBatch.Body>
</super:ForEachDataBatch>
```
