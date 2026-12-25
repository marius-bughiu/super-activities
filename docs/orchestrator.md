# Read Orchestrator jobs and Robot assets

Use [`super jobs`](cli.md#list-orchestrator-jobs) for an operator-run listing.
[`super access grants`](access-report.md#collect-the-grants) reads folders, accounts and asset names.
Activity authors can use the Robot adapter below. Other .NET 6 or later callers
can reference `M.Super.Extensions.Core` and supply an application or personal token
through [configuration](configuration.md). See the [client decision](orchestrator-client.md).

**Verification status.** Local HTTPS tests cover token grants, Robot feature
gates with a simulated executor, folder headers, job pages and asset reads.
Live Robot permissions and live Cloud, Suite and standalone calls still need
[deployment checks](#check-a-deployment). Do not rely on a particular Robot
scope or an elevated automation rate limit.

## Select the deployment

Use a trusted HTTPS endpoint from the operator. Keep credentials, queries and
fragments out of the URI. Anyone controlling this URL can receive the credential
or token. Confirm the hostname, organization and tenant before creating a client.

| `OrchestratorDeployment` factory | API root relative to the origin | Token path |
| --- | --- | --- |
| [`Cloud(org, tenant)`](https://docs.uipath.com/automation-cloud/automation-cloud/latest/api-guide/api-endpoint-url-structure) | `/{org}/{tenant}/orchestrator_/odata/` | [`/{org}/identity_/connect/token`](https://docs.uipath.com/automation-cloud/automation-cloud/latest/api-guide/accessing-uipath-resources-using-external-applications) |
| [`Suite(authority, org, tenant)`](https://docs.uipath.com/orchestrator/automation-suite/2.2510/api-guide/building-api-requests) | `/{org}/{tenant}/orchestrator_/odata/` | [`/{org}/identity_/connect/token`](https://docs.uipath.com/automation-suite/automation-suite/2.2510/api-guide/accessing-uipath-resources-using-external-applications) |
| [`Standalone(root)`](https://docs.uipath.com/orchestrator/standalone/2026.10/api-guide/building-api-requests) | `/odata/` | [`/identity/connect/token`](https://docs.uipath.com/orchestrator/standalone/2026.10/api-GuidE/accessing-uipath-resources-using-external-applications) |

Cloud defaults to `https://cloud.uipath.com`. For Public Sector pass
`new Uri("https://govcloud.uipath.us")` as the third argument.
Suite requires an HTTPS authority. A standalone virtual directory prefixes
both paths. Check the installation's identity endpoint before using this profile.
The Robot adapter takes the resource root for its scope from the executor.

All API traffic uses the [outbound HTTP profile](outbound-http.md). The API
and identity clients have separate pools. The identity client omits the
destination client certificate. Neither client follows redirects or saves
cookies. Install the correct CA and set the profile before binding the client.
Use one binding for the duration of a run and dispose it after all reads finish.

## Read an asset in an activity

Start the binding on the workflow thread while the `ActivityContext` is
valid. Do not retain the context after yielding. Use an asynchronous activity
and pass its cancellation token. Here `scope` is the executor-supported scope
for the test tenant, `folderId` is a numeric folder ID and `robotId` identifies
the Robot. No folder, Robot ID or OAuth scope is guessed from telemetry labels.

```csharp
using Super.Extensions;
using Super.Orchestrator;

using var client = await SuperExtensions.OrchestratorForRunAsync(context, scope, cancellationToken);
var folder = OrchestratorFolder.ById(folderId);
var asset = await client.GetRobotAssetAsync(folder, robotId, "SuperReadProbe", cancellationToken);
bool matches = asset.Value == "probe-ok";
```

The adapter checks `ExecutorFeatureKeys.AccessProvider` and V3 or V2 before
accessing `IExecutorRuntime.AccessProvider`. It calls `GetResourceUrl` and
`GetAccessToken` with the same scope. The V3 overloads accept cancellation.
With V2, cancellation stops waiting for the result. The host can finish its
lookup later. The Robot owns its token cache. A 401 permits one forced token
refresh. A 403 does not trigger a retry or credential change.

[GetRobotAssetByRobotId](https://docs.uipath.com/orchestrator/automation-cloud/latest/api-guide/assets-requests)
uses the Robot ID and asset name in the path. Pass the original name. Treat it
as potentially visible in network traces. The client requires an exact name
match and reads [Text, Bool and Integer](https://docs.uipath.com/orchestrator/automation-cloud/latest/api-guide/enumerated-types)
as strings using lowercase Boolean values and invariant numbers. Keep the
result out of logs, telemetry and captured workflow arguments. Credential
assets are refused. Continue to retrieve their passwords with the Robot's
[Get Credential activity](https://docs.uipath.com/activities/other/latest/workflow/get-robot-credential).
This asynchronous API leaves existing synchronous `IConfigurationAssetProvider`
bindings in place. Configuration lookup never starts an Orchestrator request
on its own.

## Read a text asset or a bucket file

These reads need no Robot ID. The [signed policy](signed-policy.md) uses them.

```csharp
var text = await client.GetTextAssetAsync(folder, "SuperPolicy", cancellationToken);
byte[] file = await client.ReadBucketFileAsync(folder, "Policies", "team/policy.jws", cancellationToken: cancellationToken);
```

| Read | [Permissions](https://docs.uipath.com/orchestrator/automation-cloud/latest/api-guide/permissions-per-endpoint) in the folder | Limit |
| --- | --- | --- |
| Text asset | Assets: View | 8 MiB for the whole response |
| Bucket file | Storage Buckets: View, Storage Files: View | 1 MiB by default, 8 MiB at most |

Names must match exactly. Other asset types, and assets with a value for each robot, are refused. A bucket read asks
Orchestrator for a signed address of the file and downloads it over HTTPS without redirects. The address works like a
password for a short time, so it never appears in a log, an exception or a result. The Orchestrator token stays with
Orchestrator. If a bucket in its own store requires the token, the client sends it only to the same server.

For audit entries and the history of jobs use the activities in [Forward audit and job events](orchestrator-events.md).

## Choose a separate identity explicitly

For an external application, register a confidential client. Assign only
the required roles on the intended folders. For a fine-grained Cloud
application, [request `OR.Default`](https://docs.uipath.com/automation-cloud/automation-cloud/latest/api-guide/accessing-uipath-resources-using-external-applications).
Use the scopes configured by the administrator for other deployments.
A job can choose the application up front when Robot access is unavailable.

```csharp
var deployment = OrchestratorDeployment.Cloud("acme", "operations");
using var client = SuperExtensions.OrchestratorWithExternalApplicationForRun(
    context, deployment, "OR.Default");
var listing = await client.ListJobsAsync(OrchestratorFolder.ById(42), 50, cancellationToken);
```

| Setting | CLI environment variable | Value |
| --- | --- | --- |
| `Super.Orchestrator.ClientId` | `SUPER_ORCHESTRATOR_CLIENT_ID` | Application ID |
| `Super.Orchestrator.ClientSecret` | `SUPER_ORCHESTRATOR_CLIENT_SECRET` | Application credential |
| `Super.Orchestrator.PersonalAccessToken` | `SUPER_ORCHESTRATOR_PAT` | Personal token without a Bearer prefix |

For the workflow, use **Super Initialize → Credentials** for the secret or bind
`Super.Orchestrator.ClientSecret` to `asset:AppCredential` and supply the
secure value under `AppCredential`. Machine and project secret literals are
ignored. The workflow resolver tries `SUPER_ORCHESTRATOR_PERSONAL_ACCESS_TOKEN`
before the short alias. The CLI accepts only the table's process variables and
the [CLI network settings](cli.md#list-orchestrator-jobs).

Portable callers supply a trusted `IConfigurationResolver` to
`OrchestratorClient.WithExternalApplication(deployment, settings, scope)`
or `OrchestratorClient.WithPersonalAccessToken(deployment, settings)`.
The resolver contract is [experimental](extension-contracts.md). Resolve
secrets from a trusted source when `secret` is true and never print the
result. Personal tokens are available to local users on
[Cloud](https://docs.uipath.com/automation-cloud/automation-cloud/latest/api-guide/personal-access-tokens)
and [Suite](https://docs.uipath.com/automation-suite/automation-suite/2.2510/api-guide/personal-access-tokens).
Verify support separately before using a personal token on standalone.

Each application binding caches its own token. One caller refreshes it when
10% of its lifetime or 60 seconds remain, whichever is shorter. The client
repeats the client credentials grant after expiry or one 401. Personal tokens
are sent as supplied. Rebind the client after rotating a credential.

## Page and retry behavior

Supply one [folder header](https://docs.uipath.com/orchestrator/automation-cloud/latest/api-guide/building-api-requests)
per request. `ById` sets `X-UIPATH-OrganizationUnitId`, `ByKey` sets
`X-UIPATH-FolderKey` and `ByPath` sets `X-UIPATH-FolderPath`. For Unicode
paths use `ByPath(path, encoded: true)` to send UTF-16LE bytes in Base64 as
`X-UIPATH-FolderPath-Encoded`.

`ListJobsAsync` requests only `Id`, `Key` and `State` in increasing ID order.
Each page sets `$top` (1–100), `$skip` and `$count=true`. The next offset
uses the actual number returned. The client buffers the complete list.
Allow memory for all selected jobs. The API response limit is 8 MiB per
page and the token response limit is 64 KiB. A count change, an early empty
page or overlapping IDs abort the read. Rerun it on a quieter folder.
OData paging cannot guarantee a point-in-time snapshot.

Up to four HTTP exchanges run concurrently for a given tenant root in one
loaded Core assembly. This limit includes token grants. Other processes
and assembly load contexts have their own limits. It does not impose a
per-minute quota. Plan for the [Cloud limit for other integrations](https://docs.uipath.com/orchestrator/automation-cloud/latest/api-guide/rate-limits)
of 100 Jobs list requests per minute per tenant. UiPath lists a higher
limit for specific UiPath activities.

HTTP 429 allows three retries by default. Portable callers may set `maxRetries`
from 0 to 5. Each page, asset read and token grant has a separate allowance.
A token refresh preserves the page's remaining attempts. The client waits
for `Retry-After` in seconds or HTTP date form and adds 20–250 ms jitter.
Without a header it starts at one second and doubles the wait per retry.
An invalid delay or a delay over two minutes stops the operation. Set an
overall cancellation deadline as well as a per-request timeout.

## Check a deployment

1. Use a disposable folder with two or more known jobs and a nonsecret Text
   asset `SuperReadProbe` with value `probe-ok`. Record only the deployment
   type and version, package versions, test scope and success or failure.
2. Run the activity example on a licensed Robot. Compare the value in memory.
   If denied, check the [endpoint permissions](https://docs.uipath.com/orchestrator/automation-cloud/latest/api-guide/permissions-per-endpoint),
   the folder and the executor's granted scopes with the administrator.
   Record the HTTP status and any confirmed missing scope. A 403 alone
   cannot establish which grant is missing.
3. Run the [CLI examples](cli.md#list-orchestrator-jobs) with an application
   on Cloud and standalone, adding `--page-size 1`. Compare the reported count
   and ordered keys with the same folder in Orchestrator. Confirm a denied
   folder returns exit 2 without a partial listing. Repeat on Suite if available.
4. Save only count comparisons and outcomes in [issue #130](https://github.com/marius-bughiu/super-activities/issues/130).
   Omit hostnames, IDs, response bodies, asset contents, credentials and traces.
   Remove the test data and revoke temporary grants after the check.
