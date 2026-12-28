# M.Super.Http.Activities

**Get OAuth Token** gets an access token from the server that the workflow names. **Clear Token Cache** deletes stored
tokens. The [signature activities](../signing.md) **Create JWT**, **Validate JWT**, **Sign AWS Request** and **Verify Webhook
Signature** work on the machine. Of these four, only **Validate JWT** can use the network.
[Send GraphQL Request](../graphql.md) posts a document and its variables to the API chosen by the author.

## Destinations

| Destination | When | What is sent |
| --- | --- | --- |
| The HTTPS address in **Token endpoint** | No valid token is in the cache | The client ID, the scope and what the sign-in method needs: a client secret, refresh token, assertion or device code |
| The address in **Device authorization endpoint**, on the same host and port | The author chose device sign-in | Client ID and scope |
| The HTTPS address in **Key set URL** of **Validate JWT** | No key set of the last hour is in memory, or the token names an unknown key | A request without a body, credentials or the token |
| The HTTPS address in **Endpoint** of **Send GraphQL Request** | Once, or once per requested page | Query, optional operation name, variables including any cursor, headers and optional bearer token |
| [The proxy of the machine](M.Super.Extensions.Core.md#proxy) or the one in the network settings | When configured and the destination is not bypassed | The name of the destination and, if needed, the sign-in to the proxy |

There is no built-in address. Redirects are refused, so the credentials reach only the address in the workflow. The
request that later uses the token is made by another activity, such as **Send GraphQL Request** or UiPath's **HTTP Request**.
The [identity connection](../outbound-http.md) bypasses the proxy for loopback and omits the collector certificate.

The key set address never comes from a token. An unknown key causes at most one download a minute for each address, and an
answer above 256 KB is refused. Steps that wait for a download share its result.

## Data

The package sends no telemetry, and Super's [argument capture](../telemetry-capture.md) skips all activities. The token is an
output, as a `SecureString` unless the author allows plain text. The workflow decides where it goes next.

**Create JWT** returns its token in the same way. **Validate JWT** returns the claims of a valid token as text. **Signed headers** of
**Sign AWS Request** contains the session token, because the request needs it.

For device sign-in the activity shows the address and the code of your sign-in server in a window.

GraphQL results and the error properties `ErrorsJson` and `PartialDataJson` contain untrusted server data.
They can repeat inputs. Keep them private, including in later steps and exception handlers.

## Local files

None by default. **Use Windows disk cache** stores access and refresh tokens in
`%LOCALAPPDATA%\M.Super.Http.Activities\oauth-v1.bin`, encrypted for the Windows account of the Robot.
See [OAuth token cache](local-artifacts.md#oauth-token-cache).

## Secrets

- Client secret, refresh token, assertion and PFX password are `SecureString` inputs. Get them from a credential asset.
- The private key comes from a PFX file or from the Windows certificate store. **Create JWT** also takes one as a PEM text in a
  `SecureString`.
- Shared secrets of tokens and webhooks, the secret access key and the session token of AWS are `SecureString` inputs too.
- **Send GraphQL Request** accepts the secure **Access token** directly. Custom headers are plain text.
  Keep credentials out of the endpoint, document, variables, project files and logs.
- The proxy password comes from the [network settings](../outbound-http.md#route-through-a-proxy). The variables for the proxy of
  the machine can contain one too.

Error messages contain the kind of failure and, if it is a standard code, the server's error code. They leave out the text
of the answer.

## Permissions

- On the Robot, the account that runs the job, and access to the private key if you use a certificate.
- At the identity provider, only the scopes in the step. A key set is public and needs no permission.
- At the GraphQL service, only the fields and operations the job needs. Use a fixed trusted address.

## Cryptography

TLS for each request. RSA signs a client assertion and RSA or ECDSA serves mutual TLS. PKCS#12 opens the PFX file. The
SHA-1 thumbprint only finds a certificate in its store. SHA-256 names cache entries, and Windows DPAPI encrypts the
cache file.

The signature activities use RSA and ECDSA with SHA-256, SHA-384 or SHA-512, and HMAC-SHA-256, HMAC-SHA-384 or HMAC-SHA-512. The author lists the algorithms that a token can
have. `none` does not exist. A public key or a certificate in PEM, DER or JSON Web Key form is refused as a shared secret, also as Base64,
Base64Url or Hex text. HMAC values are compared in constant time.
See the [inventory](cryptography.md#inventory).

## When it fails

It fails closed. The activity raises an error and returns no token if the server refuses, the network settings are
invalid, the disk cache is not usable or `SUPER_DISABLED=true`. It never writes a cache without encryption.

**Validate JWT** and **Verify Webhook Signature** raise an error for an invalid input. If the author turns that off, **Is valid** is
false and the claims are empty. Wrong settings and a failed download are errors in any case. With `SUPER_DISABLED=true`
only the download fails.

**Send GraphQL Request** fails before sending if a bound access token is missing,
the connection path or profile is invalid or `SUPER_DISABLED=true`.
HTTP failures expose the status without response text. GraphQL errors on HTTP success raise
`GraphQLException` with the failing page's details outside the exception message. A malformed reply
or an exceeded byte limit fails the step. A page or item limit can return a truncated array.
If `hasNextPage` is true, a repeated cursor fails the step even at a limit.
Cancellation or timeout cannot undo a mutation already sent.
