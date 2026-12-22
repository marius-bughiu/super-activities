## Placement

Place **Track Event** at the business step to record. For automatic monitoring,
run **Super Initialize** first in each XAML entry point. The registered extension
queues the named event for the workflow's completion flush. Track Event produces
no second automatic event for itself.

Without a registered App Insights extension, Track Event reads the effective
settings for this run and requests a flush on each call. Both paths honor
`SUPER_DISABLED` and `SUPER_DISABLED_EXTENSIONS`. Run Super Initialize first if
the destination or credentials come from workflow inputs. **SUPER-001** still defaults
to Error if initialization is missing or late. For standalone events only,
the project can lower this rule to Warning where policy permits.

**Event Name** must evaluate to a nonblank string. Each **Event Properties** row
has a fixed key and a typed expression. Explicit properties go through redaction
even with automatic capture off. Keep sensitive data out of names and values.

## Minimal XAML

```xml
<app:TrackEvent
    xmlns:app="clr-namespace:Super.AppInsights.Activities;assembly=Super.AppInsights.Activities"
    EventName="OrderSubmitted" />
```

See the [event dimensions and queries](../telemetry-schema.md).
