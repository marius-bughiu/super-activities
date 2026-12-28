# Obtain a bearer token for UiPath HTTP Request

Use **Get OAuth Token** to authenticate a registered application or exchange
a previously authorized grant. Use UiPath's [HTTP Request](https://docs.uipath.com/activities/other/latest/developer/http-request)
for the API call. This workflow needs no Integration Service connection.

## Start with a test application

1. Install **M.Super.Http.Activities** in a Windows or cross-platform project.
   Add **UiPath.WebAPI.Activities** if you need HTTP Request. Place
   **Super Initialize** first in the entry sequence for SUPER-001. The
   OAuth activities can also run without an installed tracking participant.
2. Set **Token endpoint** to the exact HTTPS URL from the trusted provider.
   Fix the tenant, client ID, token endpoint and resource host in reviewed
   deployment configuration. Never select them from queue items, email or
   the document being processed. Use separate registrations for unrelated
   jobs and give each only the permissions it needs. Keep OAuth fields and
   credentials out of token and device endpoint URLs. A provider-specific
   query such as `?realm=internal` is allowed. The client rejects OAuth
   parameter names even if URL-encoded. See [RFC 6749, section 3.2](https://www.rfc-editor.org/rfc/rfc6749#section-3.2).
3. Select **Grant** and **Client authentication**. Bind secrets using narrow
   `SecureString` variables from a [Credential asset](https://docs.uipath.com/activities/other/latest/workflow/get-robot-credential)
   or equivalent store. Do not write credentials in XAML or project settings.
4. Bind **Access token** to a `SecureString` variable. **Expires at** is a
   UTC `DateTimeOffset`, or `DateTimeOffset.MinValue` if the provider sends
   no lifetime. **Granted scopes** contains the returned scopes, or the
   request's space-separated scopes if the response omits `scope`. An empty
   value means that the provider reported none. Check the returned
   permissions before assuming access.
5. Call **Get OAuth Token** again when the next API call needs a token.
   It reuses a matching, sufficiently fresh entry. It does not keep a timer
   running or replay a failed business operation.

### Hand off to Send GraphQL Request

Bind **Access token** directly to **Access token** on [Send GraphQL Request](graphql.md).
Leave **Allow plain text output** off. The activity adds the bearer prefix.

### Hand off to HTTP Request

In **UiPath.WebAPI.Activities 2.5.3**, the Windows and portable
`NetHttpRequest.OAuthToken` fields both take a `String`. Direct binding of a
`SecureString` fails VB compilation. Inline conversion can trigger
[ST-SEC-009](https://docs.uipath.com/studio/standalone/latest/user-guide/st-sec-009).

For this boundary only, enable **Allow plain text output** and bind
**Plain text bearer token** to a local String variable. Select **Bearer token**
in HTTP Request and supply that variable alone. HTTP Request adds the
`Bearer ` prefix. Leave redirects, raw request and response saving, and
unnecessary retries off. The output is empty unless explicitly enabled.

Treat the variable and workflow as sensitive. Limit the variable's scope
to these two steps, avoid persistence and debugging with real credentials,
and keep argument logging off. **Get OAuth Token** and **Clear Token Cache**
suppress their own automatic Super argument capture, including expressions.
For HTTP Request and downstream consumers, use **Private** where available
and display names matching [excludedLoggedData](telemetry-capture.md).
The example relies on `Private:*`. Check the actual project's patterns.
Do not log tokens, authorization headers, response bodies or method inputs.
A secure output reduces accidental capture. The protocol and a String
handoff still use ordinary process memory.

## Choose a grant and client authentication

| Grant | Bind | Notes |
| --- | --- | --- |
| `ClientCredentials` | Client ID, scopes and a registered authentication method | Default. Requires client authentication. Use `None` here only with mutual TLS. |
| `RefreshToken` | Current **Refresh token** and the client's registered authentication | If **New refresh token** is present, replace the stored credential securely and coordinate rotation among jobs. The next call can use the replacement and still get the cached access token. If absent, keep the current value. |
| `JwtBearer` | A signed **JWT bearer assertion** in a secure variable | A trusted issuer supplies the grant assertion. It is separate from the optional client assertion. Respect replay limits and supply a fresh grant where required. |
| `DeviceCode` | Public client ID and **Device authorization endpoint** | Set authentication to `None`. Use only in an eligible attended session. |

[OAuth 2.0](https://www.rfc-editor.org/rfc/rfc6749) distinguishes a grant
from the authentication of the calling client. Set **Client authentication**
to one of these values and leave unrelated fields unbound.

- `Basic` is the default. The activity form-encodes the client ID and secret
  separately before creating the HTTP Basic header.
- `ClientSecretPost` sends **Client secret** as a form field for providers
  requiring this method.
- `PrivateKeyJwt` signs a [client assertion](https://www.rfc-editor.org/rfc/rfc7523)
  with the selected RSA key. The default audience is the exact token endpoint.
  Override **Assertion audience** only for a provider requiring a different
  identifier. Each request uses a fresh ID and an expiration no more than
  60 seconds after issuance. Synchronize executor clocks.
- `None` includes the client ID without a client secret or signed assertion.
  Select it only for the registered public client or certificate-only method.

### Use a certificate

Choose one certificate source. Provide either an absolute local **Certificate
file** path to a PFX of at most 1 MiB and its optional secure password, or
a 40-hex-digit **Certificate thumbprint** from the Windows personal store.
The store defaults to CurrentUser. Select **Use machine store** to use
LocalMachine. Grant the Robot account access to the private key and restrict
file and store permissions. The certificate must be valid and permit digital
signatures if key usage is present. Use RSA of at least 2048 bits for signing.

**Signing algorithm** defaults to `PS256`. [Entra client assertions](https://learn.microsoft.com/en-us/entra/identity-platform/certificate-credentials)
use it with the SHA-256 certificate thumbprint header. Select `RS256` for a
provider that does not accept `PS256`, such as [Okta](#okta). If a provider
needs `kid`, supply the registered **Signing key ID** using 1–128 ASCII
letters, digits or `-._~`.

**Mutual TLS** explicitly sends this certificate to the token endpoint.
Select the provider's [mTLS endpoint](https://www.rfc-editor.org/rfc/rfc8705)
where applicable. This option also supports ECDSA keys of at least 256 bits
for TLS alone. A certificate-bound access token can require the same
certificate on the separate HTTP Request to the resource server. On Windows
a PFX for mutual TLS needs a [temporary key file](security/local-artifacts.md#oauth-token-cache).

### Network settings

Token and device requests use the shared [outbound HTTP profile](outbound-http.md)
for the proxy, trusted certificates, minimum TLS version and timeouts. Its
collector certificate is never implicitly used for these requests.

The activity stops if the profile is invalid. It also stops when
`SUPER_DISABLED=true`, because that switch turns off the settings reader.
It never sends credentials through another proxy or trust store instead.
To pause monitoring only, exclude the sinks with
[`SUPER_DISABLED_EXTENSIONS`](configuration.md#start-with-the-two-operations-switches).
**Clear Token Cache** works in both cases.

### Attended device authorization

Use the [device authorization grant](https://www.rfc-editor.org/rfc/rfc8628)
only with an attended Windows Robot in an interactive session launched from
Assistant or Studio. The host must advertise the job, initiator and license
features and report an attended license. Missing or unknown values fail closed.
Use an HTTPS device endpoint on the same origin as the token endpoint.
Disk reuse and mutual TLS are disabled for this grant.

The [Windows dialog](https://learn.microsoft.com/en-us/windows/win32/api/wtsapi32/nf-wtsapi32-wtssendmessagew)
displays the verification URL and user code. Approve only a request you
initiated on a site you recognize. Sign in, then select **OK**. The dialog
does not open a browser. It closes by itself after five minutes or when the
code expires, whichever comes first. After five minutes the activity keeps
checking until the code expires, so you can still finish signing in. Only
**Cancel** declines the request.

Workflow cancellation ends the activity but cannot close an open system
dialog. The client sends no further requests for that code. Time spent
signing in counts toward the first polling interval. The client honors the
[provider interval](https://www.rfc-editor.org/rfc/rfc8628#section-3.5),
increases it after `slow_down` and stops at expiry. Reuse is limited to this
workflow instance.

## Provider examples

### Microsoft Entra ID

Open the [VB sample](../samples/oauth-entra/README.md) with
`in_RunExample` left false. Register a test confidential client and configure
its [client credentials flow](https://learn.microsoft.com/en-us/entra/identity-platform/v2-oauth2-client-creds-grant-flow).
Replace the placeholder tenant GUID. Use `ClientCredentials`, `ClientSecretPost`
and `https://graph.microsoft.com/.default`. This example uses a read-only
[Microsoft Graph organization request](https://learn.microsoft.com/en-us/graph/api/organization-list?view=graph-rest-1.0).
After approval and configuration, enable the input only in the test job.
Repeat in Windows and cross-platform projects. Confirm HTTP 200 without
recording the token or the response. A loopback provider does not validate
a tenant, license or consent.

### Okta

Set **in_Provider** to `Okta` in the [Basic client sample](../samples/oauth-basic/README.md).
For a [custom authorization server](https://developer.okta.com/docs/guides/implement-grant-type/clientcreds/main/),
choose `ClientCredentials` and `Basic`. Use an endpoint such as
`https://okta.example.org/oauth2/default/v1/token` and an approved custom
scope such as `orders.read`. Supply the application's ID and secure secret.
For an [Okta API service app](https://developer.okta.com/docs/guides/implement-oauth-for-okta-serviceapp/main/)
with private key JWT authentication, use the org server's `/oauth2/v1/token`,
the registered RSA key and the corresponding key ID. Set **Signing algorithm**
to `RS256`. Okta does not accept the `PS256` default. Request only granted
Okta scopes.

Okta [enables DPoP by default](https://support.okta.com/help/s/article/receiving-use-dpop-nonce-error-when-requesting-access-token)
for new service applications. This activity supports bearer tokens only.
For the test application, clear **Require Demonstrating Proof of Possession
(DPoP) header in token requests**. If your policy requires DPoP, use another
client.

### Keycloak

Set **in_Provider** to `Keycloak` in the [Basic client sample](../samples/oauth-basic/README.md).
For a confidential client with service accounts enabled, set **Token endpoint**
to `https://id.example.org/realms/orders/protocol/openid-connect/token`.
Replace the host and realm using [provider metadata](https://www.keycloak.org/securing-apps/oidc-layers).
Choose `ClientCredentials` and `Basic` for a client registered for Basic.
Supply the credential asset. Grant only the [service account roles](https://www.keycloak.org/docs/latest/server_admin/index.html)
required by the API. Leave scopes empty to request the configured defaults.
**Granted scopes** is empty if no client scope is included in the token.

## Cache lifetime and clearing

The in-memory cache holds up to 128 entries per loaded executor library.
Matching includes the exact endpoint, client, scopes, grant and credential
material, authentication options, certificate and outbound profile partition.
A change of credential or scope causes a separate request. The exception is
a rotated refresh token. Its entry matches both the token that was sent and
the replacement.

Concurrent matching requests share one acquisition. Cancelling one workflow
does not stop it for the others, because the provider may already have
consumed the refresh token. The request stops when the last caller cancels.

A cached token must have more than **Refresh early by seconds** remaining.
The default is 60 and the range is 0–3600. The activity measures `expires_in`
from the start of the token request. Use the default unless the issuer has a
shorter lifetime. A token without `expires_in` is never cached, so each call
sends another request. A token that expires before the activity can return it, for example while the
disk cache is in use, is an error.

On Windows, **Use Windows disk cache** enables a separate cache partition
and the [current-user encrypted file](security/local-artifacts.md#oauth-token-cache).
Keep it off for shared accounts or if policy prohibits local persistence.
Other processes with access to that account can use current-user DPAPI.
Separate executors do not coordinate concurrent token acquisition. Use a
single owner for a rotating refresh token.

**Keep disk caching off when the provider rotates refresh tokens.** If the
cache write fails after rotation, the activity faults before returning
**New refresh token**. The provider may already have invalidated the old
token. Reauthorize the grant before continuing.

**Clear Token Cache** drops executor entries and prevents older in-flight
requests from restoring them. **Clear Windows disk cache** also removes
the current user's file. Memory clears even if disk cleanup fails. Other
executors can retain their own memory and create new files. Clearing the
cache neither revokes provider credentials nor clears workflow variables.

## Errors

The client requires a successful JSON bearer response with `access_token`
and `token_type`. The token can contain any visible ASCII character except
a space. If present, `expires_in` must be positive. The client rejects
redirects, oversized responses above 128 KiB and duplicate response fields.

- For `invalid_client`, check the client ID, authentication method,
  credential, certificate and **Signing algorithm**.
- For `invalid_grant`, check the grant, clock, audience and refresh rotation.
- `access_denied` means that the user or a provider policy refused the request.
- `invalid_dpop_proof` and `use_dpop_nonce` mean that the registration
  requires DPoP. This activity supports bearer tokens only.
- If the activity cannot read the outbound HTTP settings, check their value
  and `SUPER_DISABLED`. See [network settings](#network-settings).

Do not retry blindly. Error messages omit provider descriptions and request
bodies. The activity never starts an authorization server or handles passwords
for resource owners.
