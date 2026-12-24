## Placement

Place **Super Initialize** first in each entry point for **SUPER-001**. Then
place **Send Splunk Event** right after a business decision that your Splunk
team wants to see.

Use [Send Security Event](https://github.com/marius-bughiu/super-activities/blob/main/docs/security-events.md#record-business-events)
if the event should reach every destination. This activity sends it to Splunk
alone. It needs a forwarder that the operator of the machine has enabled and
connected to Splunk. Without that it does nothing and **Accepted** is false. It
never stops the workflow.

## Minimal example

```xml
<siem:SendSplunkEvent
    xmlns:siem="clr-namespace:Super.Siem.Activities;assembly=Super.Siem.Activities"
    EventName="AccessApproved" />
```

**Event Name** is a fixed label. It starts with a letter and has up to 64
letters, digits, underscores and hyphens.

## Choose an index and a source type

**Index** and **Source Type** replace the values from the settings of the
machine for this event. The token must allow the index. An index has up to 80 lowercase
letters, digits, underscores and hyphens and starts with a letter or a digit. A source type can
also contain capital letters, periods, colons and slashes. An event with another
name is not sent, and the Robot log contains `SUPER-D014`.

## Add details

Add a row to **Event Properties** for each value. The key is fixed text, such as
`Region`, and the value is an expression. List the allowed keys under **Project
Settings → Super Security Events → Business properties**. All other keys are
left out. The redaction policy of the project applies.

## Check the result

**Accepted** is true when the event is in the queue for Splunk. It can still
fail to arrive, for example if the token does not allow the index. Look for a
message that starts with `Splunk` in the Robot log. The
[Splunk guide](https://github.com/marius-bughiu/super-activities/blob/main/docs/splunk.md#if-nothing-arrives)
explains each one.
