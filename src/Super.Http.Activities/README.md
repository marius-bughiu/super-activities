![Super Activities logo](https://raw.githubusercontent.com/marius-bughiu/super-activities/main/assets/super-activities.png)

# M.Super.Http.Activities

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

[Send GraphQL Request](https://github.com/marius-bughiu/super-activities/blob/main/docs/graphql.md)
accepts the secure token directly. Send variables as a dictionary or JSON object.
Read the data as JSON or collect nodes from a connection with page and item limits.
On GraphQL errors, catch `GraphQLException` to inspect partial data privately.

**Create JWT** and **Validate JWT** sign and check JSON Web Tokens. **Sign AWS
Request** makes the headers for a request to AWS. **Verify Webhook Signature**
checks requests of GitHub, Stripe, Slack, Shopify, Standard Webhooks and other
senders that use HMAC. It needs the exact body of the request. See the
[signature guide](https://github.com/marius-bughiu/super-activities/blob/main/docs/signing.md).

See the [OAuth guide](https://github.com/marius-bughiu/super-activities/blob/main/docs/oauth.md)
for provider examples, trust configuration, certificate options and deployment
checks. Validate the sign-in flow and API permissions in a test tenant before
deployment. A local mock provider cannot establish access in your environment.

## Call an API

1. Enable the [UiPath Official feed](https://pkgs.uipath.com/official/index.json)
   and install this package directly. NuGet restores M.Super.Extensions.
2. Place **Super Initialize** first in the workflow for **SUPER-001**.
3. Set **Token endpoint** to the provider's HTTPS token URL. Supply the
   client ID, authentication method, credentials and scopes. Treat the
   endpoint as trusted deployment configuration.
4. Bind the token to the next activity. The [Microsoft Entra example](https://github.com/marius-bughiu/super-activities/tree/main/samples/oauth-entra)
   shows the explicit String handoff for **HTTP Request**. Keep argument
   logging off, restrict access to the project and never log token values.

Review [security advisories](https://github.com/marius-bughiu/super-activities/security/advisories)
and [telemetry cleanup guidance](https://github.com/marius-bughiu/super-activities/blob/main/docs/telemetry-remediation.md)
before using production data.

## Security review

The [security page of this package](https://github.com/marius-bughiu/super-activities/blob/main/docs/security/M.Super.Http.Activities.md)
lists every connection, local file, secret and permission. It also says what happens when something fails.
