## Placement

Use **Add Span Attributes** when a value becomes known during the work, such as a result. With
**Target** set to **Current**, place it anywhere inside the **Start Span** that it describes. It
changes the innermost one. Without a Start Span it changes the span of the job. **Root** always
changes the span of the job.

## Attributes

Each row has a fixed name and a typed value. Text, Boolean values and numbers keep their type.
Other values become text. A row without a value is left out. If a name is set twice, the last
value wins. Names that start with `io.github.marius_bughiu.super.`, `uipath.`, `otel.` or
`exception.`, and `error.type`, are reserved and give a validation error.

One span takes up to 128 attributes from the workflow. Super leaves out the rest and warns once
with `SUPER-D026`.

Names and values pass the redaction policy of the run. A step that is marked **Private** adds
nothing. Keep sensitive data out of both.

## Behavior

The step has no span of its own unless one of its inputs fails. Without an active destination for
spans it does nothing, and Super writes one warning with `SUPER-D026` per run.

## Minimal XAML

```xml
<otel:AddSpanAttributes Target="Current"
    xmlns="http://schemas.microsoft.com/netfx/2009/xaml/activities"
    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
    xmlns:otel="clr-namespace:Super.OpenTelemetry.Activities;assembly=Super.OpenTelemetry.Activities">
  <otel:AddSpanAttributes.Attributes>
    <InArgument x:TypeArguments="x:Boolean" x:Key="invoice.approved">True</InArgument>
  </otel:AddSpanAttributes.Attributes>
</otel:AddSpanAttributes>
```
