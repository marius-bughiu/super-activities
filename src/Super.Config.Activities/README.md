![Super Activities logo](https://raw.githubusercontent.com/marius-bughiu/super-activities/main/assets/super-activities.png)

# M.Super.Config.Activities

Load settings once at the start of a UiPath workflow. Read typed values, check
required assets and queues, and see which source supplied each setting.

Enable the [UiPath Official feed](https://pkgs.uipath.com/official/index.json) in
Studio and install this package. NuGet restores M.Super.Extensions and
M.Super.Json.Activities.

## Set a retry limit

1. Add `config.json` containing `{"RetryCount":3}` to the project. Set **File**
   on **Load Configuration** to `config.json`. To use a different limit in tests,
   add `config.Test.json` and set **Environment name** to `Test`.
2. Set **Rules** to `{"RetryCount":{"type":"Integer","required":true,"min":0,"max":5}}`.
   Loading fails if the value is missing or outside the range. If the workflow
   uses **Super Initialize**, place it immediately after **Load Configuration**
   in the same Sequence.
3. Use **Validate Configuration** for additional checks such as a local JSON
   Schema. Branch on **Is valid** before processing work.
4. Set **Key** on **Get Config Value** to `RetryCount` and bind **Integer value**
   to an `Int32` variable. **Provenance** on **Load Configuration** tells you
   whether the setting came from the base file, the overlay or another source.

## Turn a step on or off with a feature flag

1. Add `flags.json` to the project.

```json
{"flags":{"new-tax-check":{"state":"ENABLED","variants":{"on":true,"off":false},"defaultVariant":"off"}}}
```

2. Set **Project Settings > Super Feature Flags > Feature flags** to `flags.json`.
3. Set **Key** on **If Feature Enabled** to `new-tax-check` and put the new steps into **Then**.

The variable `SUPER_CONFIG_FEATURE_FLAGS` replaces the setting for a job or Robot. **Get Feature Flag** returns text, numbers and
JSON too. If the flags cannot be read, both activities use their default value and log a warning. The
[guide](https://github.com/marius-bughiu/super-activities/blob/main/docs/feature-flags.md) explains rules, rollouts to a share of
the Robots and how to stop a running queue job.

## Migrate an existing workflow

Start with **Workbook** set to the path of your REFramework `Config.xlsx`.
Move settings into JSON or YAML as needed. File settings override workbook
entries with the same key. Keep secrets out of files and logs. Use an
`asset:Name` reference and supply the protected value through **Credentials**.

See the [configuration guide](https://github.com/marius-bughiu/super-activities/blob/main/docs/configuration-activities.md)
for the migration example, source precedence, file limits and optional Robot
access. The package includes activity reference pages under `content/docs`.

[Security advisories](https://github.com/marius-bughiu/super-activities/security/advisories)
and [telemetry cleanup guidance](https://github.com/marius-bughiu/super-activities/blob/main/docs/telemetry-remediation.md)

## Security review

The [security page of this package](https://github.com/marius-bughiu/super-activities/blob/main/docs/security/M.Super.Config.Activities.md)
lists every connection, local file, secret and permission. It also says what happens when something fails.
