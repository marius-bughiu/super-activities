## Placement

Place **Inject Trace Context** after **Super Initialize**, and before the step
that sends the dictionary. It connects the trace of this job to the receiver.

## Choose the dictionary

Create the dictionary first and bind it to **Target**.

| Receiver | Type | Keys |
| --- | --- | --- |
| HTTP request headers | `Dictionary(Of String, String)` | Message |
| Item collection of Add Queue Item | `Dictionary(Of String, Object)` | Message |
| Input arguments of another process | `Dictionary(Of String, Object)` | Job arguments |

**Message** adds `traceparent`, and `tracestate` if the caller of this job sent
one. A dictionary with `Object` values does not get a `tracestate` that contains
`[` or a double quote, because a queue item can refuse it. **Job arguments** adds
`in_TraceParent` and `in_TraceState`. The started process must declare these
`String` arguments. Its Super Initialize reads them. Without Super Initialize the
workflow [attaches by itself](https://github.com/marius-bughiu/super-activities/blob/main/docs/workflow-attachment.md#attach-without-super-initialize)
if it contains an activity of a package that uses Super Extensions, such as
**Super Scope**. Use Super Initialize in the entry point of a published process,
because SUPER-001 requires it.

If the dictionary already has one of the two names, in upper or lower case, it
stays unchanged. Turn on **Overwrite** to replace both. **Injected** tells you
whether the dictionary now has the context of this job.

A missing, read-only or unsuitable dictionary logs one `SUPER-D022` warning.
The job continues. The people who can view a queue also see these entries.

## Minimal XAML

```xml
<Sequence xmlns="http://schemas.microsoft.com/netfx/2009/xaml/activities"
    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
    xmlns:scg="clr-namespace:System.Collections.Generic;assembly=System.Private.CoreLib"
    xmlns:super="clr-namespace:Super.Extensions;assembly=Super.Extensions">
  <Sequence.Variables>
    <Variable x:TypeArguments="scg:Dictionary(x:String, x:String)" Name="headers"
        Default="[New Dictionary(Of String, String)]" />
  </Sequence.Variables>
  <super:InjectTraceContext Target="[headers]" />
</Sequence>
```
