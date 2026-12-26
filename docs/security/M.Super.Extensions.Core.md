# M.Super.Extensions.Core

A library without activities. It has the Orchestrator client and the HTTP connections that other Super
packages and the [CLI](M.Super.Cli.md) share.

## Destinations

The library connects only when a caller asks for it.

| Destination | When | What is sent |
| --- | --- | --- |
| `https://cloud.uipath.com/{organization}/{tenant}/orchestrator_/odata/`, or the HTTPS address that the caller names for another cloud, Automation Suite or a standalone Orchestrator | A caller lists jobs, assets, queues or folders, reads an asset or a bucket file, lists the accounts and roles of a folder, reads the audit, or changes a text asset | GET requests with a bearer token, and one PUT request for a changed asset. The folder ID, key or path is in a header. The address contains the organization, the tenant and, depending on the call, an asset name or its beginning, a queue name or the Robot ID. |
| The HTTPS address that Orchestrator returns for a file in a storage bucket | A caller reads a bucket file, such as a [signed policy](../signed-policy.md) | The request that Orchestrator prepared. The bearer token goes along only if Orchestrator asks for it and the address is on the same server. |
| `https://cloud.uipath.com/{organization}/identity_/connect/token`, or `/identity/connect/token` on a standalone Orchestrator | The caller chose an external application | Client ID, client secret and scope |
| [The proxy of the machine](#proxy) or the one in the network settings | Always, unless you turn it off or there is none | The name of the destination and, if needed, the sign-in to the proxy |

A Robot token comes from the Robot itself. The library then uses the address that the Robot supplies and never
calls the sign-in address. It accepts only HTTPS, follows no redirects and keeps no cookies.
[Contract tests](../../tests/Super.Extensions.Core.Tests/OrchestratorContractTests.cs) check the requests.

### Proxy

This applies to the HTTP requests of all Super packages. [Syslog](../syslog.md) and
[Get Server Certificate](../certificates.md) always connect directly. If you set nothing, [.NET takes the proxy](https://learn.microsoft.com/en-us/dotnet/api/system.net.http.httpclient.defaultproxy)
from `HTTPS_PROXY`, `HTTP_PROXY` or `ALL_PROXY`, or else from the proxy settings of the Windows account or of macOS. Hosts in
`NO_PROXY` are reached directly. With `proxyMode` in the [network settings](../outbound-http.md#route-through-a-proxy) you can
name another proxy (`explicit`) or use none (`none`).

The proxy sees the name of each host. It sees the content of a request only if the address starts with `http://`, or if
the proxy decrypts HTTPS with a certificate that the machine trusts.

A sign-in request never uses a proxy if it goes to a local address, to `169.254.169.254` or to the address in
`IDENTITY_ENDPOINT` or `MSI_ENDPOINT`. [A test](../../tests/Super.Extensions.Tests/OutboundConnectivityTests.cs) checks this
for local addresses.

## Data

It reads this from Orchestrator:

- `Id`, `Key` and `State` of jobs in one folder
- `Id` and `Name` of assets and queues
- The value of a Text, Bool or Integer asset. It refuses credential assets.
- For [`super access grants`](../access-report.md), the paths of folders, the names, types and roles of accounts, and the types of assets
- One file of a storage bucket, up to a size that the caller sets
- For the [Orchestrator events](../orchestrator-events.md), audit entries with the names and addresses of persons, and the times, state and names of jobs

It changes only one thing, the value of a text asset that exists and that the caller names. The forwarder of Orchestrator events keeps its position there.

The calling package decides what happens with these values. The library sends no telemetry. Its errors
name the kind of failure and leave out addresses, tokens and response bodies.

## Local files

None. It reads a CA file from the path in the network settings.

## Secrets

- `SUPER_ORCHESTRATOR_CLIENT_ID` and `SUPER_ORCHESTRATOR_CLIENT_SECRET` for an external application, or
  `SUPER_ORCHESTRATOR_PAT` for a personal access token.
- The proxy password. `HTTPS_PROXY`, `HTTP_PROXY` and `ALL_PROXY` can also contain a user name and password.
- The private key of an optional client certificate, which stays in the certificate store.

Tokens stay in memory. The library requests a new one before the old one expires or after one 401 response.

## Permissions

- The Orchestrator identity needs read access to the jobs, assets, queues or buckets of the folder that the caller names.
  Grant nothing else. Only the [checkpoint](../orchestrator-events.md#permissions) of Orchestrator events needs to change an asset. The caller names the scope, and Super never adds one.
- An optional client certificate needs read access to its private key.

## Cryptography

TLS for connections, with an optional minimum version. X.509 checks against your own CA file. SHA-256 for
fingerprints and SHA-1 thumbprint only to find your certificate in its store. HMAC-SHA-256 with a key from
Random numbers keeps proxy passwords apart in memory. See the [inventory](cryptography.md#inventory).

## When it fails

It fails closed. Invalid network settings, a rejected certificate, a 403 response or too many retries end the call
with an error. The library never tries another route, identity or folder. The caller decides whether
the job continues.
