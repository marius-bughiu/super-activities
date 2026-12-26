# Sign requests, check tokens and verify webhooks

`M.Super.Http.Activities` has four activities for signatures. They work without Super Initialize and without Integration
Service, in Windows and cross-platform projects.

| Activity | Use it to |
| --- | --- |
| **Create JWT** | Sign a JSON Web Token for an API that trusts your key |
| **Validate JWT** | Check the signature, issuer, audience and lifetime of a token |
| **Sign AWS Request** | Get the headers for a request to AWS that another activity sends |
| **Verify Webhook Signature** | Check that a webhook comes from the sender who has the shared secret |

The automated tests use the published examples of the standards and vendors. Stripe and Shopify publish only the format,
so we made their examples ourselves. Nothing here has run in Studio, on a live Robot or against a live service. See the
[open checks](robot-compatibility.md#check-the-signature-activities).

To sign in to an identity provider with a certificate, use [Get OAuth Token](oauth.md) with `PrivateKeyJwt` instead of a
token of your own.

## Choose what happens with an invalid token or request

**Validate JWT** and **Verify Webhook Signature** stop with an error by default. To branch in the workflow, turn off
**Throw on invalid** and check **Is valid** before you use anything from the token or the body. **Failure reason** says what
is wrong and contains no value from the input.

Wrong settings are always an error, whatever you choose. Examples are a missing key, an unknown algorithm or a key set that
cannot be downloaded. The step never treats an input as valid because it could not check it.

## Create a token

1. Select **Algorithm**. The default is `PS256`. Ask the receiver what it accepts.
2. Set exactly one key.

   | Algorithm | Key |
   | --- | --- |
   | `PS256`, `PS384`, `PS512`, `RS256`, `RS384`, `RS512` | RSA key with 2048 to 8192 bits |
   | `ES256`, `ES384`, `ES512` | EC key on P-256, P-384 or P-521, in this order |
   | `HS256`, `HS384`, `HS512` | **Shared secret** with at least 32, 48 or 64 bytes |

   An RSA or EC key is a PEM text in **Private key**, a PFX file or a certificate in the Windows store. A PEM key must not
   have a password. The certificate options have the same limits as [Get OAuth Token](oauth.md).
3. Set **Issuer**, **Subject** and **Audience** as the receiver expects them. Put other claims as one JSON object into
   **Additional claims**. A claim that is set twice is an error.
4. Bind **Token** to a `SecureString`. If the next activity needs a `String`, turn on **Allow plain text output** and bind
   **Plain text token** in the smallest scope.

The step sets `iat`, `exp` and a random `jti`. The token expires after 300 seconds unless you change **Lifetime in seconds**. You
can set `iat`, `nbf` and `jti` in the additional claims. A token is signed and not encrypted. Everyone who gets it can read the claims.

## Validate a token

Set all of these. None of them has a default that accepts more than you expect.

- **Allowed algorithms**: the names that you accept, such as `RS256` or `RS256, ES256`. The token cannot add one. The name
  `none` does not exist here. One list cannot have HS algorithms together with others.
- **Issuer** and **Audience**: compared exactly, with upper and lower case. A token without one of them is not valid.
- One source of [keys](#keys). A **Public key** that fits none of the allowed algorithms is an error of the settings.

The token must have an expiry time. **Clock tolerance in seconds** is 60 by default and 600 at most. It applies to `exp` and
`nbf`. A token with the `crit` header is refused, because it asks for an extension that this step does not have. Addresses and
keys inside the token (`jku`, `x5u`, `jwk`, `x5c`) are never used.

**Claims** and **Header** have the JSON of a valid token and are empty for any other one. Read a claim with
[Query JSON](json-activities.md). The step does not know your access rules. Check scopes and roles in the workflow.

This step suits a token that proves who sent something to your job. Access tokens that you got for an API are for that API. Do
not check them here.

### Keys

- **Key set URL** is the HTTPS address of a JSON Web Key Set. You find it as `jwks_uri` in the
  `/.well-known/openid-configuration` document of the issuer. Put it into the reviewed configuration and never take it from
  the token. The step does not read that document itself.
- **Public key** needs no network. It takes a PEM public key or the JSON of a key set.
- **Shared secret** is only for HS algorithms. A public key or a certificate is refused here, because everyone who knows it could sign with it.
  The step recognizes PEM, DER and JSON Web Keys, also as Base64, Base64Url or Hex text.

The download uses the [network settings](outbound-http.md) of Super Extensions. It follows no redirect, stops at 256 KB and needs a
trusted certificate. With `SUPER_DISABLED=true` the step fails if it needs the download. The other key sources and activities
continue to work.

The executor process keeps a key set in memory for one hour. If the token names an unknown key, the step downloads the set
once more, but at most once a minute for each address. A key that the issuer removes stays valid here for up to one hour.

Steps that wait for the same download share its result, also when it fails. A step that starts later tries again.

Keys for encryption, RSA keys below 2048 bits, other key types and keys that the system cannot use are ignored. The other keys of the
set still work.

## Sign an AWS request

**Sign AWS Request** makes the headers of [Signature Version 4](https://docs.aws.amazon.com/IAM/latest/UserGuide/reference_sigv-create-signed-request.html).
It sends nothing. The request itself needs another activity, such as
[HTTP Request](https://docs.uipath.com/activities/other/latest/developer/http-request).

1. Set **Method**, **URL**, **Region** and **Service**. The service is the name in signatures, such as `execute-api`, `s3`,
   `lambda` or `sqs`.
2. Set the access key. With temporary credentials also set **Session token**. Prefer temporary credentials with few permissions.
3. Set the body as **Body text** or **Body bytes**, exactly as the request sends it. Text is signed as UTF-8.
4. Put headers that AWS must check into **Headers**, such as `X-Amz-Target`. All of them are signed.
5. Pass all entries of **Signed headers** to the request at once. AWS accepts them only for a few minutes. Sign again for each attempt,
   so do not use the retry of the HTTP activity.

The signature covers the address, the body and the signed headers. If one of them changes on the way, AWS answers with
`SignatureDoesNotMatch`. Note these points.

- Write a space in the address as `%20` and a plus sign as `%2B`. A plain `+` in the query is an error, because services read it in
  different ways. For Amazon S3 it is an error in the path too, because S3 reads it as a space.
- Leave out a header that the client can change, such as `Content-Type` or `User-Agent`. Whether HTTP Request changes a signed
  header is [not checked yet](robot-compatibility.md#check-the-signature-activities).
- Amazon S3 reads the encoded path once and the other services read it twice. The step follows the name of the service. For S3 it
  signs `%2F` in the path as a slash.
- S3 and OpenSearch Serverless (`aoss`) need the hash of the body in `x-amz-content-sha256`. The step adds this header for them. For
  another service that needs it, put it into **Headers** with the SHA-256 hash of the body in lower case.
- With the value `UNSIGNED-PAYLOAD` in `x-amz-content-sha256`, the signature does not cover the body. Use it only where the service asks for
  it, as [VPC Lattice](https://docs.aws.amazon.com/vpc-lattice/latest/ug/sigv4-authenticated-requests.html) (`vpc-lattice-svcs`) does.
- **Signed headers** contains the session token and a valid signature. Keep it in the smallest scope and out of logs.

Signature Version 4a, presigned addresses, S3 Express session tokens and bodies in chunks are not supported.

## Verify a webhook

The signature covers the body byte by byte. Pass the body as it arrived.

- **Body bytes** is the safest input. **Body text** works if the text was read as UTF-8 without a change. A byte order mark that a
  reader removes, a new line at the end or another character set makes the check fail.
- A body that was parsed and written again has other spaces or another order. It can never be verified.

The [documentation of the HTTP Webhook connector](https://docs.uipath.com/integration-service/automation-cloud/latest/user-guide/uipath-http-webhook-authentication)
of Integration Service names no check of vendor signatures. We have not checked whether its trigger keeps the original
body. Use an intake that does. Examples are a small HTTP endpoint that stores the body as a file or in a queue item, together
with the headers.

1. Select **Sender**.

   | Sender | Header with the signature | Signed time |
   | --- | --- | --- |
   | `StandardWebhooks` | `webhook-signature`, version `v1` | Yes |
   | `GitHub` | `X-Hub-Signature-256` | No |
   | `Stripe` | `Stripe-Signature` | Yes |
   | `Slack` | `X-Slack-Signature` | Yes |
   | `Shopify` | `X-Shopify-Hmac-SHA256` | No |
   | `Custom` | As you describe it | As you describe it |

2. Bind **Headers** to a `Dictionary(Of String, String)` with the headers of the request. More headers do no harm.
3. Bind **Secret** to the signing secret from a credential store. Keep the prefix `whsec_`. While the sender changes its secret,
   set the old one as **Previous secret**.
4. Set the body.

### Stop a repeated request

**Replay window in seconds** is 300 by default. A request with an older time is not valid, and neither is one from the future. If the
workflow reads a request later, for example from a queue, set a longer window. Better check it before it goes into the queue.

The window does not stop a second copy within these minutes, and GitHub and Shopify sign no time at all. Use the ID inside the body, or
`webhook-id` for Standard Webhooks, as the key of [Run Once](run-once.md). The delivery IDs in the headers of GitHub and Shopify
are not signed.

### Describe another sender

Select `Custom` and fill in these properties. Read them in the documentation of the sender.

| Property | Example |
| --- | --- |
| **Signature header** | `X-Signature` |
| **Signature prefix** | `sha256=`, or empty |
| **Signature encoding** | `Hex` or `Base64` |
| **Hash** | `Sha256`, `Sha384` or `Sha512` |
| **Timestamp header** | `X-Timestamp` with Unix seconds or milliseconds, or empty |
| **Signed content** | `{timestamp}.{body}` |
| **Secret encoding** | `Utf8`, `Base64`, `Base64Url` or `Hex` |

**Signed content** must contain `{body}` once. If you set a timestamp header, it must contain `{timestamp}` too. A time outside the signature
would prove nothing.

Some senders put no separator between the two, as in `{timestamp}{body}`. Then the timestamp must be in milliseconds. If seconds were valid
too, digits could move between the timestamp and the body and the signature would still match. A digit is not a separator.

For a [webhook of UiPath Orchestrator](https://docs.uipath.com/orchestrator/automation-cloud/latest/user-guide/about-webhooks), set the header
`X-UiPath-Signature` and the encoding `Base64`, and leave the other properties at their defaults.

SHA-1 signatures, such as `X-Hub-Signature` of GitHub, and signatures with a public key, such as `v1a` and `v2a` of Standard
Webhooks, are not supported. A public key as **Secret** is an error.

## Secrets and telemetry

Get each key and secret from a credential store as a `SecureString`. Super's [argument capture](telemetry-capture.md) skips all four
activities, and their error messages contain no value from the inputs. This does not cover the log of the Robot or the activity that
uses the outputs.

The [cryptography inventory](security/cryptography.md) lists each algorithm. All of them run in the libraries of the operating
system.
