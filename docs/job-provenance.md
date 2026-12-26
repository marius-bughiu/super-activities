# Which package ran in this job?

Install **M.Super.Audit.Activities** as a direct process dependency and put
**Super Initialize** first in the entry point. This opts the process into
collection and delivery, even without a query activity. If the project restricts
extension types, allow `Super.Audit.Activities.JobProvenanceExtension`. Self-hosted
workflows can pass a `JobProvenanceExtension` to `UseSuperExtensions`.

1. Review who can see the host name, process, package identity, versions and file
   hashes at every enabled destination. Set retention before enabling collection.
2. Place **Get Job Provenance** after the work you want to inspect. Bind **Record**
   to a String variable. This returns a new JSON snapshot each time. Without an
   active collector the activity throws `InvalidOperationException`.
3. To compare the snapshot with the deployment inventory, supply **Expected SBOM**
   as JSON text from a trusted copy of the build report. Keep both strings out of
   logs. Super suppresses argument capture on this activity. Other activities,
   workflow persistence and Robot logging can still retain copies.

## Identify a package

The collector reads the [executor's project directory](run-context.md) for this job.
It looks beside the extracted project, at `<id>/<version>`, `content` or
`lib/<tfm>` within that version directory. For a custom layout it needs a usable
process key and version for the adjacent archive name and an exact match between
the installed and packed project manifests. A display name alone cannot identify
the archive. The collector checks package identity and version in the nuspec.

UiPath's [Robot configuration](https://docs.uipath.com/robot/standalone/2026.10/admin-guide/configuration-files)
allows a custom `PackagesInstallationFolder`. In service mode the default profile
depends on the job user. Audit never searches other users' profiles or asks
Orchestrator for the missing archive. `PackageSaveWithoutNupkg` can leave only
extracted files. In that case expect missing package evidence even if assemblies
are observable.

| `data.job.package.signature` | Interpretation |
| --- | --- |
| `unsigned` | The identified archive has no root `.signature.p7s`. |
| `signed-unverified` | The [NuGet primary signer](https://github.com/NuGet/Home/wiki/Package-Signatures-Technical-Details) supplied a readable certificate. `signerSha256` is its SHA-256 thumbprint. The primary signer may be a repository. |
| `unavailable` | The job gave insufficient location information or the archive could not be read. |
| `invalid` | The identity, manifest, archive or signature data failed a structural check. |

Compare `package.sha256` with the approved **whole archive**, including any
signature. Missing evidence is null. A certificate fingerprint alone proves
neither integrity nor trust. Apply [Robot signature verification](https://docs.uipath.com/robot/standalone/latest/admin-guide/package-signature-verification)
at installation. An extracted file can differ from an archive member. Changing
files after load can also change the on-disk evidence.

## Read the records

Version `1.0.0` is a separate JSON contract. It does not use the
[security event envelope](telemetry/security/1.2.0.md), which [AI records](ai-audit-records.md) of this package use.
The prefix follows the [Super conventions](telemetry/1.2.0.md).
Each delivered event has one JSON string in `Record`. For example, an assembly
observed after initialization can produce this event.

```json
{
  "type": "io.github.marius_bughiu.super.job.provenance.assembly",
  "schemaVersion": "1.0.0",
  "provenanceId": "cc8ecbea-81d1-45b0-aede-f2f8bd5960ca",
  "eventTime": "2026-12-23T08:30:00Z",
  "data": {
    "index": 2,
    "initialLoad": false,
    "assembly": {
      "name": "Orders",
      "version": "1.2.3.0",
      "pkt": "",
      "sha256": "8e383ef000fd38ed527a2c39f662c04cbde979e7e799163ff7ee31a98d287ee5"
    }
  }
}
```

`eventTime` is the UTC observation time. Use `io.github.marius_bughiu.super.`
before each type below. Ignore additional fields in compatible versions.

| Type | Contents of `data` |
| --- | --- |
| `job.provenance` | `job`, `initialCount` and `truncated` at collection start |
| `job.provenance.assembly` | Zero-based `index`, `initialLoad` and one `assembly` |
| `job.provenance.drift` | Counts of `added`, `removed` and `changed` names plus `truncated` when a comparison finds differences |
| `job.provenance.snapshot` | Activity output only. `job`, UTC `started`, `truncated`, `assemblies` and `drift` with name arrays or null when no comparison was requested |

`job` contains `workflowInstanceId`, `traceId`, optional `jobId`, `isChildExecutor`,
`resumeSuspended`, `processName`, `processVersion`, `host`, `os`, `dotNetVersion`,
`robotVersion`, `workflowVersion`, `superVersion` and `package`. The package object
has `id`, `version`, `sha256`, `signature` and `signerSha256`. Robot version uses
the informational version of a recognized executor entry assembly when available.
The SDK version alone cannot establish that value. Unknown values can be null.

Join [lifecycle callbacks](workflow-events.md) by `e.Run.ProvenanceId`. A dispatcher
reserves this GUID before run start, including when discovery runs later or no
collector is enabled. Portable observers can read `IRunContext.ProvenanceId`.
A normal repeat of Super Initialize keeps the session. A successful retry after
configuration failure can replace its header and restart the index under the
same ID. A new dispatcher on reload gets a fresh ID. Use the workflow instance ID
across activations. Resumed callbacks refer to the current dispatcher. `e.Run.Segment` gives the
order of the [parts of a suspended job](workflow-attachment.md#segments).

If the operator set a [signed policy](signed-policy.md), `job.policy` has its `id`, `version` and `sha256`. Otherwise it is null.

### Delivery and privacy

Register a sink extension implementing `IRunRecordSink`. In `EnqueueRecord`,
submit the immutable event to [`SinkPipeline.TryEnqueueExplicit`](sink-delivery.md)
and return promptly. The enabled Application Insights sink does this for both
dimension settings. Event names match the record type. The other dimensions use
the same prefix with `job.provenance.id`, `workflow.instance.id`, `trace.id` and,
when available, `job.key`. These explicit records bypass activity sampling.
Queues can drop events. Check [delivery counters](diagnostics.md) before treating
a missing record as evidence. Audit has no independent network destination.

The collector omits account names, project paths, workflow labels and raw SBOM
text. [Redaction](telemetry-capture.md) applies to variable labels before JSON
serialization. Text exceeding the configured length or 512 bytes after JSON
escaping becomes null. Fixed schema keys, timestamps, typed IDs and numeric counts
keep their types. File digests and public key tokens are computed hex fields.
Adding `Record` to sensitive names prevents delivery to sinks. The workflow can
still request a local snapshot.

## Interpret the assembly list

The collector includes registered extension assemblies and loaded managed files
within the project. A recognized NuGet cache can also supply assemblies under
`lib/<tfm>`. It includes DLLs directly in the version directory only when the
executor selects that directory as the project. System and UiPath platform assemblies, unrelated cache folders and
dynamic assemblies are excluded from project discovery. The assembly's public
key token (`pkt`) can be empty, as can the file digest for an unreadable or
in-memory assembly. SHA-256 values come from the file at observation time.
The 512-entry digest cache shared with discovery keys on path, size and last
write time. Replacing a file while preserving all three can leave a stale value.

The [assembly load callback](https://learn.microsoft.com/en-us/dotnet/api/system.appdomain.assemblyload)
queues weak references. The dispatcher checks new loads during tracking, on a
query and at shutdown. A collectible assembly can disappear before that check.
The pending queue and distinct inventory each hold at most 512 entries. Check
`truncated` on the latest snapshot. Jobs sharing a package directory can observe
each other's loaded files. Presence does not establish that a job invoked code
in that file.

### Compare with a build

```sh
super sbom ./Orders.1.0.0.nupkg --configfile ./nuget.config --output orders.cdx.json
```

Use [Super CLI output](project-sbom.md) in CycloneDX 1.6, CycloneDX 1.7 or
SPDX 2.3 format, up to 8 MiB of UTF-8. Invalid or unsupported input throws
`FormatException`. The activity never follows file paths or URLs in this input.

Compare managed files by simple name, ignoring case. An observed name absent
from the report is **added**. An expected name with any observed version and
SHA-256 pair outside its approved variants is **changed**. A missing digest
cannot establish a match. **Removed** means unobserved so far. The report can
include unused libraries, build tools and dependencies loaded from other caches.
Native and unidentified DLLs do not participate. Investigate these differences
before using a count as a deployment gate.

## Startup cost

A local Release run on macOS 27.0.1 arm64 with SDK 10.0.302 timed invocation
through entry to the first step after Super Initialize. The test reuses cached
workflow metadata, warms up ten pairs and alternates order over 100 measured
pairs per runtime. It uses a Robot API double, two registered assemblies, a small
unsigned test archive (380–383 bytes with Audit) and an in-memory receiver.

| Runtime | Control median / p95 | Audit median / p95 | Difference of medians |
| --- | --- | --- | --- |
| .NET 8.0.34 | 0.164 / 0.260 ms | 0.320 / 0.540 ms | +0.156 ms |
| .NET 10.0.10 | 0.182 / 0.274 ms | 0.320 / 0.465 ms | +0.138 ms |

Reproduce after a Release build, running one target at a time.

```sh
dotnet test tests/Super.Audit.Activities.Tests -c Release -f net8.0 --no-build \
  --filter FullyQualifiedName~MeasureStartupThroughFirstStep --logger 'console;verbosity=detailed'
```

Repeat with `-f net10.0`. These are warm in-process measurements. Hashing reads
the whole package for each activation. Cold starts, signed archives, large files,
network storage and executor policy can change the result. For
[Robot qualification](robot-compatibility.md), repeat with production-sized
test packages in user and service modes. Compare known unsigned and signed
archive hashes and certificate fingerprints. Check the missing-archive case,
the displayed Robot version and an assembly loaded during execution.
