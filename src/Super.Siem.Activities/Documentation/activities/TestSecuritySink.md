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
written the event within its time limit. Registered sinks, such as App Insights,
only confirm that they have queued it. Check those at the receiving system.

If **Delivered** is false, check the following points:

- The operator has enabled the forwarder and set a destination in the
  environment of this Robot. Restart the Robot after a change.
- **Super Initialize** ran first and the project allows the extension
  `Super.Siem.Activities.SecurityEventForwarder`.
- The Robot user can write to the folder. `SUPER-D009` in the Robot log points
  to a failed write and `SUPER-D014` to an invalid setting.
