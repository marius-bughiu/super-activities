## Placement

Place **Record Metric** where a number is known that you want to follow over many jobs, such as the
amount of an invoice, the size of a file or the length of a list. For something that you only count,
use **Increment Counter**.

## Inputs

**Name** is fixed text, such as `invoice.amount`. **Value** is a finite number. **Instrument** is
**Histogram** for values that you want to add up or compare by percentile, and **Gauge** for a state
of which only the latest value matters. **Unit** is an optional UCUM code, such as `s`, `By` or
`{invoice}`. In XAML write `{}{invoice}` for a text that starts with a brace. The first use of a name
in a job fixes its unit and instrument.

Each row of **Attributes** has a fixed name and a typed value. Every combination of values is a series
that the backend stores, so use values that repeat, such as a country. Up to 16 rows are possible.

Names and values pass the redaction policy of the run. A step that is marked **Private** records
nothing. Keep sensitive data out of both.

## Behavior

Super combines the values of a job and sends them at its end, before a suspension and once a minute in
between. The values carry the resource of the job, such as the process name, without the job key.

A wrong value, or a job without a destination for metrics, never fails the workflow. Super writes one
warning with `SUPER-D047` per run. Beyond the limit for series, Super combines further values under
`otel.metric.overflow` and writes `SUPER-D046` once.

Metrics go to the OpenTelemetry exporter only and not to Application Insights.

## Minimal XAML

```xml
<otel:RecordMetric MetricName="invoice.amount" Value="[129.95]" Unit="EUR"
    xmlns:otel="clr-namespace:Super.OpenTelemetry.Activities;assembly=Super.OpenTelemetry.Activities" />
```
