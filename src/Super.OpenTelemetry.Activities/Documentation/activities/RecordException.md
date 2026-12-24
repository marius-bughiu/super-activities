## Placement

Place **Record Exception** in a **Catch** of a Try Catch and pass the exception variable. The
exception is added to the innermost **Start Span** around the step, otherwise to the span of the job.

Super already adds an exception to the activity where it started. This activity adds it to your
own span as well. In a workflow that contains it, Super records **Activity hierarchy** and **Activity
faults** for the trace of the whole job, even if they are not selected on Super Initialize.

## What is sent

- The type of the exception and whether it is a business or a system fault.
- The message, only if **Capture exception messages** is on for the destination. It passes the
  redaction policy of the run.
- **Never the stack trace.** It can contain paths and values.

A step that is marked **Private** sends only the type. So do the exception of a
private activity and its inner exceptions.

## Behavior

The activity neither changes nor throws the exception. A **Rethrow** after it keeps the original
stack trace.

**Set error status** gives the span the status Error. Without a Start Span the whole job then
looks failed in the trace. An exception variable without a value is ignored.

`OTEL_SEMCONV_EXCEPTION_SIGNAL_OPT_IN=logs` removes the exception from spans that go to an
OpenTelemetry collector. The status stays.

The step has no span of its own unless one of its inputs fails. Without an active destination for
spans it does nothing, and Super writes one warning with `SUPER-D026` per run.

## Minimal XAML

Inside a Catch, enter its exception variable instead of `problem`. The variable needs no declaration there.

```xml
<Sequence
    xmlns="http://schemas.microsoft.com/netfx/2009/xaml/activities"
    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
    xmlns:s="clr-namespace:System;assembly=System.Private.CoreLib"
    xmlns:otel="clr-namespace:Super.OpenTelemetry.Activities;assembly=Super.OpenTelemetry.Activities">
  <Sequence.Variables>
    <Variable x:TypeArguments="s:Exception" Name="problem" />
  </Sequence.Variables>
  <otel:RecordException Exception="[problem]" SetErrorStatus="True" />
</Sequence>
```
