---
name: super-configure-sink
description: Sends the telemetry of a UiPath project with Super to Application Insights or OpenTelemetry. Sets the destination per environment without secrets in the project. Use when somebody asks to connect Super to a monitoring backend, to change the destination for test or production, or to turn telemetry off.
---

# Choose where Super sends its telemetry

The project needs Super Initialize first. Check it with `super verify`, or use the skill `super-adopt`.

## Rules

- Never ask for a key, a connection string or a password, and never write one into a file, a command or the chat. The user enters it in Orchestrator.
- Do not open or edit the folder `.settings`. Studio owns these files, and they can hold values that you should not see.
  Ask the user to look at the project settings or to change them in Studio.
- Do not change Orchestrator. Prepare the list of variables and let the user enter them.

## Steps

1. Ask the user for the backend and the environments. Then choose the package.

   | Backend | Package | Name in the log | Address | Secret |
   | --- | --- | --- | --- | --- |
   | Application Insights | `M.Super.AppInsights.Activities` | `AppInsights` | In the connection string | `SUPER_APPINSIGHTS_CONNECTION_STRING` |
   | A backend with OTLP over HTTP | `M.Super.OpenTelemetry.Activities` | `OpenTelemetry` | `SUPER_OPENTELEMETRY_ENDPOINT` | `SUPER_OPENTELEMETRY_API_KEY` |

2. Add the package as a direct dependency in `project.json`, or ask the user to install it in Studio. Super ignores a package that only another package brings.
   Use an exact version from the user's feed, such as `"[<version>]"`. NuGet.org does not have the versions for these steps yet.
3. For both backends, Super Initialize in each entry workflow needs `Hierarchy` and `Faults` in `AdditionalEvents`. Keep the values that are
   there, because another package can need them: `AdditionalEvents="Lifecycle, Faults"` becomes `AdditionalEvents="Lifecycle, Hierarchy, Faults"`.
   Leave `All` as it is. Without `Faults` the exceptions are missing. Without `Hierarchy` parallel branches can have the wrong parent.
4. For OpenTelemetry, look up the [preset](https://github.com/marius-bughiu/super-activities/blob/main/docs/opentelemetry-backends.md) of the backend.
   It goes into `SUPER_OPENTELEMETRY_PRESET`. The key works only with a preset that expects one.
5. Give the user the variables for each environment. With Robot 25.10 or later they belong into **Environment Configuration** of the process.
   A secret comes from a secret asset in the same folder.

   ```text
   SUPER_OPENTELEMETRY_PRESET=GrafanaCloud
   SUPER_OPENTELEMETRY_ENDPOINT=https://otlp.example.com/otlp
   SUPER_OPENTELEMETRY_API_KEY=%ASSETS/OtlpKey%
   ```

   For an older Robot, follow [Supply assets from the workflow](https://github.com/marius-bughiu/super-activities/blob/main/docs/configuration.md#supply-assets-from-the-workflow).
6. The user can enter values that are the same everywhere and are no secret in **Project Settings** in Studio. A variable wins over them.
7. Only the user decides about **Capture arguments**, **Capture exception messages** and, for OpenTelemetry, **Send log messages**. Leave
   them off until then. The user should first read [what can leave a workflow](https://github.com/marius-bughiu/super-activities/blob/main/docs/telemetry-capture.md).

## Check the result

```sh
super verify ./Orders
super scan ./Orders
```

`super scan` reports hardcoded secrets with exit code 1. Its output is confidential.

After a test job, ask the user for the startup line of the Robot log. It has `status=Attached`, and `sinks` contains the name from the table.
If the name is missing, compare the direct dependency and the variable. Ask the user for **Allowed extension types** under **Super Extensions** in Studio.

## Turn it off

`SUPER_DISABLED=true` turns off Super for a job. `SUPER_DISABLED_EXTENSIONS` turns off one extension, for example
`Super.OpenTelemetry.Activities.OpenTelemetryExtension` or `Super.AppInsights.Activities.AppInsightsActivityExtension`.
Some activities stop with an error while Super is off. Read
[the two switches](https://github.com/marius-bughiu/super-activities/blob/main/docs/configuration.md#start-with-the-two-operations-switches) first.

After the restore, Studio copies the documentation to `.local/docs/packages/<PackageId>/` in the project folder.
The file `settings.md` there lists all settings of your version.
