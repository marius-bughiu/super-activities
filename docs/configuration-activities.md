# Typed workflow configuration

Install `M.Super.Config.Activities` for Windows or cross-platform projects.
It uses the [same resolver](configuration.md) as Super extensions. Start with
the [REFramework migration sample](../samples/reframework-config/README.md)
to run one workflow in two environments.

The package also has [feature flags](feature-flags.md).

## Load before work starts

1. Place **Load Configuration** at the start of the entry Sequence. When using
   automatic monitoring, place **Super Initialize** immediately after it.
   SUPER-001 and `super inject` recognize this one exception in the same Sequence,
   including a flowchart's start step or the initial state's Entry. Supply
   **Overrides** and **Credentials** to the loader. Additional dictionaries on
   the initializer cause initialization to fail.
2. Set **File** to `config.json` and optionally set **Environment name** to `Test`.
   The loader requires `config.Test.json` alongside the base file. For a
   `settings.yaml` base the overlay would be `settings.Test.yaml`. Use up to
   64 ASCII letters, digits, underscores or hyphens as the selector.
3. Set **Rules** to the declaration below. Keep declarations in the workflow
   so a file being checked cannot relax its own requirements.
4. Before processing work, use **Validate Configuration** for extra rules or a
   trusted local JSON Schema and **Get Config Value** for each typed result.
   Bind the matching output, for example **Integer value** for `Orders.RetryLimit`.

For example, the base file could contain the following.

```json
{
  "Orders": {
    "RetryLimit": 2,
    "DryRun": true,
    "Password": "asset:OrdersLogin"
  }
}
```

Use these **Rules** with a protected value for `OrdersLogin` under **Credentials**.
Supply only JSON in the Studio string value. Escape quotes as needed in an expression.

```json
{
  "Orders.RetryLimit": { "type": "Integer", "required": true, "min": 0, "max": 5 },
  "Orders.DryRun": { "type": "Boolean" },
  "Orders.Password": { "type": "Secret", "required": true }
}
```

Each activity works without Super Initialize. Projects enforcing SUPER-001
still need the initializer for automatic monitoring. The global operations
switch `SUPER_DISABLED=true` disables the resolver and makes the loader fail
before file or Orchestrator reads. This prevents a job from proceeding with
unchecked defaults.

## Identify the winning source

**Configuration** is an optional handle to the current workflow's snapshot.
**Provenance** is a separate dictionary from logical name to source name.
It omits missing optional settings, values, paths and asset identifiers.
Only use non-sensitive logical names. A host policy can veto any selected value.

| Priority | Source name | Input |
| ---: | --- | --- |
| 1 | Environment | `SUPER_ORDERS_RETRY_LIMIT`, following [Super's naming convention](configuration.md#map-keys-to-environment-variables) |
| 2 | Override | **Overrides**, a dictionary keyed by exact logical name |
| 3 | Asset | Matching **Asset prefix** after removing the prefix, then named asset references from machine, merged files or Studio in that order |
| 4 | Machine | Administrator's non-secret machine defaults |
| 5 | Overlay | Selected environment file |
| 6 | BaseFile | Base JSON or YAML |
| 7 | Workbook | Imported settings and constants |
| 8 | Project | Studio project defaults |

File layers replace earlier file entries by key before resolution. A winning
`asset:Name` reference always reports `Asset`. A missing asset fails validation
even when a lower layer has a literal default. A present empty string wins over
a lower value. Declare keys supplied solely by the environment, machine or Studio
in **Rules** so they participate in the snapshot. Super's operations switches
remain independent of workflow settings.

The resolver checks every selected key and reports missing required values,
unavailable assets, conversion errors, range failures and unverified queues
together. A failed load installs nothing. Fix the inputs before retrying.
Only an unavailable [capture level](capture-level.md#when-the-override-cannot-be-read)
does not fail the load, unless the machine configuration requires one.
A successful load lasts for one live workflow instance. It cannot replace an
existing load or an initialized binding. Getters can omit **Configuration** in
the same workflow. The handle serializes only an identifier. A separate job,
isolated child or resumed instance cannot use it to recover values. Pass typed
non-secret inputs explicitly and resolve protected values in the receiving job.
Use a provider or job environment for settings needed across persistence.

In a monitored workflow Super rebinds to the new host **before** the resumed
bookmark runs. The new reader is already bound. You cannot run the loader
again to rebuild that snapshot or call the getters with the persisted handle.
Carry typed non-secret values in ordinary workflow variables. A workflow without
Super Initialize can load a new snapshot after a resume and replace the expired
handle, also if it [attached by itself](workflow-attachment.md#attach-without-super-initialize).
The new snapshot then applies to activities only. Tracking keeps the settings that
the new host supplied when the workflow was loaded, so put its redaction rules and
exporter settings into the project or the job environment. See [the reload tests](../tests/Super.AppInsights.Activities.Tests/ConfigurationReloadTests.cs).

## Read and validate values

- Names are case-sensitive, start with an ASCII letter and contain up to 160
  letters, digits, dots, underscores or hyphens. Keep capitalization consistent
  across layers. Pick names with distinct environment-variable spellings.
- `type` defaults to `String`. Other choices are `Integer` (signed 32-bit),
  `Decimal` (invariant, no precision loss), `Boolean` (`true` or `false`) and
  `Secret` (`SecureString`). Numeric bounds `min` and `max` are inclusive.
  Each rule can set `required`. Unknown fields and duplicate names are rejected.
- **Get Config Value** uses the declared type unless **Value type** requests
  a conversion. A missing key returns **Found** false. Supply **Default value**
  as invariant text for a missing non-secret. **Required** takes precedence
  over that default. Conversions never turn a protected value into a plain string.
- **Validate Configuration** checks the snapshot, including additional **Rules**,
  **Required queues** and optional **Schema**. Use **Is valid** and **Errors**
  to branch, or set **Throw on invalid** to fail with one report. A newly
  required key must have been included at load. An additional rule inherits
  the loaded type if you omit `type`. A required secret cannot be empty.
  The [offline schema engine](../src/Super.Json.Activities/README.md)
  sees a flat object of typed public values. In this example the keys are
  `Orders.RetryLimit` and `Orders.DryRun`. A schema failure reports a count
  to avoid exposing data or parts of the schema.

## Keep credentials out of files

Declare **Secret** for every credential. Super also protects names matching
its [default sensitive fragments](../src/Super.Extensions/ValueRedaction.cs),
including `key`, `password`, `secret` and `token`, and references to names in
**Credentials**. A protected field in a file, workbook or override must contain
an `asset:Name` reference. This applies even to a lower file masked by an
overlay. All selected aliases for a protected asset receive the same protection.
Do not put credentials in the non-secret **Assets** dictionary.
Use a trusted host asset provider, a process variable or a protected value
keyed by asset name in **Credentials**. The loader cannot identify a secret
disguised as ordinary text under an unrelated name.

Super suppresses its own argument capture for the three activities and their
expressions. It may log logical setting names and origins. Use private Robot
logging settings for credential-producing activities. Never print the result,
put it in display names, pass it to ordinary log arguments or persist it.
`SecureString` protects the workflow interface. Providers and the resolver
can still hold plaintext in process memory.

## Verify folder resources

**Local mode** makes no Orchestrator call. Pass **Assets** as a dictionary of
non-secret text values by asset name. For example, with prefix `Orders_`,
`Orders_RetryLimit` supplies `RetryLimit`. Bind **Available queues** to the
folder's queue names and **Required queues** to the expected subset. A missing
queue is identified by its one-based position. Use an up-to-date snapshot.

**Robot mode** requires a positive **Folder ID** and **Scope** approved for
the Robot. Leave **Available queues** unset. Supply a positive **Robot ID** for
non-secret asset reads. Super uses [the shared client](orchestrator.md), the
Robot access provider and the outbound policy available **before** the load.
No application identity fallback or credential download occurs. Supply protected
values separately. A failed asset read in this folder never falls back to a
different host provider. Only winning references require Robot asset values.
Use the narrowest prefix and ensure the Robot can view
[assets and queue definitions](https://docs.uipath.com/orchestrator/standalone/2025.10/api-GuidE/permissions-per-endpoint)
in that folder. There is a limit of 256 matching asset names, 256 remote
asset reads and 256 required queues per load. Only explicitly verified queues
are present for subsequent validation. Start a new job to refresh the snapshot.

The direct client handles text, Boolean and integer asset values. For a
[JSON asset](https://docs.uipath.com/orchestrator/automation-cloud/latest/user-guide/about-assets),
use [Get Asset](https://docs.uipath.com/activities/other/latest/workflow/get-robot-asset)
in a caller with a compatible [System package](https://docs.uipath.com/activities/other/latest/workflow/release-notes-uipath-system-activities).
Pass the JSON text under the asset name and validate it separately if needed.
A [Solution deployment](https://docs.uipath.com/cicd-integrations/standalone/2025.10/user-guide/deploying-and-activating-solutions)
can bind different resources per environment. Verify access scopes and bindings
in the target tenant. Local HTTPS tests exercise the protocol with a Robot double.

## Prepare files

Use trusted deployment paths. Relative paths start at the Robot project directory
when available and otherwise the process working directory. Absolute paths are
accepted. Include the files in the deployment and check the packaged contents.

- JSON, YAML and rules each accept up to 256 KiB and 1,024 settings. Use a UTF-8
  mapping. Nested objects become dotted keys. Arrays remain JSON text. YAML
  arrays accept scalars only. Recognized credential fields within JSON arrays
  are rejected. Avoid aliases, tags, merges, nulls and duplicate
  names. YAML reads `true`, `True` and `TRUE` as a Boolean value, and the same
  forms of `false`. Another spelling such as `tRuE` stays text.
  Configuration documents allow eight levels and 4,096 values.
- [REFramework workbooks](../samples/reframework-config/README.md) use **Name**
  and **Value** columns on Settings and Constants. On Assets the **Asset** or
  **Value** column supplies the referenced asset name. Use plain cells with
  unique names. Numeric cells use their stored values. Excel string escapes
  are decoded once, including carriage returns and literal escaped underscores.
  Formulas in data cells
  and external workbook links are rejected. Limits include 2 MiB compressed,
  8 MiB expanded, 256 archive parts and 4,096 settings. No Excel host is required.
