Use **Get OAuth Token** before a protected API call in a Windows or
cross-platform UiPath workflow. Keep credentials in an Orchestrator Credential
asset or an equivalent secret store. The default **Access token** output is
a `SecureString`. Only opt into the additional plain text output at a
boundary that requires it, such as HTTP Request in WebAPI 2.5.3.

Choose client credentials for a registered application, refresh token for
an existing user grant, or JWT bearer for an assertion issued by a trusted
party. Device code requires a local attended Windows Robot. **Clear Token
Cache** removes reusable tokens from executor memory and optionally the
Windows user cache. Disk storage starts off.

**Send GraphQL Request** accepts the secure token directly. It sends a document and
variables, returns JSON and can collect nodes with page and item limits. The
workflow tests use a local HTTPS server. Studio and Robot checks are pending.

**Create JWT** and **Validate JWT** sign and check JSON Web Tokens. **Sign AWS
Request** makes the headers for a request to AWS. **Verify Webhook Signature**
checks requests of GitHub, Stripe, Slack, Shopify, Standard Webhooks and other
senders that use HMAC. It needs the exact body of the request. See the
[signature guide](https://github.com/marius-bughiu/super-activities/blob/main/docs/signing.md).

See the [OAuth guide](https://github.com/marius-bughiu/super-activities/blob/main/docs/oauth.md)
for provider examples, trust configuration, certificate options and deployment
checks. Validate the sign-in flow and API permissions in a test tenant before
deployment. A local mock provider cannot establish access in your environment.
