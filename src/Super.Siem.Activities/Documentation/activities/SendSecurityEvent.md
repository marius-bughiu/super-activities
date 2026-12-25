## Placement

Place **Super Initialize** first in each entry point for **SUPER-001**. Then
place **Send Security Event** right after a business decision that you want to
record, for example on the approved branch of an access request.

The activity needs an enabled forwarder with a destination or the
[audit trail](https://github.com/marius-bughiu/super-activities/blob/main/docs/audit-trail.md).
Without them it does nothing and **Accepted** is false. It never stops the
workflow.

## Minimal example

```xml
<siem:SendSecurityEvent
    xmlns:siem="clr-namespace:Super.Siem.Activities;assembly=Super.Siem.Activities"
    EventName="AccessApproved" />
```

**Event Name** is a fixed label. It starts with a letter and has up to 64
letters, digits, underscores and hyphens. An event with another name is not
sent. The same applies to a name that the redaction policy of the project
matches. The Robot log then contains `SUPER-D014` with the reason.

## Add details

Add a row to **Event Properties** for each value. The key is fixed text, such as
`Region`, and the value is an expression, as in **Track Event**. List the allowed
keys under **Project Settings → Super Security Events → Business properties**.
All other keys are left out.

Text, numbers, Booleans, dates, GUIDs and time spans up to 256 characters are
recorded. The redaction policy of the project applies. Keep personal data and
secrets out of labels and values.

## Check the result

**Accepted** is true when a destination has queued the event. The event can
still fail to arrive. Look for `SUPER-D009` in the Robot log and check the
destination. The Windows event log and standard output take business events only
if the operator allows all events there.
