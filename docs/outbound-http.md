# Configure outbound HTTP for Super sinks

Set **Project Settings → Super Extensions → Outbound HTTP** in each execution
mode. The [configuration resolver](configuration.md) also accepts the logical
key `Super.Extensions.OutboundHttp` and the process variable
`SUPER_EXTENSIONS_OUTBOUND_HTTP`. Supply a JSON object or a reference such as
`asset:NetworkProfile`. Leave it blank for the system proxy and trust store.

The [Orchestrator client](orchestrator.md) uses this profile for the API
and a separate identity connection for external applications. The
[standalone CLI](cli.md#list-orchestrator-jobs) accepts environment settings
only, including a process-scoped proxy password. The Robot's credential
requirements below apply even when a portable client uses a workflow resolver.

Application Insights uses this profile for automatic events and standalone
Track Event. Install both updated packages before enabling a custom profile.
The [OpenTelemetry exporter](opentelemetry.md#choose-the-address) uses it for traces with
two rules of its own. It connects to a loopback address without any proxy, whatever the mode.
It refuses plain HTTP to another computer unless an operator allows it.
The [Splunk destination](splunk.md) for security events also uses it. It refuses plain HTTP to another computer.
The [Microsoft Sentinel destination](sentinel.md) uses it for the events and the separate identity connection to sign in.
The [syslog destination](syslog.md#certificates) takes only the certificates and `minimumTls` from it and never uses a proxy.
The [audit trail](audit-trail.md) uses it for its key service, storage and timestamps, and the separate identity
connection to sign in. Uploads of [attached files](audit-evidence.md#settings) have a time limit of their own instead of `requestTimeoutMs`.
[Azure Monitor has separate internal clients](security/M.Super.AppInsights.Activities.md#traffic-that-the-azure-sdk-adds).
For deployments that prohibit independent SDK traffic, set
`APPLICATIONINSIGHTS_STATSBEAT_DISABLED=true` and
`APPLICATIONINSIGHTS_SDKSTATS_DISABLED=true` before starting the process.

[Get OAuth Token](oauth.md#network-settings) uses the separate identity
connection for token and device requests. Its own **Mutual TLS** option opens
a new connection for each request with the certificate from that activity.
When UiPath's HTTP Request uses the token, that activity controls its own network settings.
[Validate JWT](signing.md#keys) uses the same identity connection to download a key set.
[Send GraphQL Request](graphql.md) uses the identity connection for each HTTPS POST.
It bypasses proxies for loopback and does not present the collector certificate.
Its optional **Timeout in milliseconds** replaces `requestTimeoutMs` for each page, including its body.

[MCP Client Scope](mcp.md#connect-to-a-remote-server) uses this profile for remote servers and the separate
identity connection for its access tokens. It connects to a loopback address without any proxy. Its own
**Request timeout** replaces `requestTimeoutMs` for calls to the server.

[Coding Agent Scope](coding-agents.md#reach-the-model) does not pass this profile on to the agent. Set the variables that the agent
reads for a proxy in the scope.

The [coordination activities](coordination.md) and the [messaging activities](messaging.md)
do not depend on Super Extensions and do not read this profile. Azure Blob uses the system
proxy and trust store.

**Get Server Certificate** of the [certificate activities](certificates.md) does not read it either. It connects
directly and never uses a proxy.

## Route through a proxy

For an explicit authenticated HTTP proxy, configure the following JSON. The
example names are placeholders. Use the actual host names approved by operations.

```json
{
  "proxyMode": "explicit",
  "proxyUrl": "http://proxy.example.org:8080",
  "proxyUsername": "automation",
  "bypass": ["collector.internal.example.org", "*.lab.example.org"],
  "connectTimeoutMs": 5000,
  "requestTimeoutMs": 30000
}
```

Set **Proxy credential asset** to `asset:ProxyCredential`. Retrieve the secure
password with [Get Credential](https://docs.uipath.com/activities/other/latest/workflow/get-robot-credential)
and supply it in **Super Initialize → Credentials** under `ProxyCredential`.
A host credential provider can supply the same asset. You can also use
`Super.Extensions.ProxyPassword` as a direct **Credentials** dictionary key.
Never put the password in the JSON, proxy URL, plain workflow arguments or
project file. An environment override for that key can contain an asset
reference only. Omit the username for an unauthenticated proxy.

| Mode | Route |
| --- | --- |
| `system` | Use [HttpClient.DefaultProxy](https://learn.microsoft.com/en-us/dotnet/api/system.net.http.httpclient.defaultproxy). On Windows, .NET falls back to the running account's settings. On macOS it uses system settings. On Linux the fallback is direct. |
| `explicit` | Use only the configured proxy and bypass list. Provide a host and optional port in an `http://` URL without user information, path, query or fragment. |
| `none` | Connect directly even when the process has proxy variables. |

For `system`, check `HTTP_PROXY`, `HTTPS_PROXY`, `ALL_PROXY` and `NO_PROXY` in
the executor environment. On case-sensitive systems .NET checks lowercase
names first. For `explicit`, supply up to 64 distinct ASCII host names, exact IP
addresses or patterns like `*.example.org`. A wildcard covers subdomains only.
Matching ignores case. Omit ports and schemes. List loopback addresses explicitly
to bypass the proxy. The proxy handles destination DNS for a tunneled connection.

The shared .NET 6 implementation supports HTTPS destinations through HTTP CONNECT.
[Encrypted connections to the proxy itself arrived in .NET 8](https://devblogs.microsoft.com/dotnet/dotnet-8-networking-improvements/).
Use a protected network for the client-to-proxy link. Basic proxy authentication
on that link can expose a reusable password even when the destination uses TLS.

### Service-mode Robots

Check the **account running the job**. A working connection from Studio under a
different account does not establish that the unattended executor can use it.
UiPath documents [service proxy configuration](https://docs.uipath.com/robot/standalone/latest/admin-guide/redirecting-unattended-robots-through-a-proxy-server)
in `proxy.json`. On [supported Robot versions](https://docs.uipath.com/robot/standalone/2025.10/release-notes/2025-10-17),
the machine setting `UIPATH_APPLY_SERVICE_PROXY=True` selects the configured
service proxy for Robot processes. Restart the Robot Service after the change.
Check the proxy address or PAC configuration and available credentials.

Super never reads that file or its saved credentials. Inheritance by a third-party
`HttpClient` inside a service-mode executor remains unverified. Run **Check Super
Connections** under the unattended account with an approved test destination,
compare proxy access records with the switch off and on, and record the Robot
build. Use `explicit` when Super needs a fixed route.

## Trust private services and present a client certificate

For Windows system trust, provision the issuing CA through your organization's
certificate management process in a store the job account can use. Leave
`caBundle` unset. To restrict this profile to a set of private roots, supply an
absolute path to a PEM file. Example for a service that also requires mutual TLS
(mTLS), with an illustrative thumbprint that must be replaced.

```json
{
  "caBundle": "C:\\ProgramData\\Example\\collector-roots.pem",
  "clientCertificate": "0123456789ABCDEF0123456789ABCDEF01234567",
  "storeLocation": "LocalMachine",
  "minimumTls": "1.2"
}
```

- A CA bundle must contain at least one root and can include intermediate CAs.
  Keep it local, readable by the executor and writable only by trusted administrators.
  Limit it to 128 certificates and 1 MiB. Do not include private keys.
  [CustomRootTrust](https://learn.microsoft.com/en-us/dotnet/api/system.security.cryptography.x509certificates.x509chaintrustmode)
  replaces the system root list for this profile. Include every required issuer,
  including those for identity services when applicable. Super preserves server
  name checks and validates the certificate chain, dates and server purpose.
  The custom chain builder disables issuer downloads. There is no trust-all setting.
- For mTLS, provision the certificate and its private key in the Personal (`My`)
  store. Supply the certificate's 40 hexadecimal thumbprint characters without
  spaces. `storeLocation` defaults to `CurrentUser`. Use `LocalMachine` on
  Windows with the job account granted access to the private key. Check
  [platform-specific certificate store support](https://learn.microsoft.com/en-us/dotnet/standard/security/cross-platform-cryptography)
  before deployment. An unavailable or expired identity stops client creation.
  The identity client used for token requests does not present the collector certificate.
- The [OS TLS policy](https://learn.microsoft.com/en-us/dotnet/core/extensions/sslstream-best-practices)
  applies by default (`system`). Set `minimumTls` to `1.2` for TLS 1.2 or 1.3, or
  `1.3` for TLS 1.3 only. The operating system must support the requested protocol.
- `connectTimeoutMs` defaults to 10,000 and `requestTimeoutMs` to 100,000.
  Each accepts an integer from 1 to 600,000. The request budget includes connection
  establishment. Azure Monitor and Azure Identity use the request timeout for
  [individual network operations](https://learn.microsoft.com/en-us/dotnet/api/azure.core.retryoptions.networktimeout?view=azure-dotnet),
  including reads after the response headers arrive. Multiple reads or SDK
  retries can take longer in total. The queue drain deadline limits how long
  the workflow waits. The JSON limit is 16,384 characters. Unknown or duplicate
  fields and invalid values stop profile creation.

## Check the connection on demand

1. Place **Super Initialize** first. For a standalone **Track Event** sender, run
   the event before checking it so the sender has registered its destination.
2. Run [Check Super Connections](../src/Super.Extensions/Documentation/activities/CheckSuperConnections.md)
   and bind **Status** to a `Super.Extensions.SuperStatus` variable. The activity
   sends one HEAD request per registered sink through the matching transport,
   with up to four concurrent checks. It sends no bearer token or telemetry body.
   Proxy authentication and TLS client authentication still apply.
3. Inspect `Status.Sinks`. Each entry's `Connectivity` holds the latest
   `CheckedAt` UTC timestamp, `Stage`, optional `StatusCode` and `Reachable`.
   [Get Super Status](diagnostics.md) reads the same result without repeating
   the request. An unchecked or unsupported destination has a null result.
   A changed registration, new binding or new check clears the previous result.
   If parallel branches check the same route, only the most recently started
   check can update the result, even if an earlier request finishes later.

| Stage | What to check |
| --- | --- |
| `Dns` | Check the destination name and the job account's name resolution. |
| `Proxy` | Check proxy lookup, route, CONNECT permission and credentials. A 407 indicates rejected proxy authentication. |
| `Tls` | Check server name, issuer trust, certificate dates, client identity and protocol versions. |
| `Http` | Check the HTTP status, listening port and timeouts. A 401 or 405 can confirm reachability while rejecting HEAD. |

The result reflects the available network evidence. For an HTTPS tunnel rejected
with 407, .NET 10 exposes the status code. On .NET 6 and 8 the proxy stage can
have a null status because the runtime only includes the code in localized
exception text. A tunnel failure can hide
a destination DNS error. A server can close a secure connection without sending
a TLS alert. Verify ambiguous resets with the collector or proxy administrator.
A response confirms reachability only. Check actual event delivery separately.
No check endpoint, credentials, exception text or response body enter the status.

## Use the factory from a sink

Resolve settings at sender activation and dispose the returned client at sender
shutdown. A standalone sender registers the endpoint for each workflow binding,
including on cache hits. Keep one public label per distinct destination so the
latest registration is unambiguous.

```csharp
var transport = OutboundHttp.Resolve(SuperExtensions.CurrentSettings);
transport.RegisterSink(SuperExtensions.CurrentSettings, "Orders", endpoint);
using var client = transport.CreateClient();
```

For an extension, keep the resolved transport with the sender. Implement
`ISinkExtension.RegisterConnectivity(settings)` to call
`transport.RegisterSink(settings, "Orders", endpoint)` when the activity asks
for the current destinations. Register synchronously with the same label as
`SinkName`. Each check asks active extensions again. Returning null from
`SinkName`, opening the circuit breaker or throwing during registration leaves
that extension out of the check. Standalone registrations persist for the binding.
A successful configuration retry can keep an
existing sender. Check its actual delivery address and profile. A declaration
that discovery rejected must never leave a destination behind.

The [OpenTelemetry exporter](../src/Super.OpenTelemetry.Activities/OpenTelemetryExtension.cs)
follows this pattern. A direct TLS sender can use
`transport.CreateTlsOptions(expectedHost)` with `SslStream`. HTTP proxy routing
does not apply to a raw TLS stream.

The factory pools handlers by resolved settings, trust material and credential
identity for the lifetime of the loaded assembly. Connections rotate after five
minutes. Credential rotation separates pools. The factory refuses new profiles
after 256 distinct profiles in one loaded copy. Recycle the executor to reclaim
old pools. Use a new job after changing settings. Cookies and automatic redirects
are off. Requests carry no trace headers and create no HTTP client span, so a
listener in the same process does not record Super's own traffic.
A credential client uses separate TLS options and [bypasses proxies
for Azure instance metadata](https://learn.microsoft.com/en-us/azure/virtual-machines/instance-metadata-service#proxies),
loopback and the [platform's managed identity endpoint](https://learn.microsoft.com/en-us/azure/app-service/overview-managed-identity)
from `IDENTITY_ENDPOINT` or `MSI_ENDPOINT`.

A future Orchestrator client must resolve its own route before making any
Orchestrator asset request. Supply bootstrap settings from the environment,
protected machine file or workflow inputs retrieved independently. Avoid a dependency
on an asset fetched through the very connection being configured.
