# M.Super.Http.Activities

## Unreleased

- Each activity lets a separate workflow [attach without Super Initialize](https://github.com/marius-bughiu/super-activities/blob/main/docs/workflow-attachment.md#attach-without-super-initialize)
  if its caller passes a trace context.
- Add [Get OAuth Token](https://github.com/marius-bughiu/super-activities/blob/main/docs/oauth.md)
  for client credentials, refresh tokens, JWT bearer and attended device code.
- Add **Clear Token Cache** for executor memory and the optional Windows user cache.
- Add a [security review page](https://github.com/marius-bughiu/super-activities/blob/main/docs/security/M.Super.Http.Activities.md)
  that lists the connections, data, local files, secrets and permissions of this package.

Review [security advisories](https://github.com/marius-bughiu/super-activities/security/advisories)
and [telemetry cleanup guidance](https://github.com/marius-bughiu/super-activities/blob/main/docs/telemetry-remediation.md)
before using production data.
