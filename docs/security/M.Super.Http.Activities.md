# M.Super.Http.Activities

**Get OAuth Token** gets an access token from the server that the workflow names. **Clear Token Cache** deletes stored
tokens.

## Destinations

| Destination | When | What is sent |
| --- | --- | --- |
| The HTTPS address in **Token endpoint** | No valid token is in the cache | The client ID, the scope and what the sign-in method needs: a client secret, refresh token, assertion or device code |
| The address in **Device authorization endpoint**, on the same host and port | The author chose device sign-in | Client ID and scope |
| [The proxy of the machine](M.Super.Extensions.Core.md#proxy) or the one in the network settings | Always, unless you turn it off or there is none | The name of the destination and, if needed, the sign-in to the proxy |

There is no built-in address. Redirects are refused, so the credentials reach only the address in the workflow. The
request that later uses the token is made by another activity, such as UiPath's **HTTP Request**.

## Data

The package sends no telemetry, and Super's [argument capture](../telemetry-capture.md) skips both activities. The token is an
output, as a `SecureString` unless the author allows plain text. The workflow decides where it goes next.

For device sign-in the activity shows the address and the code of your sign-in server in a window.

## Local files

None by default. **Use Windows disk cache** stores access and refresh tokens in
`%LOCALAPPDATA%\M.Super.Http.Activities\oauth-v1.bin`, encrypted for the Windows account of the Robot.
See [OAuth token cache](local-artifacts.md#oauth-token-cache).

## Secrets

- Client secret, refresh token, assertion and PFX password are `SecureString` inputs. Get them from a credential asset.
- The private key comes from a PFX file or from the Windows certificate store.
- The proxy password comes from the [network settings](../outbound-http.md#route-through-a-proxy). The variables for the proxy of
  the machine can contain one too.

Error messages contain the kind of failure and, if it is a standard code, the server's error code. They leave out the text
of the answer.

## Permissions

- On the Robot, the account that runs the job, and access to the private key if you use a certificate.
- At the identity provider, only the scopes in the step.

## Cryptography

TLS for each request. RSA signs a client assertion and RSA or ECDSA serves mutual TLS. PKCS#12 opens the PFX file. The
SHA-1 thumbprint only finds a certificate in its store. SHA-256 names cache entries, and Windows DPAPI encrypts the
cache file. See the [inventory](cryptography.md#inventory).

## When it fails

It fails closed. The activity raises an error and returns no token if the server refuses, the network settings are
invalid, the disk cache is not usable or `SUPER_DISABLED=true`. It never writes a cache without encryption.
