# M.Super.Config.Activities

## Unreleased

- Each activity lets a separate workflow [attach without Super Initialize](https://github.com/marius-bughiu/super-activities/blob/main/docs/workflow-attachment.md#attach-without-super-initialize)
  if its caller passes a trace context.
- Add **Load Configuration** for REFramework workbooks, JSON and YAML files,
  environment overlays, asset references and queue checks. The activity uses
  the M.Super.Extensions resolver and reports the source of each setting.
- Add **Get Config Value** with typed outputs, optional defaults and a
  protected output for secrets.
- Add **Validate Configuration** for additional setting rules and local JSON
  Schema checks through M.Super.Json.Activities. See the
  [configuration guide](https://github.com/marius-bughiu/super-activities/blob/main/docs/configuration-activities.md)
  for setup and migration.
- Add **Get Feature Flag** and **If Feature Enabled**. They read [feature flags](https://github.com/marius-bughiu/super-activities/blob/main/docs/feature-flags.md)
  in the JSON format of flagd from a file, an asset, a variable or a project setting. If a flag cannot be read, the job continues
  with a default value.
- Add a [security review page](https://github.com/marius-bughiu/super-activities/blob/main/docs/security/M.Super.Config.Activities.md)
  that lists the connections, data, local files, secrets and permissions of this package.

Review [security advisories](https://github.com/marius-bughiu/super-activities/security/advisories)
and [telemetry cleanup guidance](https://github.com/marius-bughiu/super-activities/blob/main/docs/telemetry-remediation.md)
before using production data.
