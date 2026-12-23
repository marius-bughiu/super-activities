## Placement

Put all steps for one queue item into a **Sequence** and make **Link Trace From
Item** its first step. **Super Initialize** must run earlier in the job.

## What it does

The Sequence becomes a consumer span with a link to the job that added the item.
The steps in the Sequence are below it. The job keeps its own trace. The span has
the status Error if a fault left the Sequence, also if a Catch further out handled
it. This needs no selection under **Additional events** on Super Initialize.

- Bind **Specific content** to the item, such as
  `TransactionItem.SpecificContent`. The dispatcher adds the context with
  [Inject Trace Context](InjectTraceContext.md).
- **Queue name** is part of the name of the span.
- **Item ID** identifies the item, such as its key. Do not use a reference that
  contains personal data. Both texts pass through the redaction policy.
- **Linked** is true if the item has a valid context and this job sends spans. It is false for an
  item without a context and in a job that sends no spans. A span has room for 128 links.
  Super leaves out the ones after that and logs a warning, but **Linked** is still true for them.

A malformed context logs a `SUPER-D022` warning without its value. A missing one
logs nothing. The activity never fails the job.

## Minimal XAML

```xml
<Sequence xmlns="http://schemas.microsoft.com/netfx/2009/xaml/activities"
    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
    xmlns:scg="clr-namespace:System.Collections.Generic;assembly=System.Private.CoreLib"
    xmlns:super="clr-namespace:Super.Extensions;assembly=Super.Extensions">
  <Sequence.Variables>
    <Variable x:TypeArguments="scg:Dictionary(x:String, x:Object)" Name="specificContent"
        Default="[New Dictionary(Of String, Object)]" />
  </Sequence.Variables>
  <super:LinkTraceFromItem SpecificContent="[specificContent]" QueueName="Invoices" />
</Sequence>
```
