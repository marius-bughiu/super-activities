## Placement

Put **Start Span** around the steps that belong together, after **Super Initialize** in the entry
workflow (**SUPER-001**). The steps run in order. Their spans are children of this span. Nest one
Start Span in another to divide the work further.

## Name, kind and attributes

- **Name** is the name of the span. Use few different names and put data into attributes. If the
  result is empty, the span uses the display name.
- **Kind** says what the span describes. Keep **Internal** unless the steps call another system
  (**Client**), hand work over (**Producer**) or process received work (**Consumer**, **Server**).
  Application Insights ignores it.
- **Attributes** has a fixed name and a typed value in each row. Names that start with
  `io.github.marius_bughiu.super.`, `uipath.`, `otel.` or `exception.`, and `error.type`, are
  reserved and give a validation error.

Names and values pass the redaction policy of the run. An activity that is marked **Private**
sends neither. Keep sensitive data out of both.

## Behavior

If a step fails, the span has the status Error and the exception continues unchanged. If a Try
Catch inside handles the fault, the span has no status.

The span is sent even if the volume policy leaves out ordinary successful activities. It counts
towards the limits of the policy. Activity rules and capture levels can hide it.

If the job pauses inside the scope, the span ends there and a new one with the same name starts in
the next part of the job.

Without an active destination for spans, such as OpenTelemetry or Application Insights, the steps
run as usual. Super writes one warning with `SUPER-D026` per run.

## Minimal XAML

```xml
<otel:StartSpan Name="Process invoice" Kind="Internal"
    xmlns="http://schemas.microsoft.com/netfx/2009/xaml/activities"
    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
    xmlns:otel="clr-namespace:Super.OpenTelemetry.Activities;assembly=Super.OpenTelemetry.Activities">
  <otel:StartSpan.Attributes>
    <InArgument x:TypeArguments="x:String" x:Key="invoice.id">INV-1042</InArgument>
  </otel:StartSpan.Attributes>
  <WriteLine Text="Processing" />
</otel:StartSpan>
```
