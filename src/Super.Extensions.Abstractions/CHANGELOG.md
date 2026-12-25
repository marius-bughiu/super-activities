# M.Super.Extensions.Abstractions

## Initial release

- `ConfigurationSource.Policy` identifies a value from the operator's [signed policy](https://github.com/marius-bughiu/super-activities/blob/main/docs/signed-policy.md).

- `RedactionDetectors` recognizes more credentials. These are passwords in connection
  strings and URLs, further Azure, AWS and Google keys, and tokens of providers such as
  GitLab, Slack, Stripe, OpenAI, Anthropic, npm and UiPath. They use the
  [detector IDs](https://github.com/marius-bughiu/super-activities/blob/main/docs/redaction-policy.md#check-what-ran)
  `password`, `cloud-key` and `token`.

- `ConfigurationSource` identifies workbook, base file, overlay and override values.

- Select single detectors by name with a new `RedactionDetectors` constructor.
  `RedactionDetectors.Names` lists them. Another constructor also sets the time limit for documents.
- `RedactionDetectors.Find` takes a time limit for the whole search of a text.
- `ISuppressArgumentCapture` now lives here, in the same namespace. An activity can opt out
  of argument capture without a reference to `M.Super.Extensions`.
- `RedactionDetectors` now implements the experimental `IRedactionDetector`
  contract used by [Guardrails](https://github.com/marius-bughiu/super-activities/blob/main/docs/guardrails.md).
- Join lifecycle observations to [job provenance](https://github.com/marius-bughiu/super-activities/blob/main/docs/job-provenance.md)
  with `IRunContext.ProvenanceId`. Older implementations default to `Guid.Empty`.
- Share offline value detectors and the IRedactionPolicy contract through SUPEREXP001.

- Opt into the shared resolver, asset provider and veto-only configuration policy with SUPEREXP001.
- Build batch sinks and declare extensions without installing a workflow runtime.
- Opt into experimental activity and lifecycle observations, run context, ordering,
  enrichment and redaction with the SUPEREXP001 diagnostic.
- Add a [security review page](https://github.com/marius-bughiu/super-activities/blob/main/docs/security/M.Super.Extensions.Abstractions.md)
  that lists the connections, data, local files, secrets and permissions of this package.

[Security advisories](https://github.com/marius-bughiu/super-activities/security/advisories) · [Telemetry cleanup](https://github.com/marius-bughiu/super-activities/blob/main/docs/telemetry-remediation.md)
