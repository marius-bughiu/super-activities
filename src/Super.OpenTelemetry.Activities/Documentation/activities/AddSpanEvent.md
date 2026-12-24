## Placement

Place **Add Span Event** where something happens that explains the span around it, such as the
change to a fallback. The event belongs to the innermost **Start Span** around the step, otherwise
to the span of the job.

For a business event that you count, use **Track Event** of `M.Super.AppInsights.Activities`.

## Inputs

**Event name** is the name of the event. Use few different names. **Attributes** has a fixed name
and a typed value in each row and follows the rules of **Add Span Attributes**. An event with an
empty name is not sent.

Names and values pass the redaction policy of the run. A step that is marked **Private** adds
nothing. Keep sensitive data out of both.

## Behavior

The event has the time at which the step ran. OpenTelemetry shows it in the span. Application
Insights shows it in `customEvents`. One span takes up to 128 events. Super leaves out the rest
and warns once with `SUPER-D026`.

The step has no span of its own unless one of its inputs fails. Without an active destination for
spans it does nothing, and Super writes one warning with `SUPER-D026` per run.

## Minimal XAML

```xml
<otel:AddSpanEvent EventName="Local list used"
    xmlns:otel="clr-namespace:Super.OpenTelemetry.Activities;assembly=Super.OpenTelemetry.Activities" />
```
