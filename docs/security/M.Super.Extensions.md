# M.Super.Extensions

The framework that other Super packages build on. **Super Initialize** attaches it to a workflow, loads
the extensions that the project depends on and passes them what happens in the workflow.

## Destinations

None on its own. It opens a connection in these cases:

| Destination | When | What is sent |
| --- | --- | --- |
| The address of each registered sink | A workflow runs [Check Super Connections](../outbound-http.md#check-the-connection-on-demand) | One HEAD request without data or a token |
| The Orchestrator address that the Robot supplies | The operator's [signed policy](../signed-policy.md) is in an asset or a storage bucket | A read request for this asset or file. A file comes from the HTTPS address that Orchestrator names for the bucket, which can be a storage service. |
| The Orchestrator address that the Robot supplies, or one that the workflow author names | Another package or a custom activity asks for the [Orchestrator client](../orchestrator.md) | See [M.Super.Extensions.Core](M.Super.Extensions.Core.md#destinations) |

By default these requests go through the [proxy of the machine](M.Super.Extensions.Core.md#proxy). If **Outbound HTTP**
names a proxy, Super signs in to it with the user name in that setting and the proxy password.

## Data

- **Reads** the workflow's activity names, classes, IDs, states and times, the project's `project.json`, the
  versions and SHA-256 hashes of loaded extensions, and the job, process, machine and user names.
- **Reads argument values** only if an extension asks for them. In every Super package this is off by
  default. The [capture rules](../telemetry-capture.md) filter the values first. If one extension turns capture
  on, every extension that applies to the activity sees the filtered values.
- **Joins** the trace of a caller. **Inject Trace Context** and **Get Trace Context** give the workflow the trace ID and a span ID
  that it can hand on. The variable `TRACEPARENT` can supply them. The `tracestate` of the caller, up to 512 characters of
  **text that the caller chose**, goes along unchanged and passes no redaction rule. `TRACESTATE` can supply it. Never put a secret or
  personal data there.
- **Passes** all of this to the loaded extensions. They run inside the job process with all of its rights,
  so install only extensions that you trust.
- **Writes** to the Robot log: a startup line with versions, setting sources, loaded extensions and the ID of
  the redaction policy, warnings with [fixed codes](../diagnostics.md#stable-diagnostic-codes), and a summary with
  counts. The Robot sends its log to Orchestrator as you configured it. `SUPER_DIAGNOSTICS=1` adds one
  line. If the Robot has no logger, the codes go to the local event source `M.Super.Extensions`.
- **Some warnings contain the text of an error.** If an extension fails, the warning has the type and message of the
  exception and the display name of the activity. The [redaction rules](../telemetry-capture.md) filter both, and the
  message is cut at 300 characters. If an extension cannot be created or Super cannot attach, no rule filters the
  message. Super withholds it only if it contains a secret from the settings. A filter can miss data, so do not put data
  into the exceptions of your own extensions.

An extension loads only if the project depends on its package directly and the assembly declares it. To name
the accepted types yourself, use **Allowed extension types**. [Project discovery tests](../../tests/Super.Extensions.Tests/ProjectDiscoveryTests.cs)
cover both rules.

## Local files

For itself it writes only the copy of a [signed policy](local-artifacts.md#signed-policy), `super-policy-*.jws`, and only if the
operator named one. The shared file writer for these files is also part of this package. Other packages use it, after an operator
or a project turns them on:

| File | Package |
| --- | --- |
| `super-flight-*.jsonl`, `super-failure-*.json` | [Diagnostics](M.Super.Diagnostics.Activities.md#local-files) |
| `super-security-*.jsonl` | [Siem](M.Super.Siem.Activities.md#local-files) |
| `super-audit-*.jsonl` | [Audit](M.Super.Audit.Activities.md#local-files) |
| `super-evidence-*.bin` | [Audit](M.Super.Audit.Activities.md#local-files) |
| `super-ai-usage-*.jsonl` | [Governance](M.Super.Governance.Activities.md#local-files) |

It reads the [machine settings file](../machine-configuration.md) `settings.json` and refuses it if anyone except
trusted administrators can change it.

## Secrets

Super Initialize can pass secrets to the packages that need them. Supply each one through **Credentials**, as an
asset, or in the environment where the table allows it.

| Secret | Variable | Used for |
| --- | --- | --- |
| Proxy password | `SUPER_EXTENSIONS_PROXY_PASSWORD`, with an `asset:` reference only | [Outbound HTTP](../outbound-http.md#route-through-a-proxy) |
| Redaction key | `SUPER_EXTENSIONS_REDACTION_HMAC_KEY`, with an `asset:` reference only | [Pseudonyms](../redaction-policy.md) |
| Orchestrator client secret | `SUPER_ORCHESTRATOR_CLIENT_SECRET` | [Orchestrator client](../orchestrator.md#choose-a-separate-identity-explicitly) |
| Personal access token | `SUPER_ORCHESTRATOR_PERSONAL_ACCESS_TOKEN` or `SUPER_ORCHESTRATOR_PAT` | Orchestrator client |

The connection string for App Insights can come from `SUPER_APPINSIGHTS_CONNECTION_STRING` or
`APPLICATIONINSIGHTS_CONNECTION_STRING`. Super ignores secrets that are written as plain text in project
settings, the machine file or the **Configuration** input. It keeps the values in memory for the run. The variables for
the [proxy of the machine](M.Super.Extensions.Core.md#proxy) can contain a password too.

Super also reads the outputs of steps such as **Get Credential** and **Get Secret** to [mask them in telemetry](../secret-masking.md).
It keeps only keyed hashes and lengths of them in memory, with a random key for each workflow.

## Permissions

- The account that runs the job. No administrator rights.
- Read access to the project and package folders and, if you use it, the machine settings file.
- In Orchestrator, access to the assets that the settings refer to. For a signed policy, read access to its
  [asset or bucket](../signed-policy.md#settings-of-the-operator).

## Cryptography

SHA-256 for the hashes of loaded extensions and for IDs in a trace, HMAC-SHA-256 for the [secrets of a workflow](../secret-masking.md) in memory, optional pseudonyms and the texts of
[AI records](../ai-audit-records.md), and TLS for connections. ECDSA or RSA checks the signature of a policy against the keys that the operator named.
Random numbers of the operating system give the key for the secrets of a workflow.
See the [inventory](cryptography.md#inventory).

## When it fails

It fails open by default. If Super cannot attach, the job continues without its extensions and the log says so.
Set `SUPER_EXTENSIONS_FAIL_JOB_ON_ATTACH_FAILURE=true` to fail the job instead.

- An error in an extension never reaches the workflow. After 10 failures in a row of the same callback the
  extension is off for the run.
- If a setting cannot be resolved, for example because an asset is missing, no extension attaches for the run.
  Super does not fall back to a setting with lower priority.
- A run without its signed policy continues with `SUPER_POLICY_FAIL_MODE=Open`, the default. With `Closed`, **Super Initialize** fails.
- [**Super Scope**](../super-scope.md) fails closed. If a check inside the scope throws or returns nothing, the step does
  not run. A scope without a registered check runs every step.

`SUPER_DISABLED=true` turns off Super for a job or machine and `SUPER_DISABLED_EXTENSIONS` turns off single
extensions. Only the environment and the machine file can set them. Two more switches,
`SUPER_FLIGHT_RECORDER` and `SUPER_FAILURE_SNAPSHOT`, belong to the
[Diagnostics package](M.Super.Diagnostics.Activities.md).

If somebody other than an administrator can change the machine file or its folder, Super refuses the file, and **no extension
attaches for any job on this machine**. On Windows a standard user can cause this. Follow
[SUPER-H010](host-hardening.md#super-h010) on every machine, also if you do not use the file.
