## Placement

Place **Super Initialize** first in each entry point for **SUPER-001**. Then
place **Test Security Sink** next to it in a small test workflow.

The activity sends one real event with the name `test`. Collectors and SIEM
rules receive it like any other record.

## Minimal example

```xml
<siem:TestSecuritySink
    xmlns:siem="clr-namespace:Super.Siem.Activities;assembly=Super.Siem.Activities" />
```

## Check the result

**Delivered** is true when every destination in the `Super.Siem` settings has
written the event within its time limit. If the operator also turned on
`RegisteredSinks`, every registered sink, such as App Insights, must have queued
it. Check at the receiving system whether it arrived. A sink that is installed
but has no connection settings makes the result false.

If **Delivered** is false, check the following points:

- The operator has enabled the forwarder and set a destination in the
  environment of this Robot. Restart the Robot after a change.
- **Super Initialize** ran first and the project allows the extension
  `Super.Siem.Activities.SecurityEventForwarder`.
- The Robot user can write to the folder. `SUPER-D009` in the Robot log points
  to a failed write and `SUPER-D014` to an invalid setting.
- If the operator turned on the
  [Windows event log](https://github.com/marius-bughiu/super-activities/blob/main/docs/event-log.md),
  an administrator has registered it on this machine and it replaces or archives old events
  when it is full. If not, `SUPER-D014` names the script.
- If the operator turned on
  [Splunk](https://github.com/marius-bughiu/super-activities/blob/main/docs/splunk.md#if-nothing-arrives),
  the Robot log has a message that starts with `Splunk` and names the cause.
- The same applies to
  [Microsoft Sentinel](https://github.com/marius-bughiu/super-activities/blob/main/docs/sentinel.md#if-nothing-arrives).
  A new role assignment can need 30 minutes.
- For [syslog](https://github.com/marius-bughiu/super-activities/blob/main/docs/syslog.md#if-nothing-arrives),
  the message starts with `The syslog receiver`. **Delivered** is true once the receiver has read the event. It
  can still drop it, so look for it in the SIEM.
