# Set one signed policy for all robots

A policy is a JSON file with rules for Super, such as "never capture exception messages" or
"every job writes security events". You sign it, publish it once in Orchestrator and name it on
each Robot. Every job then applies it above its own settings. A policy can only make settings stricter.

Without the settings on this page nothing changes, and Super reads nothing.

UiPath Automation Ops [governs UiPath products](https://docs.uipath.com/automation-ops/automation-cloud/latest/user-guide/governance-intro).
Its documentation describes no way for other packages to add policies, so Super brings its own.
Use an Automation Ops policy to [require the package and its analyzer rules](governance.md).

## Start

You need the [`super` tool](cli.md) and an operator who can change the Robot machines.

1. Copy the [sample policy](../samples/policy/README.md). Change `id` and `settings`.
2. Create a key. With OpenSSL 3:

   ```sh
   openssl ecparam -name prime256v1 -genkey -noout -out policy-key.pem
   ```

   Keep this file away from robots and repositories. The `openssl` of macOS is LibreSSL. About one of its keys in
   256 lacks a leading zero, and .NET cannot read it. Create another one then.
3. Check and sign the policy:

   ```sh
   super policy lint policy.json
   super policy sign policy.json --key policy-key.pem --out policy.jws
   ```

   `sign` prints the **key pin**. It is the SHA-256 of the public key and no secret.
4. Create a text asset with one value for all robots, for example `SuperPolicy` in the folder `Shared/Governance`. Paste the
   content of `policy.jws` as its value. Give the robot accounts [read access](#give-the-robots-access).
5. Add these keys to the protected [machine file](machine-configuration.md) of a test Robot:

   ```json
   {
     "Super.Policy.Source": "asset:SuperPolicy",
     "Super.Policy.Folder": "Shared/Governance",
     "Super.Policy.Keys": "<the key pin>"
   }
   ```

6. Run a job. Its [startup line](diagnostics.md#reading-the-log) now has `policy=contoso-production/1` and `policySha256=`
   with the hash that `sign` printed. Compare the hash with `sha256sum policy.json`.

To test without Orchestrator, use `file:` and the full path of `policy.jws` as the source.

## Settings of the operator

Only the environment and the [machine file](machine-configuration.md) supply these settings. Super
ignores them in projects, assets and workflow inputs.

| Key | Environment variable | Default | Meaning |
| --- | --- | --- | --- |
| `Super.Policy.Source` | `SUPER_POLICY_SOURCE` | None | `asset:Name`, `bucket:Bucket/path/in/bucket` or `file:` with an absolute path |
| `Super.Policy.Keys` | `SUPER_POLICY_KEYS` | None | One to 16 key pins, separated by commas |
| `Super.Policy.Folder` | `SUPER_POLICY_FOLDER` | None | Orchestrator folder of the asset or bucket: its path, numeric ID or key. Required for both. |
| `Super.Policy.Id` | `SUPER_POLICY_ID` | The ID in the cache | Accept only a policy with this ID |
| `Super.Policy.FailMode` | `SUPER_POLICY_FAIL_MODE` | `Open` | `Open` or `Closed`. Any other word means `Closed`. |
| `Super.Policy.MaxAgeMinutes` | `SUPER_POLICY_MAX_AGE_MINUTES` | `15` | Use the cached policy for this long before reading again, 0 to 10,080 |
| `Super.Policy.GraceHours` | `SUPER_POLICY_GRACE_HOURS` | `72` | Use the cached policy for this long if there is no current one, 0 to 8,760 |
| `Super.Policy.CacheDirectory` | `SUPER_POLICY_CACHE_DIRECTORY` | A folder in the account's local application data | Absolute path of a private folder |
| `Super.Policy.Scope` | `SUPER_POLICY_SCOPE` | `Orchestrator` | Scope that Super asks the Robot for |

**Use the machine file.** A workflow can change the environment of its own process, but not a protected file. If the
machine file has any `Super.Policy.` key, Super takes all of them from there and ignores the variables. With
variables alone, the policy guards against mistakes and not against a developer who wants to avoid it.

The connection uses only the [outbound HTTP settings](outbound-http.md) of the environment and the machine
file. A project could otherwise block the policy with a proxy of its own.

## Write a policy

```json
{
  "$schema": "https://raw.githubusercontent.com/marius-bughiu/super-activities/main/docs/super-policy.schema.json",
  "schemaVersion": 1,
  "id": "contoso-production",
  "version": 2,
  "notAfter": "2027-12-31T23:59:59Z",
  "settings": {
    "Super.Siem.Enabled": true,
    "Super.Extensions.CaptureLevelLimit": "Span"
  }
}
```

| Member | Rule |
| --- | --- |
| `schemaVersion` | Always 1 |
| `id` | A letter, then up to 62 letters, digits, periods, underscores or hyphens |
| `version` | A whole number. Increase it with every change. A Robot refuses a lower number than the one in its cache, and the same number with other content. |
| `notAfter` | Optional last valid time in UTC. A policy that expired is refused, also in the cache. |
| `description` | Optional text for people. It is not secret. |
| `settings` | The rules, with the same keys that Super uses elsewhere |

The [JSON schema](super-policy.schema.json) gives an editor names and values. The file can have up to 190,000 bytes,
because the signed form is a third larger and may have 256 KiB. UiPath allows
[1,000,000 characters](https://docs.uipath.com/orchestrator/automation-cloud/latest/api-guide/assets-requests) in a text asset.

### What a policy can set

The policy stands above every other source, also above the environment and the machine file. Each setting has one
rule that decides how the two values become one.

| Rule | Settings |
| --- | --- |
| Only `true` | `Super.Extensions.CaptureLevelRequired`, `Super.Extensions.FailJobOnAttachFailure`, `Super.AppInsights.Enabled`, `Super.OpenTelemetry.Enabled`, `Super.Siem.Enabled`, `Super.Audit.Trail.Enabled`, `Super.Diagnostics.RunSummary.Enabled` |
| Only `false` | `Super.Extensions.CaptureOutputArguments`, `Super.Extensions.AiPreviews`, `Super.Extensions.TestProfile`, `Super.AppInsights.CaptureArguments`, `Super.AppInsights.CaptureExceptionMessages`, `Super.OpenTelemetry.AllowPlainHttp`, `Super.OpenTelemetry.CaptureArguments`, `Super.OpenTelemetry.CaptureExceptionMessages`, `Super.OpenTelemetry.Logs`, `Super.Siem.CaptureInputs`, `Super.Audit.Trail.CaptureInputs`, `Super.Diagnostics.RunSummary.IncludeMessages`, `Super.Diagnostics.FlightRecorder.CaptureArguments`, `Super.Diagnostics.FailureSnapshot.IncludeMessages`, `Super.Diagnostics.FailureSnapshot.IncludeStack` |
| The lower value | `Super.Extensions.CaptureLevelLimit`, `Super.Extensions.MaxValueLength`, `Super.Diagnostics.FlightRecorder.RetentionDays`, `Super.Diagnostics.FailureSnapshot.RetentionDays`, `Super.Audit.Trail.CheckpointRecords`, `Super.Audit.Trail.CheckpointSeconds` |
| The higher value | `Super.Siem.File.RetentionDays`, `Super.Audit.Trail.LocalRetentionDays`, `Super.Audit.Trail.Aws.RetentionDays` |
| Both lists together | `Super.Extensions.SensitiveNames`, `Super.Extensions.SensitiveTypes`, `Super.Extensions.RequiredExtensionTypes`, `Super.Extensions.ForbiddenExtensionTypes` |
| Only entries in both lists | `Super.Extensions.AllowedExtensionTypes` |
| [Own rule](#settings-with-their-own-rule) | `Super.Extensions.RedactionPolicy`, `Super.Extensions.ActivityRules`, `Super.Mcp.AllowedServers`, `Super.Governance.AiBudgetLimit` |

A setting that the policy does not name keeps its normal sources. Lists are JSON arrays, for example
`["CustomerNumber"]`.

- **Required extensions** join the project's allow-list. The policy cannot install a package. If the project does not
  have it, the run reports a [gap](#gaps).
- **Some settings also require their extension.** The five `Enabled` switches and `Super.Governance.AiBudgetLimit` work as if
  the policy named the extension under required extensions. Each job
  whose project lacks the package reports a gap, so set only those that all your projects can follow.
- **Forbidden extensions** never start, whatever the allow-list says.
- **A destination has to exist.** `Super.Siem.Enabled` needs one, such as a file folder in the machine file. App Insights
  needs a connection string and OpenTelemetry a collector address. `SUPER_SIEM_REGISTERED_SINKS` counts only if another extension of
  the job, such as App Insights, can take the records. The [audit trail](audit-trail.md#settings) needs its folder and
  signing key, and any storage that you want. Without it there is a gap.
- `OTEL_SDK_DISABLED`, `OTEL_TRACES_EXPORTER`, `OTEL_METRICS_EXPORTER` and `OTEL_LOGS_EXPORTER` do not turn off the OpenTelemetry exporter that a policy requires.
  `OTEL_SDK_DISABLED=true` still [turns off App Insights](app-insights-transactions.md#limits), because the SDK in that package obeys it.
  The job then reports a gap.
- For the switches with only `true` or only `false`, Super does not need the project's value. It can be an asset that is missing.
- **The policy repairs no invalid value.** A project that writes `none` for the days of the flight recorder turns the recorder off,
  and it stays off with a policy that names the days. Only the five `Enabled` switches, `FailJobOnAttachFailure` and
  `MaxValueLength` replace such a text, because there the policy's value is the stricter one. The
  settings of a [failure snapshot](failure-snapshot.md) that come from a project stay refused too.

### Settings with their own rule

A [redaction policy](redaction-policy.md) in a policy can have four members:

| Member | Effect |
| --- | --- |
| `mode` | Only `drop`. It replaces `mask` and `hmac`. |
| `allowListOnly` | Only `true` |
| `patterns` | Added to the patterns of the project. More than eight in total make the redaction policy invalid. Super then withholds everything. |
| `properties` | Only names that are also in the project's list, or your list if the project has none. A project with `allowListOnly` and no names permits none, and that stays. |

The project keeps its `id` and its HMAC key, because existing pseudonyms depend on them. A mistake in the project's redaction
policy, or `hmac` without a valid key, still stops all output, as without a policy.

[Activity rules](activity-rules.md) in a policy are a ceiling. For each activity the first rule that matches counts.
The activity then gets at most its `level`, and only the `arguments` that both the project and the policy allow. The
project's own rule still applies below that.

```json
{"Super.Extensions.ActivityRules": [
  {"type": "UiPath.Core.Activities.GetRobotCredential", "level": "Errors"},
  {"displayName": "*", "level": "Span"}
]}
```

The [allowed MCP servers](mcp.md#allow-servers-and-tools) of a policy have the format of the project setting. A connection or
a tool needs both lists.

- A server counts only if both lists have its address, or its command with arguments that both allow. The same is true for each
  name under `variables` and `tools`. A server without `tools` in the policy can run no tool.
- The policy gives no permission. A project without a list still allows nothing. A list with a mistake stays one.
- `{"servers": []}` forbids all MCP servers.
- A command must be the same text in both lists. `npx` and `C:\Program Files\nodejs\npx.cmd` are two commands.

The [AI budget limit](ai-usage.md#budgets-of-an-operator) needs at least one limit. For each budget the lowest number of the
policy, the machine file, the environment and the project counts. A project can no longer remove activities from the count.

```json
{
  "Super.Governance.AiBudgetLimit": {"job": {"calls": 50}, "process": {"cost": {"USD": 20}}},
  "Super.Mcp.AllowedServers": {"servers": [{"url": "https://mcp.example.com/mcp", "tools": ["read_*"]}]}
}
```

### Settings that a policy does not have

For these neither value is the stricter one, so a policy could only replace them. Set them in the protected
[machine file](machine-configuration.md).

| Settings | Why |
| --- | --- |
| [Splunk](splunk.md#set-it-up): `Url`, `Token`, `Index`, `SourceType`, `Source`, `Host`, `Compress`, `Acknowledge` | They say where and how events are sent, and the token is a secret. `Acknowledge` has to match the token. `Super.Siem.Enabled` requires the forwarder, but any working destination satisfies it. |
| [Microsoft Sentinel](sentinel.md#set-it-up): every setting that begins with `Super.Siem.Sentinel.` | The same. The identity also belongs to a machine and its account. |
| [Syslog](syslog.md#settings): every setting that begins with `Super.Siem.Syslog.` | They say where and how events are sent. |
| Audit trail: `Directory`, `Signer`, `Key`, `Algorithm`, `TimestampUrl`, the Azure and AWS settings except for the retention, `MachineStore` | The same. The signing key also belongs to a machine and its account. |
| Audit trail: `MaxMegabytes`, `EvidenceMegabytes`, `FlushSeconds`, `EvidenceSeconds` | A larger number loses fewer records or files but takes more disk space or time from the job. |
| `Super.Governance.AiCatalogOverride`, `Super.Governance.AiUsageDirectory` | An entry of the catalog can raise or lower a count, and the folder is a place. |
| Activity map and volume policy | A project describes its own activities and its load with them. |

The limit for coding agents, `Super.CodingAgents.MaxAccess`, has a stricter value. A policy cannot contain it yet, so
[set it on the machine](coding-agents.md#permit-changes) too.

### See the effect on a project

Collect the project's settings in one flat JSON file, in the form of the machine file. Then run:

```sh
super policy test policy.json settings.json
```

It prints one line for each setting of the policy, with its value before and after. The output repeats these values. It
also compares

- the project's `Super.Extensions.CaptureLevel` with the limit,
- its allow-list with the required and the forbidden extensions,
- its `Super.Governance.AiBudget` with the budget limit,
- each of its activity rules with those of the policy, by type, name and `idRef`.

The exit code is 1 if the policy overrides something. It is 3 if the tool cannot decide, because a value is an asset reference
or because two activity rules overlap only for some activities. An invalid value of the project stays as it is. The tool reads
no workflow and does not know which packages the project has. A [Set Capture Level](capture-level.md) in a workflow is not
compared either.

## Sign with a key service

The private key can stay in a hardware module or a key service. Sign in two steps:

```sh
super policy sign policy.json --public-key policy-public.pem --signing-input policy.input
# Let the service sign the bytes of policy.input. It writes the signature to policy.sig.
super policy sign --signing-input policy.input --signature policy.sig --out policy.jws
```

`--public-key` takes a public key or a certificate in PEM form. The signature can be binary or Base64, and for an
elliptic curve key in the raw or the ASN.1 form. The second step checks it before it writes the policy.

Services limit the size of a message. [AWS KMS](https://docs.aws.amazon.com/kms/latest/APIReference/API_Sign.html) accepts
4,096 bytes. For a larger policy give it the SHA-256 digest of `policy.input` and the message type `DIGEST`. The two steps
are tested with OpenSSL. No key service was tested.

`sign` also reads the key from an environment variable with `--key-env NAME`, and the password of an encrypted key with
`--password-env NAME`. It never takes either one as an argument.

| Key | Algorithm in the file |
| --- | --- |
| P-256 | ES256 |
| RSA with 2,048 to 8,192 bits, for example of a company certificate | PS256 |

For a certificate, the pin covers its public key only. Super does not check its dates, its issuer or a revocation. Remove
the pin to stop trusting the key.

### Change the key

1. Add the pin of the new key to `Super.Policy.Keys` on every Robot. Keep the old one.
2. Sign the next version with the new key and publish it.
3. Remove the old pin when all Robots use the new version. A cached policy with the old key is ignored from then on.

## Give the robots access

| Source | [Permissions](https://docs.uipath.com/orchestrator/automation-cloud/latest/api-guide/permissions-per-endpoint) of the robot account in the folder |
| --- | --- |
| Asset | Assets: View |
| Bucket | Storage Buckets: View, Storage Files: View |
| File | Read access to the file |

Only the publishers of the policy need Edit. Someone who can edit the asset cannot change the policy, because the
signature would not match. That person can delete it or put an older version back. The [cache](#cache-and-outages) and `Closed` cover this.

Super uses the job's own [Robot connection](orchestrator.md#read-an-asset-in-an-activity), so you store no credentials. A Robot
without this feature reports `unreachable`. A read from a real Orchestrator [has not been tested yet](robot-compatibility.md#verify-the-signed-policy).

## Cache and outages

Super keeps the valid policy with the highest version in a private folder of the Robot account. It checks the signature again each
time it reads this copy. A run waits up to five seconds for the policy, in **Super Initialize** or `SuperCode.Begin`. In a
workflow without them, the first activity of Super waits instead. After an attempt that took more than a second and failed, other
runs in the same process do not ask this store for five minutes. They go on as if it could not be reached.

| Situation | `Open` | `Closed` |
| --- | --- | --- |
| The copy was read within the maximum age | The copy applies without a request | The same |
| The store cannot be reached, within the grace period | The copy applies. Warning and event. | The same |
| The store cannot be reached, later or without a copy | The job runs without a policy. Warning and event. | **Super Initialize** fails the job. Warning and event. |
| The document is changed, wrongly signed, expired, older or not a valid policy | The copy applies within the grace period, otherwise no policy. Warning and event. | **Super Initialize** fails the job, also with a copy. Warning and event. |

"Cannot be reached" includes a missing asset, a missing permission and a Robot without the needed connection.

- Jobs that run at the same time can read different versions from the store. The highest version stays in the copy, also if a
  slower job saves an older one after it. A job that notices a higher version in the copy uses that one.
- The grace period starts when Super last read the policy from its store. A copy whose time lies in the future is too old.
  The next successful read replaces it.
- With `Closed`, a job that fails sends only the policy event. A later **Super Initialize** in the same workflow asks the store again at once.
  It starts all extensions anew with the policy, also after **Load Configuration**.
- With `Closed`, **Super Initialize** also fails the job if there is a valid policy, but [Super cannot attach](#a-run-that-cannot-attach).
- **The first job of an account has no copy to compare with.** It accepts any version with a valid signature. Set `notAfter`
  so that old versions end, and `Super.Policy.Id` if one key signs several policies.
- An account that can write to its own cache can also delete it. Super then behaves as on the first job.

If no policy can be cached, `SUPER-D014` says so. The [file inventory](security/local-artifacts.md#signed-policy) lists the files.

## Read the reports

| Where | What |
| --- | --- |
| Startup line in the Robot log | `policy=<id>/<version>`, `policySha256=` and `policyProblem=` |
| [Get Super Status](../src/Super.Extensions/Documentation/activities/GetSuperStatus.md) | `PolicyId`, `PolicyVersion`, `PolicySha256`, `PolicyProblem` |
| Each [security event](security-events.md), Application Insights event and record | `policy.id`, `policy.version`, `policy.sha256` |
| [Get Job Provenance](job-provenance.md), [run summary](run-summary.md), span of the job | The same three values |

| Code | Meaning |
| --- | --- |
| `SUPER-D036` | The policy was rejected or could not be read. The line has the reason and says what applies now. |
| `SUPER-D037` | A part of the policy does not apply to this run |
| `SUPER-D038` | The policy overrides a setting. One line for each key and run, with the source and without the values. |

The first two are warnings and also [security events](telemetry/security/1.2.0.md#policy-events): `policy.rejected`,
`policy.unavailable` and `policy.gap`. The events need a destination, for example the
[Security Event Forwarder](security-events.md). The volume policy cannot remove them.

### Reasons

| Reason | Meaning |
| --- | --- |
| `bad_signature` | The document was changed after signing |
| `unknown_key` | It was signed with a key that is not in `Super.Policy.Keys` |
| `unsupported` | It uses another algorithm or a header that Super does not know |
| `malformed`, `too_large` | It is no signed policy, or larger than 256 KiB. Check that the asset has the whole text. |
| `invalid_policy` | The signature is good, but the content is not a policy. Run `super policy lint`. |
| `wrong_id` | It is another policy than the one in the cache or in `Super.Policy.Id` |
| `old_version` | The version is lower than the one in the cache, or it is the same with other content |
| `expired` | `notAfter` has passed |
| `configuration` | The [settings of the operator](#settings-of-the-operator) are incomplete or invalid |
| `no_robot` | An Orchestrator source needs a job on a Robot |
| `timeout`, `unreachable`, `http_403` and other numbers | The store did not answer in time, could not be used or answered with this status |

### Gaps

| Reason | Meaning |
| --- | --- |
| `unknown_setting` | This version of Super does not know the setting. Update the package on the project. |
| `invalid_value` | The setting has a value that a policy cannot have. `super policy lint` explains it. |
| `extension_missing` | The project does not have the package of a required extension |
| `extension_inactive` | The extension is there, but it is off or has no destination |
| `extension_disabled` | The operator turned a required extension off |
| `attach_failed` | Super [could not attach](#a-run-that-cannot-attach), so no part of the policy applies |

Except for the last one, all other settings of the policy still apply.

### A run that cannot attach

Some mistakes in a project's settings stop Super for the whole run, for example an invalid redaction policy or a missing asset
with sensitive names. Super then records nothing, because it no longer knows what to hide. It does not apply the policy
either. Such a run

- logs `SUPER-D037`,
- sends one `policy.gap` event with `attach_failed`, through the project's extensions and with the operator's settings only,
- fails the job if the fail mode is `Closed` or the policy has `Super.Extensions.FailJobOnAttachFailure`.

If the allow-list itself cannot be read, only required extensions get the event. With `Open` and without that setting the
job continues. Use one of the two if a job must not run without the policy.

## Turn something off in an emergency

`SUPER_DISABLED` and `SUPER_DISABLED_EXTENSIONS` stay the [only switches](configuration.md#start-with-the-two-operations-switches),
and they win over the policy. Only operators can set them, in the environment or in the machine file. A policy that kept a
broken extension running would take this choice away from the people who run the robots.

- `SUPER_DISABLED_EXTENSIONS` with a required type logs `SUPER-D037` and sends `policy.gap` through the extensions that remain.
- `SUPER_DISABLED` also turns off the policy and every event. The Robot log has `SUPER-D037`. Alert on it.

## Limits

- **A project without Super is not covered.** Super Initialize or an automatic attach has to run. Enforce it with the
  [analyzer rules](governance.md). A job key in Orchestrator without a matching `run.started` event shows a gap.
- `Closed` stops the job in **Super Initialize** or `SuperCode.Begin`. A workflow that attaches [automatically](workflow-attachment.md#attach-without-super-initialize)
  or resumes after a suspension continues, but sends nothing. **MCP Client Scope** and **Coding Agent Scope** also refuse to start there.
- A workflow runs with the rights of the Robot account. Code in it can avoid Super. The policy guards settings and is not a sandbox.
- The policy is not encrypted. Do not put secrets into it.
- A job keeps its policy until it ends. A new version applies to jobs that start after the maximum age.
- Anyone who can change a project can break its settings. See [a run that cannot attach](#a-run-that-cannot-attach).

## For maintainers

[PolicySetting.cs](../src/Shared/Policy/PolicySetting.cs) has the table of all settings with their merge rules. To add one,
add a row there, in the [JSON schema](super-policy.schema.json) and in the table above. Check what its reader does with an
invalid text, an empty one and a value from a project, and say so in the row. A setting that does nothing without an extension
also names its type. A test compares the three. The consumer needs no change if it
reads the setting through `RunConfiguration`. Never change the rule of a setting that has shipped, because signed policies depend on it.
