## Placement

Run once before reading settings or initializing Super. For SUPER-001, make
**Load Configuration** and **Super Initialize** the first two enabled activities
in the entry Sequence, in that order. Pass overrides and credentials to the
loader. Leave **Configuration** and **Credentials** on the initializer unset.

## Choose the sources

- **Workbook** imports the Settings, Constants and Assets sheets present in
  the REFramework workbook `Config.xlsx`. Use plain cells with Name and Value columns.
  The Assets sheet also accepts an Asset column in place of Value.
- **File** reads a UTF-8 JSON or YAML mapping. A nested setting such as
  `Orders.RetryCount` uses a dotted key. With `config.json` and an
  **Environment name** of `Test`, include `config.Test.json` too. The loader
  applies the workbook, base file and environment file in that order.
- **Overrides** accepts values or asset references by setting key. A process
  environment variable takes precedence. Declare environment-only keys in
  **Rules**, for example `RetryCount` for `SUPER_RETRY_COUNT`.
- **Assets** accepts non-secret values by asset name. For a secret, use an
  `asset:Name` reference and supply a protected value under that name in
  **Credentials**. Keep secret literals out of all layers.

For local queue checks, supply **Required queues** and **Available queues**.
For Robot reads, leave **Available queues** unset and supply a positive
**Folder ID** and an approved **Scope**. Include **Robot ID** to retrieve
non-secret asset values. **Asset prefix** maps matching asset names to setting
keys by removing the prefix.

Loading checks declarations, references and required queues. If a check fails,
correct the reported problem before continuing. On success, **Provenance** maps
setting names to their sources. The **Configuration** handle is optional for
later activities in this workflow.

## Minimal XAML

This declares an optional integer with an inclusive range of zero to five.
The leading `{}` escapes the JSON in XAML. Omit it in the Studio editor.

```xml
<config:LoadConfiguration
    xmlns:config="clr-namespace:Super.Config.Activities;assembly=Super.Config.Activities"
    Rules='{}{"RetryCount":{"type":"Integer","min":0,"max":5}}' />
```
