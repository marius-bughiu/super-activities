Send each job as a trace and as metrics to an OpenTelemetry collector or backend. The job is the root span. Its
activities are the spans below it, nested as in the workflow. Four activities add your own
spans and values. Install the package directly in a Windows or cross-platform project.

## Send a first trace

Place **Super Initialize** first in the entry workflow. Under **Additional events**, select
**Activity hierarchy** and **Activity faults**. Set **Project Settings → OpenTelemetry → Endpoint** to
the base address of the collector, such as `http://127.0.0.1:4318`. Run the process and look for
`OpenTelemetry` in `sinks` on the Robot's startup line.

## Add your own spans

Put **Start Span** around steps that belong together, such as the work on one invoice. **Add Span
Attributes**, **Add Span Event** and **Record Exception** add details to the span around them. The
activities also work if `M.Super.AppInsights.Activities` is the only destination. Then set **Project
Settings → OpenTelemetry → Enabled** to **False**. Without a destination they do nothing and warn
once with `SUPER-D026`.

## Measure jobs and transactions

Metrics go to the same address: durations of activities, jobs and queue transactions, exceptions,
transactions by queue and retries. **Record Metric** and **Increment Counter** add your own numbers.
Use attributes with few different values. Beyond a limit Super combines them under
`otel.metric.overflow` and writes `SUPER-D046`. Set **Send metrics** to **False** to turn metrics off.

## Add log messages

Set **Send log messages** to **True** to send the messages of **Log Message** activities with the trace and span they belong to. This is off
by default, because messages can hold personal data. **Minimum log level** is **Info** unless you change it. If the project has activity
rules, a rule must list the argument `Message`. Messages above the limits of the volume policy stay out with `SUPER-D057`.

## Configure a job

`OTEL_EXPORTER_OTLP_ENDPOINT`, `OTEL_EXPORTER_OTLP_HEADERS`, `OTEL_SERVICE_NAME` and the other standard
variables of the job win over project settings. Headers usually hold an API key. Keep them in a
secret asset. Only HTTP with protobuf is supported. Plain `http` to another computer needs
`SUPER_OPENTELEMETRY_ALLOW_PLAIN_HTTP=true` on the Robot. `OTEL_SDK_DISABLED=true` turns the exporter off.

## Send to a hosted backend

Select it in **Preset** or `SUPER_OPENTELEMETRY_PRESET`. Enter the address that it shows in **Endpoint** and the key alone in
`SUPER_OPENTELEMETRY_API_KEY` or as `asset:Name` in **API key asset**. The preset adds the path and the header. Your own
headers and the `OTEL_*` variables win over it. Azure Monitor needs your own Collector. Prometheus takes
only metrics.

## Protect trace data

Activity names, types, times, exception types, the job key and the host name leave the Robot.
Argument values, exception messages and log messages are off by default. Keep display names free of sensitive data.

## If no trace arrives

Look for `SUPER-D021` for a problem with a setting and `SUPER-D009` for a problem with delivery. The
messages never contain the address, a header or text from the server. If a failed activity has no
exception event, select **Activity faults** on Super Initialize. Each workflow instance that Super
attaches to waits at its end for the collector, but no longer than **Flush timeout**. Unsent spans are then
lost. Verify delivery on the intended Robot before relying on traces.
