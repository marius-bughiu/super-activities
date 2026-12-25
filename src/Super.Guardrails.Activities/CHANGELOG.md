# M.Super.Guardrails.Activities

## Unreleased

- Add Screen Prompt Injection, Wrap Untrusted Text, Check Output Policy and Sanitize Markup.
  See the [offline guardrails guide](https://github.com/marius-bughiu/super-activities/blob/main/docs/guardrails.md)
  for configuration and limitations.
- Use the shared detectors from M.Super.Extensions.Abstractions through M.Super.Extensions.
  Install M.Super.Json.Activities separately for structured output validation.
- **Check Output Policy** also blocks replies with a password in a connection string or URL and
  with tokens of [more providers](https://github.com/marius-bughiu/super-activities/blob/main/docs/security-rules.md#recognized-formats).
- Add a [security review page](https://github.com/marius-bughiu/super-activities/blob/main/docs/security/M.Super.Guardrails.Activities.md)
  that lists the connections, data, local files, secrets and permissions of this package.

Review [security advisories](https://github.com/marius-bughiu/super-activities/security/advisories)
and [telemetry cleanup guidance](https://github.com/marius-bughiu/super-activities/blob/main/docs/telemetry-remediation.md)
before using production data.
