# M.Super.Extensions.Abstractions

## Initial release

- `ConfigurationSource` identifies workbook, base file, overlay and override values.

- `RedactionDetectors` now implements the experimental `IRedactionDetector`
  contract used by [Guardrails](https://github.com/marius-bughiu/super-activities/blob/main/docs/guardrails.md).
- Join lifecycle observations to [job provenance](https://github.com/marius-bughiu/super-activities/blob/main/docs/job-provenance.md)
  with `IRunContext.ProvenanceId`. Older implementations default to `Guid.Empty`.
- Share offline value detectors and the IRedactionPolicy contract through SUPEREXP001.

- Opt into the shared resolver, asset provider and veto-only configuration policy with SUPEREXP001.
- Build batch sinks and declare extensions without installing a workflow runtime.
- Opt into experimental activity and lifecycle observations, run context, ordering,
  enrichment and redaction with the SUPEREXP001 diagnostic.

[Security advisories](https://github.com/marius-bughiu/super-activities/security/advisories) · [Telemetry cleanup](https://github.com/marius-bughiu/super-activities/blob/main/docs/telemetry-remediation.md)
