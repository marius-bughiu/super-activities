## Placement

Place **Get Trace Context** after **Super Initialize**. Use it where another
activity needs the trace context as text, such as a single HTTP header or a
job argument. For a dictionary use [Inject Trace Context](InjectTraceContext.md).

## Outputs

- **Trace parent** has the W3C `traceparent` value of this job. It names the job
  span as the parent of the next system.
- **Trace state** has the `tracestate` value that the caller of this job sent.
  It is usually empty. Do not send an empty value.

If this job sends no spans, both outputs have the caller's own values, so the
next system does not refer to a missing span. Without a caller, Trace parent
still has a new context.

Both outputs are empty if `SUPER_DISABLED` is on or Super Initialize did not
succeed. The second case logs one `SUPER-D022` warning. The job continues.

## Minimal XAML

```xml
<super:GetTraceContext
    xmlns:super="clr-namespace:Super.Extensions;assembly=Super.Extensions" />
```
