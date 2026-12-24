## Placement

Place **Track Event** at the business step to record. For automatic monitoring,
run **Super Initialize** first in each XAML entry point. The registered extension
queues the named event immediately. It bypasses automatic sampling and can arrive
before earlier buffered completions. Track Event produces no second automatic
event for itself. Super excludes the activity's arguments and nested input
expressions from automatic value capture, even when
**Capture output arguments** is on. The expressions still run to supply the
explicit event.

After Super Initialize the event has the operation ID of the job and appears in its
transaction. It is sent even if the caller of the job does not record its trace.
Every event names the process, its version and the computer.

Without a registered App Insights extension, Track Event reads the effective
settings for this run and requests a flush on each call. Both paths honor
`SUPER_DISABLED` and `SUPER_DISABLED_EXTENSIONS`. Run Super Initialize first if
the destination, credentials or **Outbound HTTP** settings come from workflow
inputs. For standalone delivery, run **Check Super Connections** after the
first Track Event creates its sender. **SUPER-001** still defaults
to Error if initialization is missing or late. For standalone events only,
the project can lower this rule to Warning where policy permits.

**Event Name** must evaluate to a nonblank string. Each **Event Properties** row
has a fixed key and a typed expression. The run's redaction policy checks the
event name and explicit properties even with automatic capture off. Keep
sensitive data out of names and values.

With `allowListOnly` enabled, list permitted row keys under `properties` in
`Super.Extensions.RedactionPolicy`. Use the original key, before any dimension
prefix. Sensitive keys are still omitted. In `drop` mode a detector match in
the event name skips the event. A matching text value omits just that row.

## Minimal XAML

```xml
<app:TrackEvent
    xmlns:app="clr-namespace:Super.AppInsights.Activities;assembly=Super.AppInsights.Activities"
    EventName="OrderSubmitted" />
```

See the [event dimensions and queries](../telemetry-schema.md).
