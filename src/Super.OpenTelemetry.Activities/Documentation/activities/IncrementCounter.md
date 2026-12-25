## Placement

Place **Increment Counter** after something that you want to count, such as a processed page or a
rejected invoice. The backend adds up the counts of all jobs.

Super already counts exceptions, retries and queue transactions. You do not need a counter for them.

## Inputs

**Name** is fixed text, such as `invoice.pages`. **Increment** is how much to add. If it is blank, the
activity adds 1. A counter cannot decrease, so a negative number is ignored. **Unit** is an optional
UCUM code or a singular noun in braces, such as `{page}`. In XAML write `{}{page}`.

**Attributes** follow the rules of **Record Metric**. Use few different values.

## Behavior

A job sends the sum at its end, before a suspension and once a minute in between. A wrong value, or a
job without a destination for metrics, never fails the workflow. Super writes one warning with
`SUPER-D047` per run.

Names and values pass the redaction policy. A step that is marked **Private** counts nothing. Metrics
go to the OpenTelemetry exporter only and not to Application Insights.

## Minimal XAML

```xml
<otel:IncrementCounter CounterName="invoice.pages"
    xmlns:otel="clr-namespace:Super.OpenTelemetry.Activities;assembly=Super.OpenTelemetry.Activities" />
```
