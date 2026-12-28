# M.Super.Http.Activities

## Unreleased

- Each activity lets a separate workflow [attach without Super Initialize](https://github.com/marius-bughiu/super-activities/blob/main/docs/workflow-attachment.md#attach-without-super-initialize)
  if its caller passes a trace context.
- Add [Get OAuth Token](https://github.com/marius-bughiu/super-activities/blob/main/docs/oauth.md)
  for client credentials, refresh tokens, JWT bearer and attended device code.
- Add **Clear Token Cache** for executor memory and the optional Windows user cache.
- Add [Send GraphQL Request](https://github.com/marius-bughiu/super-activities/blob/main/docs/graphql.md)
  with dictionary or JSON variables, secure bearer tokens, partial data on GraphQL errors and optional
  bounded pagination. Document the new HTTPS destination and error properties in the security review.
- Add [Create JWT and Validate JWT](https://github.com/marius-bughiu/super-activities/blob/main/docs/signing.md)
  with an allow-list of algorithms and public keys from a key set, a PEM text or a shared secret.
- Add [Sign AWS Request](https://github.com/marius-bughiu/super-activities/blob/main/docs/signing.md#sign-an-aws-request)
  for Signature Version 4.
- Add [Verify Webhook Signature](https://github.com/marius-bughiu/super-activities/blob/main/docs/signing.md#verify-a-webhook)
  for Standard Webhooks, GitHub, Stripe, Slack, Shopify and custom HMAC formats.
- Add a [security review page](https://github.com/marius-bughiu/super-activities/blob/main/docs/security/M.Super.Http.Activities.md)
  that lists the connections, data, local files, secrets and permissions of this package.

Review [security advisories](https://github.com/marius-bughiu/super-activities/security/advisories)
and [telemetry cleanup guidance](https://github.com/marius-bughiu/super-activities/blob/main/docs/telemetry-remediation.md)
before using production data.
