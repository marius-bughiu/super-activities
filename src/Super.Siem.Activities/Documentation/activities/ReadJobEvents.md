## Placement

Use this activity to examine when the jobs of a folder were created, started and ended. To send these events to a SIEM, use
**Forward Orchestrator Events**, which remembers its position. Place **Super Initialize** first in each entry point for
**SUPER-001**.

This activity only reads. It works without an enabled forwarder.

## Minimal example

```xml
<siem:ReadJobEvents
    xmlns:siem="clr-namespace:Super.Siem.Activities;assembly=Super.Siem.Activities"
    FolderPath="Finance" Scope="OR.Jobs.Read" From="[System.DateTimeOffset.UtcNow.AddHours(-1)]" />
```

Bind **Records** to a variable with the type `String[]`. **Folder** is the path, key or numeric ID. Subfolders are not included.

## Choose the identity

Without **Orchestrator URL** the Robot supplies the token. Set **Scope** to the scopes that it needs. With **Orchestrator
URL** the activity uses an external application. Supply its client ID and secret through the settings
`Super.Orchestrator.ClientId` and `Super.Orchestrator.ClientSecret`. The
[guide](https://github.com/marius-bughiu/super-activities/blob/main/docs/orchestrator-events.md#permissions) lists the permissions.

## Understand the events

A job gives one event when it is created, one when it starts and one when it ends. Only the events inside the window are
returned, so a job that started earlier can appear with its end alone. The arguments and the error text of a job are never
requested.

**From** is included and **To** is not. Without **To** the activity reads up to one minute before the time of the server. If there are
more than 5,000 jobs, it returns the first part. **Read Until** tells where it ends. Repeat the step from there.

Each item of **Records** is a JSON object in the
[security event format](https://github.com/marius-bughiu/super-activities/blob/main/docs/telemetry/security/1.2.0.md#orchestrator-events).
